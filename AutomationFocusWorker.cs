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
    /// <summary>UIAワーカー内で比較したRuntimeIdの状態。識別値自体は判定スナップショットへ含めない。</summary>
    public AutomationRuntimeIdComparison RuntimeIdComparison { get; init; } = AutomationRuntimeIdComparison.Unavailable;
    /// <summary>RuntimeId整数列から作った非可逆比較値。ログへ記録しない。</summary>
    public AutomationRuntimeIdFingerprint? RuntimeIdFingerprint { get; init; }

    /// <summary>入力判定に使える情報がない場合の値。失敗理由は固定ラベルで示す。</summary>
    /// <param name="source">未取得の理由を表す固定文字列。</param>
    /// <returns>誤って入力欄と分類しない空のスナップショット。</returns>
    public static AutomationFocusElement Unavailable(string source) =>
        new(false, IntPtr.Zero, source, "None", FocusControlKind.Unknown, false, null, false, null, false);
}

/// <summary>RuntimeId比較結果を、変化と取得不能を分けて表す機能判定値。</summary>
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

/// <summary>直前に適用されたUIA要素と比較するため、RuntimeId列を不可逆に要約した値。</summary>
/// <param name="First">独立した64bit集約値1。</param>
/// <param name="Second">独立した64bit集約値2。</param>
internal readonly record struct AutomationRuntimeIdFingerprint(ulong First, ulong Second);

/// <summary>RuntimeId配列を固定上限内で比較し、要素ID自体をログや受渡し値へ含めず状態だけ返す。</summary>
internal static class AutomationRuntimeIdPolicy
{
    /// <summary>一時保持するRuntimeId構成要素数の上限。異常に大きい値は比較不能にする。</summary>
    public const int MaximumComponents = 64;

    /// <summary>前回と今回の配列を比較する。取得失敗時は古い基準を破棄して判定不能を返す。</summary>
    /// <param name="previous">前回成功時の配列。未取得ならnull。</param>
    /// <param name="current">今回ワーカー内で取得した配列。取得失敗ならnull。</param>
    /// <returns>RuntimeId配列を保持せず、診断状態と非可逆比較値だけを返す。</returns>
    public static (AutomationRuntimeIdComparison Status, AutomationRuntimeIdFingerprint? Next) Compare(
        AutomationRuntimeIdFingerprint? previous, int[]? current)
    {
        if (current is null || current.Length == 0 || current.Length > MaximumComponents)
            return (AutomationRuntimeIdComparison.Unavailable, null);
        var first = 14695981039346656037UL;
        var second = 7809847782465536322UL;
        foreach (var component in current)
        {
            var bits = unchecked((uint)component);
            first = (first ^ bits) * 1099511628211UL;
            second ^= bits + 0x9E3779B97F4A7C15UL + (second << 6) + (second >> 2);
            second = (second << 27) | (second >> 37);
            second *= 0x3C79AC492BA7B653UL;
        }
        first ^= (uint)current.Length;
        second ^= ((ulong)current.Length << 32) | (uint)current.Length;
        var fingerprint = new AutomationRuntimeIdFingerprint(first, second);
        if (previous is not { } prior)
            return (AutomationRuntimeIdComparison.Baseline, fingerprint);
        return (prior == fingerprint ? AutomationRuntimeIdComparison.Unchanged
            : AutomationRuntimeIdComparison.Changed, fingerprint);
    }
}
/// <summary>一回のフォーカス照会に必要な要求番号と対象世代。</summary>
/// <param name="RequestId">生成順に増える要求番号。</param>
/// <param name="FocusGeneration">フォーカス通知ごとに変わる世代番号。</param>
/// <param name="ForegroundRoot">要求を作った時点の前面ウィンドウRootOwner。</param>
/// <param name="GuiFocusWindow">要求時点でUSER32が報告したGUIフォーカスHWND。</param>
internal readonly record struct AutomationFocusRequest(
    long RequestId, long FocusGeneration, IntPtr ForegroundRoot, IntPtr GuiFocusWindow)
{
    /// <summary>要求時に取得したGUIフォーカスHWNDのスレッド識別子。</summary>
    public uint GuiFocusThreadId { get; init; }
    /// <summary>要求時に取得したGUIフォーカスHWNDのプロセス識別子。</summary>
    public uint GuiFocusProcessId { get; init; }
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
        IsCurrentRequestAndRoot(result, currentFocusGeneration, currentForegroundRoot, lastAppliedRequestId)
        && result.Request.GuiFocusWindow == currentGuiFocusWindow;

    /// <summary>GUIフォーカスの可否とは分けて、要求順・世代・前面Rootだけを検証する。</summary>
    /// <param name="result">UIAワーカーが返した値スナップショット。</param>
    /// <param name="currentFocusGeneration">現在のフォーカス世代。</param>
    /// <param name="currentForegroundRoot">現在の前面RootOwner。</param>
    /// <param name="lastAppliedRequestId">最後に適用した要求ID。</param>
    /// <returns>要求順、世代、RootOwnerが有効な場合true。</returns>
    public static bool IsCurrentRequestAndRoot(AutomationFocusResult result,
        long currentFocusGeneration, IntPtr currentForegroundRoot, long lastAppliedRequestId) =>
        result.Request.RequestId > lastAppliedRequestId
        && result.Request.FocusGeneration == currentFocusGeneration
        && result.Request.ForegroundRoot != IntPtr.Zero
        && result.Request.ForegroundRoot == currentForegroundRoot;

    /// <summary>要求・世代・Root・GUI HWNDに加え、GUI HWND所有者も一致する結果だけを適用する。</summary>
    /// <param name="result">UIAワーカーが返した値スナップショット。</param>
    /// <param name="currentFocusGeneration">現在のフォーカス世代。</param>
    /// <param name="currentForegroundRoot">現在の前面RootOwner。</param>
    /// <param name="currentGuiFocusWindow">現在のGUIフォーカスHWND。</param>
    /// <param name="currentGuiFocusAvailable">現在のGUIフォーカスを有効に取得できたか。</param>
    /// <param name="currentThreadId">現在HWNDのスレッドID。</param>
    /// <param name="currentProcessId">現在HWNDのプロセスID。</param>
    /// <param name="lastAppliedRequestId">最後に適用した要求ID。</param>
    /// <returns>要求時と現在のフォーカスコンテキストが一致する場合true。</returns>
    public static bool IsCurrentInGuiFocusContext(AutomationFocusResult result,
        long currentFocusGeneration, IntPtr currentForegroundRoot,
        IntPtr currentGuiFocusWindow, bool currentGuiFocusAvailable,
        uint currentThreadId, uint currentProcessId, long lastAppliedRequestId) =>
        IsCurrentRequestAndRoot(result, currentFocusGeneration, currentForegroundRoot, lastAppliedRequestId)
        && AutomationFocusCachePolicy.Compare(result.Request.GuiFocusWindow,
            result.Request.GuiFocusThreadId, result.Request.GuiFocusProcessId,
            currentGuiFocusWindow, currentGuiFocusAvailable,
            currentThreadId, currentProcessId) == AutomationFocusCacheContext.Match;
}

/// <summary>適用済みUIAキャッシュと現在のGUIフォーカスが同じ取得コンテキストかを表す。</summary>
internal enum AutomationFocusCacheContext
{
    /// <summary>両時点でフォーカス先が取得不能、または取得先と識別情報が一致している。</summary>
    Match,
    /// <summary>比較に必要なGUIフォーカスまたはHWND識別情報が不足している。</summary>
    Unavailable,
    /// <summary>取得要求時と現在でGUIフォーカス先またはHWND所有者が異なる。</summary>
    Mismatch,
    /// <summary>過去に不一致で破棄され、再取得まで再利用できない。</summary>
    Discarded
}

/// <summary>適用済みUIAキャッシュを現在のフォーカスコンテキストで再利用できるか判定する。</summary>
internal static class AutomationFocusCachePolicy
{
    /// <summary>要求時と利用時のGUIフォーカスおよびHWND所有者を比較する。</summary>
    /// <param name="requestedFocus">UIA要求時のGUIフォーカスHWND。</param>
    /// <param name="requestedThreadId">要求時HWNDのスレッドID。</param>
    /// <param name="requestedProcessId">要求時HWNDのプロセスID。</param>
    /// <param name="currentFocus">現在取得したGUIフォーカスHWND。</param>
    /// <param name="currentFocusAvailable">現在のGUIフォーカスが有効に取得できたか。</param>
    /// <param name="currentThreadId">現在HWNDのスレッドID。</param>
    /// <param name="currentProcessId">現在HWNDのプロセスID。</param>
    /// <returns>一致、不一致、または比較不能のいずれか。</returns>
    public static AutomationFocusCacheContext Compare(nint requestedFocus,
        uint requestedThreadId, uint requestedProcessId, nint currentFocus,
        bool currentFocusAvailable, uint currentThreadId, uint currentProcessId)
    {
        var requestedAvailable = requestedFocus != IntPtr.Zero;
        var currentAvailable = currentFocusAvailable && currentFocus != IntPtr.Zero;

        // GUIフォーカスを一貫して取得できないアプリでは、同じ不明状態を許容しUIA判定を保つ。
        if (!requestedAvailable && !currentAvailable) return AutomationFocusCacheContext.Match;
        // 一方だけ取得できない状態は不一致と断定せず、このサンプルだけキャッシュを使わない。
        if (!requestedAvailable || !currentAvailable) return AutomationFocusCacheContext.Unavailable;
        if (requestedFocus != currentFocus) return AutomationFocusCacheContext.Mismatch;

        // HWND値が再利用されても、所有スレッドまたはプロセスが変われば別コンテキストとする。
        if (requestedThreadId == 0 || requestedProcessId == 0
            || currentThreadId == 0 || currentProcessId == 0)
            return AutomationFocusCacheContext.Unavailable;
        return requestedThreadId == currentThreadId && requestedProcessId == currentProcessId
            ? AutomationFocusCacheContext.Match
            : AutomationFocusCacheContext.Mismatch;
    }
}

/// <summary>UIA適用要求のフォーカスコンテキストと破棄状態を保持し、復帰時の古い再利用を防ぐ。</summary>
internal sealed class AutomationFocusCacheContextTracker
{
    private bool _hasRequest;
    private bool _discarded;
    private long _discardedThroughRequestId;
    private AutomationFocusRequest _request;

    /// <summary>最新の適用済みUIA要求を取得する。</summary>
    public AutomationFocusRequest Request => _request;

    /// <summary>破棄時点より後に発行された要求かを確認する。</summary>
    /// <param name="request">適用しようとしているUIA要求。</param>
    /// <returns>破棄境界より後、または未破棄ならtrue。</returns>
    public bool CanApply(AutomationFocusRequest request) =>
        !_discarded || request.RequestId > _discardedThroughRequestId;

    /// <summary>新しいUIA結果を適用し、以前の破棄状態を解除する。</summary>
    /// <param name="request">UIA要求時に記録したフォーカス情報。</param>
    public bool Apply(AutomationFocusRequest request)
    {
        if (!CanApply(request)) return false;
        _request = request;
        _hasRequest = true;
        _discarded = false;
        _discardedThroughRequestId = 0;
        return true;
    }

    /// <summary>現在のフォーカス情報を比較し、不一致後の再利用を恒久的に止める。</summary>
    /// <param name="currentFocus">現在のGUIフォーカスHWND。</param>
    /// <param name="currentFocusAvailable">GUIフォーカスを有効に取得できたか。</param>
    /// <param name="currentThreadId">現在HWNDのスレッドID。</param>
    /// <param name="currentProcessId">現在HWNDのプロセスID。</param>
    /// <param name="latestIssuedRequestId">現在までに発行済みの最大要求ID。</param>
    /// <returns>一致、不一致、取得不能、または破棄済み。</returns>
    public AutomationFocusCacheContext Observe(nint currentFocus, bool currentFocusAvailable,
        uint currentThreadId, uint currentProcessId, long latestIssuedRequestId)
    {
        if (!_hasRequest || _discarded) return AutomationFocusCacheContext.Discarded;
        var context = AutomationFocusCachePolicy.Compare(_request.GuiFocusWindow,
            _request.GuiFocusThreadId, _request.GuiFocusProcessId,
            currentFocus, currentFocusAvailable, currentThreadId, currentProcessId);
        if (context == AutomationFocusCacheContext.Mismatch)
        {
            _discarded = true;
            _discardedThroughRequestId = Math.Max(_discardedThroughRequestId, latestIssuedRequestId);
        }
        return context;
    }

    /// <summary>タイムアウト等で値を再利用できない状態にする。</summary>
    /// <param name="latestIssuedRequestId">破棄時点までに発行済みの最大要求ID。</param>
    public void Discard(long latestIssuedRequestId)
    {
        _discarded = true;
        _discardedThroughRequestId = Math.Max(_discardedThroughRequestId, latestIssuedRequestId);
    }
}
