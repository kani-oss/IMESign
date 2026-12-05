using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Threading;

namespace IMESign;

/// <summary>前面アプリのテキスト入力フォーカスとIME状態を監視する。</summary>
internal sealed class ImeMonitor : IDisposable
{
    // WinEvent通知で変化を検出し、250msサンプルで通知欠落や同一入力欄内のIME切替を補う。
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectFocus = 0x8005;
    private const uint WineventOutOfContext = 0;
    private const uint GaRootOwner = 3;
    private readonly ImeStateReader _reader;
    private readonly IndicatorWindow _indicator;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private readonly WinEventDelegate _callback;
    private readonly AutomationFocusWorker _automationWorker;
    private AutomationFocusElement _automationFocus = AutomationFocusElement.Unavailable("NoFocusedElement");
    private long _automationFocusGeneration = -1;
    private IntPtr _automationFocusRoot;
    private long _automationFocusReceivedTimestamp;
    private long _lastAppliedAutomationRequestId;
    private long _lastLoggedAutomationTimeoutRequestId;
    private long _nextAutomationRequestId;
    private long _focusGeneration;
    // 以下の状態はサンプル間の差分検出に使う。HWNDはログへ出さず、毎回前面ルートを検証してから使う。
    private IntPtr _lastFocusWindow;
    private long _lastFocusTimestamp;
    private IntPtr _foregroundHook;
    private IntPtr _focusHook;
    private IntPtr _lastTarget;
    private ImeState _lastState = ImeState.Unknown;
    private bool _lastTextInputFocused;
    private bool _focusEvent;
    private IntPtr _focusEventWindow;
    private bool _foregroundEvent;
    private IntPtr _foregroundEventWindow;
    private IntPtr _lastForegroundRoot;
    private volatile bool _disposed;
    private DateTimeOffset _lastSampleLog = DateTimeOffset.MinValue;

    /// <summary>取得器、表示窓、共有設定を受け取り、UIスレッド上のサンプルタイマーを準備する。</summary>
    public ImeMonitor(ImeStateReader reader, IndicatorWindow indicator, AppSettings settings)
    {
        _reader = reader;
        _indicator = indicator;
        _settings = settings;
        _callback = OnWinEvent;
        _automationWorker = new AutomationFocusWorker(QueryFocusedElement, QueueAutomationResult);
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _timer.Tick += OnTick;
    }

    /// <summary>監視機能の有効状態。変更は診断記録し、呼び出し元が設定を保存する。</summary>
    public bool Enabled
    {
        get => _settings.Enabled;
        set
        {
            if (_settings.Enabled == value) return;
            _settings.Enabled = value;
            DiagnosticLog.Write("FEATURE_ENABLED", $"Value={value}");
        }
    }

    /// <summary>前面・フォーカス通知を登録して状態サンプルを開始する。</summary>
    public void Start()
    {
        DiagnosticLog.Write("MONITOR_START", $"DispatcherAccess={_timer.Dispatcher.CheckAccess()} IntervalMs={(int)_timer.Interval.TotalMilliseconds}");
        var foregroundError = 0;
        var focusError = 0;
        try
        {
            _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero,
                _callback, 0, 0, WineventOutOfContext);
            if (_foregroundHook == IntPtr.Zero) foregroundError = Marshal.GetLastWin32Error();
        }
        catch (Exception ex)
        {
            foregroundError = -1;
            DiagnosticLog.WriteException("WINEVENT_FOREGROUND_HOOK_EXCEPTION", ex);
        }
        try
        {
            _focusHook = SetWinEventHook(EventObjectFocus, EventObjectFocus, IntPtr.Zero,
                _callback, 0, 0, WineventOutOfContext);
            if (_focusHook == IntPtr.Zero) focusError = Marshal.GetLastWin32Error();
        }
        catch (Exception ex)
        {
            focusError = -1;
            DiagnosticLog.WriteException("WINEVENT_FOCUS_HOOK_EXCEPTION", ex);
        }
        DiagnosticLog.Write("WINEVENT_HOOKS",
            $"Foreground={(_foregroundHook != IntPtr.Zero ? "Registered" : $"Failed_Win32_{foregroundError}")} Focus={(_focusHook != IntPtr.Zero ? "Registered" : $"Failed_Win32_{focusError}")}");
        try
        {
            _timer.Start();
            DiagnosticLog.Write("MONITOR_TIMER", $"Started={_timer.IsEnabled} DispatcherAccess={_timer.Dispatcher.CheckAccess()}");
        }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("MONITOR_TIMER_EXCEPTION", ex);
        }
    }

    /// <summary>ネイティブコールバックでは軽いフラグだけ更新し、UI Automationを呼び出さない。</summary>
    /// <param name="hook">発生元のWinEvent hook識別子。診断監視では個別処理しない。</param>
    /// <param name="eventType">前面変更またはオブジェクトフォーカスのイベント番号。</param>
    /// <param name="hwnd">イベントを起こしたウィンドウ。ログには値を出さない。</param>
    /// <param name="idObject">フォーカスイベント対象のアクセシビリティObject ID。</param>
    /// <param name="idChild">対象UI要素の子ID。</param>
    /// <param name="eventThread">イベント発生GUIスレッドID。</param>
    /// <param name="eventTime">OSのイベント時刻情報。</param>
    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime)
    {
        if (eventType == EventSystemForeground)
        {
            Interlocked.Increment(ref _focusGeneration);
            _foregroundEvent = true;
            _foregroundEventWindow = hwnd;
            DiagnosticLog.Write("WINEVENT_FOREGROUND", $"WindowPresent={hwnd != IntPtr.Zero}");
        }
        else if (eventType == EventObjectFocus)
        {
            Interlocked.Increment(ref _focusGeneration);
            _focusEvent = true;
            _focusEventWindow = hwnd;
            _lastFocusWindow = hwnd;
            _lastFocusTimestamp = Environment.TickCount64;
            DiagnosticLog.Write("WINEVENT_FOCUS", $"WindowPresent={hwnd != IntPtr.Zero} ObjectId={idObject} ChildId={idChild}");
        }
    }

    /// <summary>周期タイマーの例外を監視ループ内に閉じ込める。</summary>
    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            Sample();
        }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("MONITOR_SAMPLE_EXCEPTION", ex);
        }
    }

    /// <summary>フォーカス、入力可能性、IME状態を照合し、妥当な契機だけ表示へ進める。</summary>
    /// <remarks>UIAの意味情報とUSER32の現在キャレットを併用する。ボタン等の明示的非入力要素は残存キャレットより優先して除外し、入力内容には触れない。</remarks>
    private void Sample()
    {
        var now = DateTimeOffset.Now;
        var foreground = SafeGetForegroundWindow(out var foregroundResult);
        var focusEvent = _focusEvent;
        var focusEventWindow = _focusEventWindow;
        var foregroundEvent = _foregroundEvent;
        var foregroundEventWindow = _foregroundEventWindow;
        _focusEvent = _foregroundEvent = false;
        _focusEventWindow = _foregroundEventWindow = IntPtr.Zero;

        var (guiFocus, caretWindow, guiFocusResult) = GetGuiFocus(foreground);
        var foregroundRoot = GetRootOwner(foreground);
        if (foregroundRoot != IntPtr.Zero && foregroundRoot != _lastForegroundRoot)
        {
            // WinEventを取りこぼしても、実際のRootOwner変更で前世代のUIA結果を無効にする。
            Interlocked.Increment(ref _focusGeneration);
        }
        var focusGeneration = Interlocked.Read(ref _focusGeneration);
        if (foregroundRoot != IntPtr.Zero)
        {
            // 呼出しは専用MTAへ非同期に渡す。Dispatcherは照会完了を待たず、周期処理を続ける。
            var request = new AutomationFocusRequest(++_nextAutomationRequestId, focusGeneration, foregroundRoot, guiFocus);
            if (!_automationWorker.Request(request))
                DiagnosticLog.Write("AUTOMATION_REQUEST_REJECTED", "Reason=WorkerStopping");
        }
        CheckAutomationTimeout(focusGeneration, foregroundRoot);
        var automation = GetCurrentAutomationFocus(focusGeneration, foregroundRoot);
        var automationBelongs = IsInForegroundTree(automation.Window, foreground);
        var guiFocusBelongs = IsInForegroundTree(guiFocus, foreground);
        var caretBelongs = IsInForegroundTree(caretWindow, foreground);
        var cachedFocus = _lastFocusWindow;
        var cachedFocusFresh = focusEvent && Environment.TickCount64 - _lastFocusTimestamp <= 2_000;
        var cachedFocusBelongs = IsInForegroundTree(cachedFocus, foreground);
        var foregroundRootChanged = foregroundRoot != IntPtr.Zero && foregroundRoot != _lastForegroundRoot;
        var foregroundEventBelongs = foregroundEvent && IsInForegroundTree(foregroundEventWindow, foreground);
        var isTaskbarSurface = IsTaskbarSurface(foreground);
        var foregroundWindowActivated = foregroundRootChanged && foregroundEventBelongs && !isTaskbarSurface;
        var targetSelection = FocusTargetSelector.Select(foreground,
            automation.Window, automation.Window != IntPtr.Zero, automationBelongs,
            guiFocus, guiFocusBelongs, cachedFocus, cachedFocusBelongs, cachedFocusFresh);
        var target = targetSelection.Window;
        // UIAパターンは要素の意味を、GUIキャレットは独自描画欄の現在性を補足する。
        var textInputFocused = TextInputFocusClassifier.CanAcceptText(
            automation.ControlKind, automation.HasValuePattern, automation.ValueIsReadOnly,
            automation.HasTextPattern, automation.TextIsReadOnly, automation.IsKeyboardFocusable,
            caretBelongs, guiFocusBelongs && guiFocus != IntPtr.Zero);
        var focusEventBelongs = focusEvent && IsInForegroundTree(focusEventWindow, foreground);
        // IME状態は前面ウィンドウ切替時にも必要なので、入力欄以外でも現在の対象窓へ問い合わせる。
        // 入力可能性はIME変更・入力フォーカス契機だけを制御し、ウィンドウ切替契機とは分離する。
        ImeStateReadResult result;
        var suppression = "";

        if (!Enabled)
        {
            result = new(ImeState.Unknown, ImeStateFailure.NoTargetWindow);
            suppression = "FeatureDisabled";
        }
        else if (target == IntPtr.Zero)
        {
            result = new(ImeState.Unknown, ImeStateFailure.NoTargetWindow);
            suppression = targetSelection.Source;
        }
        else
        {
            try
            {
                result = _reader.Read(target);
            }
            catch (Exception ex)
            {
                result = new(ImeState.Unknown, ImeStateFailure.NativeException, ExceptionType: ex.GetType().Name);
            }
        }

        var targetChanged = target != _lastTarget;
        var stateChanged = !targetChanged && !foregroundRootChanged
                           && result.State is (ImeState.On or ImeState.Off) && result.State != _lastState;
        var inputFocusTransition = textInputFocused &&
            (!_lastTextInputFocused || targetChanged || focusEventBelongs);
        var validState = result.State is ImeState.On or ImeState.Off;
        var decision = PopupTriggerPolicy.Evaluate(_settings, Enabled, textInputFocused,
            target != IntPtr.Zero, result.State, stateChanged, inputFocusTransition,
            foregroundWindowActivated);

        if (decision.ShouldShow)
        {
            DiagnosticLog.Write("DISPLAY_EVENT", $"Detected=true Reason={decision.DescribeTriggers()} State={result.State} TargetChanged={targetChanged} StateChanged={stateChanged}");
            _indicator.ShowState(result.State, _settings, "ImeMonitor");
        }
        else if (Enabled && target == IntPtr.Zero && string.IsNullOrEmpty(suppression))
        {
            suppression = "NoTextInputTarget";
        }
        else if (Enabled && !textInputFocused && !foregroundWindowActivated)
        {
            suppression = automation.ControlKind switch
            {
                FocusControlKind.NonTextControl => "FocusedOnNonTextControl",
                FocusControlKind.SpreadsheetCell => "SpreadsheetCellHasNoCaret",
                _ => "NoTextCaretOrEditableTextPattern"
            };
        }
        else if (Enabled && foregroundWindowActivated)
        {
            suppression = !validState
                ? $"ImeStateUnknown_{result.Failure}"
                : "WindowTriggerDisabled";
        }
        else if (Enabled && textInputFocused && target != IntPtr.Zero)
        {
            suppression = !validState
                ? $"ImeStateUnknown_{result.Failure}"
                : BuildDisabledTriggerReason(stateChanged, inputFocusTransition, foregroundWindowActivated);
        }

        var textInputFocusChanged = textInputFocused != _lastTextInputFocused;
        var logSample = targetChanged || stateChanged || textInputFocusChanged || focusEvent || foregroundEvent
                        || now - _lastSampleLog >= TimeSpan.FromSeconds(1);
        if (logSample)
        {
            DiagnosticLog.Write("MONITOR_SAMPLE",
                $"Enabled={Enabled} ForegroundWindowPresent={foreground != IntPtr.Zero} ForegroundResult={foregroundResult} ForegroundRootChanged={foregroundRootChanged} ForegroundActivationEligible={foregroundWindowActivated} TaskbarSurface={isTaskbarSurface} " +
                $"FocusSource={targetSelection.Source} AutomationFocusSource={automation.Source} ControlType={automation.ControlType} FocusKind={automation.ControlKind} UiaKeyboardFocusable={automation.IsKeyboardFocusable} ValuePattern={automation.HasValuePattern} ValueReadOnly={automation.ValueIsReadOnly?.ToString() ?? "Unknown"} TextPattern={automation.HasTextPattern} TextReadOnly={automation.TextIsReadOnly?.ToString() ?? "Unknown"} AutomationBelongsToForeground={automationBelongs} " +
                $"GuiFocusResult={guiFocusResult} GuiFocusBelongsToForeground={guiFocusBelongs} CaretBelongsToForeground={caretBelongs} TextInputFocused={textInputFocused} CachedFocusFresh={cachedFocusFresh} CachedFocusBelongsToForeground={cachedFocusBelongs} FocusTargetPresent={target != IntPtr.Zero} " +
                $"ImeQueryPerformed={Enabled && target != IntPtr.Zero} " +
                $"FocusEvent={focusEvent} FocusEventBelongsToForeground={focusEventBelongs} ForegroundEvent={foregroundEvent} ForegroundEventBelongsToForeground={foregroundEventBelongs} " +
                $"ImeState={result.State} ImeFailure={result.Failure} RawResponse={result.RawResponse?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None"} " +
                $"NativeError={result.NativeErrorCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None"} Exception={result.ExceptionType ?? "None"} " +
                $"TargetChanged={targetChanged} StateChanged={stateChanged} Triggers=IME:{_settings.ShowOnImeChange},Focus:{_settings.ShowOnTextFocus},Window:{_settings.ShowOnWindowChange} " +
                $"TriggerIme={decision.ImeChange} TriggerTextFocus={decision.TextFocus} TriggerWindow={decision.WindowChange} " +
                $"DisplayRequested={decision.ShouldShow} Suppression={suppression}");
            _lastSampleLog = now;
        }

        _lastTarget = target;
        _lastForegroundRoot = foregroundRoot;
        _lastState = result.State;
        _lastTextInputFocused = textInputFocused;
    }

    /// <summary>
    /// 専用MTAワーカーからだけ呼ばれ、現在要素の分類属性を値へ写す。
    /// AutomationElementやPatternなどCOMラッパーはこのメソッドの外へ返さない。
    /// </summary>
    private static AutomationFocusElement QueryFocusedElement()
    {
        var focused = AutomationElement.FocusedElement;
        if (focused is null) return AutomationFocusElement.Unavailable("NoFocusedElement");

        // UIAから要素の種類と編集可能性だけを読む。Name、Value、DocumentRangeの本文は要求しない。
        var type = focused.Current.ControlType;
        var controlKind = ClassifyControlType(type);
        var controlType = type.ProgrammaticName;
        var isKeyboardFocusable = focused.Current.IsKeyboardFocusable;
        var hasValuePattern = focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePatternObject);
        bool? valueIsReadOnly = hasValuePattern && valuePatternObject is ValuePattern valuePattern
            ? valuePattern.Current.IsReadOnly : null;
        var hasTextPattern = focused.TryGetCurrentPattern(TextPattern.Pattern, out var textPatternObject);
        bool? textIsReadOnly = null;
        if (hasTextPattern && textPatternObject is TextPattern textPattern)
        {
            var attribute = textPattern.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
            if (attribute is bool readOnly) textIsReadOnly = readOnly;
        }
        var hwnd = new IntPtr(focused.Current.NativeWindowHandle);
        var source = hwnd == IntPtr.Zero ? "FocusedElementWithoutWindowHandle" : "UIAutomationFocusedElement";
        return new AutomationFocusElement(true, hwnd, source, controlType, controlKind, hasValuePattern,
            valueIsReadOnly, hasTextPattern, textIsReadOnly, isKeyboardFocusable);
    }

    /// <summary>ワーカー結果をUI Dispatcherへ非同期転送する。ここでは照会結果を待たない。</summary>
    /// <param name="result">UI Automationの値だけを含む結果。</param>
    private void QueueAutomationResult(AutomationFocusResult result)
    {
        if (_disposed) return;
        var dispatcher = _timer.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        try
        {
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => ApplyAutomationResult(result)));
        }
        catch (InvalidOperationException exception)
        {
            DiagnosticLog.WriteException("AUTOMATION_RESULT_DISPATCH_FAILED", exception);
        }
    }

    /// <summary>UIスレッドで要求世代と前面ルートを再確認し、まだ有効な値だけをキャッシュする。</summary>
    /// <param name="result">MTAワーカーから届いたUIA値。</param>
    private void ApplyAutomationResult(AutomationFocusResult result)
    {
        if (_disposed) return;
        var generationBefore = Interlocked.Read(ref _focusGeneration);
        var foreground = SafeGetForegroundWindow(out _);
        var foregroundRoot = GetRootOwner(foreground);
        var currentGuiFocus = GetGuiFocus(foreground).Focus;
        var generationAfter = Interlocked.Read(ref _focusGeneration);
        if (generationBefore != generationAfter || !AutomationFocusResultPolicy.IsCurrent(
                result, generationAfter, foregroundRoot, currentGuiFocus, _lastAppliedAutomationRequestId))
        {
            DiagnosticLog.Write("AUTOMATION_RESULT_IGNORED", "Reason=StaleGenerationSequenceOrForeground");
            return;
        }

        _lastAppliedAutomationRequestId = result.Request.RequestId;
        _automationFocus = result.Element;
        _automationFocusGeneration = result.Request.FocusGeneration;
        _automationFocusRoot = result.Request.ForegroundRoot;
        _automationFocusReceivedTimestamp = Stopwatch.GetTimestamp();
        DiagnosticLog.Write("AUTOMATION_RESULT",
            $"Failure={result.Failure} ElapsedMs={result.ElapsedMilliseconds} ElementAvailable={result.Element.Available} Exception={result.ExceptionType ?? "None"}");
    }

    /// <summary>低速・停止した同期照会をUI側から監視し、古いUIAキャッシュを直ちに無効にする。</summary>
    /// <param name="focusGeneration">現在のWinEvent世代。</param>
    /// <param name="foregroundRoot">現在の前面RootOwner。</param>
    private void CheckAutomationTimeout(long focusGeneration, IntPtr foregroundRoot)
    {
        var active = _automationWorker.ActiveCall;
        if (active is not { TimedOut: true } call || call.Request.FocusGeneration != focusGeneration
            || call.Request.ForegroundRoot != foregroundRoot)
            return;

        if (_lastLoggedAutomationTimeoutRequestId != call.Request.RequestId)
        {
            _lastLoggedAutomationTimeoutRequestId = call.Request.RequestId;
            DiagnosticLog.Write("AUTOMATION_QUERY_TIMEOUT",
                $"RequestId={call.Request.RequestId} TimeoutMs={(long)AutomationFocusWorker.DefaultTimeout.TotalMilliseconds}");
        }

        // UIA呼び出しはまだ実行中でも、以前の情報で入力可能と誤判定しない。
        _automationFocus = AutomationFocusElement.Unavailable("TimedOut");
        _automationFocusGeneration = -1;
        _automationFocusRoot = IntPtr.Zero;
        _automationFocusReceivedTimestamp = 0;
    }

    /// <summary>現在のフォーカス世代・ウィンドウと短い有効期間が揃うUIA値だけを返す。</summary>
    /// <param name="focusGeneration">現在のWinEvent世代。</param>
    /// <param name="foregroundRoot">現在前面のRootOwner。</param>
    /// <returns>有効なキャッシュ。期限切れ・世代違いの場合は入力根拠のない値。</returns>
    private AutomationFocusElement GetCurrentAutomationFocus(long focusGeneration, IntPtr foregroundRoot)
    {
        if (_automationFocusGeneration != focusGeneration || _automationFocusRoot != foregroundRoot
            || _automationFocusReceivedTimestamp == 0
            || Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp) > TimeSpan.FromMilliseconds(750))
            return AutomationFocusElement.Unavailable("NoCurrentAutomationResult");
        return _automationFocus;
    }

    /// <summary>UIA標準型をテキスト欄、表セル、非テキスト操作、その他へ分類する。</summary>
    /// <param name="type">UI Automationが返した標準コントロール種別。</param>
    /// <returns>入力欄、セル、非入力要素、その他のいずれか。</returns>
    private static FocusControlKind ClassifyControlType(ControlType type)
    {
        if (type == ControlType.Edit) return FocusControlKind.Edit;
        if (type == ControlType.ComboBox) return FocusControlKind.ComboBox;
        if (type == ControlType.Document) return FocusControlKind.Document;
        if (type == ControlType.DataItem) return FocusControlKind.SpreadsheetCell;
        if (type == ControlType.Button || type == ControlType.CheckBox || type == ControlType.RadioButton
            || type == ControlType.MenuItem || type == ControlType.TabItem || type == ControlType.ListItem
            || type == ControlType.TreeItem || type == ControlType.Hyperlink || type == ControlType.Slider
            || type == ControlType.ProgressBar || type == ControlType.Text)
            return FocusControlKind.NonTextControl;
        return FocusControlKind.Unknown;
    }

    /// <summary>HWNDの所有ルートを取得する。ウィンドウ切替差分にトップレベル単位を使う。</summary>
    /// <param name="hwnd">ルート所有者を調べるHWND。</param>
    /// <returns>有効なルート所有者。無効またはAPI失敗時は零。</returns>
    private static IntPtr GetRootOwner(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return IntPtr.Zero;
        try { return GetAncestor(hwnd, GaRootOwner); }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("FOREGROUND_ROOT_QUERY_EXCEPTION", ex);
            return IntPtr.Zero;
        }
    }

    /// <summary>タスクバー自身と通知領域ウィンドウを切替先として扱わない。</summary>
    /// <remarks>対象アプリの名前ではなくWindowsシェルの公開ウィンドウクラスで識別し、タスクバー操作中の誤表示を防ぐ。</remarks>
    /// <param name="hwnd">現在の前面ウィンドウ。</param>
    /// <returns>既知のWindowsシェル操作面ならtrue。</returns>
    private static bool IsTaskbarSurface(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var root = GetRootOwner(hwnd);
        // 固定長WCHAR配列を使い、StringBuilderマーシャリング時の追加割り当てを避ける。
        var className = new char[128];
        try
        {
            var characterCount = GetClassName(root, className, className.Length);
            if (characterCount == 0) return false;
            return IsTaskbarWindowClass(new string(className, 0, characterCount));
        }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("TASKBAR_SURFACE_QUERY_EXCEPTION", ex);
            return false;
        }
    }

    /// <summary>Windowsシェルのタスクバー、通知領域、Alt+Tab面、標準メニュー面を識別する。</summary>
    /// <param name="className">GetClassNameで取得したウィンドウクラス名。</param>
    /// <returns>タスクバーを操作中の一時面ならtrue。</returns>
    internal static bool IsTaskbarWindowClass(string className) => className is
        "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow"
        or "TopLevelWindowForOverflowXamlIsland" or "XamlExplorerHostIslandWindow"
        or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "#32768";

    /// <summary>USER32のGetGUIThreadInfoで前面GUIスレッドのフォーカスとキャレットHWNDを読む。</summary>
    /// <remarks>切替中の古いHWNDを排除するため、呼出し側で有効性と前面RootOwnerを再確認する。</remarks>
    /// <param name="foreground">スレッドIDを求める現在の前面ウィンドウ。</param>
    /// <returns>フォーカスHWND、キャレットHWND、成功/失敗を示す固定ラベル。</returns>
    private static (IntPtr Focus, IntPtr Caret, string Result) GetGuiFocus(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero) return (IntPtr.Zero, IntPtr.Zero, "NoForegroundWindow");
        try
        {
            var threadId = GetWindowThreadProcessId(foreground, out _);
            if (threadId == 0) return (IntPtr.Zero, IntPtr.Zero, "NoForegroundThread");
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (!GetGUIThreadInfo(threadId, ref info))
                return (IntPtr.Zero, IntPtr.Zero, $"Failed_Win32_{Marshal.GetLastWin32Error()}");
            return (info.FocusWindow, info.CaretWindow, info.FocusWindow == IntPtr.Zero ? "NoFocusWindow" : "Success");
        }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("GUI_FOCUS_QUERY_EXCEPTION", ex);
            return (IntPtr.Zero, IntPtr.Zero, $"Exception_{ex.GetType().Name}");
        }
    }

    /// <summary>候補HWNDが有効で、前面ウィンドウと同じRootOwner配下か検証する。</summary>
    /// <param name="candidate">検証するフォーカス候補。</param>
    /// <param name="foreground">現在の前面ウィンドウ。</param>
    /// <returns>両HWNDが有効で同じルートに属する場合true。</returns>
    private static bool IsInForegroundTree(IntPtr candidate, IntPtr foreground)
    {
        if (candidate == IntPtr.Zero || foreground == IntPtr.Zero || !IsWindow(candidate) || !IsWindow(foreground))
            return false;
        try
        {
            return candidate == foreground || GetAncestor(candidate, GaRootOwner) == GetAncestor(foreground, GaRootOwner);
        }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("FOCUS_ROOT_QUERY_EXCEPTION", ex);
            return false;
        }
    }

    /// <summary>状態は取得できたが契機設定が許可しない場合、抑止理由を固定ラベルで作る。</summary>
    /// <param name="stateChanged">同一対象のIME状態が前回から変化したか。</param>
    /// <param name="focusTransition">入力可能要素への遷移が発生したか。</param>
    /// <param name="foregroundWindowActivated">新しいアプリの前面化契機が有効か。</param>
    /// <returns>ユーザー情報を含まない抑止理由一覧。</returns>
    private string BuildDisabledTriggerReason(bool stateChanged, bool focusTransition, bool foregroundWindowActivated)
    {
        var reasons = new List<string>();
        if (!stateChanged) reasons.Add("NoImeStateChange");
        else if (!_settings.ShowOnImeChange) reasons.Add("ImeTriggerDisabled");
        if (!focusTransition) reasons.Add("NoTextFocusTransition");
        else if (!_settings.ShowOnTextFocus) reasons.Add("FocusTriggerDisabled");
        if (!foregroundWindowActivated) reasons.Add("NoEligibleForegroundActivation");
        else if (!_settings.ShowOnWindowChange) reasons.Add("WindowTriggerDisabled");
        return string.Join(",", reasons);
    }

    /// <summary>USER32の前面窓取得を例外隔離し、結果を状態名として返す。</summary>
    /// <param name="result">成功・取得不能・例外種別を示す固定ラベル。</param>
    /// <returns>現在の前面ウィンドウHWND。取得不能時は零。</returns>
    private static IntPtr SafeGetForegroundWindow(out string result)
    {
        try
        {
            var hwnd = GetForegroundWindow();
            result = hwnd == IntPtr.Zero ? "NoForegroundWindow" : "Success";
            return hwnd;
        }
        catch (Exception ex)
        {
            result = $"Exception_{ex.GetType().Name}";
            return IntPtr.Zero;
        }
    }

    /// <summary>タイマーとネイティブフックを解放する。複数回呼んでも安全。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _automationWorker.Dispose();
        var focusUnhooked = SafeUnhook(_focusHook, "Focus");
        var foregroundUnhooked = SafeUnhook(_foregroundHook, "Foreground");
        DiagnosticLog.Write("MONITOR_STOP", $"TimerStopped={!_timer.IsEnabled} FocusUnhooked={focusUnhooked} ForegroundUnhooked={foregroundUnhooked}");
        _foregroundHook = _focusHook = IntPtr.Zero;
    }

    /// <summary>終了処理へ例外を伝播させず、登録済みWinEvent hookを解除する。</summary>
    private static bool SafeUnhook(IntPtr hook, string name)
    {
        if (hook == IntPtr.Zero) return true;
        try { return UnhookWinEvent(hook); }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException($"WINEVENT_{name.ToUpperInvariant()}_UNHOOK_EXCEPTION", ex);
            return false;
        }
    }

    // SetWinEventHookに渡すネイティブdelegate。hook生存中にGCされないようフィールドで保持する。
    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint eventThread, uint eventTime);

    /// <summary>GetGUIThreadInfoが返すGUIスレッド状態。各HWNDの順序と構造体サイズをWin32定義へ合わせる。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr ActiveWindow;
        public IntPtr FocusWindow;
        public IntPtr CaptureWindow;
        public IntPtr MenuOwnerWindow;
        public IntPtr MoveSizeWindow;
        public IntPtr CaretWindow;
        public Rect CaretRect;
    }

    /// <summary>モニター/キャレット座標を受け渡すWin32互換の四辺矩形。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    // 以下の宣言はUSER32へWinEvent購読、前面窓/GUIフォーカス取得、HWND検証を要求する境界。
    // ネイティブハンドルは各サンプルで再検証し、終了時はUnhookWinEventで解放する。
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr eventHook,
        WinEventDelegate callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);
}
