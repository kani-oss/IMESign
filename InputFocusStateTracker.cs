namespace IMESign;

/// <summary>現在の入力フォーカス判定を確定状態、否定状態、情報不足に分ける。</summary>
internal enum InputFocusStatus
{
    /// <summary>現在の入力可能性を安全に確認できた。</summary>
    Focused,
    /// <summary>編集不可要素、セル選択、または確認済みのフォーカス喪失を示す。</summary>
    NotFocused,
    /// <summary>UIA期限切れなどで肯定・否定のどちらも確定できない。</summary>
    Unknown
}

/// <summary>入力フォーカス遷移を表示許可へ結び付けた理由。</summary>
internal enum InputFocusTransitionReason
{
    /// <summary>新しい表示許可遷移は成立していない。</summary>
    None,
    /// <summary>前面Root、GUIフォーカス、または入力対象が変わった。</summary>
    ConfirmedContextChanged,
    /// <summary>同じ確認済みコンテキストでNotFocusedからFocusedへ移った。</summary>
    ConfirmedFocusRegained,
    /// <summary>WinEventと新しいUIA要素の確認が一致した。</summary>
    FocusEventAndUiaElementChanged,
    /// <summary>フォーカスイベント後、新世代のUIAが入力フォーカスを再確認した。</summary>
    FocusEventAndConfirmedFocusRegained,
    /// <summary>同一コンテキストで直前のfallbackをfresh UIAが再確認しただけなので二重表示を抑止した。</summary>
    DuplicateFallbackConfirmationSuppressed
}

/// <summary>今回の生観測を確定状態へ反映したか、保留したかを示す理由。</summary>
internal enum InputFocusStateUpdateReason
{
    /// <summary>入力可能の観測を確定した。</summary>
    ObservedFocused,
    /// <summary>入力不可の観測を確定した。</summary>
    ObservedNotFocused,
    /// <summary>情報不足の観測なので直前の確定状態を維持した。</summary>
    UnknownPreserved,
    /// <summary>実際のコンテキスト変更に伴う入力開始として代替根拠を確定した。</summary>
    FallbackAcceptedForContextEntry,
    /// <summary>現世代の前面フォーカスイベントとキャレットが揃い、代替根拠を確定した。</summary>
    FallbackAcceptedForFocusEvent,
    /// <summary>同一コンテキストで弱い代替根拠しかないため、直前の確定状態を維持した。</summary>
    FallbackPreservedPriorState
}

/// <summary>フォーカス状態を同一の観測コンテキストへ結び付ける。</summary>
/// <param name="Generation">WinEventで進むフォーカス世代。</param>
/// <param name="ForegroundRoot">前面ウィンドウのRootOwner。ログには出さない。</param>
/// <param name="GuiFocus">GUIスレッドの現在フォーカス。ログには出さない。</param>
/// <param name="Target">UIA結果から確定した入力対象。ログには出さない。</param>
/// <param name="ForegroundWindow">前面ウィンドウ。ログには出さない。</param>
/// <param name="TargetConfirmed">UIA結果が有効で対象HWNDを確認できた場合true。</param>
internal readonly record struct InputFocusContext(
    long Generation, nint ForegroundRoot, nint GuiFocus, nint Target,
    nint ForegroundWindow = default, bool TargetConfirmed = true);

/// <summary>一回の状態更新で得た観測、遷移理由、確定状態を返す。</summary>
/// <param name="Observed">今回の三状態判定。</param>
/// <param name="PreviousConfirmed">コンテキスト更新前の確定状態。</param>
/// <param name="Confirmed">今回反映後に保持する確定状態。</param>
/// <param name="Transition">表示条件として使える確認済み遷移が成立したか。</param>
/// <param name="Reason">診断に用いる固定理由。</param>
/// <param name="ContextChanged">前面Root、GUIフォーカス、または対象が変化したか。</param>
/// <param name="GenerationChanged">WinEvent世代が変化したか。</param>
/// <param name="UiaElementChanged">UIAの判定用属性が変化したか。</param>
/// <param name="Evidence">生観測の判定根拠。</param>
/// <param name="StateUpdateReason">確定状態を維持または更新した理由。</param>
internal readonly record struct InputFocusTransitionResult(
    InputFocusStatus Observed,
    InputFocusStatus PreviousConfirmed,
    InputFocusStatus Confirmed,
    bool Transition,
    InputFocusTransitionReason Reason,
    bool ContextChanged,
    bool GenerationChanged,
    bool UiaElementChanged,
    InputFocusEvidence Evidence,
    InputFocusStateUpdateReason StateUpdateReason);

/// <summary>Unknownをフォーカス喪失として保存せず、確認済み境界だけを遷移として返す。</summary>
internal sealed class InputFocusStateTracker
{
    private static readonly long FocusEventRetentionTicks =
        (long)(System.Diagnostics.Stopwatch.Frequency * 0.75);
    private bool _hasContext;
    private InputFocusContext _context;
    private InputFocusStatus _confirmed = InputFocusStatus.Unknown;
    private bool _pendingContextEntry;
    private bool _pendingFocusEvent;
    private bool _pendingKnownFocusLoss;
    private long _pendingFocusEventGeneration = -1;
    private long _pendingFocusEventTimestamp;
    private AutomationFocusElement _lastAutomation = AutomationFocusElement.Unavailable("NoBaseline");
    private bool _hasAutomationBaseline;
    private InputFocusContext _lastFallbackAcceptedContext;
    private bool _hasLastFallbackAcceptedContext;

    /// <summary>前面内イベントを現在の入力フォーカス根拠として使えるか、呼出側のHWND照合結果から判定する。</summary>
    /// <param name="belongsToForeground">イベントHWNDが現前面Root配下である場合true。</param>
    /// <param name="caretBelongsToForeground">キャレットHWNDが現前面Root配下である場合true。</param>
    /// <param name="matchesGuiFocus">イベントHWNDが現GUIフォーカスと同一または親子関係にある場合true。</param>
    /// <param name="matchesCaret">イベントHWNDが現キャレットと同一または親子関係にある場合true。</param>
    /// <returns>イベントが現在の前面入力領域と相関する場合true。</returns>
    public static bool CanConfirmFocusEvent(bool belongsToForeground, bool caretBelongsToForeground,
        bool matchesGuiFocus, bool matchesCaret) =>
        belongsToForeground && caretBelongsToForeground && matchesGuiFocus && matchesCaret;

    /// <summary>一回の観測を適用し、必要な入力フォーカス遷移だけを返す。</summary>
    /// <param name="observation">UIA・GUIフォーカス・キャレットから得た生状態と根拠。</param>
    /// <param name="context">現在の世代、前面Root、GUIフォーカス、IME対象。</param>
    /// <param name="focusEventBelongs">前面ツリー内のWinEventが今回の集約に含まれる場合true。</param>
    /// <param name="automationIsFresh">現世代・Rootの有効期限内のUIA結果がある場合true。</param>
    /// <param name="automation">COMオブジェクトを含まないUIA値スナップショット。</param>
    /// <param name="nowTimestamp">イベント保留期限を評価する単調時計の現在値。</param>
    /// <returns>フォーカス状態の更新結果。</returns>
    public InputFocusTransitionResult Observe(InputFocusStatus observed, InputFocusContext context,
        bool focusEventBelongs, bool automationIsFresh, AutomationFocusElement automation, long nowTimestamp) =>
        Observe(new InputFocusObservation(observed,
                observed == InputFocusStatus.Focused
                    ? InputFocusEvidence.UiaInputElement
                    : InputFocusEvidence.Insufficient),
            context, focusEventBelongs, automationIsFresh, automation, nowTimestamp);

    /// <summary>観測の状態と根拠を適用し、表示可能な遷移だけを確定する。</summary>
    /// <param name="observation">生の三状態と、その判定根拠。</param>
    /// <param name="context">現在の世代、前面Root、GUIフォーカス、IME対象。</param>
    /// <param name="focusEventBelongs">前面ツリー内のWinEventが今回の集約に含まれる場合true。</param>
    /// <param name="automationIsFresh">現世代・Rootの有効期限内のUIA結果がある場合true。</param>
    /// <param name="automation">COMオブジェクトを含まないUIA値スナップショット。</param>
    /// <param name="nowTimestamp">イベント保留期限を評価する単調時計の現在値。</param>
    /// <returns>生観測、確定状態、遷移と更新理由。</returns>
    public InputFocusTransitionResult Observe(InputFocusObservation observation, InputFocusContext context,
        bool focusEventBelongs, bool automationIsFresh, AutomationFocusElement automation, long nowTimestamp)
    {
        var observed = observation.Status;
        var confirmedTargetChanged = context.TargetConfirmed && _context.TargetConfirmed
            && context.Target != _context.Target;
        var contextChanged = !_hasContext || context.ForegroundWindow != _context.ForegroundWindow
            || context.ForegroundRoot != _context.ForegroundRoot || context.GuiFocus != _context.GuiFocus
            || confirmedTargetChanged;
        var generationChanged = !_hasContext || context.Generation != _context.Generation;
        var previousConfirmed = _confirmed;

        // HWND等の実際の入力コンテキスト変更は新しい入力機会になり得るため保留し、
        // 世代番号だけの変更は過去状態を無効化するだけで表示理由にはしない。
        if (contextChanged)
        {
            _confirmed = InputFocusStatus.Unknown;
            _pendingContextEntry = true;
            _pendingKnownFocusLoss = false;
            _pendingFocusEvent = false;
            _hasAutomationBaseline = false;
        }
        else if (generationChanged)
        {
            _pendingKnownFocusLoss = _confirmed == InputFocusStatus.NotFocused;
            // WinEvent世代はUIAキャッシュを更新する境界だが、同じHWND/Root/GUIフォーカスに
            // 結び付いた直前の入力状態を否定する証拠ではないため、確定状態自体は維持する。
        }

        if (focusEventBelongs)
        {
            _pendingFocusEvent = true;
            _pendingFocusEventGeneration = context.Generation;
            _pendingFocusEventTimestamp = nowTimestamp;
        }
        if (_pendingFocusEvent && (context.Generation != _pendingFocusEventGeneration
            || nowTimestamp < _pendingFocusEventTimestamp
            || nowTimestamp - _pendingFocusEventTimestamp > FocusEventRetentionTicks))
        {
            _pendingFocusEvent = false;
            _pendingKnownFocusLoss = false;
        }

        var uiaElementChanged = automationIsFresh && automation.Available && _hasAutomationBaseline
            && (HasRuntimeIdentityChanged(automation, _lastAutomation)
                || !HasSameFocusSemantics(automation, _lastAutomation));
        // 新鮮なUIAがUnknownを返した場合のキャレット/GUI補完は現時点の情報であり、
        // UIA利用不能時のキャレット単独観測より強いため、同一コンテキストでも従来どおり採用する。
        var fallbackEvidence = observation.Evidence is InputFocusEvidence.CaretFallback
            or InputFocusEvidence.GuiFocusFallback;
        var confirmedEventTransition = observed == InputFocusStatus.Focused
            && _pendingFocusEvent && _pendingFocusEventGeneration == context.Generation
            && (_pendingKnownFocusLoss || (automationIsFresh && uiaElementChanged));
        // UIAが一時的に欠落した間、同じHWND/Root/GUIフォーカスに残るキャレットは
        // 入力対象への新規遷移を証明しない。現コンテキストへの進入、または現世代の
        // 前面フォーカスイベントで裏付けられた場合だけ弱い代替根拠を採用する。
        var fallbackHeld = observed == InputFocusStatus.Focused && fallbackEvidence
            && !contextChanged && !confirmedEventTransition;
        var stateToApply = fallbackHeld ? InputFocusStatus.Unknown : observed;

        // fallbackで既に表示可能な入力開始を受け入れた直後、同じHWND/Root/世代の
        // fresh UIA UnknownWithCaretが追認しても、それだけでは別の入力開始とみなさない。
        // 明示的なEdit等や、新しい相関イベントとUIA要素変化はこの抑止の対象外。
        var duplicateFallbackConfirmation = stateToApply == InputFocusStatus.Focused
            && previousConfirmed == InputFocusStatus.Focused
            && observation.Evidence == InputFocusEvidence.UiaUnknownWithCaret
            && automationIsFresh && !confirmedEventTransition
            && _hasLastFallbackAcceptedContext
            && HasSameFallbackContext(context, _lastFallbackAcceptedContext);

        var transition = stateToApply == InputFocusStatus.Focused && !duplicateFallbackConfirmation
            && (_pendingContextEntry || _confirmed == InputFocusStatus.NotFocused || confirmedEventTransition);
        var reason = duplicateFallbackConfirmation ? InputFocusTransitionReason.DuplicateFallbackConfirmationSuppressed
            : !transition ? InputFocusTransitionReason.None
            : _pendingContextEntry ? InputFocusTransitionReason.ConfirmedContextChanged
            : confirmedEventTransition && _pendingKnownFocusLoss
                ? InputFocusTransitionReason.FocusEventAndConfirmedFocusRegained
            : confirmedEventTransition ? InputFocusTransitionReason.FocusEventAndUiaElementChanged
            : InputFocusTransitionReason.ConfirmedFocusRegained;

        // Unknownは一時的な根拠不足として保持し、確定状態を上書きしない。
        if (stateToApply != InputFocusStatus.Unknown)
        {
            _confirmed = stateToApply;
            if (stateToApply == InputFocusStatus.NotFocused)
            {
                _pendingContextEntry = false;
                _pendingFocusEvent = false;
                _pendingKnownFocusLoss = false;
            }
            else
            {
                _pendingContextEntry = false;
                // UIAなどの強いFocused観測だけで復帰が確定した場合も、保留イベントは
                // その遷移に消費済みとする。後着イベントで同じFocused状態を再表示しない。
                if (confirmedEventTransition || !fallbackEvidence || contextChanged)
                {
                    _pendingFocusEvent = false;
                    _pendingKnownFocusLoss = false;
                }
            }
        }

        // 同じ世代・Rootに対応する値だけを次回比較の基準として保持する。
        if (automationIsFresh && automation.Available)
        {
            _lastAutomation = automation;
            _hasAutomationBaseline = true;
        }
        if (stateToApply == InputFocusStatus.Focused && fallbackEvidence && contextChanged)
        {
            _lastFallbackAcceptedContext = context;
            _hasLastFallbackAcceptedContext = true;
        }
        else if (stateToApply == InputFocusStatus.NotFocused
            || stateToApply == InputFocusStatus.Focused && observation.Evidence == InputFocusEvidence.UiaInputElement)
        {
            _hasLastFallbackAcceptedContext = false;
        }
        // UIAが期限切れの間は対象候補の変化を確定せず、次の有効なUIA結果で比較する。
        var retainedTarget = context.TargetConfirmed ? context.Target : _context.Target;
        var retainedTargetConfirmed = context.TargetConfirmed || (_hasContext && _context.TargetConfirmed);
        _context = context with { Target = retainedTarget, TargetConfirmed = retainedTargetConfirmed };
        _hasContext = true;

        var stateUpdateReason = fallbackHeld
            ? InputFocusStateUpdateReason.FallbackPreservedPriorState
            : stateToApply == InputFocusStatus.Unknown
                ? InputFocusStateUpdateReason.UnknownPreserved
                : fallbackEvidence && contextChanged
                    ? InputFocusStateUpdateReason.FallbackAcceptedForContextEntry
                    : fallbackEvidence && confirmedEventTransition
                        ? InputFocusStateUpdateReason.FallbackAcceptedForFocusEvent
                        : stateToApply == InputFocusStatus.Focused
                            ? InputFocusStateUpdateReason.ObservedFocused
                            : InputFocusStateUpdateReason.ObservedNotFocused;
        return new InputFocusTransitionResult(observed, previousConfirmed, _confirmed, transition,
            reason, contextChanged, generationChanged, uiaElementChanged, observation.Evidence, stateUpdateReason);
    }

    /// <summary>表示判定に使う既存UIA属性だけを比較し、RuntimeId診断値は参照しない。</summary>
    /// <param name="left">今回取得したUIAスナップショット。</param>
    /// <param name="right">以前のUIAスナップショット。</param>
    /// <returns>既存のフォーカス意味属性が等しい場合true。</returns>
    private static bool HasSameFocusSemantics(AutomationFocusElement left, AutomationFocusElement right) =>
        left.Available == right.Available && left.Window == right.Window && left.Source == right.Source
        && left.ControlType == right.ControlType && left.ControlKind == right.ControlKind
        && left.HasValuePattern == right.HasValuePattern && left.ValueIsReadOnly == right.ValueIsReadOnly
        && left.HasTextPattern == right.HasTextPattern && left.TextIsReadOnly == right.TextIsReadOnly
        && left.IsKeyboardFocusable == right.IsKeyboardFocusable;

    /// <summary>直前に採用したUIA要素の識別値を優先し、破棄済みqueryの比較結果を採用しない。</summary>
    /// <param name="current">今回のfresh UIA要素。</param>
    /// <param name="previous">前回採用済みのUIA要素。</param>
    /// <returns>採用済み要素と識別値が異なる場合true。</returns>
    private static bool HasRuntimeIdentityChanged(AutomationFocusElement current,
        AutomationFocusElement previous)
    {
        if (current.RuntimeIdFingerprint is { } currentFingerprint
            && previous.RuntimeIdFingerprint is { } previousFingerprint)
            return currentFingerprint != previousFingerprint;
        return current.RuntimeIdComparison == AutomationRuntimeIdComparison.Changed;
    }

    /// <summary>fallback追認が同じ前面Root/Window、GUIフォーカス、イベント世代に属するか照合する。</summary>
    /// <param name="current">今回の入力フォーカスコンテキスト。</param>
    /// <param name="accepted">直前に受け入れた弱いfallbackのコンテキスト。</param>
    /// <returns>識別要素が一致する場合true。</returns>
    private static bool HasSameFallbackContext(InputFocusContext current, InputFocusContext accepted) =>
        current.Generation == accepted.Generation && current.ForegroundWindow == accepted.ForegroundWindow
        && current.ForegroundRoot == accepted.ForegroundRoot && current.GuiFocus == accepted.GuiFocus;
}
