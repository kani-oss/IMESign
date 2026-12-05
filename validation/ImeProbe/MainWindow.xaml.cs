using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace ImeProbe;

/// <summary>IME取得APIの挙動を手動比較するためのデスクトップ検証窓。製品コードとは分離する。</summary>
public partial class MainWindow : Window
{
    // 0x0005はデスクトップWin32で保証されない候補値。応答を仮定せずログに記録して実機で検証する。
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectFocus = 0x8005;
    private const uint WineventOutOfContext = 0;
    private const int SampleIntervalMs = 200;
    private const uint WmImeControl = 0x0283;
    // IMC_GETOPENSTATUS (0x0005)はWindows CE資料にはあるがWin32公開一覧にない。生応答のみを検証する。
    private const int ImcGetOpenStatusCandidate = 0x0005;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SmtoErrorOnExit = 0x0020;
    private static readonly TimeSpan LogInterval = TimeSpan.FromMilliseconds(500);
    private static readonly UTF8Encoding LogEncoding = new(false);

    // ネイティブフックが有効な間delegateを保持し、GCによる無効化を防ぐ。
    private readonly WinEventProc _callback;
    private readonly DispatcherTimer _timer;
    private readonly EventHandler _timerTickHandler;
    private readonly Dictionary<string, IntPtr> _lastFocusWindowByApp = new(StringComparer.Ordinal);
    private readonly Queue<string> _history = new();
    private readonly string _logPath;
    private IntPtr _foregroundHook;
    private IntPtr _focusHook;
    private long _eventSequence;
    private long _lastRenderedEventSequence = -1;
    private string _lastEvent = "起動";
    private string _lastEventApp = "Other";
    private DateTimeOffset _lastLogTime = DateTimeOffset.MinValue;

    /// <summary>ログ先、WPFタイマー、ネイティブ通知コールバックを初期化する。</summary>
    public MainWindow()
    {
        InitializeComponent();
        _callback = OnWinEvent;
        _timerTickHandler = (_, _) => Sample();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SampleIntervalMs) };
        _timer.Tick += _timerTickHandler;
        _logPath = Path.Combine(FindProjectDirectory(), "ime-probe.log");
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    /// <summary>ログファイルを準備してWinEvent hookと定期サンプルを開始する。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LogPathText.Text = $"ログ: {_logPath} （入力文字・タイトル・HWNDは記録しません）";
        try
        {
            File.AppendAllText(_logPath, $"# run-start\t{DateTimeOffset.Now:O}{Environment.NewLine}", LogEncoding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddHistory($"ログ初期化失敗: {ex.GetType().Name}");
        }

        _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground,
            IntPtr.Zero, _callback, 0, 0, WineventOutOfContext);
        _focusHook = SetWinEventHook(EventObjectFocus, EventObjectFocus,
            IntPtr.Zero, _callback, 0, 0, WineventOutOfContext);
        if (_foregroundHook == IntPtr.Zero || _focusHook == IntPtr.Zero)
            AddHistory("WinEvent hook登録失敗。ログのTICK行で状態を確認してください。");
        _timer.Start();
    }

    /// <summary>手動検証終了時にタイマーとOS登録hookを解放する。</summary>
    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _timer.Tick -= _timerTickHandler;
        // 終了時にOSへ登録したフックを解放する。
        if (_focusHook != IntPtr.Zero) _ = UnhookWinEvent(_focusHook);
        if (_foregroundHook != IntPtr.Zero) _ = UnhookWinEvent(_foregroundHook);
    }

    /// <summary>前面・フォーカスイベントを記録し、直近候補を短期間だけ保持する。</summary>
    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint eventThread, uint eventTime)
    {
        if (hwnd == IntPtr.Zero) return;
        var app = GetAppLabel(hwnd);
        _lastEvent = eventType == EventSystemForeground ? "Foreground" : "Focus";
        _lastEventApp = app;
        if (eventType == EventObjectFocus && IsTargetApp(app))
        {
            // 対象アプリごとに最後のフォーカスHWNDを保持し、タスクバー等の通知で上書きしない。
            _lastFocusWindowByApp[app] = hwnd;
        }
        Interlocked.Increment(ref _eventSequence);
    }

    /// <summary>現在の前面・GUIフォーカスを調べ、比較対象APIの結果を定期記録する。</summary>
    /// <remarks>プローブのみ固定アプリラベルを表示する。ログにはタイトル、入力文字、HWND、ファイルパスを含めない。</remarks>
    private void Sample()
    {
        var timestamp = DateTimeOffset.Now;
        var foreground = SafeGetForegroundWindow(out var foregroundCall);
        var foregroundApp = GetAppLabel(foreground);
        var (focus, guiFocusResult) = GetGuiFocus(foreground);
        var focusApp = GetAppLabel(focus);
        var focusSource = focus == IntPtr.Zero ? "None" : "GetGUIThreadInfo";

        if (!IsTargetApp(focusApp) && IsTargetApp(foregroundApp) &&
            _lastFocusWindowByApp.TryGetValue(foregroundApp, out var cachedFocus))
        {
            focus = cachedFocus;
            focusApp = foregroundApp;
            focusSource = "WinEventFocusCache";
        }

        var candidateWindow = IntPtr.Zero;
        var candidateApp = "Other";
        var candidateSource = "NoTargetWindow";
        if (IsTargetApp(focusApp) && focus != IntPtr.Zero)
        {
            candidateWindow = focus;
            candidateApp = focusApp;
            candidateSource = focusSource;
        }
        else if (IsTargetApp(foregroundApp) && foreground != IntPtr.Zero)
        {
            candidateWindow = foreground;
            candidateApp = foregroundApp;
            candidateSource = "ForegroundWindow";
        }
        else if (IsTargetApp(_lastEventApp) && _lastFocusWindowByApp.TryGetValue(_lastEventApp, out var eventFocus))
        {
            candidateWindow = eventFocus;
            candidateApp = _lastEventApp;
            candidateSource = "WinEventFocusCache";
        }

        var foregroundImm = ReadImmStatus(foreground);
        var focusImm = ReadImmStatus(focus);
        var candidateImm = ReadImmStatus(candidateWindow);
        var defaultIme = ReadDefaultImeStatus(candidateWindow);
        var sequence = Interlocked.Read(ref _eventSequence);
        var eventChanged = sequence != _lastRenderedEventSequence;

        CurrentStatus.Text =
            $"前面: {foregroundApp} GetForegroundWindow={foregroundCall} IMM32={foregroundImm}\n" +
            $"フォーカス: {focusApp} GetGUIThreadInfo={guiFocusResult} IMM32={focusImm}\n" +
            $"照会対象: {candidateApp}/{candidateSource} IMM32={candidateImm}\n" +
            $"既定IME窓: {candidateApp} WM_IME_CONTROL/0x5={defaultIme}";

        if (eventChanged)
        {
            AddHistory($"{timestamp:HH:mm:ss.fff} {_lastEvent} app={_lastEventApp}\n{CurrentStatus.Text}");
            _lastRenderedEventSequence = sequence;
        }

        if (timestamp - _lastLogTime >= LogInterval)
        {
            WriteDiagnosticSample(timestamp, foregroundApp, foregroundImm, foregroundCall,
                focusApp, guiFocusResult, focusImm, candidateApp, candidateSource, candidateImm, defaultIme, sequence);
            _lastLogTime = timestamp;
        }
    }

    /// <summary>状態やAPI結果を個人情報を含まない固定フィールドに整形して記録する。</summary>
    private void WriteDiagnosticSample(DateTimeOffset timestamp, string foregroundApp, string foregroundImm,
        string foregroundCall, string focusApp, string guiFocusResult, string focusImm, string candidateApp,
        string candidateSource, string candidateImm, string defaultIme, long sequence)
    {
        var time = timestamp.ToString("O");
        var lines = new List<string>
        {
            $"{time}\tTICK\tForeground={foregroundApp}\tGetForegroundWindow={foregroundCall}" +
            $"\tFocus={focusApp}\tGetGUIThreadInfo={guiFocusResult}\tFocusIMM32={focusImm}" +
            $"\tLastEvent={_lastEvent}:{_lastEventApp}\tevent={sequence}",
            $"{time}\tIMM32\t{foregroundApp}\tForegroundWindow\t{foregroundImm}",
            IsTargetApp(candidateApp)
                ? $"{time}\tIMM32\t{candidateApp}\t{candidateSource}\t{candidateImm}"
                : $"{time}\tIMM32\tNoTarget\t{candidateSource}\tNotAttempted_NoTargetHandle",
            IsTargetApp(candidateApp)
                ? $"{time}\tDEFAULT_IME_WM_CONTROL\t{candidateApp}\t{candidateSource}\t{defaultIme}"
                : $"{time}\tDEFAULT_IME_WM_CONTROL\tNoTarget\t{candidateSource}\tNotAttempted_NoTargetHandle"
        };

        try
        {
            File.AppendAllLines(_logPath, lines, LogEncoding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddHistory($"ログ書き込み失敗: {ex.GetType().Name}");
        }
    }

    /// <summary>ImmGetContext経由の状態取得を試し、コンテキスト失敗とON/OFFを区別する。</summary>
    private static string ReadImmStatus(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "NotAttempted_NoWindowHandle";
        IntPtr context;
        try
        {
            context = ImmGetContext(hwnd);
        }
        catch (Exception ex)
        {
            return $"Exception_ImmGetContext:{ex.GetType().Name}";
        }
        if (context == IntPtr.Zero) return "NoContext";

        var status = "Unknown";
        try
        {
            // HIMC取得成功後に限ってFALSEをIME OFFとして分類する。
            status = ImmGetOpenStatus(context) ? "Acquired_ON" : "Acquired_OFF";
        }
        catch (Exception ex)
        {
            status = $"Exception_ImmGetOpenStatus:{ex.GetType().Name}";
        }
        try
        {
            if (!ImmReleaseContext(hwnd, context)) status += "_ReleaseFailed";
        }
        catch (Exception ex)
        {
            status += $"_ReleaseException:{ex.GetType().Name}";
        }
        return status;
    }

    /// <summary>既定IME窓にWM_IME_CONTROLを送る方式を試し、応答・タイムアウト等を分類する。</summary>
    private static string ReadDefaultImeStatus(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "NotAttempted_NoWindowHandle";
        IntPtr imeWindow;
        try
        {
            imeWindow = ImmGetDefaultIMEWnd(hwnd);
        }
        catch (Exception ex)
        {
            return $"Exception_ImmGetDefaultIMEWnd:{ex.GetType().Name}";
        }
        if (imeWindow == IntPtr.Zero) return "NoDefaultIMEWindow";

        try
        {
            // 応答しない別スレッドを待ち続けないよう、読み取りメッセージに上限を設ける。
            var completed = SendMessageTimeout(imeWindow, WmImeControl,
                new IntPtr(ImcGetOpenStatusCandidate), IntPtr.Zero,
                SmtoAbortIfHung | SmtoErrorOnExit, 150, out var response);
            if (completed != IntPtr.Zero) return $"Response_{response.ToInt64()}";

            var error = Marshal.GetLastWin32Error();
            return error == 1460 ? "Timeout" : $"SendFailed_Win32_{error}";
        }
        catch (Exception ex)
        {
            return $"Exception_SendMessageTimeout:{ex.GetType().Name}";
        }
    }

    /// <summary>USER32から前面GUIスレッドの入力フォーカスを取得する。</summary>
    private static (IntPtr Focus, string Result) GetGuiFocus(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero) return (IntPtr.Zero, "NoForegroundWindow");
        try
        {
            var threadId = GetWindowThreadProcessId(foreground, out _);
            if (threadId == 0) return (IntPtr.Zero, "NoForegroundThread");
            var info = new GuiThreadInfo { CbSize = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (!GetGUIThreadInfo(threadId, ref info))
                return (IntPtr.Zero, $"Failed_Win32_{Marshal.GetLastWin32Error()}");
            return info.HwndFocus == IntPtr.Zero
                ? (IntPtr.Zero, "Success_NoFocusHandle")
                : (info.HwndFocus, "Success_FocusHandle");
        }
        catch (Exception ex)
        {
            return (IntPtr.Zero, $"Exception:{ex.GetType().Name}");
        }
    }

    /// <summary>前面ウィンドウ取得を隔離し、失敗理由を状態ラベルで返す。</summary>
    private static IntPtr SafeGetForegroundWindow(out string result)
    {
        try
        {
            var window = GetForegroundWindow();
            result = window == IntPtr.Zero ? "NoForegroundWindow" : "Success";
            return window;
        }
        catch (Exception ex)
        {
            result = $"Exception:{ex.GetType().Name}";
            return IntPtr.Zero;
        }
    }

    /// <summary>検証画面向けに対象アプリを固定ラベルへ変換する。プロセス名をログへ出さない。</summary>
    private static string GetAppLabel(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "Other";
        try
        {
            var threadId = GetWindowThreadProcessId(hwnd, out var processId);
            if (threadId == 0 || processId == 0) return "Other";
            var processName = Process.GetProcessById((int)processId).ProcessName;
            return processName.ToLowerInvariant() switch
            {
                "notepad" => "Notepad",
                "chrome" => "Chrome",
                "code" => "VS Code",
                "imeprobe" => "Probe",
                _ => "Other"
            };
        }
        catch (Exception)
        {
            return "Other";
        }
    }

    /// <summary>プローブ画面上で比較対象として表示する3アプリだけを選別する。</summary>
    private static bool IsTargetApp(string appLabel) => appLabel is "Notepad" or "Chrome" or "VS Code";

    /// <summary>プローブプロジェクトのログ配置先を実行ディレクトリの親から探す。</summary>
    private static string FindProjectDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ImeProbe.csproj"))) return directory.FullName;
        return AppContext.BaseDirectory;
    }

    /// <summary>画面内の短い履歴を上限付きで更新する。ファイルログとは別に扱う。</summary>
    private void AddHistory(string text)
    {
        _history.Enqueue(text);
        while (_history.Count > 100) _history.Dequeue();
        History.Text = String.Join(Environment.NewLine + "--------------------" + Environment.NewLine, _history);
        History.ScrollToEnd();
    }

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint eventThread, uint eventTime);

    /// <summary>GetGUIThreadInfoの結果を受け取るネイティブ互換構造体。</summary>
    /// <remarks>構造体サイズとメンバー順はWin32宣言と一致させる必要がある。</remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint CbSize, Flags;
        public IntPtr HwndActive, HwndFocus, HwndCapture, HwndMenuOwner, HwndMoveSize, HwndCaret;
        public Rect RcCaret;
    }
    /// <summary>Win32 APIが使う左上・右下座標の矩形値。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventProc callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hwnd);
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);
    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmGetOpenStatus(IntPtr context);
    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(IntPtr hwnd, IntPtr context);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
