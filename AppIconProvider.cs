using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace IMESign;

/// <summary>ICOリソースをWPFウィンドウとWindows Formsトレイで共有する。</summary>
internal static class AppIconProvider
{
    // Product DLLに埋め込まれた単一ICOを参照し、ファイル配置に依存しない。
    private static readonly Uri ResourceUri = new("/IMESign;component/Assets/IMESign.ico", UriKind.Relative);

    /// <summary>ICOの高解像度フレームをWPFウィンドウ用の凍結済み画像として返す。</summary>
    /// <returns>ウィンドウのタイトルバーに設定できる最初のICOフレーム。</returns>
    public static BitmapFrame LoadWindowIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(ResourceUri)
            ?? throw new FileNotFoundException("アプリケーションアイコンが見つかりません。", ResourceUri.ToString());
        using var stream = resource.Stream;
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames.OrderByDescending(image => image.PixelWidth).First();
        frame.Freeze();
        return frame;
    }

    /// <summary>ICOを複製してトレイアイコンに渡す。元ストリームは戻る前に閉じる。</summary>
    /// <returns>NotifyIconが保持できる独立したアイコンインスタンス。</returns>
    public static System.Drawing.Icon LoadTrayIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(ResourceUri)
            ?? throw new FileNotFoundException("アプリケーションアイコンが見つかりません。", ResourceUri.ToString());
        using var stream = resource.Stream;
        using var source = new System.Drawing.Icon(stream);
        return (System.Drawing.Icon)source.Clone();
    }
}
