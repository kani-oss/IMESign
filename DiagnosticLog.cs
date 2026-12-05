using System.IO;
using System.Text;

namespace IMESign;

/// <summary>個人情報を含めず、IME監視から表示までの診断段階だけを記録する。</summary>
internal static class DiagnosticLog
{
    // ログ項目を固定的な状態情報に限定し、容量上限と例外隔離で監視動作への影響を抑える。
    private static readonly object Sync = new();
    private static readonly UTF8Encoding Encoding = new(false);
    private static readonly Lazy<string> ResolvedPath = new(ResolvePath);
    private const long MaximumBytes = 2 * 1024 * 1024;
    private static volatile bool _enabled;

    public static string FilePath => ResolvedPath.Value;

    /// <summary>アプリ起動後に診断イベントのファイル出力を許可する。</summary>
    public static void Enable() => _enabled = true;

    /// <summary>個人情報を含まない診断イベントを追記する。</summary>
    /// <param name="stage">アプリ内で定義した固定の診断段階名。</param>
    /// <param name="details">状態や数値。タイトルや入力文字列は渡さない。</param>
    public static void Write(string stage, string details)
    {
        if (!_enabled) return;
        // 呼び出し元は固定ラベル・enum・bool・数値のみを渡し、例外本文やアプリの文字列を記録しない。
        var line = $"{DateTimeOffset.Now:O}\t{stage}\t{details}{Environment.NewLine}";
        try
        {
            lock (Sync)
            {
                var path = FilePath;
                AppendBounded(path, line, MaximumBytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            System.Diagnostics.Trace.WriteLine($"IMESign diagnostic write failed: {ex.GetType().Name}");
        }
    }

    /// <summary>例外本文やメッセージを避け、例外型だけを記録する。</summary>
    public static void WriteException(string stage, Exception exception) =>
        Write(stage, $"Exception={exception.GetType().Name}");

    /// <summary>上限を超える直前に直近ログを一世代退避し、新しい記録を受け付ける。</summary>
    /// <param name="path">現在のログファイル。</param>
    /// <param name="line">追記する一行。</param>
    /// <param name="maximumBytes">現行ログの最大バイト数。</param>
    /// <remarks>書き込み順を保つため、呼び出し側はSyncロックを保持する。テストは一時ファイルのみ使う。</remarks>
    internal static void AppendBounded(string path, string line, long maximumBytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (length > 0 && (length >= maximumBytes || length + Encoding.GetByteCount(line) > maximumBytes))
        {
            // 上限到達後も新しい診断を取れるよう、直近1世代だけ退避する。
            var previousPath = path + ".1";
            if (File.Exists(previousPath)) File.Delete(previousPath);
            File.Move(path, previousPath);
            File.WriteAllText(path,
                $"{DateTimeOffset.Now:O}\tLOG_ROTATED\tPreviousLog=ime-sign-diagnostics.log.1{Environment.NewLine}", Encoding);
        }
        File.AppendAllText(path, line, Encoding);
    }

    /// <summary>開発時はリポジトリのログ先、配布時はユーザーデータ配下を選ぶ。</summary>
    private static string ResolvePath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "IMESign.csproj")))
                return Path.Combine(directory.FullName, "validation", "ImeProbe", "ime-sign-diagnostics.log");
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IMESign", "ime-sign-diagnostics.log");
    }
}
