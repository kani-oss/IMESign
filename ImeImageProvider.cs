using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;

namespace IMESign;

/// <summary>カスタムPNGとアセンブリ内標準PNGを読み込み、失敗時の代替を一元管理する。</summary>
internal static class ImeImageProvider
{
    // Lazy化して標準画像を必要なとき一度だけ読み、アセンブリ内リソースを再展開しない。
    // ON/OFFを独立保持することで、各状態の初回表示後はデコード処理を繰り返さない。
    private static readonly Lazy<BitmapImage> DefaultOn = new(() => LoadEmbedded("ImeOn.png"));
    private static readonly Lazy<BitmapImage> DefaultOff = new(() => LoadEmbedded("ImeOff.png"));

    /// <summary>カスタム画像を優先し、未指定・失敗時は埋め込み標準PNGを返す。</summary>
    /// <param name="state">ONまたはOFF。Unknownは画像選択として不正。</param>
    /// <param name="customPath">任意のユーザーPNGファイル。</param>
    /// <returns>UIスレッド間で共有できるフリーズ済み画像。</returns>
    public static BitmapSource Load(ImeState state, string? customPath, long sampleId = 0, long displayId = 0)
    {
#if IMESIGN_ENABLE_DIAGNOSTICS
        var started = Stopwatch.GetTimestamp();
#else
        const long started = 0;
#endif
        if (state is not (ImeState.On or ImeState.Off))
            throw new ArgumentOutOfRangeException(nameof(state));

        var customConfigured = !string.IsNullOrWhiteSpace(customPath);
        DiagnosticLog.Write("IMAGE_REQUEST", $"State={state} CustomConfigured={customConfigured}");
        if (customConfigured)
        {
            var custom = TryLoadCustom(customPath);
            if (custom is not null)
            {
#if IMESIGN_ENABLE_DIAGNOSTICS
                var loadedAt = Stopwatch.GetTimestamp();
#else
                const long loadedAt = 0;
#endif
                DiagnosticLog.Write("IMAGE_LOAD", $"Source=Custom Result=Success PixelWidth={custom.PixelWidth} PixelHeight={custom.PixelHeight}");
                DiagnosticLog.WriteMetric("IMAGE_LOAD", 0, sampleId, 0, displayId, started,
                    loadedAt, "Source=Custom Result=Success");
                return custom;
            }
            DiagnosticLog.Write("IMAGE_FALLBACK", $"Source=Custom Result=Standard State={state}");
        }

        var standard = state == ImeState.On ? DefaultOn.Value : DefaultOff.Value;
#if IMESIGN_ENABLE_DIAGNOSTICS
        var standardLoadedAt = Stopwatch.GetTimestamp();
#else
        const long standardLoadedAt = 0;
#endif
        DiagnosticLog.Write("IMAGE_LOAD", $"Source=EmbeddedStandard State={state} Result=Success PixelWidth={standard.PixelWidth} PixelHeight={standard.PixelHeight}");
        DiagnosticLog.WriteMetric("IMAGE_LOAD", 0, sampleId, 0, displayId, started,
            standardLoadedAt, $"Source=EmbeddedOrFallback State={state}");
        return standard;
    }

    /// <summary>ユーザー画像をメモリへ読み、ファイルロックを残さない。失敗時はnull。</summary>
    private static BitmapImage? TryLoadCustom(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException
                                   or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
            DiagnosticLog.Write("IMAGE_CUSTOM_FAILED", $"Exception={ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>WPF ResourceからPNGを読み、ファイル配置に依存しないBitmapSourceを作る。</summary>
    private static BitmapImage LoadEmbedded(string resourceName)
    {
        // WPFのResourceパックURIから読むことで、ファイル配置に依存せず単体EXEでも利用する。
        var uri = new Uri($"/IMESign;component/Assets/{resourceName}", UriKind.Relative);
        var resource = System.Windows.Application.GetResourceStream(uri)
            ?? throw new FileNotFoundException("埋め込み標準IME画像が見つかりません。", resourceName);
        using var stream = resource.Stream;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
