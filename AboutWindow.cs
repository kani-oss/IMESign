using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace IMESign;

/// <summary>確定している製品情報とVersion 1.0の対応範囲を表示する専用画面。</summary>
internal sealed class AboutWindow : Window
{
    /// <summary>アセンブリのバージョン情報を読み、説明文と閉じる操作を配置する。</summary>
    public AboutWindow()
    {
        Title = "IMESign について";
        Icon = AppIconProvider.LoadWindowIcon();
        Width = 560;
        Height = 610;
        MinWidth = 500;
        MinHeight = 500;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // 表示名やバージョンは固定値を重複させず、実行アセンブリの製品メタデータから得る。
        var assembly = Assembly.GetEntryAssembly() ?? typeof(App).Assembly;
        var version = assembly.GetName().Version?.ToString(3) ?? "不明";
        var content = new StackPanel { Margin = new Thickness(22) };
        content.Children.Add(new System.Windows.Controls.Image
        {
            Source = AppIconProvider.LoadWindowIcon(),
            Width = 64,
            Height = 64,
            Stretch = System.Windows.Media.Stretch.Uniform,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        });
        content.Children.Add(new TextBlock
        {
            Text = $"IMESign  {version}",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14)
        });

        var description = new TextBlock
        {
            Text = "日本語入力のIME状態を、入力欄へのフォーカスやIME切替時に短時間表示するWindows常駐アプリです。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        content.Children.Add(description);
        content.Children.Add(Section("主な機能",
            "・IME ON/OFFを画像で一時表示\n・表示サイズ・時間・表示契機の設定\n・状態別の標準画像またはユーザー画像の選択\n・Windowsサインイン時の自動起動設定"));
        content.Children.Add(Section("対応OS・IME",
            "Windows 11およびMicrosoft IMEをVersion 1.0の対象とします。状態を正確に取得できない場合は誤表示を避けるため表示しません。"));
        content.Children.Add(Section("アプリケーション対応と制約",
            "Windowsメモ帳、Google Chrome、Visual Studio Codeで動作を確認しています。アプリケーションによってIME状態や入力欄の情報を取得できず、動作しない、または動作がおかしい場合があります。OpenOffice Calc固有のセル選択・編集判定は対象外です。Microsoft ExcelとWordは実機未検証です."));
        content.Children.Add(Section("開発技術", "C# / .NET 10 / WPF / Windows Forms"));
        content.Children.Add(Section("ライセンス・公開先", "MITライセンス採用方針（著作権者表記・画像権利は確認中）\nGitHub公開先：未設定"));

        var close = new System.Windows.Controls.Button
        {
            Content = "閉じる",
            IsCancel = true,
            MinWidth = 90,
            Padding = new Thickness(14, 5, 14, 5),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        close.Click += (_, _) => Close();
        content.Children.Add(close);
        Content = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    /// <summary>小見出しと折り返し説明文からなる読みやすい情報ブロックを作る。</summary>
    /// <param name="title">ブロックの見出し。</param>
    /// <param name="body">表示する説明文。</param>
    /// <returns>About画面へ追加できる縦並びのUI要素。</returns>
    private static StackPanel Section(string title, string body)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        group.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            Foreground = System.Windows.SystemColors.ControlTextBrush
        });
        group.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap });
        return group;
    }
}
