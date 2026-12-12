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
#if !IMESIGN_ENABLE_DIAGNOSTICS
    private static long _droppedRecords;
#endif
#if IMESIGN_ENABLE_DIAGNOSTICS
    private static readonly string RunId = Guid.NewGuid().ToString("N");
    private static readonly DiagnosticLogQueueWriter SequencedQueueWriter = new(RunId);
    private static long _metricProducerTicks;
    private static long _metricProducerCount;
#endif

    public static string FilePath => ResolvedPath.Value;
    internal static bool IsEnabled => _enabled;
#if IMESIGN_ENABLE_DIAGNOSTICS
    internal static long QueueWriterDropCount => SequencedQueueWriter.Snapshot().Dropped;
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
#if IMESIGN_ENABLE_DIAGNOSTICS
        Write("LOG_SHUTDOWN", $"Requested=true DroppedTotal={SequencedQueueWriter.Snapshot().Dropped}");
#endif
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
#if IMESIGN_ENABLE_DIAGNOSTICS
            var finalDropped = SequencedQueueWriter.Snapshot().Dropped;
            if (finalDropped > 0 && !_writerFailed)
            {
                var notice = SequencedQueueWriter.CreateFinalDropNotice(finalDropped);
                if (notice is not null && !TryAppendSafely(FilePath, notice, MaximumBytes)) _writerFailed = true;
            }
#else
            var finalDropped = Interlocked.Exchange(ref _droppedRecords, 0);
            if (finalDropped > 0 && !_writerFailed)
            {
                var notice = $"{DateTimeOffset.Now:O}\tMETRICS_DROPPED\tCount={finalDropped}{Environment.NewLine}";
                if (!TryAppendSafely(FilePath, notice, MaximumBytes)) _writerFailed = true;
            }
#endif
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
#if IMESIGN_ENABLE_DIAGNOSTICS
        SequencedQueueWriter.TryEnqueue(queue, line);
#else
        var dropped = Interlocked.Exchange(ref _droppedRecords, 0);
        if (dropped > 0)
        {
            var notice = $"{DateTimeOffset.Now:O}\tMETRICS_DROPPED\tCount={dropped}{Environment.NewLine}";
            if (!TryEnqueue(queue, notice)) Interlocked.Add(ref _droppedRecords, dropped);
        }
        if (!TryEnqueue(queue, line)) Interlocked.Increment(ref _droppedRecords);
#endif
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
#if IMESIGN_ENABLE_DIAGNOSTICS
            // LogSeqの固定文字列は数値連番の対象外であることを示し、解析時に別扱いできるようにする。
            File.WriteAllText(path,
                $"{DateTimeOffset.Now:O}\tRunId={RunId}\tLogSeq=ROTATION\tLOG_ROTATED{Environment.NewLine}", Encoding);
#else
            File.WriteAllText(path,
                $"{DateTimeOffset.Now:O}\tLOG_ROTATED\tPreviousLog=ime-sign-diagnostics.log.1{Environment.NewLine}", Encoding);
#endif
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

#if IMESIGN_ENABLE_DIAGNOSTICS
/// <summary>採番と有界キュー投入を直列化し、欠落時も監視側を待たせず累積数を残す。</summary>
internal sealed class DiagnosticLogQueueWriter
{
    private readonly object _sync = new();
    private readonly string _runId;
    private long _sequence;
    private long _dropped;

    /// <summary>実行IDを受け取り、キュー順の連番採番を開始する。</summary>
    public DiagnosticLogQueueWriter(string runId) => _runId = runId;

    /// <summary>行を試行順に採番し、キュー満杯なら欠落数だけ更新して直ちに戻る。</summary>
    /// <param name="queue">有限容量の非ブロッキング出力キュー。</param>
    /// <param name="line">タイムスタンプ・段階名・詳細を含む元行。</param>
    /// <returns>キューに確定投入できた場合true。</returns>
    public bool TryEnqueue(BlockingCollection<string> queue, string line)
    {
        lock (_sync)
        {
            var separator = line.IndexOf('\t');
            if (separator < 0)
            {
                _dropped++;
                return false;
            }

            var nextSequence = _sequence + 1;
            var decorated = $"{line[..separator]}\tRunId={_runId}\tLogSeq={nextSequence.ToString(CultureInfo.InvariantCulture)}" +
                $"\tDroppedBefore={_dropped.ToString(CultureInfo.InvariantCulture)}{line[separator..]}";
            if (decorated.Length > DiagnosticLog.MaximumLineCharacters)
                decorated = decorated[..(DiagnosticLog.MaximumLineCharacters - Environment.NewLine.Length)] + Environment.NewLine;

            // TryAddは待機しない。成功した場合だけ連番を確定し、欠落後の次行へ累積数を載せる。
            if (!DiagnosticLog.TryEnqueue(queue, decorated))
            {
                _dropped++;
                return false;
            }
            _sequence = nextSequence;
            return true;
        }
    }

    /// <summary>テストと終了診断で使う連番・欠落のスナップショットを返す。</summary>
    public (long Sequence, long Dropped) Snapshot()
    {
        lock (_sync) return (_sequence, _dropped);
    }

    /// <summary>終了時に後続ログがない場合も、受理済み連番の次として欠落総数を追記する。</summary>
    /// <param name="droppedTotal">キュー投入が失敗した累積レコード数。</param>
    /// <returns>追記用の最終行。欠落がない場合はnull。</returns>
    public string? CreateFinalDropNotice(long droppedTotal)
    {
        if (droppedTotal <= 0) return null;
        lock (_sync)
        {
            var nextSequence = ++_sequence;
            return $"{DateTimeOffset.Now:O}\tRunId={_runId}\tLogSeq={nextSequence.ToString(CultureInfo.InvariantCulture)}" +
                $"\tDroppedBefore={droppedTotal.ToString(CultureInfo.InvariantCulture)}\tMETRICS_DROPPED\tCount={droppedTotal}{Environment.NewLine}";
        }
    }
}
#endif
