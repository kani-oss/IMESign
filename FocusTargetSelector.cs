namespace IMESign;

/// <summary>アプリ名に依存せず、前面ウィンドウと同じオーナールートに属する最新フォーカスを選ぶ。</summary>
internal static class FocusTargetSelector
{
    /// <summary>IME照会先を信頼度順に選び、前面ウィンドウと無関係な古いHWNDを避ける。</summary>
    /// <param name="foregroundWindow">現在の前面トップレベルウィンドウ。</param>
    /// <param name="automationWindow">UI Automationから得たフォーカス要素のHWND。</param>
    /// <param name="automationWindowAvailable">UIA要素から有効なHWNDを得たか。</param>
    /// <param name="automationBelongsToForeground">UIA候補が前面ウィンドウと同じルートか。</param>
    /// <param name="guiFocusWindow">GetGUIThreadInfoが返す現在のGUIスレッドのフォーカス。</param>
    /// <param name="guiFocusBelongsToForeground">GUIフォーカス候補のルートが一致するか。</param>
    /// <param name="cachedFocusWindow">直近のWinEventフォーカス通知で得た候補。</param>
    /// <param name="cachedFocusBelongsToForeground">キャッシュ候補のルートが一致するか。</param>
    /// <param name="cachedFocusIsRecent">キャッシュ候補が有効期間内か。</param>
    /// <returns>選んだHWNDと診断用の固定ソース名。</returns>
    public static (IntPtr Window, string Source) Select(
        IntPtr foregroundWindow,
        IntPtr automationWindow,
        bool automationWindowAvailable,
        bool automationBelongsToForeground,
        IntPtr guiFocusWindow,
        bool guiFocusBelongsToForeground,
        IntPtr cachedFocusWindow,
        bool cachedFocusBelongsToForeground,
        bool cachedFocusIsRecent)
    {
        if (automationWindowAvailable && automationBelongsToForeground && automationWindow != IntPtr.Zero)
            return (automationWindow, "UIAutomationFocusedElement");

        if (guiFocusBelongsToForeground && guiFocusWindow != IntPtr.Zero)
            return (guiFocusWindow, "GetGUIThreadInfo");

        if (cachedFocusIsRecent && cachedFocusBelongsToForeground && cachedFocusWindow != IntPtr.Zero)
            return (cachedFocusWindow, "RecentWinEventFocus");

        return foregroundWindow == IntPtr.Zero
            ? (IntPtr.Zero, "NoForegroundWindow")
            : (foregroundWindow, "ForegroundWindowFallback");
    }
}
