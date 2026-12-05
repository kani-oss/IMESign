using System.Runtime.InteropServices;

namespace IMESign;

/// <summary>IME状態取得結果。未取得とIME OFFを区別する。</summary>
public enum ImeState
{
    /// <summary>値を取得できなかった。OFFと同一視せず表示を抑止する。</summary>
    Unknown,
    /// <summary>IMEのオープン状態がOFF。</summary>
    Off,
    /// <summary>IMEのオープン状態がON。</summary>
    On
}

/// <summary>IME状態を取得できなかった原因。状態OFFとは別の失敗として呼び出し側へ伝える。</summary>
public enum ImeStateFailure
{
    /// <summary>状態を0/1で正常取得した。</summary>
    None,
    /// <summary>照会対象ウィンドウがなかった。</summary>
    NoTargetWindow,
    /// <summary>対象に対応する既定IMEウィンドウが得られなかった。</summary>
    NoDefaultImeWindow,
    /// <summary>指定時間内に別スレッドから応答がなかった。</summary>
    Timeout,
    /// <summary>メッセージ送信がOSから失敗を返された。</summary>
    MessageFailed,
    /// <summary>完了したが0/1以外の応答値だった。</summary>
    UnexpectedResponse,
    /// <summary>ネイティブ連携で例外が発生した。</summary>
    NativeException
}

/// <summary>IME状態と、取得できなかった場合の理由・安全な診断情報を保持する。</summary>
public readonly record struct ImeStateReadResult(
    ImeState State,
    ImeStateFailure Failure,
    long? RawResponse = null,
    int? NativeErrorCode = null,
    string? ExceptionType = null);

/// <summary>
/// 前面アプリの既定IME窓からIME開閉状態を読む。
/// デスクトップ版Win32で未掲載のIMC_GETOPENSTATUSを対象Windows 11環境で検証した結果に基づき使用する。
/// </summary>
public sealed class ImeStateReader
{
    private readonly IImeWindowApi _api;

    /// <summary>製品用のUSER32/IMM32 API実装を使うリーダーを作成する。</summary>
    public ImeStateReader() : this(new WindowsImeWindowApi())
    {
    }

    /// <summary>OS呼び出しを抽象化し、応答分類を自動テストできるよう依存先を受け取る。</summary>
    internal ImeStateReader(IImeWindowApi api)
    {
        _api = api;
    }

    /// <summary>対象の既定IME窓へ問い合わせ、UnknownをOFFと推測せず理由とともに返す。</summary>
    /// <param name="targetWindow">現サンプルで前面ルートとの一致を確認した候補HWND。</param>
    /// <returns>IME ON/OFF、または取得失敗の分類。</returns>
    public ImeStateReadResult Read(IntPtr targetWindow)
    {
        if (targetWindow == IntPtr.Zero)
            return new(ImeState.Unknown, ImeStateFailure.NoTargetWindow);

        IntPtr imeWindow;
        try
        {
            imeWindow = _api.GetDefaultImeWindow(targetWindow);
        }
        catch (Exception ex)
        {
            return new(ImeState.Unknown, ImeStateFailure.NativeException, ExceptionType: ex.GetType().Name);
        }

        if (imeWindow == IntPtr.Zero)
            return new(ImeState.Unknown, ImeStateFailure.NoDefaultImeWindow);

        NativeMessageResponse response;
        try
        {
            response = _api.SendGetOpenStatus(imeWindow);
        }
        catch (Exception ex)
        {
            return new(ImeState.Unknown, ImeStateFailure.NativeException, ExceptionType: ex.GetType().Name);
        }

        return DecodeResponse(response);
    }

    // OS APIに依存しない生応答の解釈部分は独立させ、状態変換だけを個別検証できるようにする。
    /// <summary>WM_IME_CONTROL応答の0/1だけをIME状態として受け入れる。</summary>
    internal static ImeStateReadResult DecodeResponse(NativeMessageResponse response)
    {
        if (!response.Completed)
        {
            var failure = response.ErrorCode == WindowsImeWindowApi.ErrorTimeout
                ? ImeStateFailure.Timeout
                : ImeStateFailure.MessageFailed;
            return new(ImeState.Unknown, failure, NativeErrorCode: response.ErrorCode);
        }

        var raw = response.Value.ToInt64();
        return raw switch
        {
            0 => new(ImeState.Off, ImeStateFailure.None, RawResponse: raw),
            1 => new(ImeState.On, ImeStateFailure.None, RawResponse: raw),
            _ => new(ImeState.Unknown, ImeStateFailure.UnexpectedResponse, RawResponse: raw)
        };
    }
}

/// <summary>IMEリーダーとWin32の境界。差し替え可能にして応答分類をOS非依存で検証する。</summary>
internal interface IImeWindowApi
{
    /// <summary>対象ウィンドウに対応する既定IMEウィンドウを返す。</summary>
    /// <param name="targetWindow">同じ前面GUIルートに属する対象HWND。</param>
    /// <returns>IME窓HWND。取得できない場合は零。</returns>
    IntPtr GetDefaultImeWindow(IntPtr targetWindow);

    /// <summary>IME窓へ開閉状態照会を送り、完了値とWin32失敗コードを返す。</summary>
    /// <param name="imeWindow">既定IME窓。</param>
    /// <returns>タイムアウトを含むネイティブ応答。</returns>
    NativeMessageResponse SendGetOpenStatus(IntPtr imeWindow);
}

/// <summary>制限時間付きWindowsメッセージの完了有無、戻り値、失敗コードを保持する。</summary>
internal readonly record struct NativeMessageResponse(bool Completed, IntPtr Value, int ErrorCode);

/// <summary>IMM32/USER32を使って既定IME窓の状態を読むWindows実装。</summary>
internal sealed class WindowsImeWindowApi : IImeWindowApi
{
    internal const int ErrorTimeout = 1460;
    private const uint WmImeControl = 0x0283;
    // Win32 SDKでは未掲載。Windows CE資料の値をWindows 11 Microsoft IMEで実測したため、この候補値を使う。
    private const int ImcGetOpenStatus = 0x0005;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SmtoErrorOnExit = 0x0020;
    private const uint SendTimeoutMs = 150;

    /// <summary>IMM32で指定GUIに対応するIMEウィンドウハンドルを調べる。</summary>
    public IntPtr GetDefaultImeWindow(IntPtr targetWindow) => ImmGetDefaultIMEWnd(targetWindow);

    /// <summary>WM_IME_CONTROLを応答上限付きで送り、対象アプリが停止中でも待ち続けない。</summary>
    /// <param name="imeWindow">問い合わせ先として得た既定IMEウィンドウ。</param>
    /// <returns>送信完了時の生値、または取得失敗コード。</returns>
    public NativeMessageResponse SendGetOpenStatus(IntPtr imeWindow)
    {
        // 応答しない別スレッドを待ち続けないようタイムアウトを設け、対象アプリへの影響を抑える。
        var completed = SendMessageTimeout(imeWindow, WmImeControl,
            new IntPtr(ImcGetOpenStatus), IntPtr.Zero,
            SmtoAbortIfHung | SmtoErrorOnExit, SendTimeoutMs, out var response);
        if (completed != IntPtr.Zero)
            return new(true, response, 0);

        return new(false, IntPtr.Zero, Marshal.GetLastWin32Error());
    }

    // ImmGetDefaultIMEWndはGUIウィンドウへ対応するIMEウィンドウを返し、他プロセスのIMMコンテキストを直接取得しない。
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);

    // SendMessageTimeoutは別プロセスが応答しない場合に監視スレッドが永久停止しないよう使用する。
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
