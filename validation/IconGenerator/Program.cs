using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IconGenerator;

/// <summary>編集可能な幾何学図形から複数解像度のWindows ICOと確認用PNGを生成する。</summary>
internal static class Program
{
    private static readonly int[] FrameSizes = [16, 24, 32, 48, 64, 128, 256];

    /// <summary>出力ICOとプレビューPNGを作る。描画はWPFベクターで行い外部画像依存を避ける。</summary>
    /// <param name="args">出力ICOファイルと確認用PNGファイルの2パス。</param>
    /// <returns>生成成功時は0。不足引数や入出力失敗時は非0。</returns>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: IconGenerator <output.ico> <preview.png>");
            return 2;
        }

        var icoPath = Path.GetFullPath(args[0]);
        var previewPath = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(Path.GetDirectoryName(icoPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);

        var frames = FrameSizes.Select(size => (Size: size, Png: RenderPng(size))).ToArray();
        WriteIcon(icoPath, frames);
        File.WriteAllBytes(previewPath, frames[^1].Png);
        Console.WriteLine($"Created multi-resolution ICO ({string.Join(", ", FrameSizes)} px) and 256 px preview.");
        return 0;
    }

    /// <summary>指定ピクセル寸法でベクターシンボルをWPFラスタライズし、PNGバイト列にする。</summary>
    /// <param name="size">出力する正方形画像の幅と高さ。</param>
    /// <returns>アルファ付きPNGデータ。</returns>
    private static byte[] RenderPng(int size)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(size / 256d, size / 256d));
            DrawMark(context);
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>ライト/ダーク両テーマで識別できる濃色タイルと、状態切替を示す二色マークを描く。</summary>
    /// <param name="context">256×256のベース座標系を受け取るWPF描画コンテキスト。</param>
    private static void DrawMark(DrawingContext context)
    {
        var tile = Brush(23, 36, 62);
        var white = Brush(245, 248, 255);
        var teal = Brush(0, 175, 163);
        var amber = Brush(242, 154, 36);
        var dark = Brush(23, 36, 62);
        context.DrawRoundedRectangle(tile, new Pen(white, 8), new Rect(8, 8, 240, 240), 48, 48);
        context.DrawRoundedRectangle(white, null, new Rect(36, 78, 184, 100), 50, 50);
        context.DrawEllipse(teal, new Pen(Brushes.White, 5), new Point(88, 128), 34, 34);
        context.DrawEllipse(amber, new Pen(Brushes.White, 5), new Point(168, 128), 34, 34);

        // 互い向きの矢印は小さな解像度でも「状態の切替」を示す。文字や既存ブランド形状は使わない。
        var arrows = new StreamGeometry();
        using (var geometry = arrows.Open())
        {
            geometry.BeginFigure(new Point(111, 112), false, false);
            geometry.PolyLineTo([new Point(136, 112), new Point(128, 104)], true, false);
            geometry.BeginFigure(new Point(136, 112), false, false);
            geometry.LineTo(new Point(128, 120), true, false);
            geometry.BeginFigure(new Point(145, 144), false, false);
            geometry.PolyLineTo([new Point(120, 144), new Point(128, 136)], true, false);
            geometry.BeginFigure(new Point(120, 144), false, false);
            geometry.LineTo(new Point(128, 152), true, false);
        }
        arrows.Freeze();
        context.DrawGeometry(null, new Pen(dark, 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, arrows);
    }

    /// <summary>ICOのディレクトリと各PNGフレームをWindows標準の小端バイナリ形式で書き出す。</summary>
    /// <param name="path">作成先ICO。</param>
    /// <param name="frames">解像度とPNGデータの組。</param>
    private static void WriteIcon(string path, (int Size, byte[] Png)[] frames)
    {
        const int directoryHeaderSize = 6;
        const int directoryEntrySize = 16;
        var imageOffset = directoryHeaderSize + directoryEntrySize * frames.Length;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0); // 予約領域
        writer.Write((ushort)1); // ICO形式
        writer.Write((ushort)frames.Length);
        foreach (var frame in frames)
        {
            writer.Write((byte)(frame.Size == 256 ? 0 : frame.Size));
            writer.Write((byte)(frame.Size == 256 ? 0 : frame.Size));
            writer.Write((byte)0); // パレット未使用
            writer.Write((byte)0); // 予約領域
            writer.Write((ushort)1); // 色プレーン数
            writer.Write((ushort)32); // RGBA相当の色深度
            writer.Write((uint)frame.Png.Length);
            writer.Write((uint)imageOffset);
            imageOffset += frame.Png.Length;
        }
        foreach (var frame in frames) writer.Write(frame.Png);
    }

    /// <summary>描画用の不変色ブラシを作る。</summary>
    private static SolidColorBrush Brush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
