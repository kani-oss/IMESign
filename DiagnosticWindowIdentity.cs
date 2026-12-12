#if IMESIGN_ENABLE_DIAGNOSTICS
using System.Runtime.InteropServices;

namespace IMESign;

/// <summary>診断ログ内でHWNDを一貫した匿名IDへ置き換え、クラス名を許可リストで制限する。</summary>
/// <remarks>この型は診断ビルドにだけ存在し、実HWNDをログへ出さない。</remarks>
internal sealed class DiagnosticWindowIdentity
{
    internal const int Capacity = 512;
    internal const int MaximumClassLookupsPerSample = 8;
    private static readonly HashSet<string> AllowedClassNames = new(StringComparer.Ordinal)
    {
        "#32768", "#32770", "Button", "ComboBox", "Edit", "EXCEL7", "XLMAIN",
        "_WwG", "WwG", "OpusApp", "rctrl_renwnd32", "NetUIHWND", "NUIDialog",
        "NUIPane", "MsoCommandBar", "RichEdit20W", "RichEdit50W", "RichEditD2DPT",
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame", "TaskSwitcherWnd"
    };

    private readonly object _sync = new();
    private readonly Dictionary<IntPtr, LinkedListNode<Entry>> _entries = new();
    private readonly LinkedList<Entry> _leastRecentlyUsed = new();
    private long _nextId;
    private long _generation;
    private long _evictedCount;

    /// <summary>HWNDを匿名化し、必要なら許可リスト上のクラス名を一度だけ取得する。</summary>
    /// <param name="hwnd">診断対象のウィンドウ。ゼロは固定ラベルへ変換する。</param>
    /// <param name="includeClass">サンプル上限内でクラス情報を要求する場合true。</param>
    /// <returns>ログへ出せる匿名ID・許可クラス名・登録世代の固定情報。</returns>
    public DiagnosticWindowLabel Get(IntPtr hwnd, bool includeClass)
    {
        if (hwnd == IntPtr.Zero) return new("None", "None", 0);

        lock (_sync)
        {
            if (_entries.TryGetValue(hwnd, out var node))
            {
                var existing = node.Value;
                if (includeClass && existing.ClassName == "Pending")
                {
                    existing = existing with { ClassName = ReadAllowedClassName(hwnd) };
                    node.Value = existing;
                }
                _leastRecentlyUsed.Remove(node);
                _leastRecentlyUsed.AddLast(node);
                return ToLabel(existing);
            }

            while (_entries.Count >= Capacity && _leastRecentlyUsed.First is { } oldest)
            {
                _leastRecentlyUsed.RemoveFirst();
                _entries.Remove(oldest.Value.Window);
                _generation++;
                _evictedCount++;
            }

            var entry = new Entry(hwnd, ++_nextId, _generation,
                includeClass ? ReadAllowedClassName(hwnd) : "Pending");
            var newNode = _leastRecentlyUsed.AddLast(entry);
            _entries.Add(hwnd, newNode);
            return ToLabel(entry);
        }
    }

    /// <summary>登録世代と追い出し数を同期的に読み、上限超過の分析を可能にする。</summary>
    public (long Generation, long EvictedCount, int Count) Snapshot()
    {
        lock (_sync) return (_generation, _evictedCount, _entries.Count);
    }

    /// <summary>GUIフォーカスの直接親を取得し、ウィンドウ階層の診断対象を一段だけ補う。</summary>
    /// <param name="hwnd">親を調べるGUIフォーカスHWND。</param>
    /// <returns>親HWND。取得不能・親なしの場合は零。</returns>
    public static IntPtr GetParentWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        try { return GetParent(hwnd); }
        catch (Exception)
        {
            // この追加診断APIの失敗は監視状態や表示条件に影響させない。
            return IntPtr.Zero;
        }
    }

    /// <summary>OSから得たクラス名を既知の固定値と完全一致した場合だけ採用する。</summary>
    /// <param name="hwnd">クラス名を取得する既存ウィンドウ。</param>
    /// <returns>許可済みクラス名、または未取得・未知を示す固定ラベル。</returns>
    private static string ReadAllowedClassName(IntPtr hwnd)
    {
        var buffer = new char[128];
        try
        {
            var length = GetClassName(hwnd, buffer, buffer.Length);
            if (length <= 0) return "Unavailable";
            return FilterClassName(new string(buffer, 0, length));
        }
        catch (Exception)
        {
            // 診断専用APIの失敗を監視結果へ伝播させず、取得不能として扱う。
            return "Unavailable";
        }
    }

    /// <summary>許可リスト以外の値をそのまま残さず、固定ラベルに置き換える。</summary>
    /// <param name="className">OSまたはテストから得たクラス名。</param>
    /// <returns>既知の許可クラス名、または未知を示すOther。</returns>
    internal static string FilterClassName(string? className) =>
        className is not null && AllowedClassNames.Contains(className) ? className : "Other";

    /// <summary>内部エントリを表示専用の固定情報へ変換する。</summary>
    private static DiagnosticWindowLabel ToLabel(Entry entry) =>
        new($"W{entry.Id:D3}", entry.ClassName, entry.Generation);

    /// <summary>キャッシュされたHWND対応と匿名IDの登録世代を保持する。</summary>
    private readonly record struct Entry(IntPtr Window, long Id, long Generation, string ClassName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetParent(IntPtr hwnd);
}

/// <summary>ログへ出してよいウィンドウ識別情報。HWND値は保持しない。</summary>
/// <param name="Id">実行中だけ有効な匿名ID。</param>
/// <param name="ClassName">許可リスト値または固定状態ラベル。</param>
/// <param name="Generation">レジストリ追い出しを示す世代。</param>
internal readonly record struct DiagnosticWindowLabel(string Id, string ClassName, long Generation)
{
    /// <summary>タブ区切りログ用に固定フィールド名で整形する。</summary>
    public override string ToString() => $"{Id}:{ClassName}:G{Generation}";
}
#endif
