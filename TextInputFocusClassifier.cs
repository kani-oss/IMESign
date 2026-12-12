namespace IMESign;

/// <summary>入力フォーカス観測の状態と、その状態を支える固定分類の根拠。</summary>
internal readonly record struct InputFocusObservation(InputFocusStatus Status, InputFocusEvidence Evidence,
    bool IsSpreadsheetSelection = false);

/// <summary>個人情報を含まずに診断できる入力フォーカス判定の根拠。</summary>
internal enum InputFocusEvidence
{
    /// <summary>UIAが編集可能な入力要素を確認した。</summary>
    UiaInputElement,
    /// <summary>UIAのセル分類と現在キャレットを組み合わせた。</summary>
    UiaCellAndCaret,
    /// <summary>要素分類が不明で、現在キャレットだけを代替根拠とした。</summary>
    CaretFallback,
    /// <summary>新鮮UIAが未知要素を取得し、現在キャレットを補助根拠とした。</summary>
    UiaUnknownWithCaret,
    /// <summary>要素分類が不明で、GUIフォーカスとUIAのキーボード可否を代替根拠とした。</summary>
    GuiFocusFallback,
    /// <summary>新鮮UIAの未知要素がキーボード可で、GUIフォーカスを補助根拠とした。</summary>
    UiaUnknownWithGuiFocus,
    /// <summary>UIAが入力不可の要素を確認した。</summary>
    UiaNonInputElement,
    /// <summary>UIAがDataItemセルを確認した。キャレットがあってもセル選択だけでは入力開始としない。</summary>
    UiaSpreadsheetSelection,
    /// <summary>確定に足る観測情報がない。</summary>
    Insufficient
}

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
        => ClassifyObservation(automationAvailable, controlKind, hasValuePattern, valueIsReadOnly,
            hasTextPattern, textIsReadOnly, isKeyboardFocusable, hasCurrentCaret, hasCurrentGuiFocus).Status;

    /// <summary>三状態の生観測と根拠を分けて返し、後段が弱い代替根拠を識別できるようにする。</summary>
    /// <param name="automationAvailable">現世代・前面Rootの有効なUIA結果がある場合true。</param>
    /// <param name="controlKind">UIA要素の既存分類。</param>
    /// <param name="hasValuePattern">ValuePatternの有無。</param>
    /// <param name="valueIsReadOnly">ValuePatternの読み取り専用状態。</param>
    /// <param name="hasTextPattern">TextPatternの有無。</param>
    /// <param name="textIsReadOnly">TextPatternの読み取り専用状態。</param>
    /// <param name="isKeyboardFocusable">UIAが報告したキーボードフォーカス可否。</param>
    /// <param name="hasCurrentCaret">前面GUIスレッドに現在キャレットがある場合true。</param>
    /// <param name="hasCurrentGuiFocus">前面GUIスレッドに現在フォーカスHWNDがある場合true。</param>
    /// <returns>生の状態と判定根拠。</returns>
    public static InputFocusObservation ClassifyObservation(bool automationAvailable, FocusControlKind controlKind,
        bool hasValuePattern, bool? valueIsReadOnly, bool hasTextPattern, bool? textIsReadOnly,
        bool isKeyboardFocusable, bool hasCurrentCaret, bool hasCurrentGuiFocus)
    {
        if (controlKind == FocusControlKind.SpreadsheetCell)
            return new InputFocusObservation(InputFocusStatus.NotFocused,
                InputFocusEvidence.UiaSpreadsheetSelection, IsSpreadsheetSelection: true);

        if (CanAcceptText(controlKind, hasValuePattern, valueIsReadOnly, hasTextPattern,
                textIsReadOnly, isKeyboardFocusable, hasCurrentCaret, hasCurrentGuiFocus))
        {
            var evidence = controlKind switch
            {
                FocusControlKind.Unknown when hasCurrentCaret && automationAvailable => InputFocusEvidence.UiaUnknownWithCaret,
                FocusControlKind.Unknown when hasCurrentCaret => InputFocusEvidence.CaretFallback,
                FocusControlKind.Unknown when automationAvailable => InputFocusEvidence.UiaUnknownWithGuiFocus,
                FocusControlKind.Unknown => InputFocusEvidence.GuiFocusFallback,
                FocusControlKind.SpreadsheetCell => InputFocusEvidence.UiaCellAndCaret,
                _ => InputFocusEvidence.UiaInputElement
            };
            return new InputFocusObservation(InputFocusStatus.Focused, evidence);
        }

        // Unknown分類で現在のキャレットもない場合は否定根拠ではなく取得情報の不足。
        if (controlKind == FocusControlKind.Unknown && !hasCurrentCaret)
            return new InputFocusObservation(InputFocusStatus.Unknown, InputFocusEvidence.Insufficient);
        if (!automationAvailable && !hasCurrentCaret)
            return new InputFocusObservation(InputFocusStatus.Unknown, InputFocusEvidence.Insufficient);
        return new InputFocusObservation(InputFocusStatus.NotFocused,
            automationAvailable ? InputFocusEvidence.UiaNonInputElement : InputFocusEvidence.Insufficient);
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
            // DataItemセルのキャレットは選択中にも存在するため、入力可能性の根拠に使わない。
            // 編集可能なセルはUIAが公開するEdit等の入力要素、または新鮮な未知要素の独立判定で扱う。
            FocusControlKind.SpreadsheetCell => false,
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
    /// <summary>表のDataItemセル。選択状態ではキャレットの有無に関わらず入力先としない。</summary>
    SpreadsheetCell,
    /// <summary>ボタン、メニュー等。古いキャレットやUIA汎用性より優先して除外する。</summary>
    NonTextControl
}
