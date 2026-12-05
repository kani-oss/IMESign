using System.Runtime.InteropServices;
using System.Windows;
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
    public void ShowState(ImeState state, AppSettings settings, string origin = "Unknown")
    {
        var hasUiAccess = Dispatcher.CheckAccess();
        DiagnosticLog.Write("UI_DISPATCH", $"Origin={origin} HasAccess={hasUiAccess} Requested=true");
        if (!hasUiAccess)
        {
            try
            {
                var operation = Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                    new Action(() => ShowState(state, settings, origin)));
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
            DiagnosticLog.Write("POPUP_SUPPRESSED", $"Origin={origin} Reason=InvalidImeState State={state}");
            return;
        }

        try
        {
            DiagnosticLog.Write("POPUP_CALL", $"Origin={origin} State={state} Size={settings.Size} DurationSeconds={settings.DurationSeconds}");
            Width = Height = settings.Size;
            Opacity = 1;
            _image.Source = ImeImageProvider.Load(state, state == ImeState.On ? settings.OnImagePath : settings.OffImagePath);
            if (!IsVisible) Show();
            var position = PositionNearCursor();
            _timer.Stop();
            _timer.Interval = TimeSpan.FromSeconds(settings.DurationSeconds);
            _timer.Start();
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
            DiagnosticLog.WriteException("POPUP_EXCEPTION", ex);
        }
    }

    /// <summary>HWND生成後にクリック透過とNoActivateを付け、ネイティブ可視性を確認する。</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyClickThroughStyles();
    }

    /// <summary>閉じた窓のDispatcherTimer購読を外し、タイマーを止める。</summary>
    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        DiagnosticLog.Write("POPUP_CLOSED", $"Visibility={Visibility} IsVisible={IsVisible}");
        base.OnClosed(e);
    }

    /// <summary>指定時間後に非表示化し、プレビュー窓なら閉じる。</summary>
    private void OnHideTimer(object? sender, EventArgs e)
    {
        _timer.Stop();
        Hide();
        DiagnosticLog.Write("POPUP_HIDDEN", $"Reason=Timeout Visibility={Visibility} IsVisible={IsVisible}");
        if (_closeAfterHide) Close();
    }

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
