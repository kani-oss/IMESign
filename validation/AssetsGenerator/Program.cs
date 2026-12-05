using System.IO;
using System.Windows.Media.Imaging;

/// <summary>標準画像の寸法だけを検証し、採用済みPNGを書き換えない検証ツール。</summary>
internal static class Program
{
    /// <summary>Assets内のON/OFF画像が128×128 PNGであることを確認する。</summary>
    /// <param name="args">省略可能なAssetsディレクトリ。</param>
    /// <returns>検証成功時0。異常時は説明付き例外で失敗する。</returns>
    [STAThread]
    private static int Main(string[] args)
    {
        var assetsDirectory = Path.GetFullPath(args.Length == 0 ? "Assets" : args[0]);
        // ON/OFFの両ファイルを個別に検査し、片方だけ欠けた配布物を成功扱いしない。
        Validate("ImeOn.png");
        Validate("ImeOff.png");
        return 0;

        void Validate(string fileName)
        {
            // 生成処理は行わず、実際に配布するPNGの存在・形式・寸法だけを確認する。
            var path = Path.Combine(assetsDirectory, fileName);
            if (!File.Exists(path))
                throw new FileNotFoundException("標準IME画像が見つかりません。", fileName);
            using var stream = File.OpenRead(path);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count != 1 || decoder.Frames[0].PixelWidth != 128 || decoder.Frames[0].PixelHeight != 128)
                throw new InvalidDataException($"{fileName} は128×128のPNGではありません。");
            Console.WriteLine($"Verified {fileName}: 128x128 PNG; source file left unchanged.");
        }
    }
}
