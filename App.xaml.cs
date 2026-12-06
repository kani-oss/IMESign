using System.Threading;
using System.Windows;
using System.Windows.Forms;
using Microsoft.Win32;
using System.IO;
using WpfApplication = System.Windows.Application;

namespace IMESign;

/// <summary>アプリ全体の起動、トレイ常駐、設定確定、終了時の資源解放を統括する。</summary>
public partial class App : WpfApplication, IDisposable
{
    // アプリの寿命を越えて保持するリソース。終了時に各所有元をDisposeしてイベント・OS資源を解放する。
    private Mutex? _singleInstance;
    private NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _applicationTrayIcon;
    private ToolStripMenuItem? _enabledMenu;
    private ContextMenuStrip? _trayMenu;
    private ImeMonitor? _monitor;
    private IndicatorWindow? _indicator;
    private AppSettings? _settings;
    private bool _resourcesDisposed;

    /// <summary>単一起動を確保して設定をロードし、IME監視とトレイメニューを起動する。</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if IMESIGN_ENABLE_DIAGNOSTICS
        // MSBuildプロパティを明示した開発者ビルドだけで詳細ログを有効にし、通常利用では記録しない。
        DiagnosticLog.Enable();
#endif
        DiagnosticLog.Write("APP_START", "Started=true");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        _singleInstance = new Mutex(true, "IMESign.SingleInstance", out var created);
        if (!created)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            _settings = AppSettings.Load();
        }
        catch (InvalidDataException)
        {
            System.Windows.MessageBox.Show(
                "保存済み設定を読み込めず、バックアップからも復元できませんでした。設定ファイルは変更していません。",
                "IMESign", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        DiagnosticLog.Write("SETTINGS_LOADED",
            $"Enabled={_settings.Enabled} ShowOnImeChange={_settings.ShowOnImeChange} ShowOnTextFocus={_settings.ShowOnTextFocus} ShowOnWindowChange={_settings.ShowOnWindowChange} OnCustomConfigured={!string.IsNullOrWhiteSpace(_settings.OnImagePath)} OffCustomConfigured={!string.IsNullOrWhiteSpace(_settings.OffImagePath)}");
        _indicator = new IndicatorWindow();
        _monitor = new ImeMonitor(new ImeStateReader(), _indicator, _settings);
        _monitor.Start();

        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("設定", null, (_, _) => OpenSettings());
        _enabledMenu = new ToolStripMenuItem("表示機能の有効・無効") { CheckOnClick = true, Checked = _settings.Enabled };
        _enabledMenu.Click += OnEnabledMenuClicked;
        _trayMenu.Items.Add(_enabledMenu);
        _trayMenu.Items.Add("IMESignについて", null, (_, _) => new AboutWindow().ShowDialog());
        _trayMenu.Items.Add("終了", null, (_, _) => Shutdown());
        _applicationTrayIcon = AppIconProvider.LoadTrayIcon();
        _trayIcon = new NotifyIcon
        {
            Text = "IMESign",
            Icon = _applicationTrayIcon,
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        DiagnosticLog.Write("TRAY_READY", "NotifyIconVisible=true");
    }

    /// <summary>UIスレッド例外を個人情報を含まない型名だけで記録する。</summary>
    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e) =>
        DiagnosticLog.WriteException("DISPATCHER_UNHANDLED_EXCEPTION", e.Exception);

    /// <summary>UI外の未処理例外を記録し、終了予定かを付記する。</summary>
    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        DiagnosticLog.Write("APPDOMAIN_UNHANDLED_EXCEPTION", $"Exception={e.ExceptionObject?.GetType().Name ?? "Unknown"} IsTerminating={e.IsTerminating}");

    /// <summary>設定編集をモーダル表示し、保存確定後だけトレイ項目を同期する。</summary>
    private void OpenSettings()
    {
        if (_settings is null) return;
        var dialog = new SettingsWindow(_settings, TrySaveSettings);
        if (dialog.ShowDialog() != true) return;
        if (_enabledMenu is not null) _enabledMenu.Checked = _settings.Enabled;
    }

    /// <summary>トレイの表示切替を下書き保存し、成功時だけ実行中設定へ反映する。</summary>
    /// <param name="sender">クリックされたチェック付きメニュー。</param>
    /// <param name="e">クリックイベント情報。IME処理には使わない。</param>
    private void OnEnabledMenuClicked(object? sender, EventArgs e)
    {
        if (_settings is null || _monitor is null || _enabledMenu is null) return;

        // CheckOnClickはClickイベント前に表示を反転するため、まず保存済み状態へ戻す。
        // 下書き保存に失敗した場合もメニュー表示と実行中状態が食い違わない。
        var requestedValue = _enabledMenu.Checked;
        _enabledMenu.Checked = _settings.Enabled;
        var draft = CopySettings(_settings);
        draft.Enabled = requestedValue;
        var result = TrySaveSettings(draft);
        if (!result.Succeeded)
        {
            ShowCommitFailure(result);
            return;
        }

        CopySettingsTo(draft, _settings);
        _monitor.Enabled = requestedValue;
        _enabledMenu.Checked = requestedValue;
    }

    /// <summary>
    /// 必要ならWindows起動登録を先に変更し、その後JSON設定を保存する。
    /// 後段の保存失敗時にはレジストリ値を元へ戻し、画面・保存値・起動状態のずれを防ぐ。
    /// </summary>
    /// <param name="settings">保存対象。設定画面またはトレイ操作の独立した下書き。</param>
    /// <returns>設定ファイルと必要な起動登録の両方の成否。</returns>
    private SettingsCommitResult TrySaveSettings(AppSettings settings)
    {
        var startupChanged = _settings is not null && _settings.RunAtStartup != settings.RunAtStartup;
        StartupRegistrationSnapshot? previousRegistration = null;
        if (startupChanged)
        {
            try
            {
                previousRegistration = ReadStartupRegistration();
            }
            catch (Exception ex) when (IsRegistrationException(ex))
            {
                DiagnosticLog.Write("STARTUP_REGISTRATION_READ_FAILED", $"Exception={ex.GetType().Name}");
                return SettingsCommitResult.StartupRegistrationFailed(ex);
            }
        }

        Action? applyStartup = startupChanged ? () => SetStartupRegistration(settings.RunAtStartup) : null;
        Action? rollbackStartup = startupChanged && previousRegistration is not null
            ? () => RestoreStartupRegistration(previousRegistration)
            : null;
        var result = SettingsCommitCoordinator.Commit(applyStartup, settings.Save, rollbackStartup);
        if (!result.Succeeded)
            DiagnosticLog.Write("SETTINGS_COMMIT_FAILED",
                $"Failure={result.Failure} SettingsPersisted={result.SettingsPersisted} StartupRollbackSucceeded={result.StartupRollbackSucceeded} Exception={result.ExceptionType ?? "None"}");
        return result;
    }

    /// <summary>現在のユーザーのRunキーからIMESign値の有無・値・型を退避する。</summary>
    /// <returns>後続保存に失敗したとき、登録状態を元へ戻すためのスナップショット。</returns>
    private static StartupRegistrationSnapshot ReadStartupRegistration()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: false);
        var exists = key?.GetValueNames().Contains("IMESign", StringComparer.OrdinalIgnoreCase) == true;
        if (!exists || key is null)
            return new(false, null, RegistryValueKind.None);
        var kind = key.GetValueKind("IMESign");
        var value = key.GetValue("IMESign", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new(true, value, kind);
    }

    /// <summary>要求された自動起動状態を現在の実行ファイルのパスで登録・解除する。</summary>
    /// <param name="enabled">trueならRun値を登録し、falseならIMESign値を削除する。</param>
    private static void SetStartupRegistration(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath)
            ?? throw new UnauthorizedAccessException("Windows起動登録キーを開けません。");
        if (enabled)
        {
            var path = Environment.ProcessPath
                ?? throw new InvalidOperationException("実行ファイルのパスを取得できません。");
            key.SetValue("IMESign", $"\"{path}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("IMESign", throwOnMissingValue: false);
        }
    }

    /// <summary>設定ファイル保存失敗後、Runキーの登録値を取得時の状態へ戻す。</summary>
    /// <param name="snapshot">保存開始前に読み取った登録値の有無・データ・種類。</param>
    private static void RestoreStartupRegistration(StartupRegistrationSnapshot snapshot)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath)
            ?? throw new UnauthorizedAccessException("Windows起動登録キーを復元できません。");
        if (snapshot.Exists)
            key.SetValue("IMESign", snapshot.Value!, snapshot.Kind);
        else
            key.DeleteValue("IMESign", throwOnMissingValue: false);
    }

    /// <summary>レジストリ操作で想定されるアクセス・形式上の例外だけを分類する。</summary>
    private static bool IsRegistrationException(Exception exception) => exception is IOException
        or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException
        or NotSupportedException or InvalidOperationException;

    /// <summary>保存失敗の段階と補償状況を設定画面またはトレイ操作へ知らせる。</summary>
    /// <param name="result">保存処理が返した段階別結果。</param>
    private static void ShowCommitFailure(SettingsCommitResult result) =>
        System.Windows.MessageBox.Show(result.ToUserMessage(), "IMESign", MessageBoxButton.OK, MessageBoxImage.Error);

    /// <summary>設定ダイアログ用の値コピーを作り、画面操作中の確定値を保護する。</summary>
    private static AppSettings CopySettings(AppSettings source) => new()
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

    /// <summary>保存成功後だけ、候補値を実行中の共有設定へ一括反映する。</summary>
    private static void CopySettingsTo(AppSettings source, AppSettings target)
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

    /// <summary>現在のユーザーだけに適用するWindowsサインイン時起動用Runキーの相対パス。</summary>
    private const string StartupRegistryPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";

    /// <summary>補償ロールバックで値の有無・データ・型を正確に戻すための一時スナップショット。</summary>
    /// <param name="Exists">IMESign値が登録されていたか。</param>
    /// <param name="Value">登録値の元データ。存在しなければnull。</param>
    /// <param name="Kind">元のレジストリ値型。値がなければNone。</param>
    private sealed record StartupRegistrationSnapshot(bool Exists, object? Value, RegistryValueKind Kind);

    /// <summary>監視フック、トレイアイコン、Mutexを解放して終了する。</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        DiagnosticLog.Write("APP_EXIT", "Shutdown=true");
#if IMESIGN_ENABLE_DIAGNOSTICS
        _indicator?.StopDiagnostics();
#endif
        Dispose();
        DiagnosticLog.Shutdown();
        base.OnExit(e);
    }

    /// <summary>WPF終了時に停止可能な監視、トレイUI、アイコン、Mutexを一度だけ解放する。</summary>
    public void Dispose()
    {
        if (_resourcesDisposed) return;
        _resourcesDisposed = true;
        _monitor?.Dispose();
        _trayIcon?.Dispose();
        // ToolStripMenuItemはContextMenuStripの子だが、Appも参照を保持するため両方の寿命を明示する。
        _enabledMenu?.Dispose();
        _trayMenu?.Dispose();
        _applicationTrayIcon?.Dispose();
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        GC.SuppressFinalize(this);
    }
}
