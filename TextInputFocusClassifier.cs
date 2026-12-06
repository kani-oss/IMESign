namespace IMESign;

/// <summary>UI AutomationとWindowsのキャレット情報を組み合わせ、実際に文字を入力できる状態か判定する。</summary>
internal static class TextInputFocusClassifier
{
    /// <summary>既存の受入れ判定を保ちつつ、根拠不足を確定した否定から分離する。</summary>
    /// <param name="automationAvailable">現世代・前面Rootの有効なUIA結果がある場合true。</param>
    /// <param name="controlKind">UIA要素の既存分類。</param>
    /// <param name="hasValuePattern">ValuePatternの有無。</param>
    /// <param name="valueIsReadOnly">ValuePatternの読み取り専用状態。</param>
    /// <param name="hasTextPattern">TextPatternの有無。</param>
    /// <param name="textIsReadOnly">TextPatternの読み取り専用状態。</param>
    /// <param name="isKeyboardFocusable">UIAが報告したキーボードフォーカス可否。</param>
    /// <param name="hasCurrentCaret">現在のGUIスレッドにキャレットがある場合true。</param>
    /// <param name="hasCurrentGuiFocus">現在のGUIスレッドに有効なGUIフォーカスがある場合true。</param>
    /// <returns>入力可能、入力不可、根拠不足のいずれか。</returns>
    public static InputFocusStatus Classify(bool automationAvailable, FocusControlKind controlKind,
        bool hasValuePattern, bool? valueIsReadOnly, bool hasTextPattern, bool? textIsReadOnly,
        bool isKeyboardFocusable, bool hasCurrentCaret, bool hasCurrentGuiFocus)
    {
        if (CanAcceptText(controlKind, hasValuePattern, valueIsReadOnly, hasTextPattern,
                textIsReadOnly, isKeyboardFocusable, hasCurrentCaret, hasCurrentGuiFocus))
            return InputFocusStatus.Focused;

        // Unknown分類で現在のキャレットもない場合は否定根拠ではなく取得情報の不足。
        if (controlKind == FocusControlKind.Unknown && !hasCurrentCaret)
            return InputFocusStatus.Unknown;
        if (!automationAvailable && !hasCurrentCaret)
            return InputFocusStatus.Unknown;
        return InputFocusStatus.NotFocused;
    }

    /// <summary>現在フォーカス中の要素と現在キャレットから文字入力先かを判定する。</summary>
    /// <param name="controlKind">現在フォーカス中のUIA要素を分類した種類。</param>
    /// <param name="hasValuePattern">UIA要素がValuePatternを提供するか。</param>
    /// <param name="valueIsReadOnly">ValuePatternの読み取り専用状態。取得不能ならnull。</param>
    /// <param name="hasTextPattern">UIA要素が文書のTextPatternを提供するか。</param>
    /// <param name="textIsReadOnly">TextPatternの読み取り専用状態。取得不能ならnull。</param>
    /// <param name="isKeyboardFocusable">UIAがキーボードフォーカス可能と報告したか。</param>
    /// <param name="hasCurrentCaret">現在の前面GUIスレッドに実キャレットがあるか。</param>
    /// <param name="hasCurrentGuiFocus">前面GUIスレッドが現在有効なフォーカスHWNDを持つか。</param>
    /// <returns>文字入力先と判断できる場合true。情報不足なら誤表示を避けfalse。</returns>
    public static bool CanAcceptText(
        FocusControlKind controlKind,
        bool hasValuePattern,
        bool? valueIsReadOnly,
        bool hasTextPattern,
        bool? textIsReadOnly,
        bool isKeyboardFocusable,
        bool hasCurrentCaret,
        bool hasCurrentGuiFocus = false)
    {
        return controlKind switch
        {
            FocusControlKind.Edit => valueIsReadOnly != true,
            FocusControlKind.ComboBox => hasValuePattern && valueIsReadOnly == false,
            // 一部のUIAプロバイダーは読み取り専用属性を省略する。属性不明時は実キャレットを追加根拠とし、
            // 属性がtrueなら選択用キャレットの可能性があるため入力欄として扱わない。
            FocusControlKind.Document => isKeyboardFocusable && hasTextPattern
                                         && (textIsReadOnly == false || (textIsReadOnly is null && hasCurrentCaret)),
            // 表計算ソフトのセルはDataItemとして公開される場合がある。セル選択はキャレットなし、セル編集はキャレットありで区別する。
            FocusControlKind.SpreadsheetCell => hasCurrentCaret,
            // ボタンやメニューに古いキャレットが残っても入力欄と誤認しない。
            FocusControlKind.NonTextControl => false,
            // 独自のセル編集ではUIAパターンが不足する場合があるため、現在のキャレットを代替根拠にする。
            // 独自描画エディターはEdit/Documentとして公開されないことがあるため、公開されたフォーカス情報も補助根拠にする。
            // UIAが現在の要素をキーボードフォーカス可能と報告し、同じ前面GUIスレッドに実フォーカスがある場合は補完する。
            _ => hasCurrentCaret || (isKeyboardFocusable && hasCurrentGuiFocus)
        };
    }
}

/// <summary>現在フォーカス中のUI Automation要素を、入力欄・文書・明示的な非入力UIに分類する。</summary>
internal enum FocusControlKind
{
    /// <summary>UIAが要素を示さない、または一般コントロールとしてのみ示した。</summary>
    Unknown,
    /// <summary>文字入力用Edit。読み取り専用でない限り入力先として扱う。</summary>
    Edit,
    /// <summary>編集可能なValuePatternを持つコンボボックス。</summary>
    ComboBox,
    /// <summary>読み取り専用でないTextPatternを持つ文書面。</summary>
    Document,
    /// <summary>表のDataItemセル。現在キャレットがある編集状態だけを入力先とする。</summary>
    SpreadsheetCell,
    /// <summary>ボタン、メニュー等。古いキャレットやUIA汎用性より優先して除外する。</summary>
    NonTextControl
}
