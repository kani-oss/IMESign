using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace IMESign;

/// <summary>IME監視ログと性能計測ログを有界キュー経由で非同期出力する。</summary>
internal static class DiagnosticLog
{
    internal const int QueueCapacity = 1024;
    internal const int MaximumLineCharacters = 4096;
    internal const long MaximumBytes = 2 * 1024 * 1024;
    internal const int MaximumGenerations = 1;
    internal const long MaximumQueuedCharacterBytes = (long)QueueCapacity * MaximumLineCharacters * sizeof(char);
    internal const long MaximumTotalFileBytes = MaximumBytes * (MaximumGenerations + 1L);
    internal const int ShutdownDrainMilliseconds = 500;
    private static readonly UTF8Encoding Encoding = new(false);
    private static readonly Lazy<string> ResolvedPath = new(ResolvePath);
    private static BlockingCollection<string>? _queue;
    private static Thread? _writer;
    private static volatile bool _enabled;
    private static volatile bool _writerFailed;
    private static long _droppedRecords;
#if IMESIGN_ENABLE_DIAGNOSTICS
    private static long _metricProducerTicks;
    private static long _metricProducerCount;
#endif

    public static string FilePath => ResolvedPath.Value;
    internal static bool IsEnabled => _enabled;
#if IMESIGN_ENABLE_DIAGNOSTICS
    internal static double AverageMetricProducerMicroseconds =>
        Interlocked.Read(ref _metricProducerCount) == 0 ? 0
            : Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _metricProducerTicks)).TotalMicroseconds
              / Interlocked.Read(ref _metricProducerCount);
#endif

    /// <summary>明示的な診断ビルドでだけ単一バックグラウンドライターを開始する。</summary>
    public static void Enable()
    {
        if (_enabled) return;
        try
        {
            _queue = new BlockingCollection<string>(QueueCapacity);
            _writer = new Thread(WriteLoop) { IsBackground = true, Name = "IMESign diagnostic writer" };
            _writer.Start();
            _enabled = true;
        }
        catch (Exception exception)
        {
            _writerFailed = true;
            TraceFailure($"IMESign diagnostics unavailable: {exception.GetType().Name}");
        }
    }

    /// <summary>既存ログ形式を保って固定ラベルと個人情報を含まない詳細をキューへ追加する。</summary>
    /// <param name="stage">固定の診断段階名。</param>
    /// <param name="details">機密値を含まない状態や数値。</param>
    public static void Write(string stage, string details)
    {
        if (!_enabled || _writerFailed) return;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var producerStarted = Stopwatch.GetTimestamp();
#endif
        try
        {
            var line = $"{DateTimeOffset.Now:O}\t{stage}\t{details}{Environment.NewLine}";
            Enqueue(line);
        }
        catch (Exception exception)
        {
            TraceFailure($"IMESign diagnostic enqueue failed: {exception.GetType().Name}");
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        finally
        {
            Interlocked.Add(ref _metricProducerTicks, Stopwatch.GetTimestamp() - producerStarted);
            Interlocked.Increment(ref _metricProducerCount);
        }
#endif
    }

    /// <summary>単調時計の時刻差をミリ秒で記録し、IDと固定属性で段階を結び付ける。</summary>
    /// <param name="stage">固定の計測段階名。</param>
    /// <param name="eventId">該当イベントID。存在しない場合は0。</param>
    /// <param name="sampleId">該当サンプルID。存在しない場合は0。</param>
    /// <param name="requestId">UIA要求ID。該当しない場合は0。</param>
    /// <param name="displayId">表示要求ID。該当しない場合は0。</param>
    /// <param name="started">Stopwatch.GetTimestampで取得した開始値。</param>
    /// <param name="ended">Stopwatch.GetTimestampで取得した終了値。</param>
    /// <param name="details">固定ラベル、enum、bool、数値のみ。</param>
    [Conditional("IMESIGN_ENABLE_DIAGNOSTICS")]
    public static void WriteMetric(string stage, long eventId, long sampleId, long requestId,
        long displayId, long started, long ended, string details)
    {
        if (!_enabled || _writerFailed) return;
        try
        {
            var elapsed = Stopwatch.GetElapsedTime(started, ended).TotalMilliseconds;
            Write(stage, string.Create(CultureInfo.InvariantCulture,
                $"EventId={eventId} SampleId={sampleId} UiaRequestId={requestId} DisplayId={displayId} ElapsedMs={elapsed:F3} {details}"));
        }
        catch (Exception exception)
        {
            TraceFailure($"IMESign metric enqueue failed: {exception.GetType().Name}");
        }
    }

    /// <summary>例外の本文を含めず型名だけを記録する。</summary>
    public static void WriteException(string stage, Exception exception) =>
        Write(stage, $"Exception={exception.GetType().Name}");

    /// <summary>終了時に最大500msだけログを排出し、監視終了を長時間待たせない。</summary>
    public static void Shutdown()
    {
        _enabled = false;
        var queue = _queue;
        var writer = _writer;
        if (queue is null || writer is null) return;
        try { queue.CompleteAdding(); }
        catch (InvalidOperationException) { }
        if (!writer.Join(ShutdownDrainMilliseconds))
        {
            TraceFailure("IMESign diagnostic writer drain timed out");
            // 残存ワーカーがキューを参照中の可能性があるため、タイムアウト時は破棄競合を避ける。
            _queue = null;
            _writer = null;
            return;
        }
        queue.Dispose();
        _queue = null;
        _writer = null;
    }

    /// <summary>単一ライターが順序を維持してファイルへ追記し、I/O失敗は監視から隔離する。</summary>
    private static void WriteLoop()
    {
        var queue = _queue;
        if (queue is null) return;
        try
        {
            foreach (var line in queue.GetConsumingEnumerable())
            {
                if (_writerFailed) continue;
                if (!TryAppendSafely(FilePath, line, MaximumBytes))
                {
                    _writerFailed = true;
                    TraceFailure("IMESign diagnostic write failed; further records are discarded");
                }
            }
            var finalDropped = Interlocked.Exchange(ref _droppedRecords, 0);
            if (finalDropped > 0 && !_writerFailed)
            {
                var notice = $"{DateTimeOffset.Now:O}\tMETRICS_DROPPED\tCount={finalDropped}{Environment.NewLine}";
                if (!TryAppendSafely(FilePath, notice, MaximumBytes)) _writerFailed = true;
            }
        }
        catch (Exception exception)
        {
            _writerFailed = true;
            TraceFailure($"IMESign diagnostic writer failed: {exception.GetType().Name}");
        }
    }

    /// <summary>容量を超えた計測行を待たずに破棄し、次の空き枠で欠落件数を知らせる。</summary>
    /// <param name="line">追記する診断レコード。</param>
    private static void Enqueue(string line)
    {
        var queue = _queue;
        if (queue is null || _writerFailed) return;
        if (line.Length > MaximumLineCharacters)
            line = line[..(MaximumLineCharacters - Environment.NewLine.Length)] + Environment.NewLine;
        var dropped = Interlocked.Exchange(ref _droppedRecords, 0);
        if (dropped > 0)
        {
            var notice = $"{DateTimeOffset.Now:O}\tMETRICS_DROPPED\tCount={dropped}{Environment.NewLine}";
            if (!TryEnqueue(queue, notice)) Interlocked.Add(ref _droppedRecords, dropped);
        }
        if (!TryEnqueue(queue, line)) Interlocked.Increment(ref _droppedRecords);
    }

    /// <summary>容量制限付きキューへ待たずに追加し、満杯ならfalseを返す。</summary>
    /// <param name="queue">最大容量を持つ診断キュー。</param>
    /// <param name="line">追記する診断行。</param>
    /// <returns>待たずに追加できた場合true。</returns>
    internal static bool TryEnqueue(BlockingCollection<string> queue, string line) => queue.TryAdd(line);

    /// <summary>ログファイルI/Oの失敗を呼び出し元へ伝播させず成否だけ返す。</summary>
    /// <param name="path">追記先のログファイル。</param>
    /// <param name="line">診断行。</param>
    /// <param name="maximumBytes">現行ファイルの上限。</param>
    /// <returns>追記成功時true。I/Oやパス失敗時false。</returns>
    internal static bool TryAppendSafely(string path, string line, long maximumBytes)
    {
        try
        {
            AppendBounded(path, line, maximumBytes);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                           or ArgumentException or NotSupportedException
                                           or System.Security.SecurityException)
        {
            TraceFailure($"IMESign diagnostic write failed: {exception.GetType().Name}");
            return false;
        }
    }

    /// <summary>診断用Trace出力の失敗も監視動作へ漏らさない。</summary>
    /// <param name="message">例外型など個人情報を含まない固定の障害説明。</param>
    private static void TraceFailure(string message)
    {
        try { System.Diagnostics.Trace.WriteLine(message); }
        catch (Exception) { }
    }

    /// <summary>テスト用の上限付き追記。2MiBと現行・退避各1世代の総量を超えない。</summary>
    /// <param name="path">現行ログのパス。</param>
    /// <param name="line">追記する行。</param>
    /// <param name="maximumBytes">現行ログの最大バイト数。</param>
    /// <remarks>単一ライターから呼び出され、外部ロックを必要としない。</remarks>
    internal static void AppendBounded(string path, string line, long maximumBytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (length > 0 && (length >= maximumBytes || length + Encoding.GetByteCount(line) > maximumBytes))
        {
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
            if (File.Exists(Path.Combine(directory.FullName, "IMESign.csproj")))
                return Path.Combine(directory.FullName, "validation", "ImeProbe", "ime-sign-diagnostics.log");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IMESign", "ime-sign-diagnostics.log");
    }
}
