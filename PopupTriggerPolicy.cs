namespace IMESign;

/// <summary>入力フォーカスと状態取得結果に基づき、表示契機をまとめて判定する純粋ロジック。</summary>
internal static class PopupTriggerPolicy
{
    /// <summary>設定済み契機とIME状態を評価し、表示に進める条件を返す。</summary>
    /// <param name="settings">各表示契機の有効・無効を保持する確定設定。</param>
    /// <param name="enabled">全体の表示機能が有効か。</param>
    /// <param name="textInputFocused">フォーカスが文字入力可能な場所と判定されたか。</param>
    /// <param name="targetAvailable">現在サイクルで照会対象を選べたか。</param>
    /// <param name="state">今回取得したIME状態。Unknownでは表示を許可しない。</param>
    /// <param name="stateChanged">既知状態が前回値から変わったか。</param>
    /// <param name="textFocusTransition">今回入力可能状態へ入ったか。</param>
    /// <param name="foregroundWindowActivated">現在の前面アプリが新しいルートウィンドウとして確定したか。タスクバー等は除外済み。</param>
    /// <returns>表示可否と成立した契機。ウィンドウ切替だけは入力欄の有無と独立して評価する。</returns>
    public static PopupTriggerDecision Evaluate(
        AppSettings settings,
        bool enabled,
        bool textInputFocused,
        bool targetAvailable,
        ImeState state,
        bool stateChanged,
        bool textFocusTransition,
        bool foregroundWindowActivated) => Evaluate(settings, enabled, textInputFocused,
            textInputFocused, targetAvailable, state, stateChanged, textFocusTransition,
            foregroundWindowActivated);

    /// <summary>文字入力遷移と、IME状態変化を監視してよい入力面を独立して評価する。</summary>
    /// <param name="settings">各表示契機の有効・無効を保持する確定設定。</param>
    /// <param name="enabled">全体の表示機能が有効か。</param>
    /// <param name="textInputFocused">フォーカスが文字入力可能な場所と確定したか。</param>
    /// <param name="imeStateChangeEligible">IME状態変更表示を許可する入力面か。セル選択は明示的に許可されるが、一般ボタンは含めない。</param>
    /// <param name="targetAvailable">現在サイクルで照会対象を選べたか。</param>
    /// <param name="state">今回取得したIME状態。Unknownでは表示を許可しない。</param>
    /// <param name="stateChanged">既知状態が前回値から変わったか。</param>
    /// <param name="textFocusTransition">今回入力可能状態へ入ったか。</param>
    /// <param name="foregroundWindowActivated">現在の前面アプリが新しいルートウィンドウとして確定したか。</param>
    /// <returns>表示可否と成立した契機。</returns>
    public static PopupTriggerDecision Evaluate(
        AppSettings settings,
        bool enabled,
        bool textInputFocused,
        bool imeStateChangeEligible,
        bool targetAvailable,
        ImeState state,
        bool stateChanged,
        bool textFocusTransition,
        bool foregroundWindowActivated)
    {
        var knownState = state is ImeState.On or ImeState.Off;
        var imeChange = imeStateChangeEligible && stateChanged && settings.ShowOnImeChange;
        var textFocus = textInputFocused && textFocusTransition && settings.ShowOnTextFocus;
        // ウィンドウ切替は仕様上独立した契機。入力欄の有無を条件にせず、状態取得成功のみ要求する。
        var windowChange = foregroundWindowActivated && settings.ShowOnWindowChange;
        var show = enabled && targetAvailable && knownState
                   && (imeChange || textFocus || windowChange);
        return new PopupTriggerDecision(show, imeChange, textFocus, windowChange);
    }
}

/// <summary>表示可否と、成立した表示契機を監視サービスへ返す。</summary>
internal readonly record struct PopupTriggerDecision(bool ShouldShow, bool ImeChange, bool TextFocus, bool WindowChange)
{
    /// <summary>ログ用に成立した契機名だけを連結する。入力内容などは含めない。</summary>
    public string DescribeTriggers() => string.Join("+", new[]
    {
        ImeChange ? "ImeStateChanged" : null,
        TextFocus ? "TextFocus" : null,
        WindowChange ? "ForegroundChanged" : null
    }.Where(value => value is not null));
}
