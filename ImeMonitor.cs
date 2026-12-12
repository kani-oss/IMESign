using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Threading;

namespace IMESign;

/// <summary>監視サンプルの入口を示し、周期/UIA再評価/短周期照会の動作を分離する。</summary>
[Flags]
internal enum ImeEvaluationTrigger
{
    /// <summary>既存の250ms周期サンプル。</summary>
    Periodic = 1,
    /// <summary>WinEventから予約された即時または末尾サンプル。</summary>
    WinEvent = 2,
    /// <summary>有効なUIA結果の変化から予約された再評価。</summary>
    UiaResult = 4
}

/// <summary>開発時に100ms軽量IME照会を停止できる内部スイッチ。ユーザー設定には公開しない。</summary>
internal static class ImeMonitorRuntimeOptions
{
    /// <summary>有効な入力対象が確定した時だけ使う軽量IME照会の有効状態。</summary>
    public static bool FastImePollingEnabled { get; set; } = true;
}

/// <summary>短周期IME照会を停止した理由。理由ごとに再開条件を分ける。</summary>
internal enum FastImePollingPauseReason
{
    /// <summary>停止していない。</summary>
    None,
    /// <summary>有効な入力対象・前面Root・GUIフォーカスを確認できない。</summary>
    TargetNotConfirmed,
    /// <summary>照会中にフォーカス世代が変化した。</summary>
    FocusGenerationChanged,
    /// <summary>5秒内に16ms超の照会が2回発生した。</summary>
    SlowQueries,
    /// <summary>有効状態を3回連続で取得できなかった。</summary>
    ConsecutiveFailures,
    /// <summary>内部スイッチで無効化された。</summary>
    FeatureDisabled,
    /// <summary>監視終了。</summary>
    Shutdown
}

/// <summary>短周期監視と追加評価の上限をまとめ、実行時判定と回帰テストで共有する。</summary>
internal static class ImeSchedulingPolicy
{
    /// <summary>UIA根拠不足中のIME値を共有基準値へ確定せず、検証再開後の状態変化を失わない。</summary>
    /// <param name="focusStatus">現在の入力フォーカス確度。</param>
    /// <returns>フォーカスが確定している場合に基準値を更新する。</returns>
    public static bool MayCommitImeBaseline(InputFocusStatus focusStatus) =>
        focusStatus != InputFocusStatus.Unknown;

    /// <summary>短周期照会の安全な既知結果を軽量・総合両方の基準値へ同時に確定する。</summary>
    /// <param name="safetyChecksPassed">照会前後の前面、世代、フォーカス、UIA期限確認を通過した場合true。</param>
    /// <param name="state">短周期照会で得たIME状態。</param>
    /// <param name="queriedTarget">照会時に固定した対象ウィンドウ。</param>
    /// <param name="currentTarget">確定時点で有効な対象ウィンドウ。</param>
    /// <param name="queriedGeneration">照会時のフォーカス世代。</param>
    /// <param name="currentGeneration">確定時点のフォーカス世代。</param>
    /// <param name="fastBaseline">短周期照会が次回比較に使う基準値。</param>
    /// <param name="sharedBaseline">総合サンプルが比較に使う共有基準値。</param>
    /// <param name="stateChanged">短周期基準値から状態が変わっていた場合true。</param>
    /// <returns>既知状態と同一対象・世代が安全に確認され、基準値を更新した場合true。</returns>
    public static bool TryCommitFastImeState(bool safetyChecksPassed, ImeState state,
        IntPtr queriedTarget, IntPtr currentTarget, long queriedGeneration, long currentGeneration,
        ref ImeState fastBaseline, ref ImeState sharedBaseline, out bool stateChanged)
    {
        stateChanged = false;
        if (!safetyChecksPassed || state is not (ImeState.On or ImeState.Off)
            || queriedTarget == IntPtr.Zero || queriedTarget != currentTarget
            || queriedGeneration != currentGeneration)
            return false;

        stateChanged = state != fastBaseline;
        fastBaseline = state;
        sharedBaseline = state;
        return true;
    }

    /// <summary>前回の追加評価から50ms以上経過した場合だけ、次の評価を許可する。</summary>
    public static bool IsExtraEvaluationDue(long lastTimestamp, long nowTimestamp) =>
        lastTimestamp == 0 || Stopwatch.GetElapsedTime(lastTimestamp, nowTimestamp) >= TimeSpan.FromMilliseconds(50);

    /// <summary>末尾イベントを確実に評価できるよう、前回評価から50msまでの残り時間を返す。</summary>
    public static TimeSpan RemainingExtraEvaluationDelay(long lastTimestamp, long nowTimestamp)
    {
        if (lastTimestamp == 0) return TimeSpan.Zero;
        var remaining = TimeSpan.FromMilliseconds(50) - Stopwatch.GetElapsedTime(lastTimestamp, nowTimestamp);
        return remaining < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : remaining;
    }

    /// <summary>5秒窓内で16msを超える照会が2回以上なら短周期監視を停止する。</summary>
    public static bool ShouldPauseForSlowQueries(int slowQueryCount) => slowQueryCount >= 2;

    /// <summary>連続するIME照会失敗が3回以上なら短周期監視を停止する。</summary>
    public static bool ShouldPauseForFailures(int consecutiveFailures) => consecutiveFailures >= 3;

    /// <summary>世代内のUIA意味属性とRuntimeIdが前回と同じ場合は評価を省く。</summary>
    public static bool IsNewUiaResult(long generation, AutomationFocusElement element,
        long previousGeneration, AutomationFocusElement previousElement) =>
        generation != previousGeneration || RuntimeIdentityChanged(element, previousElement)
        || !HasSameFocusSemantics(element, previousElement);

    /// <summary>最新の採用済み要素と比較し、未採用のUIA queryによる比較状態の揺れを除外する。</summary>
    /// <param name="element">今回採用候補のUIA要素。</param>
    /// <param name="previousElement">直前に採用済みのUIA要素。</param>
    /// <returns>採用済みIDと異なる場合true。</returns>
    private static bool RuntimeIdentityChanged(AutomationFocusElement element,
        AutomationFocusElement previousElement)
    {
        if (element.RuntimeIdFingerprint is { } current
            && previousElement.RuntimeIdFingerprint is { } previous)
            return current != previous;
        return element.RuntimeIdComparison == AutomationRuntimeIdComparison.Changed;
    }

    /// <summary>UIA診断メタデータを除いた入力判定用の要素情報だけを比較する。</summary>
    private static bool HasSameFocusSemantics(AutomationFocusElement left, AutomationFocusElement right) =>
        left.Available == right.Available && left.Window == right.Window && left.Source == right.Source
        && left.ControlType == right.ControlType && left.ControlKind == right.ControlKind
        && left.HasValuePattern == right.HasValuePattern && left.ValueIsReadOnly == right.ValueIsReadOnly
        && left.HasTextPattern == right.HasTextPattern && left.TextIsReadOnly == right.TextIsReadOnly
        && left.IsKeyboardFocusable == right.IsKeyboardFocusable;

    /// <summary>採用済みUIA要素との要約値を優先し、未採用queryの差を機能遷移へ混ぜない。</summary>
    /// <param name="current">今回の新鮮なUIA要素。</param>
    /// <param name="previous">直前に採用したUIA要素。</param>
    /// <returns>同じ意味属性でRuntimeIdだけが変わった場合true。</returns>
    private static bool HasRuntimeIdentityChanged(AutomationFocusElement current,
        AutomationFocusElement previous)
    {
        if (current.RuntimeIdFingerprint is { } currentFingerprint
            && previous.RuntimeIdFingerprint is { } previousFingerprint)
            return currentFingerprint != previousFingerprint;
        return current.RuntimeIdComparison == AutomationRuntimeIdComparison.Changed;
    }

    /// <summary>UIA再評価の連鎖を止め、世代・Root・GUIフォーカス・キャッシュ変化時だけ新しい要求を許可する。</summary>
    public static bool ShouldRequestUia(ImeEvaluationTrigger trigger, bool rootPresent,
        long generation, IntPtr root, IntPtr guiFocus, long requestedGeneration,
        IntPtr requestedRoot, IntPtr requestedGuiFocus, bool cacheExpired, bool uncertain) =>
        rootPresent && (trigger & ImeEvaluationTrigger.UiaResult) == 0
        && (requestedGeneration != generation || requestedRoot != root
            || requestedGuiFocus != guiFocus || uncertain || cacheExpired);

    /// <summary>100ms照会開始に必要な既存入力判定とUIA鮮度条件を一括して確認する。</summary>
    public static bool CanStartFastImePolling(bool enabled, bool validState, bool textInputFocused,
        bool targetPresent, bool automationAvailable, bool cacheFresh, bool generationMatches, bool rootMatches) =>
        enabled && validState && textInputFocused && targetPresent && automationAvailable
        && cacheFresh && generationMatches && rootMatches;

    /// <summary>停止理由ごとの条件を満たす総合サンプル後にだけ短周期監視を再開する。</summary>
    public static bool MayResume(FastImePollingPauseReason reason, long pausedGeneration,
        long currentGeneration, bool fullSampleConfirmed, bool enabled) =>
        enabled && reason != FastImePollingPauseReason.Shutdown &&
        (reason switch
        {
            FastImePollingPauseReason.SlowQueries => currentGeneration != pausedGeneration,
            FastImePollingPauseReason.ConsecutiveFailures or FastImePollingPauseReason.TargetNotConfirmed
                or FastImePollingPauseReason.FocusGenerationChanged
                or FastImePollingPauseReason.FeatureDisabled => fullSampleConfirmed,
            _ => true
        });
}

#if IMESIGN_ENABLE_DIAGNOSTICS
/// <summary>HWND間の関係を、検証不能と実際の相違を区別して表す診断値。</summary>
internal enum DiagnosticWindowRelation
{
    Unknown,
    SameWindow,
    ParentChild,
    SameRootSeparateWindow,
    DifferentRoot
}

/// <summary>USER32から得た関係フラグを固定ラベルへ変換し、ハンドル値を記録しない。</summary>
internal static class DiagnosticWindowRelationPolicy
{
    /// <summary>取得できたウィンドウ情報だけから関係を判定し、足りない情報はUnknownにする。</summary>
    /// <param name="handlesAvailable">両HWNDが有効と確認できた場合true。</param>
    /// <param name="sameWindow">両HWNDが一致する場合true。</param>
    /// <param name="parentChild">一方が他方の子孫の場合true。</param>
    /// <param name="rootsAvailable">両RootOwnerを取得できた場合true。</param>
    /// <param name="sameRoot">両HWNDが同じRootOwnerに属する場合true。</param>
    /// <returns>個人情報を含まない関係区分。</returns>
    public static DiagnosticWindowRelation Classify(bool handlesAvailable, bool sameWindow,
        bool parentChild, bool rootsAvailable, bool sameRoot)
    {
        if (!handlesAvailable) return DiagnosticWindowRelation.Unknown;
        if (sameWindow) return DiagnosticWindowRelation.SameWindow;
        if (parentChild) return DiagnosticWindowRelation.ParentChild;
        if (!rootsAvailable) return DiagnosticWindowRelation.Unknown;
        return sameRoot ? DiagnosticWindowRelation.SameRootSeparateWindow
            : DiagnosticWindowRelation.DifferentRoot;
    }
}

/// <summary>入力フォーカス遷移の内訳を表示判定から独立して分類する診断理由。</summary>
#endif

#if IMESIGN_ENABLE_DIAGNOSTICS
/// <summary>複数のWinEventを一つのサンプルへ集約する際に先頭・末尾を保つ純粋処理。</summary>
internal static class DiagnosticEventBatchPolicy
{
    /// <summary>集約の最初の時刻を固定し、最後の時刻と件数を更新する。</summary>
    /// <param name="firstId">最初のイベントID。初回追加時に設定する。</param>
    /// <param name="firstTimestamp">最初の単調時計時刻。</param>
    /// <param name="lastId">直近イベントID。</param>
    /// <param name="lastTimestamp">直近イベントの単調時計時刻。</param>
    /// <param name="count">これまでに集約したイベント数。</param>
    /// <param name="eventId">今回追加するID。</param>
    /// <param name="timestamp">今回のイベント時刻。</param>
    public static void Add(ref long firstId, ref long firstTimestamp, ref long lastId,
        ref long lastTimestamp, ref int count, long eventId, long timestamp)
    {
        if (count == 0)
        {
            firstId = eventId;
            firstTimestamp = timestamp;
        }
        lastId = eventId;
        lastTimestamp = timestamp;
        count++;
    }
}
#endif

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
    private readonly DispatcherTimer _eventWindowTimer;
    private readonly DispatcherTimer _fastImeTimer;
    private readonly WinEventDelegate _callback;
    private readonly AutomationFocusWorker _automationWorker;
    // MTA UIAワーカーだけが読み書きする。生ID配列を保持せず、直近queryとの比較用要約だけを保持する。
    private AutomationRuntimeIdFingerprint? _previousQueriedRuntimeIdFingerprint;
#if IMESIGN_ENABLE_DIAGNOSTICS
    private readonly object _eventSync = new();
    private long _nextEventId;
    private long _nextSampleId;
    private long _nextDisplayId;
    private long _firstPendingEventId;
    private long _firstPendingEventTimestamp;
    private long _lastPendingEventId;
    private long _lastPendingEventTimestamp;
    private int _pendingEventCount;
#endif
    private bool _eventWindowActive;
    private bool _eventDirty;
    private bool _extraEvaluationQueued;
    private bool _sampleInProgress;
    private ImeEvaluationTrigger _pendingExtraTriggers;
    private long _lastExtraEvaluationTimestamp;
    private long _pendingUiaFollowUpRequestId;
    private AutomationFocusElement _lastUiaFollowUpElement = AutomationFocusElement.Unavailable("None");
    private long _lastUiaFollowUpGeneration = -1;
    private long _lastRequestedUiaGeneration = -1;
    private IntPtr _lastRequestedUiaRoot;
    private IntPtr _lastRequestedUiaGuiFocus;
    private bool _lastSampleHadUiaUncertainty;
    private long _lastSampleFocusGeneration = -1;
    private bool _fastImeEligible;
    private IntPtr _fastImeTarget;
    private IntPtr _fastImeRoot;
    private IntPtr _fastImeGuiFocus;
    private IntPtr _fastImeCaret;
    private long _fastImeGeneration = -1;
    private ImeState _fastImeBaseline = ImeState.Unknown;
    private FastImePollingPauseReason _fastImePauseReason;
    private long _fastImePausedGeneration = -1;
    private int _fastImeConsecutiveFailures;
    private int _fastImeSlowQueryCount;
    private long _fastImeSlowWindowStarted;
    private long _lastImeQueryTimestamp;
    private IntPtr _lastImeQueryTarget;
    private long _lastImeQueryGeneration = -1;
    private ImeStateReadResult _lastImeQueryResult = new(ImeState.Unknown, ImeStateFailure.NoTargetWindow);
#if IMESIGN_ENABLE_DIAGNOSTICS
    private readonly long[] _evaluationCounts = new long[4];
    private readonly DiagnosticWinEventBuffer _diagnosticWinEvents = new();
    private readonly DiagnosticWinEvent[] _diagnosticEventDrain = new DiagnosticWinEvent[DiagnosticWinEventBuffer.Capacity];
    private readonly DiagnosticWindowIdentity _diagnosticWindowIdentity = new();
    private readonly long[] _uiaRequestCounts = new long[3];
    private readonly long[] _imeQueryCounts = new long[4];
    private long _coalescedEventCount;
    private long _coalescedEvaluationCount;
    private long _duplicateEvaluationCount;
    private long _duplicateImeQuerySuppressions;
    private long _uiaSameResultSuppressions;
    private long _uiaReevaluationCount;
    private long _fastImeSkipCount;
    private long _fastImeTransitionCount;
    private long _reportedWinEventDrops;
#endif
    private long _currentDisplayId;
    private AutomationFocusElement _automationFocus = AutomationFocusElement.Unavailable("NoFocusedElement");
    private long _automationFocusGeneration = -1;
    private IntPtr _automationFocusRoot;
    private readonly AutomationFocusCacheContextTracker _automationFocusCacheContext = new();
    private long _automationFocusReceivedTimestamp;
    private long _lastAppliedAutomationRequestId;
#if IMESIGN_ENABLE_DIAGNOSTICS
    private long _automationFocusRequestId;
    private long _automationFocusCompletedTimestamp;
    private long _automationFocusAppliedTimestamp;
    private long _lastAutomationRequestTimestamp;
    private long _lastLoggedAutomationExpiryRequestId;
    private long _lastLoggedAutomationContextUnavailableRequestId;
#endif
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
    private readonly InputFocusStateTracker _inputFocusTracker = new();
    private bool _focusEvent;
    private IntPtr _focusEventWindow;
    private bool _foregroundEvent;
    private IntPtr _foregroundEventWindow;
    private IntPtr _lastForegroundRoot;
    private readonly SpreadsheetSelectionContextTracker _spreadsheetSelectionTracker = new();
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
        _eventWindowTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _eventWindowTimer.Tick += OnEventWindowTick;
        _fastImeTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _fastImeTimer.Tick += OnFastImeTick;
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
        if (_eventDirty || _extraEvaluationQueued)
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            Interlocked.Increment(ref _coalescedEventCount);
#endif
        }
        if (eventType == EventSystemForeground)
        {
            Interlocked.Increment(ref _focusGeneration);
#if IMESIGN_ENABLE_DIAGNOSTICS
            RecordEvent(eventType, hwnd, idObject, idChild, eventThread, eventTime, true);
#else
            _foregroundEvent = true;
            _foregroundEventWindow = hwnd;
#endif
        }
        else if (eventType == EventObjectFocus)
        {
            Interlocked.Increment(ref _focusGeneration);
#if IMESIGN_ENABLE_DIAGNOSTICS
            RecordEvent(eventType, hwnd, idObject, idChild, eventThread, eventTime, false);
#else
            _focusEvent = true;
            _focusEventWindow = hwnd;
#endif
            _lastFocusWindow = hwnd;
            _lastFocusTimestamp = Environment.TickCount64;
        }
        if (!_disposed) QueueExtraEvaluation(ImeEvaluationTrigger.WinEvent);
    }

#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>イベント集約の先頭・末尾時刻とIDを保持し、表示原因とは断定せず計測する。</summary>
    /// <param name="eventType">WinEventの種別。</param>
    /// <param name="hwnd">対象HWND。記録は有無だけに限定する。</param>
    /// <param name="idObject">アクセシビリティObject ID。</param>
    /// <param name="idChild">アクセシビリティChild ID。</param>
    /// <param name="eventThread">イベント通知元スレッド。</param>
    /// <param name="eventTime">OSイベント時刻。</param>
    /// <param name="foreground">前面変更イベントならtrue。</param>
    private void RecordEvent(uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime, bool foreground)
    {
        var eventId = Interlocked.Increment(ref _nextEventId);
        var timestamp = Stopwatch.GetTimestamp();
        lock (_eventSync)
        {
            DiagnosticEventBatchPolicy.Add(ref _firstPendingEventId, ref _firstPendingEventTimestamp,
                ref _lastPendingEventId, ref _lastPendingEventTimestamp, ref _pendingEventCount, eventId, timestamp);
            if (foreground)
            {
                _foregroundEvent = true;
                _foregroundEventWindow = hwnd;
            }
            else
            {
                _focusEvent = true;
                _focusEventWindow = hwnd;
            }
            // 集約状態と明細リングを同じロック境界で更新し、どのサンプルに属するイベントかずれないようにする。
            _diagnosticWinEvents.TryAdd(eventId, eventType, hwnd, idObject, idChild,
                eventThread, eventTime, timestamp);
        }
    }
#endif

    /// <summary>周期タイマーの例外を監視ループ内に閉じ込める。</summary>
    /// <param name="sender">周期タイマー。</param>
    /// <param name="e">タイマー通知情報。</param>
    private void OnTick(object? sender, EventArgs e)
    {
        // 周期サンプルが先に走った場合は蓄積イベントを取り込み、予約済み追加評価を無効化して二重実行を避ける。
        _eventDirty = false;
        _pendingExtraTriggers = 0;
        _eventWindowTimer.Stop();
        _eventWindowActive = false;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var sampleId = Interlocked.Increment(ref _nextSampleId);
        var sampleStarted = Stopwatch.GetTimestamp();
#else
        const long sampleId = 0;
        const long sampleStarted = 0;
#endif
        DiagnosticLog.WriteMetric("SAMPLE_BEGIN", 0, sampleId, 0, 0, sampleStarted, sampleStarted, "Source=Periodic");
        try
        {
            Sample(sampleId, sampleStarted, ImeEvaluationTrigger.Periodic);
        }
        catch (Exception ex)
        {
            DiagnosticLog.WriteException("MONITOR_SAMPLE_EXCEPTION", ex);
        }
        finally
        {
            DiagnosticLog.WriteMetric("SAMPLE_END", 0, sampleId, 0, _currentDisplayId, sampleStarted,
                Stopwatch.GetTimestamp(), "Completed=true");
            _currentDisplayId = 0;
        }
    }

    /// <summary>WinEventとUIA結果の追加評価を一つに集約し、50msごとに最大一回だけ実行する。</summary>
    private void QueueExtraEvaluation(ImeEvaluationTrigger trigger)
    {
        if (_disposed) return;
        _pendingExtraTriggers |= trigger;
        _eventDirty = true;
        if (_eventWindowActive || _extraEvaluationQueued)
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            Interlocked.Increment(ref _coalescedEvaluationCount);
#endif
            return;
        }
        if (!ImeSchedulingPolicy.IsExtraEvaluationDue(_lastExtraEvaluationTimestamp, Stopwatch.GetTimestamp()))
        {
            _eventWindowActive = true;
            _eventWindowTimer.Interval = ImeSchedulingPolicy.RemainingExtraEvaluationDelay(
                _lastExtraEvaluationTimestamp, Stopwatch.GetTimestamp());
            _eventWindowTimer.Start();
            return;
        }
        _eventWindowActive = true;
        try
        {
            _extraEvaluationQueued = true;
            _ = _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _extraEvaluationQueued = false;
                if (_disposed || !_eventDirty) return;
                _eventDirty = false;
                var consumed = _pendingExtraTriggers;
                _pendingExtraTriggers = 0;
                _lastExtraEvaluationTimestamp = Stopwatch.GetTimestamp();
                RunExtraSample(consumed);
                _eventWindowTimer.Stop();
                _eventWindowActive = false;
                if (_eventDirty) QueueExtraEvaluation(_pendingExtraTriggers);
            }));
        }
        catch (InvalidOperationException)
        {
            _extraEvaluationQueued = false;
            _eventWindowActive = false;
        }
    }

    /// <summary>固定50ms窓の末尾で最後のWinEventを評価し、後続イベントを待ち続けない。</summary>
    private void OnEventWindowTick(object? sender, EventArgs e)
    {
        if (_disposed || !_eventDirty) return;
        if (_sampleInProgress) return;
        _eventWindowTimer.Stop();
        _eventWindowTimer.Interval = TimeSpan.FromMilliseconds(50);
        _eventWindowActive = false;
        QueueExtraEvaluation(_pendingExtraTriggers);
    }

    /// <summary>追加評価を一件だけ開始し、例外時にも実行中状態を戻す。</summary>
    private void RunExtraSample(ImeEvaluationTrigger trigger)
    {
        if (_sampleInProgress || _disposed)
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            _duplicateEvaluationCount++;
#endif
            return;
        }
        _sampleInProgress = true;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var id = Interlocked.Increment(ref _nextSampleId);
        var start = Stopwatch.GetTimestamp();
        var uiaRequestId = (trigger & ImeEvaluationTrigger.UiaResult) != 0 ? _pendingUiaFollowUpRequestId : 0;
        _pendingUiaFollowUpRequestId = 0;
#else
        const long id = 0, start = 0, uiaRequestId = 0;
#endif
        DiagnosticLog.WriteMetric("SAMPLE_BEGIN", 0, id, uiaRequestId, 0, start, start,
            $"Source={trigger} UiaFollowUpDoesNotRequestUia=true");
        try { Sample(id, start, trigger); }
        catch (Exception ex) { DiagnosticLog.WriteException("MONITOR_SAMPLE_EXCEPTION", ex); }
        finally
        {
            DiagnosticLog.WriteMetric("SAMPLE_END", 0, id, uiaRequestId, _currentDisplayId,
                start, Stopwatch.GetTimestamp(), "Completed=true");
            _sampleInProgress = false;
            _currentDisplayId = 0;
        }
    }

    /// <summary>短周期IME照会を行い、対象とGUIフォーカスを照会前後に再検証する。</summary>
    private void OnFastImeTick(object? sender, EventArgs e)
    {
        if (_disposed || !_fastImeEligible) return;
        if (!Enabled || !ImeMonitorRuntimeOptions.FastImePollingEnabled)
        {
            PauseFastIme(FastImePollingPauseReason.FeatureDisabled);
            return;
        }
        if (_fastImePauseReason != FastImePollingPauseReason.None && _fastImePauseReason != FastImePollingPauseReason.TargetNotConfirmed) return;
        var generation = Interlocked.Read(ref _focusGeneration);
        var queriedTarget = _fastImeTarget;
        var foreground = SafeGetForegroundWindow(out _);
        var root = GetRootOwner(foreground);
        var (guiFocus, caret, guiFocusResult) = GetGuiFocus(foreground);
        if (generation != _fastImeGeneration)
        { PauseFastIme(FastImePollingPauseReason.FocusGenerationChanged); return; }
        if (root != _fastImeRoot || guiFocus != _fastImeGuiFocus || caret != _fastImeCaret
            || queriedTarget == IntPtr.Zero || _automationFocusGeneration != generation
            || _automationFocusRoot != root
            || Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp) > TimeSpan.FromMilliseconds(750))
        { PauseFastIme(FastImePollingPauseReason.TargetNotConfirmed); return; }
        if (guiFocus != IntPtr.Zero)
        {
            // 高速照会の対象は増やさず、同一数値HWNDの再利用だけを既存所有者IDで検出する。
            var currentThreadId = GetWindowThreadProcessId(guiFocus, out var currentProcessId);
            var cacheContext = _automationFocusCacheContext.Observe(
                guiFocus, guiFocusResult == "Success", currentThreadId, currentProcessId,
                _nextAutomationRequestId);
            if (cacheContext != AutomationFocusCacheContext.Match)
            {
                if (cacheContext == AutomationFocusCacheContext.Mismatch)
                {
                    var reason = guiFocus != _automationFocusCacheContext.Request.GuiFocusWindow
                        ? "GuiFocusHwndChanged" : "GuiFocusHwndOwnerChanged";
                    InvalidateAutomationFocusCache(reason, guiFocus);
                }
                PauseFastIme(FastImePollingPauseReason.TargetNotConfirmed);
                return;
            }
        }
        if (_lastImeQueryTimestamp != 0 && Stopwatch.GetElapsedTime(_lastImeQueryTimestamp) < TimeSpan.FromMilliseconds(50))
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            _fastImeSkipCount++;
#endif
            return;
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        var sampleId = Interlocked.Increment(ref _nextSampleId);
        _evaluationCounts[3]++;
#else
        const long sampleId = 0;
#endif
        var started = Stopwatch.GetTimestamp();
        ImeStateReadResult result;
        try { result = _reader.Read(queriedTarget); }
        catch { result = new(ImeState.Unknown, ImeStateFailure.NativeException); }
        var completed = Stopwatch.GetTimestamp();
#if IMESIGN_ENABLE_DIAGNOSTICS
        _imeQueryCounts[3]++;
        DiagnosticLog.WriteMetric("IME_QUERY", 0, sampleId, 0, 0, started, completed,
            $"Source=FastPoll Target={_diagnosticWindowIdentity.Get(queriedTarget, false)} State={result.State} Failure={result.Failure} ResultUse=PendingValidation");
#endif
        var (postFocus, postCaret, _) = GetGuiFocus(foreground);
        if (generation != Interlocked.Read(ref _focusGeneration) || SafeGetForegroundWindow(out _) != foreground
            || GetRootOwner(foreground) != root || postFocus != guiFocus || postCaret != caret
            || _fastImeTarget != queriedTarget || _fastImeGeneration != generation
            || Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp) > TimeSpan.FromMilliseconds(750))
        { PauseFastIme(FastImePollingPauseReason.TargetNotConfirmed); return; }
        _lastImeQueryTimestamp = completed;
        _lastImeQueryTarget = queriedTarget;
        _lastImeQueryGeneration = generation;
        _lastImeQueryResult = result;
        if (Stopwatch.GetElapsedTime(started, completed) > TimeSpan.FromMilliseconds(16))
        {
            var now = completed;
            if (_fastImeSlowWindowStarted == 0 || Stopwatch.GetElapsedTime(_fastImeSlowWindowStarted, now) > TimeSpan.FromSeconds(5))
            { _fastImeSlowWindowStarted = now; _fastImeSlowQueryCount = 0; }
            if (ImeSchedulingPolicy.ShouldPauseForSlowQueries(++_fastImeSlowQueryCount))
                PauseFastIme(FastImePollingPauseReason.SlowQueries);
        }
        if (result.State is not (ImeState.On or ImeState.Off))
        {
            if (ImeSchedulingPolicy.ShouldPauseForFailures(++_fastImeConsecutiveFailures))
                PauseFastIme(FastImePollingPauseReason.ConsecutiveFailures);
            return;
        }
        _fastImeConsecutiveFailures = 0;
        // ここまでに前後の安全性検証を通過している。対象や世代が変わっていた場合も
        // 基準値を触らず短周期照会を止め、次の総合サンプルで再確認させる。
        if (!ImeSchedulingPolicy.TryCommitFastImeState(true, result.State, queriedTarget,
                _fastImeTarget, generation, Interlocked.Read(ref _focusGeneration),
                ref _fastImeBaseline, ref _lastState, out var stateChanged))
        {
            PauseFastIme(FastImePollingPauseReason.TargetNotConfirmed);
            return;
        }
        if (!stateChanged) return;
        var decision = PopupTriggerPolicy.Evaluate(_settings, Enabled, true, true, result.State,
            stateChanged, false, false);
#if IMESIGN_ENABLE_DIAGNOSTICS
        _fastImeTransitionCount++;
        if (!decision.ShouldShow)
        {
            DiagnosticLog.WriteMetric("DISPLAY_DECISION", 0, sampleId, 0, 0, started, Stopwatch.GetTimestamp(),
                $"Outcome=Suppressed Reason=ImeChangeTriggerDisabled ImeChangeEnabled={_settings.ShowOnImeChange} " +
                $"Trigger={decision.DescribeTriggers()} State={result.State} Target={_diagnosticWindowIdentity.Get(queriedTarget, false)}");
            return;
        }
        var displayId = Interlocked.Increment(ref _nextDisplayId);
        DiagnosticLog.WriteMetric("DISPLAY_REQUEST", 0, sampleId, 0, displayId, started,
            Stopwatch.GetTimestamp(),
            $"Outcome=Requested Trigger={decision.DescribeTriggers()} EvaluationSource=FastIme State={result.State} Target={_diagnosticWindowIdentity.Get(queriedTarget, false)}");
#else
        if (!decision.ShouldShow) return;
        const long displayId = 0;
#endif
        _indicator.ShowState(result.State, _settings, "FastIme", sampleId, displayId, completed);
    }

    /// <summary>短周期照会を停止し、診断ビルドでは停止理由を限定値で記録する。</summary>
    private void PauseFastIme(FastImePollingPauseReason reason)
    {
        _fastImeEligible = false;
        _fastImeTimer.Stop();
        _fastImePauseReason = reason;
        _fastImePausedGeneration = Interlocked.Read(ref _focusGeneration);
#if IMESIGN_ENABLE_DIAGNOSTICS
        DiagnosticLog.Write("FAST_IME_PAUSED", $"Reason={reason}");
#endif
    }

    /// <summary>フォーカス、入力可能性、IME状態を照合し、妥当な契機だけ表示へ進める。</summary>
    /// <remarks>UIAの意味情報とUSER32の現在キャレットを併用する。ボタン等の明示的非入力要素は残存キャレットより優先して除外し、入力内容には触れない。</remarks>
    /// <param name="sampleId">今回の周期サンプル識別子。通常ビルドでは0。</param>
    /// <param name="sampleStarted">サンプル開始時の単調時計値。</param>
    private void Sample(long sampleId, long sampleStarted, ImeEvaluationTrigger trigger)
    {
#if IMESIGN_ENABLE_DIAGNOSTICS
        if ((trigger & ImeEvaluationTrigger.Periodic) != 0) _evaluationCounts[0]++;
        if ((trigger & ImeEvaluationTrigger.WinEvent) != 0) _evaluationCounts[1]++;
        if ((trigger & ImeEvaluationTrigger.UiaResult) != 0) _evaluationCounts[2]++;
#endif
        var now = DateTimeOffset.Now;
        var foreground = SafeGetForegroundWindow(out var foregroundResult);
        bool focusEvent, foregroundEvent;
        IntPtr focusEventWindow, foregroundEventWindow;
        long firstEventId = 0, firstEventTimestamp = 0, lastEventId = 0, lastEventTimestamp = 0;
        var eventCount = 0;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var diagnosticWinEventCount = 0;
        var diagnosticWinEventDrops = 0L;
        var totalDiagnosticWinEventDrops = 0L;
        lock (_eventSync)
        {
            focusEvent = _focusEvent;
            focusEventWindow = _focusEventWindow;
            foregroundEvent = _foregroundEvent;
            foregroundEventWindow = _foregroundEventWindow;
            firstEventId = _firstPendingEventId;
            firstEventTimestamp = _firstPendingEventTimestamp;
            lastEventId = _lastPendingEventId;
            lastEventTimestamp = _lastPendingEventTimestamp;
            eventCount = _pendingEventCount;
            _focusEvent = _foregroundEvent = false;
            _focusEventWindow = _foregroundEventWindow = IntPtr.Zero;
            _firstPendingEventId = _firstPendingEventTimestamp = 0;
            _lastPendingEventId = _lastPendingEventTimestamp = 0;
            _pendingEventCount = 0;
            // コールバック側と同じロック内で排出し、詳細行と集約ID範囲を同じサンプル境界に揃える。
            var diagnosticEventDrain = _diagnosticWinEvents.DrainTo(_diagnosticEventDrain);
            diagnosticWinEventCount = diagnosticEventDrain.Count;
            totalDiagnosticWinEventDrops = diagnosticEventDrain.DroppedTotal;
            diagnosticWinEventDrops = totalDiagnosticWinEventDrops - _reportedWinEventDrops;
            _reportedWinEventDrops = totalDiagnosticWinEventDrops;
        }
#else
        focusEvent = _focusEvent;
        focusEventWindow = _focusEventWindow;
        foregroundEvent = _foregroundEvent;
        foregroundEventWindow = _foregroundEventWindow;
        _focusEvent = _foregroundEvent = false;
        _focusEventWindow = _foregroundEventWindow = IntPtr.Zero;
#endif
        if (eventCount > 0)
        {
            DiagnosticLog.WriteMetric("EVENT_FIRST_TO_SAMPLE", firstEventId, sampleId, 0, 0,
                firstEventTimestamp, sampleStarted, $"EventCount={eventCount} Cause=NotAsserted");
            DiagnosticLog.WriteMetric("EVENT_LAST_TO_SAMPLE", lastEventId, sampleId, 0, 0,
                lastEventTimestamp, sampleStarted, $"EventCount={eventCount} Cause=NotAsserted");
        }

        var (guiFocus, caretWindow, guiFocusResult) = GetGuiFocus(foreground);
        var foregroundRoot = GetRootOwner(foreground);
        if (foregroundRoot != IntPtr.Zero && foregroundRoot != _lastForegroundRoot)
        {
            // WinEventを取りこぼしても、実際のRootOwner変更で前世代のUIA結果を無効にする。
            Interlocked.Increment(ref _focusGeneration);
        }
        var focusGeneration = Interlocked.Read(ref _focusGeneration);
        var uiaCacheExpired = _automationFocusReceivedTimestamp == 0
            || Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp) > TimeSpan.FromMilliseconds(750);
        var cacheContext = AutomationFocusCacheContext.Match;
        uint currentGuiThreadId = 0;
        uint currentGuiProcessId = 0;
        var currentGuiIdentityChecked = false;
        var cacheBaseMatches = _automationFocusReceivedTimestamp != 0
            && _automationFocusGeneration == focusGeneration && _automationFocusRoot == foregroundRoot;
        if (cacheBaseMatches && !uiaCacheExpired)
        {
            var currentGuiFocusAvailable = guiFocusResult == "Success" && guiFocus != IntPtr.Zero;
            var cachedRequest = _automationFocusCacheContext.Request;
            if (currentGuiFocusAvailable && guiFocus == cachedRequest.GuiFocusWindow)
            {
                // 同じ数値HWNDが再利用された場合を検出するため、既存USER32 APIで所有者情報を照合する。
                currentGuiThreadId = GetWindowThreadProcessId(guiFocus, out currentGuiProcessId);
                currentGuiIdentityChecked = true;
            }
            cacheContext = _automationFocusCacheContext.Observe(
                guiFocus,
                currentGuiFocusAvailable,
                currentGuiThreadId,
                currentGuiProcessId,
                _nextAutomationRequestId);
            if (cacheContext == AutomationFocusCacheContext.Mismatch)
            {
                var mismatchReason = guiFocus != cachedRequest.GuiFocusWindow
                    ? "GuiFocusHwndChanged" : "GuiFocusHwndOwnerChanged";
                InvalidateAutomationFocusCache(mismatchReason, guiFocus);
            }
#if IMESIGN_ENABLE_DIAGNOSTICS
            else if (cacheContext == AutomationFocusCacheContext.Unavailable
                && _lastLoggedAutomationContextUnavailableRequestId != cachedRequest.RequestId)
            {
                _lastLoggedAutomationContextUnavailableRequestId = cachedRequest.RequestId;
                DiagnosticLog.Write("UIA_CACHE_NOT_USED",
                    $"Reason=GuiFocusContextUnavailable UiaRequestId={cachedRequest.RequestId}");
            }
#endif
        }
        var shouldRequestUia = ImeSchedulingPolicy.ShouldRequestUia(trigger,
            foregroundRoot != IntPtr.Zero, focusGeneration, foregroundRoot, guiFocus,
            _lastRequestedUiaGeneration, _lastRequestedUiaRoot, _lastRequestedUiaGuiFocus,
            uiaCacheExpired || cacheContext != AutomationFocusCacheContext.Match
                || _lastSampleFocusGeneration != focusGeneration, _lastSampleHadUiaUncertainty);
        if (shouldRequestUia)
        {
            // 呼出しは専用MTAへ非同期に渡す。Dispatcherは照会完了を待たず、周期処理を続ける。
#if IMESIGN_ENABLE_DIAGNOSTICS
            var queuedTimestamp = Stopwatch.GetTimestamp();
#else
            const long queuedTimestamp = 0;
#endif
            uint requestThreadId = 0;
            uint requestProcessId = 0;
            if (guiFocus != IntPtr.Zero)
            {
                // 要求時点のHWND所有者を保存し、後の同一数値HWND再利用を区別する。
                requestThreadId = GetWindowThreadProcessId(guiFocus, out requestProcessId);
            }
            var request = new AutomationFocusRequest(++_nextAutomationRequestId, focusGeneration, foregroundRoot, guiFocus)
            {
                QueuedTimestamp = queuedTimestamp,
                SampleId = sampleId,
                GuiFocusThreadId = requestThreadId,
                GuiFocusProcessId = requestProcessId
            };
            var requestAccepted = _automationWorker.Request(request);
            if (!requestAccepted)
                DiagnosticLog.Write("AUTOMATION_REQUEST_REJECTED", "Reason=WorkerStopping");
            else
            {
                _lastRequestedUiaGeneration = focusGeneration;
                _lastRequestedUiaRoot = foregroundRoot;
                _lastRequestedUiaGuiFocus = guiFocus;
            }
#if IMESIGN_ENABLE_DIAGNOSTICS
            if (requestAccepted)
            {
                _uiaRequestCounts[(int)(trigger & ImeEvaluationTrigger.WinEvent) != 0 ? 1 : 0]++;
                var previousRequestTimestamp = _lastAutomationRequestTimestamp;
                _lastAutomationRequestTimestamp = queuedTimestamp;
                DiagnosticLog.WriteMetric("UIA_REQUEST_QUEUED", 0, sampleId, request.RequestId, 0,
                    queuedTimestamp, queuedTimestamp,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"SincePreviousRequestMs={(previousRequestTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(previousRequestTimestamp, queuedTimestamp).TotalMilliseconds):F3}"));
            }
#endif
        }
        CheckAutomationTimeout(focusGeneration, foregroundRoot);
        var automation = GetCurrentAutomationFocus(focusGeneration, foregroundRoot, sampleId, cacheContext);
        _lastSampleHadUiaUncertainty = !automation.Available;
        _lastSampleFocusGeneration = focusGeneration;
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (_automationFocusRequestId != 0 && _automationFocusGeneration == focusGeneration)
            DiagnosticLog.WriteMetric("UIA_RESULT_USED", 0, sampleId, _automationFocusRequestId, 0,
                _automationFocusCompletedTimestamp, sampleStarted, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"SinceAppliedMs={Stopwatch.GetElapsedTime(_automationFocusAppliedTimestamp, sampleStarted).TotalMilliseconds:F3} Available={automation.Available}"));
#endif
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
        var targetChanged = target != _lastTarget;
        // UIAの鮮度を保ったまま三状態へ分類し、根拠不足は直前の確定状態を壊さない。
        var inputFocusObservation = TextInputFocusClassifier.ClassifyObservation(automation.Available,
            automation.ControlKind, automation.HasValuePattern, automation.ValueIsReadOnly,
            automation.HasTextPattern, automation.TextIsReadOnly, automation.IsKeyboardFocusable,
            caretBelongs, guiFocusBelongs && guiFocus != IntPtr.Zero);
        var rawInputFocusObservation = inputFocusObservation;
        var automationIsFresh = automation.Available && _automationFocusGeneration == focusGeneration
            && _automationFocusRoot == foregroundRoot;
        var selectionCandidate = automationIsFresh && inputFocusObservation.IsSpreadsheetSelection;
        var freshSpreadsheetSelectionObserved = selectionCandidate;
        var checkSelectionIdentity = selectionCandidate
            || _spreadsheetSelectionTracker.ShouldVerifyWindowIdentity(guiFocus);
        uint selectionThreadId = 0;
        uint selectionProcessId = 0;
        var selectionGuiFocusValid = guiFocus != IntPtr.Zero;
        if (checkSelectionIdentity && selectionGuiFocusValid)
        {
            if (!currentGuiIdentityChecked)
            {
                // キャッシュ検証で取得済みの所有者情報を共用し、同一サンプル内の重複API呼び出しを避ける。
                currentGuiThreadId = GetWindowThreadProcessId(guiFocus, out currentGuiProcessId);
                currentGuiIdentityChecked = true;
            }
            selectionThreadId = currentGuiThreadId;
            selectionProcessId = currentGuiProcessId;
            selectionGuiFocusValid = selectionThreadId != 0 && selectionProcessId != 0 && IsWindow(guiFocus);
        }
        var selectionFallback = inputFocusObservation.Evidence is InputFocusEvidence.CaretFallback
            or InputFocusEvidence.GuiFocusFallback;
        var selectionDecision = _spreadsheetSelectionTracker.Observe(foregroundRoot,
            guiFocus, selectionThreadId, selectionProcessId, selectionGuiFocusValid,
            caretWindow != IntPtr.Zero && IsSameOrRelatedWindow(caretWindow, guiFocus),
            automationIsFresh, inputFocusObservation.IsSpreadsheetSelection,
            automationIsFresh && inputFocusObservation.Status == InputFocusStatus.Focused
                && inputFocusObservation.Evidence == InputFocusEvidence.UiaInputElement,
            automationIsFresh && inputFocusObservation.Status == InputFocusStatus.Focused
                && inputFocusObservation.Evidence == InputFocusEvidence.UiaUnknownWithCaret,
            automationIsFresh && inputFocusObservation.Status == InputFocusStatus.NotFocused
                && !inputFocusObservation.IsSpreadsheetSelection,
            selectionFallback);
        if (selectionDecision.SuppressCaretFallback)
        {
            // 直近にUIAがセル選択を確定した同一HWNDへ戻ったとき、反復キャレットfallbackだけを保留する。
            inputFocusObservation = new InputFocusObservation(InputFocusStatus.Unknown,
                InputFocusEvidence.Insufficient, IsSpreadsheetSelection: true);
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (selectionDecision.ShouldLog)
            DiagnosticLog.Write("SPREADSHEET_SELECTION_CONTEXT",
                $"Reason={selectionDecision.Reason} Registered={_spreadsheetSelectionTracker.HasRegistration} " +
                $"AutomationFresh={automationIsFresh} SelectionObserved={freshSpreadsheetSelectionObserved} " +
                $"DecisionSelectionContext={selectionDecision.IsSelectionContext} " +
                $"FallbackSuppressed={selectionDecision.SuppressCaretFallback}");
#endif
        var focusEventBelongs = focusEvent && IsInForegroundTree(focusEventWindow, foreground);
        var focusEventConfirmsCurrentFocus = focusEventBelongs && caretBelongs
            && InputFocusStateTracker.CanConfirmFocusEvent(true, true,
                IsSameOrRelatedWindow(focusEventWindow, guiFocus),
                IsSameOrRelatedWindow(focusEventWindow, caretWindow));
        var focusTransition = _inputFocusTracker.Observe(inputFocusObservation,
            new InputFocusContext(focusGeneration, foregroundRoot, guiFocus, target, foreground,
                automationIsFresh && automation.Window != IntPtr.Zero && automationBelongs),
            focusEventConfirmsCurrentFocus, automationIsFresh, automation, Stopwatch.GetTimestamp());
        // 表示・高速照会は生の推測値ではなく、状態トラッカーが確定した状態に従わせる。
        var textInputFocused = focusTransition.Confirmed == InputFocusStatus.Focused;
        // UIAが現世代のDataItem選択を確認したサンプルだけIME状態変化を許可する。
        // 記憶済みselectionはfallback誤表示の抑止専用とし、ボタン等へ対象を広げない。
        // 記憶済み選択はfallback抑止と現在HWNDへのIME照会に使うが、状態変更表示の許可根拠にはしない。
        var imeStateChangeEligible = textInputFocused
            || freshSpreadsheetSelectionObserved;
        // IME状態は前面ウィンドウ切替時にも必要なので、入力欄以外でも現在の対象窓へ問い合わせる。
        // 入力可能性はIME変更・入力フォーカス契機だけを制御し、ウィンドウ切替契機とは分離する。
        ImeStateReadResult result;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var imeStarted = Stopwatch.GetTimestamp();
#endif
        var suppression = "";
        var imeQueryPerformed = false;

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
            var duplicateQueryFresh = target == _lastImeQueryTarget
                && focusGeneration == _lastImeQueryGeneration
                && _lastImeQueryTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastImeQueryTimestamp) < TimeSpan.FromMilliseconds(50);
            if (duplicateQueryFresh)
            {
                // 同一HWND・世代で直近照会が済んでいる場合だけ結果を再利用し、入力先再検証を含む評価自体は省かない。
                result = _lastImeQueryResult;
#if IMESIGN_ENABLE_DIAGNOSTICS
                _duplicateImeQuerySuppressions++;
#endif
            }
            else
            {
                try
                {
#if IMESIGN_ENABLE_DIAGNOSTICS
                    _imeQueryCounts[(int)(trigger & ImeEvaluationTrigger.WinEvent) != 0 ? 1 : 0]++;
#endif
                    result = _reader.Read(target);
                }
                catch (Exception ex)
                {
                    result = new(ImeState.Unknown, ImeStateFailure.NativeException, ExceptionType: ex.GetType().Name);
                }
                _lastImeQueryTimestamp = Stopwatch.GetTimestamp();
                _lastImeQueryTarget = target;
                _lastImeQueryGeneration = focusGeneration;
                _lastImeQueryResult = result;
                imeQueryPerformed = true;
            }
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (imeQueryPerformed)
            DiagnosticLog.WriteMetric("IME_QUERY", 0, sampleId, 0, 0, imeStarted, Stopwatch.GetTimestamp(),
                $"Source={trigger} Target={_diagnosticWindowIdentity.Get(target, false)} State={result.State} Failure={result.Failure}");
        else if (target != IntPtr.Zero)
            DiagnosticLog.Write("IME_QUERY_REUSED", $"SampleId={sampleId} Source={trigger} SameTargetAndGeneration=true AgeUnderMs=50");
        else
            DiagnosticLog.Write("IME_QUERY_SKIPPED", $"SampleId={sampleId} Source={trigger} Reason={suppression}");
#endif

        var stateChanged = !targetChanged && !foregroundRootChanged
                           && result.State is (ImeState.On or ImeState.Off) && result.State != _lastState;
        var inputFocusTransition = focusTransition.Transition;
        var validState = result.State is ImeState.On or ImeState.Off;
        var decision = PopupTriggerPolicy.Evaluate(_settings, Enabled, textInputFocused,
            imeStateChangeEligible, target != IntPtr.Zero, result.State, stateChanged, inputFocusTransition,
            foregroundWindowActivated);

        if (decision.ShouldShow)
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            _currentDisplayId = Interlocked.Increment(ref _nextDisplayId);
            var displayRequestedAt = Stopwatch.GetTimestamp();
#else
            _currentDisplayId = 0;
            const long displayRequestedAt = 0;
#endif
#if IMESIGN_ENABLE_DIAGNOSTICS
            DiagnosticLog.WriteMetric("DISPLAY_REQUEST", 0, sampleId, 0, _currentDisplayId,
                sampleStarted, displayRequestedAt, $"Outcome=Requested Trigger={decision.DescribeTriggers()} EvaluationSource={trigger} ImeQueryPerformed={imeQueryPerformed} ImeStateObservation=CurrentSample FirstEventId={firstEventId} LastEventId={lastEventId} EventCount={eventCount} EventRelation=CoalescedNotCausal");
#else
            DiagnosticLog.WriteMetric("DISPLAY_REQUEST", 0, sampleId, 0, _currentDisplayId,
                sampleStarted, displayRequestedAt, $"Outcome=Requested Trigger={decision.DescribeTriggers()} ImeStateObservation=PeriodicSample FirstEventId={firstEventId} LastEventId={lastEventId} EventCount={eventCount} EventRelation=CoalescedNotCausal");
#endif
#if IMESIGN_ENABLE_DIAGNOSTICS
            DiagnosticLog.Write("DISPLAY_EVENT", $"SampleId={sampleId} DisplayId={_currentDisplayId} Detected=true Reason={decision.DescribeTriggers()} State={result.State} TargetChanged={targetChanged} StateChanged={stateChanged}");
#else
            DiagnosticLog.Write("DISPLAY_EVENT", $"Detected=true Reason={decision.DescribeTriggers()} State={result.State} TargetChanged={targetChanged} StateChanged={stateChanged}");
#endif
            _indicator.ShowState(result.State, _settings, "ImeMonitor", sampleId, _currentDisplayId, displayRequestedAt);
        }
        else
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            _currentDisplayId = Interlocked.Increment(ref _nextDisplayId);
#else
            _currentDisplayId = 0;
#endif
        }
        if (!decision.ShouldShow && Enabled && target == IntPtr.Zero && string.IsNullOrEmpty(suppression))
        {
            suppression = "NoTextInputTarget";
        }
        else if (!decision.ShouldShow && Enabled && !textInputFocused && !foregroundWindowActivated)
        {
            suppression = automation.ControlKind switch
            {
                FocusControlKind.NonTextControl => "FocusedOnNonTextControl",
                FocusControlKind.SpreadsheetCell => "SpreadsheetSelectionNotEditable",
                _ => "NoTextCaretOrEditableTextPattern"
            };
        }
        else if (!decision.ShouldShow && Enabled && foregroundWindowActivated)
        {
            suppression = !validState
                ? $"ImeStateUnknown_{result.Failure}"
                : "WindowTriggerDisabled";
        }
        else if (!decision.ShouldShow && Enabled && textInputFocused && target != IntPtr.Zero)
        {
            suppression = !validState
                ? $"ImeStateUnknown_{result.Failure}"
                : BuildDisabledTriggerReason(stateChanged, inputFocusTransition, foregroundWindowActivated);
        }
        if (!decision.ShouldShow)
        {
            DiagnosticLog.WriteMetric("DISPLAY_DECISION", 0, sampleId, 0, _currentDisplayId,
                sampleStarted, Stopwatch.GetTimestamp(), $"Outcome=Suppressed Reason={suppression} FirstEventId={firstEventId} LastEventId={lastEventId} EventCount={eventCount} EventRelation=CoalescedNotCausal");
            // 表示抑止はこのサンプルに表示要求がないことを示すだけであり、
            // 先行サンプルが受理された表示要求の描画計測を無効化しない。
        }

        var textInputFocusChanged = focusTransition.Observed != focusTransition.PreviousConfirmed;
        var logSample = targetChanged || stateChanged || textInputFocusChanged || focusEvent || foregroundEvent
                        || now - _lastSampleLog >= TimeSpan.FromSeconds(1);
        if (logSample)
        {
            DiagnosticLog.Write("MONITOR_SAMPLE",
                $"Enabled={Enabled} ForegroundWindowPresent={foreground != IntPtr.Zero} ForegroundResult={foregroundResult} ForegroundRootChanged={foregroundRootChanged} ForegroundActivationEligible={foregroundWindowActivated} TaskbarSurface={isTaskbarSurface} " +
                $"FocusSource={targetSelection.Source} AutomationFocusSource={automation.Source} ControlType={automation.ControlType} FocusKind={automation.ControlKind} UiaKeyboardFocusable={automation.IsKeyboardFocusable} ValuePattern={automation.HasValuePattern} ValueReadOnly={automation.ValueIsReadOnly?.ToString() ?? "Unknown"} TextPattern={automation.HasTextPattern} TextReadOnly={automation.TextIsReadOnly?.ToString() ?? "Unknown"} AutomationBelongsToForeground={automationBelongs} " +
                $"GuiFocusResult={guiFocusResult} GuiFocusBelongsToForeground={guiFocusBelongs} CaretBelongsToForeground={caretBelongs} TextInputFocused={textInputFocused} CachedFocusFresh={cachedFocusFresh} CachedFocusBelongsToForeground={cachedFocusBelongs} FocusTargetPresent={target != IntPtr.Zero} " +
                $"ImeQueryPerformed={imeQueryPerformed} " +
                $"FocusEvent={focusEvent} FocusEventBelongsToForeground={focusEventBelongs} FocusEventConfirmsCurrentFocus={focusEventConfirmsCurrentFocus} ForegroundEvent={foregroundEvent} ForegroundEventBelongsToForeground={foregroundEventBelongs} " +
                $"ImeState={result.State} ImeFailure={result.Failure} RawResponse={result.RawResponse?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None"} " +
                $"NativeError={result.NativeErrorCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "None"} Exception={result.ExceptionType ?? "None"} " +
                $"TargetChanged={targetChanged} StateChanged={stateChanged} Triggers=IME:{_settings.ShowOnImeChange},Focus:{_settings.ShowOnTextFocus},Window:{_settings.ShowOnWindowChange} " +
                $"TriggerIme={decision.ImeChange} TriggerTextFocus={decision.TextFocus} TriggerWindow={decision.WindowChange} " +
                $"DisplayRequested={decision.ShouldShow} Suppression={suppression}");
            _lastSampleLog = now;
        }

#if IMESIGN_ENABLE_DIAGNOSTICS
        var inputFocusTransitionReason = focusTransition.Reason;
        var caretToGuiFocus = ClassifyWindowRelationship(caretWindow, guiFocus);
        var caretToAutomation = ClassifyWindowRelationship(caretWindow, automation.Window);
        var guiFocusToAutomation = ClassifyWindowRelationship(guiFocus, automation.Window);
        DiagnosticLog.Write("FOCUS_CLASSIFICATION",
            $"SampleId={sampleId} Source={trigger} UiaRequestId={(automation.Available && _automationFocusGeneration == focusGeneration ? _automationFocusRequestId : 0)} " +
            $"EventCount={eventCount} FirstEventId={firstEventId} LastEventId={lastEventId} " +
            $"ControlKind={automation.ControlKind} ControlType={automation.ControlType} " +
            $"RawInputFocusStatus={rawInputFocusObservation.Status} RawInputFocusEvidence={rawInputFocusObservation.Evidence} " +
            $"RawSpreadsheetSelectionObserved={rawInputFocusObservation.IsSpreadsheetSelection} " +
            $"ValuePattern={automation.HasValuePattern} ValueReadOnly={automation.ValueIsReadOnly?.ToString() ?? "Unknown"} " +
            $"TextPattern={automation.HasTextPattern} TextReadOnly={automation.TextIsReadOnly?.ToString() ?? "Unknown"} " +
            $"KeyboardFocusable={automation.IsKeyboardFocusable} RuntimeIdComparison={automation.RuntimeIdComparison} " +
            $"GuiFocusResult={guiFocusResult} CaretPresent={caretWindow != IntPtr.Zero} " +
            $"GuiFocusPresent={guiFocus != IntPtr.Zero} CaretBelongsToForeground={caretBelongs} " +
            $"CaretToGuiFocus={caretToGuiFocus} CaretToUiaElement={caretToAutomation} GuiFocusToUiaElement={guiFocusToAutomation} " +
                $"InputFocusStatus={focusTransition.Observed} InputFocusEvidence={focusTransition.Evidence} ConfirmedInputFocusStatus={focusTransition.Confirmed} PreviousInputFocusStatus={focusTransition.PreviousConfirmed} StateUpdateReason={focusTransition.StateUpdateReason} " +
            $"TextInputFocused={textInputFocused} PreviousTextInputFocused={focusTransition.PreviousConfirmed == InputFocusStatus.Focused} " +
            $"TargetChanged={targetChanged} FocusContextChanged={focusTransition.ContextChanged} FocusGenerationChanged={focusTransition.GenerationChanged} UiaElementChanged={focusTransition.UiaElementChanged} " +
            $"FocusEvent={focusEvent} FocusEventBelongs={focusEventBelongs} FocusEventConfirmsCurrentFocus={focusEventConfirmsCurrentFocus} " +
            $"InputFocusTransition={inputFocusTransition} InputFocusTransitionReason={inputFocusTransitionReason} " +
            $"ImeState={result.State} StateChanged={stateChanged} " +
            $"PolicyShow={decision.ShouldShow} PolicyImeChange={decision.ImeChange} " +
            $"ImeStateChangeEligible={imeStateChangeEligible} ImeStateEligibilityReason={(textInputFocused ? "ConfirmedInputFocus" : freshSpreadsheetSelectionObserved ? "FreshConfirmedSpreadsheetSelection" : selectionDecision.IsSelectionContext ? "CachedSelectionOnlyForFallbackSuppression" : "NoEligibleInputContext")} " +
            $"PolicyTextFocus={decision.TextFocus} PolicyWindowChange={decision.WindowChange} " +
            $"DuplicateTextFocusSuppressionReason={(focusTransition.Transition ? "None" : focusTransition.PreviousConfirmed == InputFocusStatus.Focused && focusTransition.Confirmed == InputFocusStatus.Focused ? "AlreadyConfirmedFocused" : "NoConfirmedTransition")} " +
            $"DisplaySuppression={suppression}");

#endif

        _lastTarget = target;
        _lastForegroundRoot = foregroundRoot;
        // Unknown中にIME基準値を更新すると、抑止中の状態変化を次のFocused評価で失うため保留する。
        if (ImeSchedulingPolicy.MayCommitImeBaseline(focusTransition.Observed))
            _lastState = result.State;
        var mayResumeFastIme = ImeSchedulingPolicy.MayResume(_fastImePauseReason,
            _fastImePausedGeneration, focusGeneration, true, ImeMonitorRuntimeOptions.FastImePollingEnabled);
        var automationCacheFresh = _automationFocusReceivedTimestamp != 0
            && Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp) <= TimeSpan.FromMilliseconds(750);
        if (ImeSchedulingPolicy.CanStartFastImePolling(Enabled, validState, textInputFocused,
                target != IntPtr.Zero, automation.Available, automationCacheFresh,
                _automationFocusGeneration == focusGeneration, _automationFocusRoot == foregroundRoot)
            && mayResumeFastIme)
        {
            _fastImeTarget = target;
            _fastImeRoot = foregroundRoot;
            _fastImeGuiFocus = guiFocus;
            _fastImeCaret = caretWindow;
            _fastImeGeneration = focusGeneration;
            _fastImeBaseline = result.State;
            _fastImeEligible = ImeMonitorRuntimeOptions.FastImePollingEnabled;
            _fastImePauseReason = _fastImeEligible ? FastImePollingPauseReason.None : FastImePollingPauseReason.FeatureDisabled;
            if (_fastImeEligible) _fastImeTimer.Start(); else _fastImeTimer.Stop();
        }
        else
        {
            _fastImeEligible = false;
            _fastImeTimer.Stop();
            if (mayResumeFastIme)
                _fastImePauseReason = FastImePollingPauseReason.TargetNotConfirmed;
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        // クラス照会などの追加診断はIME基準値更新と短周期タイマー設定後に行い、通常処理の順序を保つ。
        var identityStarted = Stopwatch.GetTimestamp();
        var classLookups = new HashSet<IntPtr>();
        var guiFocusParent = DiagnosticWindowIdentity.GetParentWindow(guiFocus);
        var foregroundLabel = GetDiagnosticWindowLabel(foreground, classLookups);
        var rootLabel = GetDiagnosticWindowLabel(foregroundRoot, classLookups);
        var guiFocusLabel = GetDiagnosticWindowLabel(guiFocus, classLookups);
        var guiFocusParentLabel = GetDiagnosticWindowLabel(guiFocusParent, classLookups);
        var caretLabel = GetDiagnosticWindowLabel(caretWindow, classLookups);
        var automationLabel = GetDiagnosticWindowLabel(automation.Window, classLookups);
        var targetLabel = GetDiagnosticWindowLabel(target, classLookups);
        var registrySnapshot = _diagnosticWindowIdentity.Snapshot();
        DiagnosticLog.WriteMetric("WINDOW_OBSERVATION", 0, sampleId, _automationFocusRequestId,
            _currentDisplayId, identityStarted, Stopwatch.GetTimestamp(),
            $"Foreground={foregroundLabel} RootOwner={rootLabel} GuiFocus={guiFocusLabel} GuiFocusParentOrOwner={guiFocusParentLabel} Caret={caretLabel} " +
            $"Automation={automationLabel} Target={targetLabel} ClassLookups={classLookups.Count} " +
            $"RegistryCount={registrySnapshot.Count} RegistryGeneration={registrySnapshot.Generation} Evicted={registrySnapshot.EvictedCount}");
        for (var index = 0; index < diagnosticWinEventCount; index++)
        {
            var diagnosticEvent = _diagnosticEventDrain[index];
            var eventWindowLabel = GetDiagnosticWindowLabel(diagnosticEvent.Window, classLookups, false);
            var eventKind = diagnosticEvent.EventType == EventSystemForeground ? "Foreground" : "ObjectFocus";
            var inAggregateRange = eventCount > 0 && diagnosticEvent.EventId >= firstEventId
                && diagnosticEvent.EventId <= lastEventId;
            DiagnosticLog.WriteMetric("WINEVENT_DETAIL", diagnosticEvent.EventId, sampleId, 0, 0,
                diagnosticEvent.Timestamp, sampleStarted,
                $"Kind={eventKind} EventType={diagnosticEvent.EventType} ObjectId={diagnosticEvent.ObjectId} " +
                $"ChildId={diagnosticEvent.ChildId} EventThread={diagnosticEvent.EventThread} " +
                $"NativeEventTime={diagnosticEvent.NativeEventTime} Window={eventWindowLabel} " +
                $"InAggregateRange={inAggregateRange}");
        }
        if (diagnosticWinEventDrops > 0)
            DiagnosticLog.Write("WINEVENT_BUFFER_DROPPED",
                $"SampleId={sampleId} DroppedSincePreviousSample={diagnosticWinEventDrops} TotalDropped={totalDiagnosticWinEventDrops}");
#endif
    }

#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>サンプル内の異なるHWNDだけ最大8個までクラス照会し、同じHWND IDを再利用する。</summary>
    /// <param name="hwnd">匿名化する対象HWND。</param>
    /// <param name="classLookups">このサンプルですでにクラス照会を数えたHWND集合。</param>
    /// <param name="allowClassLookup">イベント対象でクラス照会を許す場合true。</param>
    /// <returns>許可リスト済みクラス名を含むログ用匿名ラベル。</returns>
    private DiagnosticWindowLabel GetDiagnosticWindowLabel(IntPtr hwnd, HashSet<IntPtr> classLookups,
        bool allowClassLookup = true)
    {
        var includeClass = allowClassLookup && hwnd != IntPtr.Zero
            && (classLookups.Contains(hwnd) || classLookups.Count < DiagnosticWindowIdentity.MaximumClassLookupsPerSample);
        if (includeClass) classLookups.Add(hwnd);
        return _diagnosticWindowIdentity.Get(hwnd, includeClass);
    }
#endif

    /// <summary>
    /// 専用MTAワーカーからだけ呼ばれ、現在要素の分類属性を値へ写す。
    /// AutomationElementやPatternなどCOMラッパーはこのメソッドの外へ返さない。
    /// </summary>
    /// <summary>既存UIA照会をMTAワーカーで実行し、例外時は要素ID比較基準も破棄する。</summary>
    private AutomationFocusElement QueryFocusedElement()
    {
        try
        {
            return QueryFocusedElementCore();
        }
        catch (Exception)
        {
            _previousQueriedRuntimeIdFingerprint = null;
            throw;
        }
    }

    /// <summary>現在要素の既存分類情報を読み、同型入力欄移動用にRuntimeId差分だけを添える。</summary>
    private AutomationFocusElement QueryFocusedElementCore()
    {
        var focused = AutomationElement.FocusedElement;
        if (focused is null)
        {
            _previousQueriedRuntimeIdFingerprint = null;
            return AutomationFocusElement.Unavailable("NoFocusedElement");
        }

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
        var element = new AutomationFocusElement(true, hwnd, source, controlType, controlKind, hasValuePattern,
            valueIsReadOnly, hasTextPattern, textIsReadOnly, isKeyboardFocusable);
        try
        {
            // UIA RuntimeIdは既存MTAワーカー内だけで比較する。値は上限付きで一時保持し、UI側・ログへ渡さない。
            var comparison = AutomationRuntimeIdPolicy.Compare(_previousQueriedRuntimeIdFingerprint,
                focused.GetRuntimeId());
            _previousQueriedRuntimeIdFingerprint = comparison.Next;
            return element with
            {
                RuntimeIdComparison = comparison.Status,
                RuntimeIdFingerprint = comparison.Next
            };
        }
        catch (Exception)
        {
            // API未対応やプロバイダー例外では従来の意味属性判定を保ち、比較基準だけを破棄する。
            _previousQueriedRuntimeIdFingerprint = null;
            return element with { RuntimeIdComparison = AutomationRuntimeIdComparison.Unavailable };
        }
    }

    /// <summary>ワーカー結果をUI Dispatcherへ非同期転送する。ここでは照会結果を待たない。</summary>
    /// <param name="result">UI Automationの値だけを含む結果。</param>
    private void QueueAutomationResult(AutomationFocusResult result)
    {
        if (_disposed)
        {
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(), "Reason=MonitorDisposed");
            return;
        }
        var dispatcher = _timer.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(), "Reason=DispatcherShutdown");
            return;
        }
        try
        {
#if IMESIGN_ENABLE_DIAGNOSTICS
            var dispatchQueued = Stopwatch.GetTimestamp();
#else
            const long dispatchQueued = 0;
#endif
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => ApplyAutomationResult(result, dispatchQueued)));
        }
        catch (InvalidOperationException exception)
        {
            DiagnosticLog.WriteException("AUTOMATION_RESULT_DISPATCH_FAILED", exception);
        }
    }

    /// <summary>UIスレッドで要求世代と前面ルートを再確認し、まだ有効な値だけをキャッシュする。</summary>
    /// <param name="result">MTAワーカーから届いたUIA値。</param>
    /// <param name="dispatchQueued">Dispatcherへ渡した単調時計時刻。</param>
    private void ApplyAutomationResult(AutomationFocusResult result, long dispatchQueued)
    {
        if (_disposed) return;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var dispatchStarted = Stopwatch.GetTimestamp();
        DiagnosticLog.WriteMetric("UIA_DISPATCH_QUEUE_WAIT", 0, result.Request.SampleId, result.Request.RequestId, 0,
            dispatchQueued, dispatchStarted, "Priority=Background");
#endif
        var generationBefore = Interlocked.Read(ref _focusGeneration);
        var foreground = SafeGetForegroundWindow(out _);
        var foregroundRoot = GetRootOwner(foreground);
        var (currentGuiFocus, _, currentGuiFocusResult) = GetGuiFocus(foreground);
        var generationAfter = Interlocked.Read(ref _focusGeneration);
        if (generationBefore != generationAfter || !AutomationFocusResultPolicy.IsCurrentRequestAndRoot(
                result, generationAfter, foregroundRoot, _lastAppliedAutomationRequestId))
        {
            DiagnosticLog.Write("AUTOMATION_RESULT_IGNORED", "Reason=StaleGenerationSequenceOrForeground");
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(),
                "Reason=StaleGenerationSequenceOrForeground");
            return;
        }

        uint currentThreadId = 0;
        uint currentProcessId = 0;
        var currentGuiFocusAvailable = currentGuiFocusResult == "Success" && currentGuiFocus != IntPtr.Zero;
        if (currentGuiFocusAvailable)
            currentThreadId = GetWindowThreadProcessId(currentGuiFocus, out currentProcessId);
        var resultContext = AutomationFocusCachePolicy.Compare(
            result.Request.GuiFocusWindow,
            result.Request.GuiFocusThreadId,
            result.Request.GuiFocusProcessId,
            currentGuiFocus,
            currentGuiFocusAvailable,
            currentThreadId,
            currentProcessId);
        if (resultContext == AutomationFocusCacheContext.Mismatch)
        {
            // 遅延した別コンテキストの結果だけを拒否し、現在のキャッシュは独立して照合する。
            var appliedCacheFresh = _automationFocusReceivedTimestamp != 0
                && _automationFocusGeneration == generationAfter
                && _automationFocusRoot == foregroundRoot
                && Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp)
                    <= TimeSpan.FromMilliseconds(750);
            if (appliedCacheFresh)
            {
                var appliedCacheContext = _automationFocusCacheContext.Observe(
                    currentGuiFocus, currentGuiFocusAvailable,
                    currentThreadId, currentProcessId, _nextAutomationRequestId);
                if (appliedCacheContext == AutomationFocusCacheContext.Mismatch)
                {
                    var reason = currentGuiFocus != _automationFocusCacheContext.Request.GuiFocusWindow
                        ? "GuiFocusHwndChanged" : "GuiFocusHwndOwnerChanged";
                    InvalidateAutomationFocusCache(reason, currentGuiFocus);
                }
            }
            DiagnosticLog.Write("AUTOMATION_RESULT_IGNORED", "Reason=ResultGuiFocusContextMismatch");
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(),
                "Reason=ResultGuiFocusContextMismatch");
            return;
        }
        if (resultContext == AutomationFocusCacheContext.Unavailable)
        {
            DiagnosticLog.Write("AUTOMATION_RESULT_IGNORED", "Reason=GuiFocusContextUnavailable");
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(),
                "Reason=GuiFocusContextUnavailable");
            return;
        }
        if (!AutomationFocusResultPolicy.IsCurrentInGuiFocusContext(
                result, generationAfter, foregroundRoot, currentGuiFocus, currentGuiFocusAvailable,
                currentThreadId, currentProcessId, _lastAppliedAutomationRequestId))
        {
            DiagnosticLog.Write("AUTOMATION_RESULT_IGNORED", "Reason=StaleGenerationSequenceOrForeground");
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(),
                "Reason=StaleGenerationSequenceOrForeground");
            return;
        }

        // 不一致を観測する前に発行された遅延要求では、破棄済みコンテキストを復帰させない。
        if (!_automationFocusCacheContext.CanApply(result.Request))
        {
            DiagnosticLog.Write("AUTOMATION_RESULT_IGNORED", "Reason=IssuedBeforeGuiFocusCacheDiscard");
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(),
                "Reason=IssuedBeforeGuiFocusCacheDiscard");
            return;
        }

        _lastAppliedAutomationRequestId = result.Request.RequestId;
        _automationFocus = result.Element;
        _automationFocusGeneration = result.Request.FocusGeneration;
        _automationFocusRoot = result.Request.ForegroundRoot;
        if (!_automationFocusCacheContext.Apply(result.Request)) return;
        _automationFocusReceivedTimestamp = Stopwatch.GetTimestamp();
        var shouldReevaluate = ImeSchedulingPolicy.IsNewUiaResult(result.Request.FocusGeneration,
            result.Element, _lastUiaFollowUpGeneration, _lastUiaFollowUpElement);
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (!shouldReevaluate) _uiaSameResultSuppressions++;
#endif
        _lastUiaFollowUpGeneration = result.Request.FocusGeneration;
        _lastUiaFollowUpElement = result.Element;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var elementLabel = _diagnosticWindowIdentity.Get(result.Element.Window, false);
        var requestRootLabel = _diagnosticWindowIdentity.Get(result.Request.ForegroundRoot, false);
        var requestFocusLabel = _diagnosticWindowIdentity.Get(result.Request.GuiFocusWindow, false);
        _automationFocusRequestId = result.Request.RequestId;
        _automationFocusCompletedTimestamp = result.CompletedTimestamp;
        _automationFocusAppliedTimestamp = _automationFocusReceivedTimestamp;
        DiagnosticLog.WriteMetric("UIA_RESULT_APPLIED", 0, result.Request.SampleId, result.Request.RequestId, 0,
            result.CompletedTimestamp, _automationFocusAppliedTimestamp,
            $"Failure={result.Failure} Element={elementLabel} RequestRoot={requestRootLabel} RequestGuiFocus={requestFocusLabel}");
#endif
        DiagnosticLog.Write("AUTOMATION_RESULT",
            $"Failure={result.Failure} ElapsedMs={result.ElapsedMilliseconds} ElementAvailable={result.Element.Available} Exception={result.ExceptionType ?? "None"}");
        if (shouldReevaluate && result.Element.Available)
        {
            _pendingUiaFollowUpRequestId = result.Request.RequestId;
#if IMESIGN_ENABLE_DIAGNOSTICS
            _uiaReevaluationCount++;
#endif
            QueueExtraEvaluation(ImeEvaluationTrigger.UiaResult);
        }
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
            DiagnosticLog.WriteMetric("UIA_QUERY_DELAYED", 0, call.Request.SampleId, call.Request.RequestId,
                0, call.StartedTimestamp, Stopwatch.GetTimestamp(), "Outcome=TimeoutStillRunning");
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
    /// <param name="sampleId">今回のサンプル識別子。</param>
    /// <returns>有効なキャッシュ。期限切れ・世代違いの場合は入力根拠のない値。</returns>
    private AutomationFocusElement GetCurrentAutomationFocus(long focusGeneration, IntPtr foregroundRoot,
        long sampleId, AutomationFocusCacheContext cacheContext)
    {
        if (cacheContext != AutomationFocusCacheContext.Match)
            return AutomationFocusElement.Unavailable(cacheContext == AutomationFocusCacheContext.Mismatch
                ? "GuiFocusContextMismatch" : "GuiFocusContextUnavailable");
        var cacheMatches = _automationFocusGeneration == focusGeneration && _automationFocusRoot == foregroundRoot
                           && _automationFocusReceivedTimestamp != 0;
        var expired = cacheMatches
                      && Stopwatch.GetElapsedTime(_automationFocusReceivedTimestamp) > TimeSpan.FromMilliseconds(750);
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (expired && _automationFocusRequestId != _lastLoggedAutomationExpiryRequestId)
        {
            _lastLoggedAutomationExpiryRequestId = _automationFocusRequestId;
            DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, sampleId, _automationFocusRequestId, 0,
                _automationFocusReceivedTimestamp, Stopwatch.GetTimestamp(), "Reason=CacheExpired");
        }
#endif
        if (_automationFocusGeneration != focusGeneration || _automationFocusRoot != foregroundRoot
            || _automationFocusReceivedTimestamp == 0
            || expired)
            return AutomationFocusElement.Unavailable("NoCurrentAutomationResult");
        return _automationFocus;
    }

    /// <summary>GUIフォーカス不一致が確定したUIA値を後続判定から除外する。</summary>
    private void InvalidateAutomationFocusCache(string reason, IntPtr currentGuiFocus,
        AutomationFocusRequest? mismatchedRequest = null)
    {
        _automationFocusCacheContext.Discard(_nextAutomationRequestId);
        _automationFocus = AutomationFocusElement.Unavailable("GuiFocusContextMismatch");
        _automationFocusGeneration = -1;
        _automationFocusRoot = IntPtr.Zero;
        _automationFocusReceivedTimestamp = 0;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var requestFocus = mismatchedRequest?.GuiFocusWindow
            ?? _automationFocusCacheContext.Request.GuiFocusWindow;
        var requestedFocusLabel = _diagnosticWindowIdentity.Get(
            requestFocus, false);
        var currentFocusLabel = _diagnosticWindowIdentity.Get(currentGuiFocus, false);
        DiagnosticLog.Write("UIA_CACHE_DISCARDED",
            $"Reason={reason} RequestGuiFocus={requestedFocusLabel} CurrentGuiFocus={currentFocusLabel}");
#endif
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

#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>フォーカスHWNDとキャレットHWNDの関係だけを取得し、生のハンドルは記録しない。</summary>
    /// <param name="first">比較する一つ目のHWND。</param>
    /// <param name="second">比較する二つ目のHWND。</param>
    /// <returns>両者の関係。照会不能ならUnknown。</returns>
    private static DiagnosticWindowRelation ClassifyWindowRelationship(IntPtr first, IntPtr second)
    {
        if (first == IntPtr.Zero || second == IntPtr.Zero)
            return DiagnosticWindowRelation.Unknown;
        try
        {
            if (!IsWindow(first) || !IsWindow(second)) return DiagnosticWindowRelation.Unknown;
            if (first == second) return DiagnosticWindowRelation.SameWindow;
            var parentChild = IsChild(first, second) || IsChild(second, first);
            var firstRoot = GetAncestor(first, GaRootOwner);
            var secondRoot = GetAncestor(second, GaRootOwner);
            return DiagnosticWindowRelationPolicy.Classify(true, false, parentChild,
                firstRoot != IntPtr.Zero && secondRoot != IntPtr.Zero, firstRoot == secondRoot);
        }
        catch (Exception)
        {
            return DiagnosticWindowRelation.Unknown;
        }
    }
#endif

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

    /// <summary>イベントHWNDが現在のGUIフォーカスおよびキャレットと同じネイティブ領域か確認する。</summary>
    /// <param name="eventWindow">WinEventが通知したHWND。</param>
    /// <param name="currentWindow">現在確認できているGUIフォーカスまたはキャレットHWND。</param>
    /// <returns>同一HWNDまたは親子HWNDならtrue。無効HWNDはfalse。</returns>
    private static bool IsSameOrRelatedWindow(IntPtr eventWindow, IntPtr currentWindow)
    {
        if (eventWindow == IntPtr.Zero || currentWindow == IntPtr.Zero)
            return false;
        if (eventWindow == currentWindow)
            return IsWindow(eventWindow);
        return IsWindow(eventWindow) && IsWindow(currentWindow)
               && (IsChild(eventWindow, currentWindow) || IsChild(currentWindow, eventWindow));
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
        _eventWindowTimer.Stop();
        _eventWindowTimer.Tick -= OnEventWindowTick;
        _fastImeTimer.Stop();
        _fastImeTimer.Tick -= OnFastImeTick;
        _fastImeEligible = false;
        _fastImePauseReason = FastImePollingPauseReason.Shutdown;
        _automationWorker.Dispose();
        var focusUnhooked = SafeUnhook(_focusHook, "Focus");
        var foregroundUnhooked = SafeUnhook(_foregroundHook, "Foreground");
        DiagnosticLog.Write("MONITOR_STOP", $"TimerStopped={!_timer.IsEnabled} FocusUnhooked={focusUnhooked} ForegroundUnhooked={foregroundUnhooked}");
#if IMESIGN_ENABLE_DIAGNOSTICS
        DiagnosticLog.Write("MONITOR_SUMMARY", string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Periodic={_evaluationCounts[0]} WinEvent={_evaluationCounts[1]} UiaResult={_evaluationCounts[2]} FastImeEvaluations={_evaluationCounts[3]} UiaRequestsPeriodic={_uiaRequestCounts[0]} UiaRequestsWinEvent={_uiaRequestCounts[1]} ImeQueriesPeriodic={_imeQueryCounts[0]} ImeQueriesWinEvent={_imeQueryCounts[1]} ImeQueriesFast={_imeQueryCounts[3]} FastImeSkips={_fastImeSkipCount} FastImeTransitions={_fastImeTransitionCount} CoalescedEvents={_coalescedEventCount} CoalescedEvaluations={_coalescedEvaluationCount} DuplicateSuppressed={_duplicateEvaluationCount} DuplicateImeQuerySuppressed={_duplicateImeQuerySuppressions} UiaSameResultSuppressed={_uiaSameResultSuppressions} UiaReevaluations={_uiaReevaluationCount} " +
            $"WinEventBufferDropped={_diagnosticWinEvents.DroppedTotal} WindowIdentityEvicted={_diagnosticWindowIdentity.Snapshot().EvictedCount} " +
            $"DiagnosticLogDropped={DiagnosticLog.QueueWriterDropCount} DiagnosticProducerAvgUs={DiagnosticLog.AverageMetricProducerMicroseconds:F2} Summary=BestEffort"));
#endif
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
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);
}
