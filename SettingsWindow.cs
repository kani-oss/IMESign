using System.IO;
using System.Windows;
using System.Windows.Controls;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfButton = System.Windows.Controls.Button;

namespace IMESign;

/// <summary>
/// IMESignの設定編集画面。編集中はドラフトだけを変更し、保存が成功したときだけ
/// 実行中アプリの設定オブジェクトへ反映する。閉じる操作とキャンセルでは何も確定しない。
/// </summary>
internal sealed class SettingsWindow : Window
{
    private const string StandardImageLabel = "\u6a19\u6e96\u753b\u50cf\u3092\u4f7f\u7528";
    private readonly AppSettings _settings;
    private readonly AppSettings _draft;
    private readonly Func<AppSettings, SettingsCommitResult>? _persistDraft;
    // 以下は画面部品。確定設定ではなく、操作中の値は必ず_draftへ取り込んでから保存する。
    private readonly WpfComboBox _size = new();
    private readonly WpfComboBox _duration = new();
    private readonly WpfCheckBox _ime = new() { Content = "IME\u306e\u5207\u66ff\u6642\u306b\u8868\u793a" };
    private readonly WpfCheckBox _focus = new() { Content = "\u30c6\u30ad\u30b9\u30c8\u5165\u529b\u6b04\u3078\u306e\u30d5\u30a9\u30fc\u30ab\u30b9\u6642\u306b\u8868\u793a" };
    private readonly WpfCheckBox _window = new() { Content = "\u30a2\u30af\u30c6\u30a3\u30d6\u30a6\u30a3\u30f3\u30c9\u30a6\u306e\u5207\u66ff\u6642\u306b\u8868\u793a" };
    private readonly WpfCheckBox _startup = new() { Content = "Windows\u8d77\u52d5\u6642\u306b\u5b9f\u884c" };
    private readonly WpfTextBox _onImage = new();
    private readonly WpfTextBox _offImage = new();
    /// <summary>直近の保存結果。失敗時に、保存段階ごとの説明を利用者へ表示する。</summary>
    internal SettingsCommitResult LastCommitResult { get; private set; } = SettingsCommitResult.Success();

    /// <summary>
    /// 設定画面を作成する。
    /// </summary>
    /// <param name="settings">保存済み設定と実行中アプリが共有している確定済み設定。</param>
    /// <param name="persistDraft">ドラフトのファイル保存と必要な起動登録を行い、段階別結果を返す処理。</param>
    public SettingsWindow(AppSettings settings, Func<AppSettings, SettingsCommitResult>? persistDraft = null)
    {
        _settings = settings;
        _draft = Copy(settings);
        _persistDraft = persistDraft;
        Title = "IMESign \u8a2d\u5b9a";
        Icon = AppIconProvider.LoadWindowIcon();
        Width = 520;
        Height = 550;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = BuildContent();
        LoadValues();
    }

    /// <summary>表示・画像・起動設定と保存、キャンセル、プレビュー操作を画面へ配置する。</summary>
    private StackPanel BuildContent()
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "\u8868\u793a", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        _size.ItemsSource = new[]
        {
            new SizeOption("\u6975\u5c0f\uff0816 DIP\uff09", 16),
            new SizeOption("\u5c0f\uff0832 DIP\uff09", 32),
            new SizeOption("\u4e2d\uff0848 DIP\uff09", 48),
            new SizeOption("\u5927\uff0864 DIP\uff09", 64)
        };
        _size.DisplayMemberPath = nameof(SizeOption.Label);
        _size.SelectedValuePath = nameof(SizeOption.Value);
        _size.Width = 165;
        panel.Children.Add(LabeledControl("\u30b5\u30a4\u30ba", _size));
        panel.Children.Add(LabeledCombo("\u8868\u793a\u6642\u9593\uff08\u79d2\uff09", _duration, "0.5", "1", "2"));
        panel.Children.Add(_ime);
        panel.Children.Add(_focus);
        panel.Children.Add(_window);
        panel.Children.Add(_startup);
        panel.Children.Add(new TextBlock { Text = "IME ON\u753b\u50cf\uff08PNG\uff09", Margin = new Thickness(0, 12, 0, 3) });
        panel.Children.Add(ImageRow(_onImage));
        panel.Children.Add(new TextBlock { Text = "IME OFF\u753b\u50cf\uff08PNG\uff09", Margin = new Thickness(0, 8, 0, 3) });
        panel.Children.Add(ImageRow(_offImage));

        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        buttons.Children.Add(CreatePreviewButton(ImeState.On, "ON\u30d7\u30ec\u30d3\u30e5\u30fc"));
        buttons.Children.Add(CreatePreviewButton(ImeState.Off, "OFF\u30d7\u30ec\u30d3\u30e5\u30fc"));

        var reset = new WpfButton { Content = "\u521d\u671f\u8a2d\u5b9a", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 5, 10, 5) };
        reset.Click += (_, _) => ResetDraft();
        buttons.Children.Add(reset);

        var cancel = new WpfButton { Content = "\u30ad\u30e3\u30f3\u30bb\u30eb", IsCancel = true, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 5, 10, 5) };
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(cancel);

        var save = new WpfButton { Content = "\u4fdd\u5b58", IsDefault = true, Padding = new Thickness(14, 5, 14, 5) };
        save.Click += (_, _) =>
        {
            if (TryCommitDraft())
            {
                DialogResult = true;
                return;
            }
            System.Windows.MessageBox.Show(LastCommitResult.ToUserMessage(), Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        };
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        return panel;
    }

    /// <summary>確定済み設定を変えずに、ドラフトだけを初期値へ戻す。</summary>
    internal void ResetDraft()
    {
        _draft.RestoreDefaults();
        LoadValues();
    }

    /// <summary>
    /// 画面の値をドラフトへ読み込み、保存処理の成功後だけ実行中設定へコピーする。
    /// 保存に失敗した場合はfalseを返し、画面と確定済み設定を維持する。
    /// </summary>
    internal bool TryCommitDraft()
    {
        ReadValues();
        try
        {
            LastCommitResult = _persistDraft is null
                ? SettingsCommitCoordinator.Commit(null, _draft.Save, null)
                : _persistDraft(_draft);
            if (!LastCommitResult.Succeeded) return false;
            CopyTo(_draft, _settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            DiagnosticLog.Write("SETTINGS_DIALOG_SAVE_FAILED", $"Exception={ex.GetType().Name}");
            LastCommitResult = SettingsCommitResult.PersistenceFailed(ex, rollbackSucceeded: true);
            return false;
        }
    }

    /// <summary>プレビューを作る。画面の未保存値はドラフトに残すが確定設定へは反映しない。</summary>
    private WpfButton CreatePreviewButton(ImeState state, string label)
    {
        var button = new WpfButton { Content = label, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 5, 8, 5) };
        button.Click += (_, _) =>
        {
            ReadValues();
            new IndicatorWindow(closeAfterHide: true).ShowState(state, Copy(_draft), "SettingsPreview");
        };
        return button;
    }

    /// <summary>ラベルと入力コントロールを横一列に配置する。</summary>
    private static DockPanel LabeledControl(string label, System.Windows.Controls.Control control)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 5) };
        row.Children.Add(new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(control);
        return row;
    }

    /// <summary>文字列選択肢を持つ設定項目を作る。</summary>
    private static DockPanel LabeledCombo(string label, WpfComboBox combo, params string[] values)
    {
        combo.ItemsSource = values;
        combo.Width = 105;
        return LabeledControl(label, combo);
    }

    /// <summary>現在の画像選択を表示し、PNGファイル選択ダイアログを提供する。</summary>
    private static DockPanel ImageRow(WpfTextBox pathBox)
    {
        pathBox.IsReadOnly = true;
        var row = new DockPanel();
        var button = new WpfButton { Content = "\u9078\u629e...", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3) };
        button.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "PNG (*.png)|*.png", CheckFileExists = true };
            if (picker.ShowDialog() == true) pathBox.Text = picker.FileName;
        };
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(pathBox);
        return row;
    }

    /// <summary>下書きの現在値を各画面コントロールへ表示する。</summary>
    private void LoadValues()
    {
        _size.SelectedValue = _draft.Size;
        _duration.SelectedItem = _draft.DurationSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        _ime.IsChecked = _draft.ShowOnImeChange;
        _focus.IsChecked = _draft.ShowOnTextFocus;
        _window.IsChecked = _draft.ShowOnWindowChange;
        _startup.IsChecked = _draft.RunAtStartup;
        _onImage.Text = _draft.OnImagePath ?? StandardImageLabel;
        _offImage.Text = _draft.OffImagePath ?? StandardImageLabel;
    }

    /// <summary>画面値を範囲検証しながら下書きモデルへ転記する。</summary>
    private void ReadValues()
    {
        if (_size.SelectedValue is int size && size is 16 or 32 or 48 or 64) _draft.Size = size;
        if (double.TryParse(_duration.SelectedItem?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var duration)
            && duration is .5 or 1 or 2)
            _draft.DurationSeconds = duration;
        _draft.ShowOnImeChange = _ime.IsChecked == true;
        _draft.ShowOnTextFocus = _focus.IsChecked == true;
        _draft.ShowOnWindowChange = _window.IsChecked == true;
        _draft.RunAtStartup = _startup.IsChecked == true;
        _draft.OnImagePath = ToImagePath(_onImage.Text);
        _draft.OffImagePath = ToImagePath(_offImage.Text);
    }

    /// <summary>標準画像の表示文言をnullに戻し、カスタムパスだけを設定値として返す。</summary>
    private static string? ToImagePath(string value) =>
        string.IsNullOrWhiteSpace(value) || value == StandardImageLabel ? null : value;

    /// <summary>設定の編集中に他の値へ副作用を与えないため、値を複製する。</summary>
    private static AppSettings Copy(AppSettings source) => new()
    {
        Enabled = source.Enabled,
        Size = source.Size,
        DurationSeconds = source.DurationSeconds,
        ShowOnImeChange = source.ShowOnImeChange,
        ShowOnTextFocus = source.ShowOnTextFocus,
        ShowOnWindowChange = source.ShowOnWindowChange,
        RunAtStartup = source.RunAtStartup,
        OnImagePath = source.OnImagePath,
        OffImagePath = source.OffImagePath
    };

    /// <summary>保存済みドラフトを、実行中アプリが参照する確定済み設定へ反映する。</summary>
    private static void CopyTo(AppSettings source, AppSettings target)
    {
        target.Enabled = source.Enabled;
        target.Size = source.Size;
        target.DurationSeconds = source.DurationSeconds;
        target.ShowOnImeChange = source.ShowOnImeChange;
        target.ShowOnTextFocus = source.ShowOnTextFocus;
        target.ShowOnWindowChange = source.ShowOnWindowChange;
        target.RunAtStartup = source.RunAtStartup;
        target.OnImagePath = source.OnImagePath;
        target.OffImagePath = source.OffImagePath;
    }

    /// <summary>サイズ選択肢の表示名と保存するDIP値をまとめる。</summary>
    private sealed record SizeOption(string Label, int Value);
}
