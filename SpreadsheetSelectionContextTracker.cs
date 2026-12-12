namespace IMESign;

/// <summary>セル選択コンテキストに関する今回の入力判定とログ理由をまとめる。</summary>
/// <param name="IsSelectionContext">今回のIME状態変化がセル選択由来として許可される場合true。</param>
/// <param name="SuppressCaretFallback">記憶済み選択へ戻った弱いキャレット判定を保留する場合true。</param>
/// <param name="Reason">個人情報を含まない固定理由。</param>
/// <param name="ShouldLog">登録・初回使用・破棄など状態変化を記録する場合true。</param>
internal readonly record struct SpreadsheetSelectionDecision(
    bool IsSelectionContext, bool SuppressCaretFallback, string Reason, bool ShouldLog);

/// <summary>最新の確定済みDataItem選択だけを記憶し、UIA欠落中の同一選択復帰を入力開始と誤認しない。</summary>
/// <remarks>容量を1件に固定する。時刻期限は導入せず、HWND・前面Rootの変化、無効HWND、fresh UIAの非入力確認、または別選択への置換で破棄する。</remarks>
internal sealed class SpreadsheetSelectionContextTracker
{
    private nint _foregroundRoot;
    private nint _guiFocus;
    private uint _guiThreadId;
    private uint _guiProcessId;
    private bool _registered;
    private bool _fallbackWasUsed;

    /// <summary>直近のセル選択コンテキストを照合する必要があるか返す。</summary>
    public bool HasRegistration => _registered;

    /// <summary>現在のGUIフォーカスHWNDが登録値と一致し、再利用識別の照合対象か返す。</summary>
    /// <param name="guiFocus">現在のGUIフォーカスHWND。</param>
    /// <returns>登録済みHWNDと同一ならtrue。</returns>
    public bool ShouldVerifyWindowIdentity(nint guiFocus) => _registered && guiFocus != IntPtr.Zero
        && guiFocus == _guiFocus;

    /// <summary>今回の生UIA・HWND状態を適用し、セル選択扱いと弱いfallback抑止を返す。</summary>
    /// <param name="foregroundRoot">現在の前面RootOwner。</param>
    /// <param name="guiFocus">現在の前面GUIスレッドのフォーカスHWND。</param>
    /// <param name="guiThreadId">GUIフォーカスHWNDの現在のスレッド識別子。</param>
    /// <param name="guiProcessId">GUIフォーカスHWNDの現在のプロセス識別子。</param>
    /// <param name="guiFocusValid">GUIフォーカスHWNDが現在有効な場合true。</param>
    /// <param name="caretMatchesGuiFocus">キャレットがGUIフォーカス内にあるか関連付けられる場合true。</param>
    /// <param name="automationFresh">現在世代・前面Rootに属するfresh UIA結果がある場合true。</param>
    /// <param name="spreadsheetSelection">fresh UIAがDataItemセル選択を確認した場合true。</param>
    /// <param name="freshInputElement">fresh UIAが入力可能要素を確認した場合true。</param>
    /// <param name="freshUnknownWithCaret">fresh UIAが未知要素と現在キャレットを確認した場合true。</param>
    /// <param name="freshNonInputElement">fresh UIAが明示的非入力要素を確認した場合true。</param>
    /// <param name="caretFallback">今回の判定が弱いCaretFallbackまたはGuiFocusFallbackである場合true。</param>
    /// <returns>今回の判定と診断理由。</returns>
    public SpreadsheetSelectionDecision Observe(nint foregroundRoot,
        nint guiFocus, uint guiThreadId, uint guiProcessId, bool guiFocusValid,
        bool caretMatchesGuiFocus, bool automationFresh, bool spreadsheetSelection,
        bool freshInputElement, bool freshUnknownWithCaret, bool freshNonInputElement,
        bool caretFallback)
    {
        var invalidated = _registered && foregroundRoot != IntPtr.Zero && foregroundRoot != _foregroundRoot;
        if (invalidated) Clear();

        if (spreadsheetSelection && automationFresh)
        {
            if (!guiFocusValid || foregroundRoot == IntPtr.Zero || guiFocus == IntPtr.Zero
                || guiThreadId == 0 || guiProcessId == 0)
                return new(true, false, "SelectionObservedButNotCached", true);
            var replaced = !_registered || _foregroundRoot != foregroundRoot
                || _guiFocus != guiFocus
                || _guiThreadId != guiThreadId || _guiProcessId != guiProcessId;
            _foregroundRoot = foregroundRoot;
            _guiFocus = guiFocus;
            _guiThreadId = guiThreadId;
            _guiProcessId = guiProcessId;
            _registered = true;
            _fallbackWasUsed = false;
            return new(true, false, invalidated || replaced ? "RegisteredOrReplaced" : "SelectionConfirmed",
                invalidated || replaced);
        }
        if (invalidated) return new(false, false, "DiscardedRootOrWindowChanged", true);

        if (_registered && automationFresh && freshNonInputElement)
        {
            Clear();
            return new(false, false, "DiscardedFreshNonInputContext", true);
        }

        if (_registered && guiFocus == _guiFocus && guiFocusValid
            && (guiThreadId != _guiThreadId || guiProcessId != _guiProcessId))
        {
            Clear();
            return new(false, false, "DiscardedReusedHwndIdentity", true);
        }

        // Fresh UIA is authoritative even when the same HWND previously represented a selected cell.
        if (automationFresh && freshInputElement)
        {
            if (_registered && guiFocus == _guiFocus)
            {
                Clear();
                return new(false, false, "DiscardedFreshInputOnSelectionWindow", true);
            }
            return new(false, false, "FreshInputElementPreferred", false);
        }

        // 同じ登録HWNDの所有者確認だけが一時失敗した場合、記憶は消さず弱いfallbackのみ抑止する。
        // 入力可能な新鮮UIAは上で先に採用済みなので、編集開始を妨げない。
        if (_registered && guiFocus == _guiFocus && !guiFocusValid)
        {
            var suppressFallback = caretFallback && caretMatchesGuiFocus;
            _fallbackWasUsed |= suppressFallback;
            return new(true, suppressFallback, "SelectionIdentityUnavailable", suppressFallback);
        }

        if (!_registered) return new(false, false, "NoSelectionContext", false);

        if (foregroundRoot != IntPtr.Zero && foregroundRoot != _foregroundRoot)
        {
            Clear();
            return new(false, false, "DiscardedWindowIdentityChanged", true);
        }

        // GUIフォーカスが一時的に未取得でも記憶を捨てず、別ウィンドウへの一致判定だけを行わない。
        if (guiFocus == IntPtr.Zero || !guiFocusValid)
        {
            if (guiFocus == _guiFocus && !guiFocusValid)
            {
                Clear();
                return new(false, false, "DiscardedInvalidRegisteredWindow", true);
            }
            return new(false, false, "CurrentGuiFocusUnavailable", false);
        }

        if (guiFocus != _guiFocus)
            return new(false, false, "SelectionContextNotMatched", false);

        if (guiFocus == _guiFocus
            && (caretFallback && caretMatchesGuiFocus || automationFresh && freshUnknownWithCaret))
        {
            var firstUse = !_fallbackWasUsed;
            _fallbackWasUsed = true;
            // 記憶は消費後も残す。連続するUIA失敗やイベントで同じ弱いfallbackが繰り返されても抑止する。
            var reason = freshUnknownWithCaret && automationFresh
                ? "FreshUnknownCaretSuppressedForKnownSelection"
                : firstUse ? "FallbackSuppressedForKnownSelection" : "FallbackSuppressedAfterUse";
            return new(true, true, reason, firstUse);
        }

        return new(false, false, "SelectionContextNotMatched", false);
    }

    /// <summary>現在登録している一件の選択コンテキストを破棄する。</summary>
    private void Clear()
    {
        _foregroundRoot = IntPtr.Zero;
        _guiFocus = IntPtr.Zero;
        _guiThreadId = 0;
        _guiProcessId = 0;
        _registered = false;
        _fallbackWasUsed = false;
    }
}
