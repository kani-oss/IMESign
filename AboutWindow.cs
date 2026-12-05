using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;

namespace IMESign;

/// <summary>確定している製品情報とVersion 1.0の対応範囲を表示する専用画面。</summary>
internal sealed class AboutWindow : Window
{
    /// <summary>About画面から案内するプロジェクトの確定済み公開先。</summary>
    private const string RepositoryUrl = "https://github.com/kani-oss/IMESign";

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
            "動作しない、または動作がおかしいアプリケーションがある可能性があります。Microsoft Office製品は実機未検証です."));
        content.Children.Add(Section("開発技術", "C# / .NET 10 / WPF / Windows Forms"));
        var repositoryLink = new Hyperlink(new Run(RepositoryUrl))
        {
            NavigateUri = new Uri(RepositoryUrl, UriKind.Absolute)
        };
        repositoryLink.RequestNavigate += OpenRepository;
        var licenseDetails = new TextBlock { TextWrapping = TextWrapping.Wrap };
        licenseDetails.Inlines.Add(new Run("MIT License / Copyright (c) 2026 kani-oss\nソースコード・同梱PNG・アプリアイコンに適用\nGitHub公開先："));
        licenseDetails.Inlines.Add(repositoryLink);
        content.Children.Add(Section("ライセンス・公開先", licenseDetails));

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
        var description = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap };
        return Section(title, description);
    }

    /// <summary>小見出しと既存のリッチテキスト要素を一つの説明ブロックにまとめる。</summary>
    /// <param name="title">ブロックの見出し。</param>
    /// <param name="body">折り返しやリンクを含めて表示する本文。</param>
    /// <returns>About画面へ追加できる縦並びのUI要素。</returns>
    private static StackPanel Section(string title, TextBlock body)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        group.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            Foreground = System.Windows.SystemColors.ControlTextBrush
        });
        group.Children.Add(body);
        return group;
    }

    /// <summary>リンク操作を既定ブラウザーへ渡し、関連付け失敗をAbout画面内で通知する。</summary>
    /// <param name="sender">RequestNavigateイベントを発生させたリンク。</param>
    /// <param name="eventArgs">開く対象URIとWPFナビゲーション状態。</param>
    private static void OpenRepository(object? sender, RequestNavigateEventArgs eventArgs)
    {
        // WPF内のページ遷移として処理させず、OSのURL関連付けを使って既定ブラウザーを開く。
        eventArgs.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(eventArgs.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // ブラウザーの関連付けがない環境でも、About画面の操作だけを失敗させる。
            System.Windows.MessageBox.Show("既定のブラウザーで公開先を開けませんでした。\n" + RepositoryUrl,
                "IMESign について", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
