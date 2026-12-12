#if IMESIGN_ENABLE_DIAGNOSTICS
namespace IMESign;

/// <summary>WinEvent診断行を固定容量で保持し、コールバックを待たせずサンプル側へ渡す。</summary>
internal sealed class DiagnosticWinEventBuffer
{
    public const int Capacity = 256;
    private readonly object _sync = new();
    private readonly DiagnosticWinEvent[] _items = new DiagnosticWinEvent[Capacity];
    private int _head;
    private int _count;
    private long _droppedCount;

    /// <summary>WinEvent明細の満杯・競合による累積破棄件数を待たずに返す。</summary>
    public long DroppedTotal => Interlocked.Read(ref _droppedCount);

    /// <summary>WinEventの機密性のない数値情報だけをTryEnterで追記する。</summary>
    /// <param name="eventType">WinEventの種別番号。</param>
    /// <param name="hwnd">メモリ内だけで匿名ID化する対象HWND。</param>
    /// <param name="objectId">アクセシビリティObject ID。</param>
    /// <param name="childId">アクセシビリティChild ID。</param>
    /// <param name="eventThread">イベントを通知したスレッドID。</param>
    /// <param name="eventTime">OSが通知したイベント時刻。</param>
    /// <returns>バッファへ追加できた場合true。競合または満杯なら即時にfalse。</returns>
    public bool TryAdd(long eventId, uint eventType, IntPtr hwnd, int objectId, int childId,
        uint eventThread, uint eventTime, long timestamp)
    {
        if (!Monitor.TryEnter(_sync))
        {
            Interlocked.Increment(ref _droppedCount);
            return false;
        }

        try
        {
            if (_count == Capacity)
            {
                Interlocked.Increment(ref _droppedCount);
                return false;
            }

            var index = (_head + _count) % Capacity;
            _items[index] = new DiagnosticWinEvent(eventId, eventType, hwnd, objectId,
                childId, eventThread, eventTime, timestamp);
            _count++;
            return true;
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>固定領域へイベントを複写して空にし、ロック外で書き出せるようにする。</summary>
    /// <param name="destination">容量256以上の再利用バッファ。</param>
    /// <returns>取り出した件数と前回取り出し以降の累積破棄数。</returns>
    public (int Count, long DroppedTotal) DrainTo(DiagnosticWinEvent[] destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length < Capacity) throw new ArgumentException("Drain buffer is too small.", nameof(destination));
        lock (_sync)
        {
            var count = _count;
            for (var index = 0; index < count; index++)
                destination[index] = _items[(_head + index) % Capacity];
            _head = 0;
            _count = 0;
            return (count, Interlocked.Read(ref _droppedCount));
        }
    }
}

/// <summary>WinEventの診断用スナップショット。HWNDはログ化前に匿名IDへ置換する。</summary>
/// <param name="EventId">コールバック到着順の連番。欠落イベントでは連番に空きができる。</param>
/// <param name="EventType">システム前面またはオブジェクトフォーカスの種別。</param>
/// <param name="Window">一時的にメモリ保持するHWND。</param>
/// <param name="ObjectId">アクセシビリティObject ID。</param>
/// <param name="ChildId">アクセシビリティChild ID。</param>
/// <param name="EventThread">WinEventを通知したスレッド。</param>
/// <param name="NativeEventTime">OS通知時刻。</param>
/// <param name="Timestamp">Stopwatchによる到着単調時刻。</param>
internal readonly record struct DiagnosticWinEvent(long EventId, uint EventType, IntPtr Window,
    int ObjectId, int ChildId, uint EventThread, uint NativeEventTime, long Timestamp);
#endif
