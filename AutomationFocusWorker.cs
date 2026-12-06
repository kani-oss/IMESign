using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace IMESign;

/// <summary>UI Automation照会から必要な値だけを取り出したスレッド間受け渡し用データ。</summary>
/// <param name="Available">実際のフォーカス要素を取得できたか。</param>
/// <param name="Window">要素が公開したHWND。ゼロの場合もある。</param>
/// <param name="Source">結果の由来を示す固定ラベル。例外時に本文は含めない。</param>
/// <param name="ControlType">要素のUIA型名。ユーザー表示文字列は含めない。</param>
/// <param name="ControlKind">入力判定用の分類。</param>
/// <param name="HasValuePattern">要素がValuePatternを提供するか。</param>
/// <param name="ValueIsReadOnly">ValuePatternの読取専用状態。不明ならnull。</param>
/// <param name="HasTextPattern">要素がTextPatternを提供するか。</param>
/// <param name="TextIsReadOnly">TextPatternの読取専用状態。不明ならnull。</param>
/// <param name="IsKeyboardFocusable">要素がキーボードフォーカス可能か。</param>
internal readonly record struct AutomationFocusElement(
    bool Available,
    IntPtr Window,
    string Source,
    string ControlType,
    FocusControlKind ControlKind,
    bool HasValuePattern,
    bool? ValueIsReadOnly,
    bool HasTextPattern,
    bool? TextIsReadOnly,
    bool IsKeyboardFocusable)
{
#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>UIAワーカー内で比較したRuntimeIdの状態。識別値自体は保持・記録しない。</summary>
    public AutomationRuntimeIdComparison RuntimeIdComparison { get; init; } = AutomationRuntimeIdComparison.Unavailable;
#endif

    /// <summary>入力判定に使える情報がない場合の値。失敗理由は固定ラベルで示す。</summary>
    /// <param name="source">未取得の理由を表す固定文字列。</param>
    /// <returns>誤って入力欄と分類しない空のスナップショット。</returns>
    public static AutomationFocusElement Unavailable(string source) =>
        new(false, IntPtr.Zero, source, "None", FocusControlKind.Unknown, false, null, false, null, false);
}

#if IMESIGN_ENABLE_DIAGNOSTICS
/// <summary>RuntimeId比較結果を、不一致と取得不能を分けて表す診断状態。</summary>
internal enum AutomationRuntimeIdComparison
{
    /// <summary>UIA要素またはRuntimeIdを取得できず、比較不能。</summary>
    Unavailable,
    /// <summary>比較対象となる前回要素がなく、現在値を基準として登録。</summary>
    Baseline,
    /// <summary>前回成功したUIA照会と同じRuntimeId。</summary>
    Unchanged,
    /// <summary>前回成功したUIA照会と異なるRuntimeId。</summary>
    Changed
}

/// <summary>RuntimeId配列を固定上限内で比較し、値をログに出さず状態と次の比較基準だけを返す。</summary>
internal static class AutomationRuntimeIdPolicy
{
    /// <summary>一時保持するRuntimeId構成要素数の上限。異常に大きい値は比較不能にする。</summary>
    public const int MaximumComponents = 64;

    /// <summary>前回と今回の配列を比較する。取得失敗時は古い基準を破棄して判定不能を返す。</summary>
    /// <param name="previous">前回成功時の配列。未取得ならnull。</param>
    /// <param name="current">今回ワーカー内で取得した配列。取得失敗ならnull。</param>
    /// <returns>RuntimeIdを含まない比較状態と、次回用の上限付き基準値。</returns>
    public static (AutomationRuntimeIdComparison Status, int[]? Next) Compare(int[]? previous, int[]? current)
    {
        if (current is null || current.Length == 0 || current.Length > MaximumComponents)
            return (AutomationRuntimeIdComparison.Unavailable, null);
        if (previous is null || previous.Length == 0 || previous.Length > MaximumComponents)
            return (AutomationRuntimeIdComparison.Baseline, current);
        return (previous.AsSpan().SequenceEqual(current)
            ? AutomationRuntimeIdComparison.Unchanged
            : AutomationRuntimeIdComparison.Changed, current);
    }
}
#endif

/// <summary>一回のフォーカス照会に必要な要求番号と対象世代。</summary>
/// <param name="RequestId">生成順に増える要求番号。</param>
/// <param name="FocusGeneration">フォーカス通知ごとに変わる世代番号。</param>
/// <param name="ForegroundRoot">要求を作った時点の前面ウィンドウRootOwner。</param>
/// <param name="GuiFocusWindow">要求時点でUSER32が報告したGUIフォーカスHWND。</param>
internal readonly record struct AutomationFocusRequest(
    long RequestId, long FocusGeneration, IntPtr ForegroundRoot, IntPtr GuiFocusWindow)
{
    /// <summary>キュー投入時刻と親サンプル。時刻は単調時計で保持する。</summary>
    public long QueuedTimestamp { get; init; }
    public long SampleId { get; init; }
}

/// <summary>バックグラウンド照会の値結果。UI AutomationやCOMオブジェクトは保持しない。</summary>
/// <param name="Request">結果が対応する要求。</param>
/// <param name="Element">入力判定に必要な値だけのスナップショット。</param>
/// <param name="Failure">照会の完了状態。</param>
/// <param name="ElapsedMilliseconds">UIA呼び出しに要した時間。</param>
/// <param name="ExceptionType">失敗時の例外型名。例外本文は含めない。</param>
internal readonly record struct AutomationFocusResult(
    AutomationFocusRequest Request,
    AutomationFocusElement Element,
    AutomationFocusFailure Failure,
    long ElapsedMilliseconds,
    string? ExceptionType)
{
    /// <summary>ワーカー照会完了時刻を単調時計で保持する。</summary>
    public long CompletedTimestamp { get; init; }
}

/// <summary>タイムアウトしても実行中の同期呼び出しを表す、単一進行中状態。</summary>
/// <param name="Request">実行中の要求。</param>
/// <param name="StartedTimestamp">Stopwatch.GetTimestampで得た開始時刻。</param>
/// <param name="TimedOut">監視側の制限時間を超えているか。</param>
internal readonly record struct AutomationFocusActiveCall(
    AutomationFocusRequest Request,
    long StartedTimestamp,
    bool TimedOut);

/// <summary>UIA問い合わせの結果区分。取得失敗や遅延をIME OFFと混同しない。</summary>
internal enum AutomationFocusFailure
{
    /// <summary>フォーカス要素を取得し、必要な属性を読み取れた。</summary>
    None,
    /// <summary>UIAが現在のフォーカス要素を返さなかった。</summary>
    NoFocusedElement,
    /// <summary>UIAまたはCOMプロバイダーが例外を返した。</summary>
    ProviderException,
    /// <summary>照会時間が制限を超えた。結果の属性は利用しない。</summary>
    TimedOut
}

/// <summary>一つのMTAスレッド上でのみUI Automationを呼び、要求を最新一件へ集約する。</summary>
internal sealed class AutomationFocusWorker : IDisposable
{
    /// <summary>UI側が待たずに縮退を始める目安。タイムアウトは同期COM呼出しを中断しない。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(500);

    private readonly object _sync = new();
    private readonly AutoResetEvent _requestAvailable = new(false);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<AutomationFocusElement> _query;
    private readonly Action<AutomationFocusResult> _publish;
    private readonly TimeSpan _timeout;
    private readonly Thread _thread;
    private AutomationFocusRequest? _pendingRequest;
    private AutomationFocusActiveCall? _activeCall;
    private bool _stopping;

    /// <summary>専用のMTAスレッドを起動し、UIスレッドを含む他スレッドからのUIA呼出しを受け付ける。</summary>
    /// <param name="query">ワーカー内で実行する同期UIA問い合わせ。戻り値は値データだけにする。</param>
    /// <param name="publish">結果をUIディスパッチャーへ非同期転送する処理。</param>
    /// <param name="timeout">応答不能として扱う経過時間。テストでは短い値を注入できる。</param>
    public AutomationFocusWorker(
        Func<AutomationFocusElement> query,
        Action<AutomationFocusResult> publish,
        TimeSpan? timeout = null)
    {
        _query = query;
        _publish = publish;
        _timeout = timeout ?? DefaultTimeout;
        if (_timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "IMESign UI Automation worker"
        };
        // UIAはデスクトップ上の別プロセスへCOM経由で問い合わせる。UIを持たない専用MTAに閉じ込める。
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>呼び出し中の要求を返す。待機中の要求は含めず、ロック保持時間を短くする。</summary>
    public AutomationFocusActiveCall? ActiveCall
    {
        get
        {
            lock (_sync)
            {
                if (_activeCall is not { } active) return null;
                var timedOut = Stopwatch.GetElapsedTime(active.StartedTimestamp) >= _timeout;
                return active with { TimedOut = timedOut };
            }
        }
    }

    /// <summary>ワーカーが最終処理を終えたことをテストや終了診断が確認するための通知。</summary>
    internal Task Stopped => _stopped.Task;

    /// <summary>照会要求を受け付ける。未処理要求があれば置換し、待ち行列を一件に制限する。</summary>
    /// <param name="request">最新の前面ウィンドウとフォーカス世代を含む要求。</param>
    /// <returns>終了処理が始まっておらず要求を登録できた場合true。</returns>
    public bool Request(AutomationFocusRequest request)
    {
#if IMESIGN_ENABLE_DIAGNOSTICS
        AutomationFocusRequest? replaced;
#endif
        lock (_sync)
        {
            if (_stopping) return false;
            // 低速なプロバイダーに要求が積み上がらないよう、未実行要求は常に最新値で置き換える。
#if IMESIGN_ENABLE_DIAGNOSTICS
            replaced = _pendingRequest;
#endif
            _pendingRequest = request;
            _requestAvailable.Set();
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (replaced is { } oldRequest)
            DiagnosticLog.WriteMetric("UIA_REQUEST_REPLACED", 0, oldRequest.SampleId, oldRequest.RequestId, 0,
                oldRequest.QueuedTimestamp, Stopwatch.GetTimestamp(), $"ReplacementRequestId={request.RequestId}");
#endif
        return true;
    }

    /// <summary>新規要求を止める。実行中のCOM呼び出しは強制中断せず、UI終了を待たせない。</summary>
    public void Dispose()
    {
#if IMESIGN_ENABLE_DIAGNOSTICS
        AutomationFocusRequest? discarded;
#endif
        lock (_sync)
        {
            if (_stopping) return;
            _stopping = true;
#if IMESIGN_ENABLE_DIAGNOSTICS
            discarded = _pendingRequest;
#endif
            _pendingRequest = null;
            _requestAvailable.Set();
        }
#if IMESIGN_ENABLE_DIAGNOSTICS
        if (discarded is { } request)
            DiagnosticLog.WriteMetric("UIA_REQUEST_DISCARDED", 0, request.SampleId, request.RequestId, 0,
                request.QueuedTimestamp, Stopwatch.GetTimestamp(), "Reason=WorkerStopping");
#endif
        GC.SuppressFinalize(this);
    }

    /// <summary>単一ワーカーで要求を順番に処理し、COMオブジェクトをスレッド外へ持ち出さない。</summary>
    private void Run()
    {
        try
        {
            while (true)
            {
                _requestAvailable.WaitOne();
                AutomationFocusRequest request;
                long startedTimestamp;
                lock (_sync)
                {
                    if (_stopping) return;
                    if (_pendingRequest is not { } pending) continue;
                    request = pending;
                    _pendingRequest = null;
                    startedTimestamp = Stopwatch.GetTimestamp();
                    _activeCall = new AutomationFocusActiveCall(request, startedTimestamp, false);
                }

                DiagnosticLog.WriteMetric("UIA_REQUEST_STARTED", 0, request.SampleId, request.RequestId, 0,
                    request.QueuedTimestamp, startedTimestamp, "Outcome=Started");

                var result = Execute(request, startedTimestamp);
                bool mayPublish;
                lock (_sync)
                {
                    _activeCall = null;
                    mayPublish = !_stopping;
                }

                if (mayPublish)
                {
                    try
                    {
                        DiagnosticLog.WriteMetric("UIA_QUERY_COMPLETED", 0, request.SampleId, request.RequestId, 0,
                            startedTimestamp, Stopwatch.GetTimestamp(), $"Failure={result.Failure} QueryElapsedMs={result.ElapsedMilliseconds}");
                        _publish(result);
                    }
                    catch (Exception exception) when (exception is InvalidOperationException)
                    {
                        // WPF終了後のDispatcher転送失敗は監視全体を止めず、例外型だけを診断する。
                        DiagnosticLog.WriteException("AUTOMATION_RESULT_DISPATCH_FAILED", exception);
                    }
                }
#if IMESIGN_ENABLE_DIAGNOSTICS
                else
                {
                    DiagnosticLog.WriteMetric("UIA_RESULT_DISCARDED", 0, result.Request.SampleId,
                        result.Request.RequestId, 0, result.CompletedTimestamp, Stopwatch.GetTimestamp(),
                        "Reason=WorkerStopping");
                }
#endif
            }
        }
        catch (ObjectDisposedException exception)
        {
            // 終了時の通知ハンドル破棄競合も、バックグラウンドスレッドから漏らさない。
            DiagnosticLog.WriteException("AUTOMATION_WORKER_SIGNAL_DISPOSED", exception);
        }
        finally
        {
            _requestAvailable.Dispose();
            _stopped.TrySetResult();
        }
    }

    /// <summary>同期UIA呼び出しを実行し、例外・遅延をIME状態とは別の結果として返す。</summary>
    /// <param name="request">実行する要求の世代情報。</param>
    /// <param name="startedTimestamp">呼び出し開始時刻。</param>
    /// <returns>値だけを含み、タイムアウト結果は属性を利用不可にした値。</returns>
    private AutomationFocusResult Execute(AutomationFocusRequest request, long startedTimestamp)
    {
        var element = AutomationFocusElement.Unavailable("NoFocusedElement");
        var failure = AutomationFocusFailure.NoFocusedElement;
        string? exceptionType = null;
        try
        {
            element = _query();
            failure = element.Available ? AutomationFocusFailure.None : AutomationFocusFailure.NoFocusedElement;
        }
        catch (Exception exception) when (IsProviderFailure(exception))
        {
            exceptionType = exception.GetType().Name;
            element = AutomationFocusElement.Unavailable($"Exception_{exceptionType}");
            failure = AutomationFocusFailure.ProviderException;
            DiagnosticLog.WriteException("AUTOMATION_FOCUS_QUERY_EXCEPTION", exception);
        }

        var elapsed = Stopwatch.GetElapsedTime(startedTimestamp);
        if (elapsed >= _timeout)
        {
            // 呼び出しが遅れて完了しても、その時点の属性を現在のフォーカス情報として流用しない。
            element = AutomationFocusElement.Unavailable("TimedOut");
            failure = AutomationFocusFailure.TimedOut;
        }

#if IMESIGN_ENABLE_DIAGNOSTICS
        return new AutomationFocusResult(request, element, failure,
            (long)elapsed.TotalMilliseconds, exceptionType) { CompletedTimestamp = Stopwatch.GetTimestamp() };
#else
        return new AutomationFocusResult(request, element, failure,
            (long)elapsed.TotalMilliseconds, exceptionType);
#endif
    }

    /// <summary>COM/UIAプロバイダーの一時的失敗として回復可能な例外だけを分類する。</summary>
    private static bool IsProviderFailure(Exception exception) => exception is ElementNotAvailableException
        or COMException or InvalidOperationException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException;
}

/// <summary>要求ID・フォーカス世代・前面ルートが一致する結果だけを採用する純粋判定。</summary>
internal static class AutomationFocusResultPolicy
{
    /// <summary>返却結果が現在のフォーカス状況に対して新しく、有効な前面ルートのものか検証する。</summary>
    /// <param name="result">MTAワーカーから戻った結果。</param>
    /// <param name="currentFocusGeneration">UI側が現在保持するフォーカス世代。</param>
    /// <param name="currentForegroundRoot">現在前面にあるウィンドウのRootOwner。</param>
    /// <param name="lastAppliedRequestId">これまで採用した要求番号。</param>
    /// <returns>すべての世代・順序・対象が一致する場合true。</returns>
    public static bool IsCurrent(
        AutomationFocusResult result,
        long currentFocusGeneration,
        IntPtr currentForegroundRoot,
        IntPtr currentGuiFocusWindow,
        long lastAppliedRequestId) =>
        result.Request.RequestId > lastAppliedRequestId
        && result.Request.FocusGeneration == currentFocusGeneration
        && result.Request.ForegroundRoot != IntPtr.Zero
        && result.Request.ForegroundRoot == currentForegroundRoot
        && result.Request.GuiFocusWindow == currentGuiFocusWindow;
}
