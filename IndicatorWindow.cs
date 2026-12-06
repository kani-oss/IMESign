using System.Runtime.InteropServices;
using System.Windows;
using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Threading;

namespace IMESign;

/// <summary>IME状態を短時間だけ表示し、フォーカスとクリックを奪わないウィンドウ。</summary>
internal sealed class IndicatorWindow : Window
{
    // 拡張スタイル定数。背後アプリのクリックと入力フォーカスを維持するために使用する。
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExLayered = 0x00080000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const int GwlExStyle = -20;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    // WPFへ渡すPNG面、消灯タイマー、プレビュー後に閉じるかのモード。
    private readonly System.Windows.Controls.Image _image;
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private readonly bool _closeAfterHide;
#if IMESIGN_ENABLE_DIAGNOSTICS
    private long _activeDisplayId;
    private long _activeSampleId;
    private long _activeRequestedAt;
    private long _hideTimerStartedTimestamp;
    private long _hideTimerDisplayId;
    private long _hideTimerSampleId;
    private EventHandler? _renderHandler;
    private bool _hasShownBefore;
    private long _sourceInitializedTimestamp;
    internal string? LastRenderTermination { get; private set; }
    internal long ActiveRenderDisplayId => _activeDisplayId;
#endif

    /// <summary>透過PNG描画面と自動非表示タイマーを用意する。</summary>
    /// <param name="closeAfterHide">プレビュー用窓で非表示後に閉じる場合true。</param>
    public IndicatorWindow(bool closeAfterHide = false)
    {
        _closeAfterHide = closeAfterHide;
        Width = 48;
        Height = 48;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        _image = new System.Windows.Controls.Image { Stretch = System.Windows.Media.Stretch.Uniform };
        Content = _image;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnHideTimer;
    }

    /// <summary>状態画像を読み、設定サイズ・時間でカーソル付近へ表示する。</summary>
    /// <param name="state">画像を決める既知のIME状態。</param>
    /// <param name="settings">サイズ、表示時間、カスタム画像の設定。</param>
    /// <param name="origin">診断用の固定ラベル。個人情報は含めない。</param>
    /// <param name="sampleId">親サンプル識別子。通常ビルドでは未使用。</param>
    /// <param name="displayId">表示要求識別子。通常ビルドでは未使用。</param>
    /// <param name="queuedTimestamp">Dispatcher投入時刻。直接呼び出し時は0。</param>
    /// <param name="wasDispatched">この呼び出しがDispatcherキュー経由で到着した場合true。</param>
    public void ShowState(ImeState state, AppSettings settings, string origin = "Unknown", long sampleId = 0, long displayId = 0, long queuedTimestamp = 0, bool wasDispatched = false)
    {
        var hasUiAccess = Dispatcher.CheckAccess();
#if IMESIGN_ENABLE_DIAGNOSTICS
        var requestedAt = queuedTimestamp == 0 ? Stopwatch.GetTimestamp() : queuedTimestamp;
#endif
        DiagnosticLog.Write("UI_DISPATCH", $"Origin={origin} HasAccess={hasUiAccess} Requested=true");
        if (!hasUiAccess)
        {
            try
            {
#if IMESIGN_ENABLE_DIAGNOSTICS
                var dispatcherQueuedAt = Stopwatch.GetTimestamp();
#else
                const long dispatcherQueuedAt = 0;
#endif
                var operation = Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                    new Action(() => ShowState(state, settings, origin, sampleId, displayId, dispatcherQueuedAt, true)));
                _ = operation.Task.ContinueWith(task =>
                {
                    if (task.IsFaulted && task.Exception is { } exception)
                        DiagnosticLog.WriteException("UI_DISPATCH_EXCEPTION", exception);
                }, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("UI_DISPATCH_EXCEPTION", ex);
            }
            return;
        }

        if (state is not (ImeState.On or ImeState.Off))
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            EndRenderNotification(displayId, "DisplayInvalidated");
#endif
            DiagnosticLog.Write("POPUP_SUPPRESSED", $"Origin={origin} Reason=InvalidImeState State={state}");
            return;
        }

        try
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            StartRenderNotification(sampleId, displayId, requestedAt);
            var uiStarted = Stopwatch.GetTimestamp();
            if (wasDispatched)
                DiagnosticLog.WriteMetric("DISPATCHER_QUEUE_WAIT", 0, sampleId, 0, displayId,
                    requestedAt, uiStarted, "Destination=IndicatorWindow Priority=Normal");
            else
                DiagnosticLog.WriteMetric("UI_DIRECT_ENTRY", 0, sampleId, 0, displayId,
                    requestedAt, uiStarted, "DispatcherQueueWait=NotApplicable");
#endif
            DiagnosticLog.Write("POPUP_CALL", $"Origin={origin} State={state} Size={settings.Size} DurationSeconds={settings.DurationSeconds}");
            Width = Height = settings.Size;
            Opacity = 1;
            _image.Source = ImeImageProvider.Load(state, state == ImeState.On ? settings.OnImagePath : settings.OffImagePath, sampleId, displayId);
#if IMESIGN_ENABLE_DIAGNOSTICS
            var showStarted = Stopwatch.GetTimestamp();
            var alreadyVisible = IsVisible;
            if (!alreadyVisible) Show();
            var showCompleted = Stopwatch.GetTimestamp();
            var firstShow = !_hasShownBefore;
            _hasShownBefore = true;
            var sourceInitMs = firstShow && _sourceInitializedTimestamp > showStarted
                ? Stopwatch.GetElapsedTime(showStarted, _sourceInitializedTimestamp).TotalMilliseconds : 0;
            DiagnosticLog.WriteMetric("POPUP_SHOW", 0, sampleId, 0, displayId,
                showStarted, showCompleted, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"Outcome={(alreadyVisible ? "UpdatedVisibleWindow" : "Shown")} FirstEver={firstShow} SourceInitialized={_sourceInitializedTimestamp != 0} SourceInitializedBeforeShow={_sourceInitializedTimestamp != 0 && _sourceInitializedTimestamp <= showStarted} SourceInitRelativeMs={sourceInitMs:F3}"));
#else
            if (!IsVisible) Show();
#endif
#if IMESIGN_ENABLE_DIAGNOSTICS
            var positionStarted = Stopwatch.GetTimestamp();
#else
            const long positionStarted = 0;
#endif
            var position = PositionNearCursor();
            DiagnosticLog.WriteMetric("POPUP_POSITION", 0, sampleId, 0, displayId,
                positionStarted, Stopwatch.GetTimestamp(), $"Result={position.Result}");
#if IMESIGN_ENABLE_DIAGNOSTICS
            var timerUpdateStarted = Stopwatch.GetTimestamp();
            var timerWasActive = _timer.IsEnabled;
#endif
            _timer.Stop();
            _timer.Interval = TimeSpan.FromSeconds(settings.DurationSeconds);
            _timer.Start();
#if IMESIGN_ENABLE_DIAGNOSTICS
            var timerStarted = Stopwatch.GetTimestamp();
            _hideTimerStartedTimestamp = timerStarted;
            _hideTimerDisplayId = displayId;
            _hideTimerSampleId = sampleId;
            DiagnosticLog.WriteMetric(timerWasActive ? "POPUP_TIMER_RESET" : "POPUP_TIMER_STARTED",
                0, sampleId, 0, displayId, timerUpdateStarted, timerStarted,
                $"DurationSeconds={settings.DurationSeconds} WasActive={timerWasActive} IsActive={_timer.IsEnabled}");
#endif
            DiagnosticLog.Write("POPUP_VISIBLE",
                $"Origin={origin} PositionResult={position.Result} X={position.X} Y={position.Y} " +
                $"Left={Left:0.##} Top={Top:0.##} Width={Width:0.##} Height={Height:0.##} " +
                $"Opacity={Opacity:0.##} ImageOpacity={_image.Opacity:0.##} " +
                $"ImagePixelWidth={(_image.Source as BitmapSource)?.PixelWidth.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None"} ImagePixelHeight={(_image.Source as BitmapSource)?.PixelHeight.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None"} " +
                $"ImageActualWidth={_image.ActualWidth:0.##} ImageActualHeight={_image.ActualHeight:0.##} " +
                $"Visibility={Visibility} IsVisible={IsVisible} NativeVisible={IsNativeVisible()} TimerActive={_timer.IsEnabled} Topmost={Topmost} " +
                $"AllowsTransparency={AllowsTransparency} WindowStyle={WindowStyle} ExStyle={ReadExtendedStyle()}");
        }
        catch (Exception ex)
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            EndRenderNotification(displayId, "DisplayException");
#endif
            DiagnosticLog.WriteException("POPUP_EXCEPTION", ex);
        }
    }

    /// <summary>HWND生成後にクリック透過とNoActivateを付け、ネイティブ可視性を確認する。</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
#if IMESIGN_ENABLE_DIAGNOSTICS
        _sourceInitializedTimestamp = Stopwatch.GetTimestamp();
        DiagnosticLog.WriteMetric("POPUP_SOURCE_INITIALIZED", 0, _activeSampleId, 0, _activeDisplayId,
            _activeRequestedAt, _sourceInitializedTimestamp, "Meaning=HwndCreatedNotPresented");
#endif
        ApplyClickThroughStyles();
    }

    /// <summary>閉じた窓のDispatcherTimer購読を外し、タイマーを止める。</summary>
    protected override void OnClosed(EventArgs e)
    {
#if IMESIGN_ENABLE_DIAGNOSTICS
        var timerStoppedAt = Stopwatch.GetTimestamp();
        var timerWasActive = _timer.IsEnabled;
#endif
        _timer.Stop();
#if IMESIGN_ENABLE_DIAGNOSTICS
        DiagnosticLog.WriteMetric("POPUP_TIMER_STOPPED", 0, _hideTimerSampleId, 0,
            _hideTimerDisplayId, _hideTimerStartedTimestamp, timerStoppedAt,
            $"Reason=WindowClosed WasActive={timerWasActive}");
        EndRenderNotification(_activeDisplayId, "Closed");
#endif
        DiagnosticLog.Write("POPUP_CLOSED", $"Visibility={Visibility} IsVisible={IsVisible}");
        base.OnClosed(e);
    }

    /// <summary>指定時間後に非表示化し、プレビュー窓なら閉じる。</summary>
    private void OnHideTimer(object? sender, EventArgs e)
    {
#if IMESIGN_ENABLE_DIAGNOSTICS
        var timerFiredAt = Stopwatch.GetTimestamp();
        var timerStartedAt = _hideTimerStartedTimestamp;
        var timerDisplayId = _hideTimerDisplayId;
        var timerSampleId = _hideTimerSampleId;
#endif
        _timer.Stop();
#if IMESIGN_ENABLE_DIAGNOSTICS
        EndRenderNotification(_activeDisplayId, "Timeout");
        DiagnosticLog.WriteMetric("POPUP_TIMER_FIRED", 0, timerSampleId, 0,
            timerDisplayId, timerStartedAt, timerFiredAt,
            $"Reason=Timeout DurationMs={_timer.Interval.TotalMilliseconds:F0}");
#endif
        Hide();
        DiagnosticLog.Write("POPUP_HIDDEN", $"Reason=Timeout Visibility={Visibility} IsVisible={IsVisible}");
        if (_closeAfterHide) Close();
    }

#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>一回限りの描画通知を開始し、前要求が残っていれば置換として解除する。</summary>
    /// <param name="sampleId">親サンプルID。</param>
    /// <param name="displayId">表示要求ID。</param>
    /// <param name="requestedAt">表示要求またはDispatcher投入時刻。</param>
    internal void StartRenderNotification(long sampleId, long displayId, long requestedAt)
    {
        EndRenderNotification(_activeDisplayId, "Replaced");
        _activeDisplayId = displayId;
        _activeSampleId = sampleId;
        _activeRequestedAt = requestedAt;
        EventHandler handler = (sender, args) => OnRendering(displayId, sampleId, requestedAt, sender, args);
        _renderHandler = handler;
        System.Windows.Media.CompositionTarget.Rendering += handler;
    }

    /// <summary>診断用の一回限りイベント購読が残っているか返す。</summary>
    internal bool IsRenderNotificationSubscribed => _renderHandler is not null;

    /// <summary>現在の計測に属する描画通知だけを処理し、古い通知から新要求を保護する。</summary>
    /// <param name="displayId">イベント購読時に捕捉した表示要求ID。</param>
    /// <param name="sampleId">イベント購読時に捕捉した親サンプルID。</param>
    /// <param name="requestedAt">表示要求の開始単調時刻。</param>
    /// <param name="sender">CompositionTargetのイベント元。</param>
    /// <param name="e">WPF描画通知情報。</param>
    private void OnRendering(long displayId, long sampleId, long requestedAt, object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        var notified = Stopwatch.GetTimestamp();
        if (!EndRenderNotification(displayId, "RenderingNotified", true)) return;
        DiagnosticLog.WriteMetric("WPF_RENDERING_NOTIFIED", 0, sampleId, 0,
            displayId, requestedAt, notified,
            "Meaning=RenderingCallbackNotPhysicalPresentation");
    }

    /// <summary>指定DisplayIdの計測だけを終了し、購読解除と通知有無・理由を記録する。</summary>
    /// <param name="displayId">終了対象の表示要求ID。</param>
    /// <param name="reason">描画通知、置換、非表示、期限切れ、例外、終了等の固定理由。</param>
    /// <param name="notified">CompositionTarget.Renderingを取得した場合true。</param>
    /// <returns>対象計測を終了した場合true。古いIDなら何も変更せずfalse。</returns>
    internal bool EndRenderNotification(long displayId, string reason, bool notified = false)
    {
        var handler = _renderHandler;
        if (handler is null || _activeDisplayId != displayId) return false;
        System.Windows.Media.CompositionTarget.Rendering -= handler;
        _renderHandler = null;
        var termination = $"DisplayId={displayId} Notified={notified} Reason={reason}";
        LastRenderTermination = termination;
        DiagnosticLog.Write("WPF_RENDERING_END", termination);
        return true;
    }

    /// <summary>アプリ終了時にCompositionTargetの静的イベント購読を解除する。</summary>
    internal void StopDiagnostics()
    {
        EndRenderNotification(_activeDisplayId, "ApplicationExit");
    }
#endif

    /// <summary>USER32拡張スタイルでクリック透過・非アクティブを設定する。</summary>
    /// <remarks>HWND作成後に設定し、画像表示中も入力フォーカスを前面アプリに残す。</remarks>
    private void ApplyClickThroughStyles()
    {
        // WS_EX_TRANSPARENTとWS_EX_NOACTIVATEを設定し、背後の入力操作を妨げない。
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = GetWindowLong(hwnd, GwlExStyle);
        // SetWindowLongの0は「以前のスタイルが0」か「失敗」の両方があるため、直前のLastErrorを消してから判定する。
        Marshal.SetLastPInvokeError(0);
        var previousStyle = SetWindowLong(hwnd, GwlExStyle, style | WsExTransparent | WsExToolWindow | WsExNoActivate);
        var styleError = Marshal.GetLastPInvokeError();
        if (previousStyle == 0 && styleError != 0)
            DiagnosticLog.Write("POPUP_SET_STYLE_FAILED", $"Win32Error={styleError}");
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        var actualStyle = GetWindowLong(hwnd, GwlExStyle);
        DiagnosticLog.Write("POPUP_WINDOW_STYLE",
            $"HwndPresent={hwnd != IntPtr.Zero} ExStyle={actualStyle} Layered={(actualStyle & WsExLayered) != 0} " +
            $"ClickThrough={(actualStyle & WsExTransparent) != 0} ToolWindow={(actualStyle & WsExToolWindow) != 0} " +
            $"NoActivate={(actualStyle & WsExNoActivate) != 0} Topmost={Topmost} AllowsTransparency={AllowsTransparency}");
    }

    /// <summary>USER32から現在の拡張スタイルを読み、診断と再適用判定に使う。</summary>
    private int ReadExtendedStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        return hwnd == IntPtr.Zero ? 0 : GetWindowLong(hwnd, GwlExStyle);
    }

    /// <summary>WPFのVisibilityではなくOSの実HWNDが可視か確認する。</summary>
    private bool IsNativeVisible()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd);
    }

    /// <summary>マウスアクティブ化通知を処理済みにし、表示窓へのフォーカス移動を拒否する。</summary>
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate) { handled = true; return new IntPtr(MaNoActivate); }
        return IntPtr.Zero;
    }

    /// <summary>モニター作業領域とDPIから画面内に収まる表示座標を計算する。</summary>
    private (string Result, int? X, int? Y) PositionNearCursor()
    {
        // モニターごとの作業領域で座標を制限し、画面端と混在DPIでのはみ出しを防ぐ。
        if (!GetCursorPos(out var point))
        {
            var error = Marshal.GetLastWin32Error();
            DiagnosticLog.Write("POPUP_POSITION", $"Result=GetCursorPosFailed Win32Error={error}");
            return ($"GetCursorPosFailed_Win32_{error}", null, null);
        }
        var monitor = MonitorFromPoint(point, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            var error = Marshal.GetLastWin32Error();
            DiagnosticLog.Write("POPUP_POSITION", $"Result=GetMonitorInfoFailed Win32Error={error}");
            return ($"GetMonitorInfoFailed_Win32_{error}", null, null);
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        var dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        var scale = dpi / 96d;
        var widthPx = (int)Math.Ceiling(Width * scale);
        var heightPx = (int)Math.Ceiling(Height * scale);
        var leftPx = Math.Clamp(point.X + 18, info.Work.Left, Math.Max(info.Work.Left, info.Work.Right - widthPx));
        var topPx = Math.Clamp(point.Y + 18, info.Work.Top, Math.Max(info.Work.Top, info.Work.Bottom - heightPx));
        // HWND_TOPMOSTを適用しつつ、非アクティブ状態と現在サイズを保って位置だけ変更する。
        var positioned = SetWindowPos(hwnd, new IntPtr(-1), leftPx, topPx, 0, 0, SwpNoActivate | SwpNoSize);
        var positionError = positioned ? 0 : Marshal.GetLastWin32Error();
        var rectRead = GetWindowRect(hwnd, out var actualRect);
        DiagnosticLog.Write("POPUP_POSITION",
            $"Result={(positioned ? "Success" : $"SetWindowPosFailed_Win32_{positionError}")} X={leftPx} Y={topPx} Dpi={dpi} WidthPx={widthPx} HeightPx={heightPx} " +
            $"RectRead={rectRead} ActualLeftPx={(rectRead ? actualRect.Left : -1)} ActualTopPx={(rectRead ? actualRect.Top : -1)} " +
            $"ActualWidthPx={(rectRead ? actualRect.Right - actualRect.Left : -1)} ActualHeightPx={(rectRead ? actualRect.Bottom - actualRect.Top : -1)}");
        return (positioned ? "Success" : $"SetWindowPosFailed_Win32_{positionError}", leftPx, topPx);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
}
