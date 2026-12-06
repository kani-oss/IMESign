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
    FocusEventAndConfirmedFocusRegained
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
internal readonly record struct InputFocusTransitionResult(
    InputFocusStatus Observed,
    InputFocusStatus PreviousConfirmed,
    InputFocusStatus Confirmed,
    bool Transition,
    InputFocusTransitionReason Reason,
    bool ContextChanged,
    bool GenerationChanged,
    bool UiaElementChanged);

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

    /// <summary>一回の観測を適用し、必要な入力フォーカス遷移だけを返す。</summary>
    /// <param name="observed">UIA・GUIフォーカス・キャレットから得た三状態。</param>
    /// <param name="context">現在の世代、前面Root、GUIフォーカス、IME対象。</param>
    /// <param name="focusEventBelongs">前面ツリー内のWinEventが今回の集約に含まれる場合true。</param>
    /// <param name="automationIsFresh">現世代・Rootの有効期限内のUIA結果がある場合true。</param>
    /// <param name="automation">COMオブジェクトを含まないUIA値スナップショット。</param>
    /// <param name="nowTimestamp">イベント保留期限を評価する単調時計の現在値。</param>
    /// <returns>フォーカス状態の更新結果。</returns>
    public InputFocusTransitionResult Observe(InputFocusStatus observed, InputFocusContext context,
        bool focusEventBelongs, bool automationIsFresh, AutomationFocusElement automation, long nowTimestamp)
    {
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
            _confirmed = InputFocusStatus.Unknown;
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
            && !HasSameFocusSemantics(automation, _lastAutomation);
        var confirmedEventTransition = observed == InputFocusStatus.Focused && automationIsFresh
            && _pendingFocusEvent && _pendingFocusEventGeneration == context.Generation
            && (_pendingKnownFocusLoss || uiaElementChanged);

        var transition = observed == InputFocusStatus.Focused
            && (_pendingContextEntry || _confirmed == InputFocusStatus.NotFocused || confirmedEventTransition);
        var reason = !transition ? InputFocusTransitionReason.None
            : _pendingContextEntry ? InputFocusTransitionReason.ConfirmedContextChanged
            : confirmedEventTransition && _pendingKnownFocusLoss
                ? InputFocusTransitionReason.FocusEventAndConfirmedFocusRegained
            : confirmedEventTransition ? InputFocusTransitionReason.FocusEventAndUiaElementChanged
            : InputFocusTransitionReason.ConfirmedFocusRegained;

        // Unknownは一時的な根拠不足として保持し、確定状態を上書きしない。
        if (observed != InputFocusStatus.Unknown)
        {
            _confirmed = observed;
            if (observed == InputFocusStatus.NotFocused)
            {
                _pendingContextEntry = false;
                _pendingFocusEvent = false;
                _pendingKnownFocusLoss = false;
            }
            else
            {
                _pendingContextEntry = false;
                if (confirmedEventTransition)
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
        // UIAが期限切れの間は対象候補の変化を確定せず、次の有効なUIA結果で比較する。
        var retainedTarget = context.TargetConfirmed ? context.Target : _context.Target;
        var retainedTargetConfirmed = context.TargetConfirmed || (_hasContext && _context.TargetConfirmed);
        _context = context with { Target = retainedTarget, TargetConfirmed = retainedTargetConfirmed };
        _hasContext = true;

        return new InputFocusTransitionResult(observed, previousConfirmed, _confirmed, transition,
            reason, contextChanged, generationChanged, uiaElementChanged);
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
}
