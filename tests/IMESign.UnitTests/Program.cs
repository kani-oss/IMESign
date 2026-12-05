using IMESign;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace IMESign.UnitTests;

/// <summary>外部テストフレームワークに依存せず、IME取得・設定・表示判定の回帰を検証する。</summary>
internal static class Program
{
    /// <summary>ICOの解像度検証に用いる不変の期待値。テストごとに配列を再確保しない。</summary>
    private static readonly int[] ExpectedIconSizes = [16, 24, 32, 48, 64, 128, 256];

    /// <summary>登録済みケースを実行し、失敗数をプロセス終了コードへ反映する。</summary>
    [STAThread]
    private static int Main()
    {
        _ = new Application();
        var tests = new (string Name, Action Run)[]
        {
            ("zero target window is unavailable without native calls", ZeroTargetWindow),
            ("missing default IME window is unavailable", MissingDefaultImeWindow),
            ("response zero means OFF", ResponseZeroMeansOff),
            ("response one means ON", ResponseOneMeansOn),
            ("unexpected response is unavailable", UnexpectedResponse),
            ("timeout is distinct", TimeoutIsDistinct),
            ("message failure retains Win32 error", MessageFailureRetainsError),
            ("default window exception is contained", DefaultWindowExceptionIsContained),
            ("message exception is contained", MessageExceptionIsContained),
            ("embedded IME ON PNG matches selected source image", EmbeddedOnImageIsValid),
            ("embedded IME OFF PNG matches selected source image", EmbeddedOffImageIsValid),
            ("application icon contains multiple useful resolutions", ApplicationIconContainsMultipleResolutions),
            ("application icon loads for the tray", TrayIconResourceLoads),
            ("about window shows project version and constraints", AboutWindowShowsVersionAndConstraints),
            ("missing custom image falls back to embedded PNG", MissingCustomImageFallsBack),
            ("invalid custom image falls back to embedded PNG", InvalidCustomImageFallsBack),
            ("first-run settings select embedded standard images", FirstRunSettingsUseStandardImages),
            ("existing non-default size and duration survive loading", ExistingDisplayDefaultsArePreserved),
            ("unset custom image shows standard image label", UnsetImageShowsStandardLabel),
            ("configured custom image is preserved in settings", CustomImageSettingIsPreserved),
            ("cancelled settings draft does not change committed settings", CancelledSettingsDraftIsDiscarded),
            ("saved settings draft updates app and persisted settings", SavedSettingsDraftIsCommitted),
            ("failed settings save leaves committed settings unchanged", FailedSettingsSaveDoesNotCommit),
            ("startup registration failure prevents settings persistence", StartupRegistrationFailureDoesNotSave),
            ("settings save failure restores startup registration", SettingsSaveFailureRestoresStartupRegistration),
            ("startup rollback failure is surfaced distinctly", StartupRollbackFailureIsReported),
            ("settings dialog keeps draft uncommitted when startup registration fails", SettingsDialogStartupFailureDoesNotCommit),
            ("reset selects standard image without modifying custom file", ResetDoesNotModifyCustomImage),
            ("settings survive a save and reload", SettingsRoundTrip),
            ("corrupt settings recover from last valid backup", SettingsRecoverFromBackup),
            ("unrecoverable settings are not silently reset", UnrecoverableSettingsArePreserved),
            ("explicit reset removes saved settings and backup", ExplicitResetRemovesPersistedValues),
            ("automation focus is preferred when in foreground root", AutomationFocusIsSelected),
            ("GUI focus handles input fields without UI Automation HWND", GuiFocusIsUsedWhenAutomationHandleIsMissing),
            ("recent focus event is fallback only in the foreground root", RecentFocusEventIsUsed),
            ("stale or foreign focus is rejected", StaleOrForeignFocusIsRejected),
            ("editable UIA controls and live caret identify text input", EditableFocusSignalsAreAccepted),
            ("buttons and navigation without a caret are not text input", NonTextFocusIsRejected),
            ("custom editor focus without UIA edit pattern can be recognized", CustomEditorFocusIsRecognized),
            ("UIA request returns without waiting for a delayed provider", AutomationRequestDoesNotBlockCaller),
            ("a timed-out UIA call stays single-flight and coalesces pending requests", AutomationTimeoutStaysSingleFlight),
            ("UIA provider exceptions become unavailable results", AutomationProviderExceptionIsContained),
            ("UIA shutdown does not wait for an in-flight provider", AutomationShutdownDoesNotWait),
            ("old UIA results are rejected by request, focus generation, and window", StaleAutomationResultsAreRejected),
            ("spreadsheet cell selection differs from cell editing", SpreadsheetCellSelectionIsSuppressed),
            ("text document needs writable TextPattern and keyboard focus", DocumentRequiresWritableTextPattern),
            ("non-input focus and unknown IME state never request a popup", PopupPolicySuppressesNonInputActions),
            ("taskbar and transient menu surfaces cannot trigger window-change popups", TaskbarActivationIsSuppressed),
            ("diagnostic log continues after bounded rotation", DiagnosticLogRotatesAndContinues),
            ("text input focus and IME transitions still request a popup", PopupPolicyKeepsRequiredInputTriggers),
            ("IME popup content is the PNG image without a backplate", PopupUsesRawImageContent)
        };

        var failures = 0;
        foreach (var test in tests)
        {
            try
            {
                test.Run();
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
            }
        }

        Console.WriteLine($"{tests.Length - failures}/{tests.Length} passed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>HWNDがないとき、Windows APIを呼ばず取得不可を返すことを検証する。</summary>
    private static void ZeroTargetWindow()
    {
        var api = new FakeImeWindowApi();
        var result = new ImeStateReader(api).Read(IntPtr.Zero);
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.NoTargetWindow, result.Failure);
        Equal(0, api.GetWindowCalls);
        Equal(0, api.SendCalls);
    }

    /// <summary>既定IMEウィンドウがない場合をOFFと混同しないことを検証する。</summary>
    private static void MissingDefaultImeWindow()
    {
        var api = new FakeImeWindowApi { DefaultImeWindow = IntPtr.Zero };
        var result = new ImeStateReader(api).Read(new IntPtr(10));
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.NoDefaultImeWindow, result.Failure);
        Equal(0, api.SendCalls);
    }

    /// <summary>WM_IME_CONTROLの成功応答0をIME OFFと解釈する。</summary>
    private static void ResponseZeroMeansOff()
    {
        var result = Read(new NativeMessageResponse(true, IntPtr.Zero, 0));
        Equal(ImeState.Off, result.State);
        Equal(ImeStateFailure.None, result.Failure);
        Equal(0L, result.RawResponse);
    }

    /// <summary>WM_IME_CONTROLの成功応答1をIME ONと解釈する。</summary>
    private static void ResponseOneMeansOn()
    {
        var result = Read(new NativeMessageResponse(true, new IntPtr(1), 0));
        Equal(ImeState.On, result.State);
        Equal(ImeStateFailure.None, result.Failure);
        Equal(1L, result.RawResponse);
    }

    /// <summary>0/1以外の応答を推測せずUnknownへ分類する。</summary>
    private static void UnexpectedResponse()
    {
        var result = Read(new NativeMessageResponse(true, new IntPtr(7), 0));
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.UnexpectedResponse, result.Failure);
        Equal(7L, result.RawResponse);
    }

    /// <summary>応答待ちのタイムアウトを他のAPI失敗と区別する。</summary>
    private static void TimeoutIsDistinct()
    {
        var result = Read(new NativeMessageResponse(false, IntPtr.Zero, WindowsImeWindowApi.ErrorTimeout));
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.Timeout, result.Failure);
        Equal(WindowsImeWindowApi.ErrorTimeout, result.NativeErrorCode);
    }

    /// <summary>メッセージ送信失敗時にWin32エラーを結果へ残す。</summary>
    private static void MessageFailureRetainsError()
    {
        var result = Read(new NativeMessageResponse(false, IntPtr.Zero, 5));
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.MessageFailed, result.Failure);
        Equal(5, result.NativeErrorCode);
    }

    /// <summary>既定IME窓取得APIの例外がアプリ外へ漏れないことを検証する。</summary>
    private static void DefaultWindowExceptionIsContained()
    {
        var api = new FakeImeWindowApi { GetWindowException = new InvalidOperationException() };
        var result = new ImeStateReader(api).Read(new IntPtr(10));
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.NativeException, result.Failure);
        Equal(nameof(InvalidOperationException), result.ExceptionType);
        Equal(0, api.SendCalls);
    }

    /// <summary>IME問い合わせAPIの例外をUnknown結果として処理する。</summary>
    private static void MessageExceptionIsContained()
    {
        var api = new FakeImeWindowApi { SendException = new DllNotFoundException() };
        var result = new ImeStateReader(api).Read(new IntPtr(10));
        Equal(ImeState.Unknown, result.State);
        Equal(ImeStateFailure.NativeException, result.Failure);
        Equal(nameof(DllNotFoundException), result.ExceptionType);
    }

    /// <summary>IME ONの埋め込みPNGが採用済み標準画像と一致する。</summary>
    private static void EmbeddedOnImageIsValid() => ValidateEmbeddedImage(ImeState.On);

    /// <summary>IME OFFの埋め込みPNGが採用済み標準画像と一致する。</summary>
    private static void EmbeddedOffImageIsValid() => ValidateEmbeddedImage(ImeState.Off);

    /// <summary>ICOヘッダーに複数のPNG解像度が含まれ、Windows用形式として正しい。</summary>
    private static void ApplicationIconContainsMultipleResolutions()
    {
        var path = Path.Combine(FindRepositoryRoot(), "Assets", "IMESign.ico");
        using var reader = new BinaryReader(File.OpenRead(path));
        Equal((ushort)0, reader.ReadUInt16());
        Equal((ushort)1, reader.ReadUInt16());
        var count = reader.ReadUInt16();
        var dimensions = new List<int>();
        for (var index = 0; index < count; index++)
        {
            var width = reader.ReadByte();
            var height = reader.ReadByte();
            _ = reader.ReadBytes(2); // パレット数と予約バイト
            _ = reader.ReadUInt16(); // プレーン数
            _ = reader.ReadUInt16(); // 色深度
            var byteCount = reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            dimensions.Add(width == 0 ? 256 : width);
            Equal(width, height);
            True(offset + byteCount <= reader.BaseStream.Length, "each image entry must fit inside the ICO file");
        }
        True(ExpectedIconSizes.All(dimensions.Contains),
            "ICO should include the declared tray, window and high-DPI sizes");
    }

    /// <summary>埋め込みICOからNotifyIconが所有可能な独立Iconを読み込めることを検証する。</summary>
    private static void TrayIconResourceLoads()
    {
        using var icon = AppIconProvider.LoadTrayIcon();
        using var bitmap = icon.ToBitmap();
        True(bitmap.Width >= 16 && bitmap.Height >= 16, "tray icon should contain a usable raster frame");
    }

    /// <summary>About画面に版番号、互換性制約、MITライセンスの適用範囲が含まれることを検証する。</summary>
    private static void AboutWindowShowsVersionAndConstraints()
    {
        var window = new AboutWindow();
        Equal("1.0.0", typeof(App).Assembly.GetName().Version?.ToString(3));
        var text = FindText((DependencyObject)window.Content!);
        True(text.Contains("動作しない、または動作がおかしいアプリケーションがある可能性があります", StringComparison.Ordinal), "application compatibility constraints should be explained");
        True(text.Contains("未検証", StringComparison.Ordinal), "unverified Office support should be labeled");
        True(text.Contains("MIT License / Copyright (c) 2026 kani-oss", StringComparison.Ordinal), "the confirmed license and copyright should be displayed");
        True(text.Contains("ソースコード・同梱PNG・アプリアイコンに適用", StringComparison.Ordinal), "the MIT license should cover source and bundled images");
        var repositoryLink = FindHyperlink((DependencyObject)window.Content!);
        True(repositoryLink?.NavigateUri?.AbsoluteUri == "https://github.com/kani-oss/IMESign",
            "the public repository should be shown as a clickable URL");
        window.Close();
    }

    /// <summary>About画面の論理ツリーから最初のクリック可能リンクを探す。</summary>
    /// <param name="element">再帰検索を始めるWPF要素。</param>
    /// <returns>見つかったリンク。存在しない場合はnull。</returns>
    private static Hyperlink? FindHyperlink(DependencyObject element)
    {
        if (element is TextBlock textBlock)
        {
            var hyperlink = textBlock.Inlines.OfType<Hyperlink>().FirstOrDefault();
            if (hyperlink is not null) return hyperlink;
        }

        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
        {
            var hyperlink = FindHyperlink(child);
            if (hyperlink is not null) return hyperlink;
        }

        return null;
    }

    /// <summary>About画面内の文字要素を再帰的に連結し、利用者向け情報を検査する。</summary>
    private static string FindText(DependencyObject element)
    {
        // Hyperlinkを含むTextBlockではTextプロパティだけに表示文字が格納されないため、TextRangeから取得する。
        if (element is TextBlock textBlock)
            return new TextRange(textBlock.ContentStart, textBlock.ContentEnd).Text + " ";
        return string.Concat(System.Windows.LogicalTreeHelper.GetChildren(element)
            .OfType<DependencyObject>()
            .Select(FindText));
    }

    /// <summary>埋め込み画像を元PNGと画素単位で比べる。</summary>
    /// <param name="state">検査対象となるIME状態。</param>
    private static void ValidateEmbeddedImage(ImeState state)
    {
        var image = ImeImageProvider.Load(state, null);
        Equal(128, image.PixelWidth);
        Equal(128, image.PixelHeight);
        True(image.CanFreeze, "embedded bitmap should be frozen for safe reuse");
        var sourceName = state == ImeState.On ? "ImeOn.png" : "ImeOff.png";
        var sourcePath = Path.Combine(FindRepositoryRoot(), "Assets", sourceName);
        var source = new System.Windows.Media.Imaging.BitmapImage();
        source.BeginInit();
        source.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        source.UriSource = new Uri(sourcePath, UriKind.Absolute);
        source.EndInit();
        source.Freeze();
        Equal(128, source.PixelWidth);
        Equal(128, source.PixelHeight);
        var expectedPixels = new byte[128 * 128 * 4];
        var actualPixels = new byte[128 * 128 * 4];
        source.CopyPixels(expectedPixels, 128 * 4, 0);
        image.CopyPixels(actualPixels, 128 * 4, 0);
        True(expectedPixels.SequenceEqual(actualPixels), "embedded PNG must exactly preserve the selected source including alpha");
    }

    /// <summary>存在しないカスタム画像パスで標準リソースへ戻ることを検証する。</summary>
    private static void MissingCustomImageFallsBack()
    {
        var defaultImage = ImeImageProvider.Load(ImeState.On, null);
        var missingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        var fallbackImage = ImeImageProvider.Load(ImeState.On, missingPath);
        True(ReferenceEquals(defaultImage, fallbackImage), "missing custom PNG should return the embedded default");
    }

    /// <summary>PNGとして読めないカスタムファイルで標準画像を使うことを検証する。</summary>
    private static void InvalidCustomImageFallsBack()
    {
        var defaultImage = ImeImageProvider.Load(ImeState.Off, null);
        var badPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        try
        {
            File.WriteAllBytes(badPath, [0, 1, 2, 3, 4]);
            var fallbackImage = ImeImageProvider.Load(ImeState.Off, badPath);
            True(ReferenceEquals(defaultImage, fallbackImage), "invalid custom PNG should return the embedded default");
        }
        finally
        {
            if (File.Exists(badPath)) File.Delete(badPath);
        }
    }

    /// <summary>初回既定値が32 DIP/1秒で、標準画像を選ぶことを検証する。</summary>
    private static void FirstRunSettingsUseStandardImages()
    {
        var settings = new AppSettings();
        Equal(32, settings.Size);
        Equal(1d, settings.DurationSeconds);
        Equal<string?>(null, settings.OnImagePath);
        Equal<string?>(null, settings.OffImagePath);
        Equal(128, ImeImageProvider.Load(ImeState.On, settings.OnImagePath).PixelWidth);
        Equal(128, ImeImageProvider.Load(ImeState.Off, settings.OffImagePath).PixelWidth);
    }

    /// <summary>旧版の保存値を新既定値で上書きしないことを検証する。</summary>
    private static void ExistingDisplayDefaultsArePreserved()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            new AppSettings { Size = 48, DurationSeconds = 1 }.SaveTo(path);
            var loaded = AppSettings.LoadFrom(path);
            Equal(48, loaded.Size);
            Equal(1d, loaded.DurationSeconds);
            new AppSettings { Size = 16, DurationSeconds = 1 }.SaveTo(path);
            var existingSmall = AppSettings.LoadFrom(path);
            Equal(16, existingSmall.Size);
            Equal(1d, existingSmall.DurationSeconds);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>画像未設定の設定画面に標準画像ラベルを表示する。</summary>
    private static void UnsetImageShowsStandardLabel()
    {
        var settings = new AppSettings();
        var window = new SettingsWindow(settings);
        Equal("\u6a19\u6e96\u753b\u50cf\u3092\u4f7f\u7528", GetImageText(window, "_onImage"));
        Equal("\u6a19\u6e96\u753b\u50cf\u3092\u4f7f\u7528", GetImageText(window, "_offImage"));
        ReadImageSettings(window);
        Equal<string?>(null, settings.OnImagePath);
        Equal<string?>(null, settings.OffImagePath);
        window.Close();
    }

    /// <summary>設定画面を開いて値を読み取っても既存カスタム画像を保つ。</summary>
    private static void CustomImageSettingIsPreserved()
    {
        var settings = new AppSettings { OnImagePath = "custom-on.png", OffImagePath = "custom-off.png" };
        var window = new SettingsWindow(settings);
        Equal("custom-on.png", GetImageText(window, "_onImage"));
        Equal("custom-off.png", GetImageText(window, "_offImage"));
        ReadImageSettings(window);
        Equal("custom-on.png", settings.OnImagePath);
        Equal("custom-off.png", settings.OffImagePath);
        window.Close();
    }

    /// <summary>キャンセルと下書きリセットが確定設定を変更しないことを確かめる。</summary>
    private static void CancelledSettingsDraftIsDiscarded()
    {
        var settings = new AppSettings { Size = 48, DurationSeconds = 1, OnImagePath = "saved.png", RunAtStartup = false };
        var window = new SettingsWindow(settings);
        SetSettingsControl(window, "_size", "SelectedValue", 16);
        SetSettingsControl(window, "_duration", "SelectedItem", "2");
        SetSettingsControl(window, "_startup", "IsChecked", true);
        SetSettingsControl(window, "_onImage", "Text", "unsaved.png");
        InvokeSettingsMethod(window, "ReadValues");
        Equal(48, settings.Size);
        Equal(1d, settings.DurationSeconds);
        Equal(false, settings.RunAtStartup);
        Equal("saved.png", settings.OnImagePath);

        window.ResetDraft();
        Equal(48, settings.Size);
        Equal("saved.png", settings.OnImagePath);
        Equal(32, GetDraft(window).Size);
        Equal(1d, GetDraft(window).DurationSeconds);
        window.Close();
    }

    /// <summary>保存操作だけが下書きを永続化し実行中設定へ反映することを確かめる。</summary>
    private static void SavedSettingsDraftIsCommitted()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var settings = new AppSettings { Size = 48, DurationSeconds = 1, OnImagePath = "before.png" };
            var window = new SettingsWindow(settings, draft =>
            {
                draft.SaveTo(path);
                return SettingsCommitResult.Success();
            });
            SetSettingsControl(window, "_size", "SelectedValue", 16);
            SetSettingsControl(window, "_duration", "SelectedItem", "2");
            SetSettingsControl(window, "_onImage", "Text", "after.png");
            True(window.TryCommitDraft(), "successful save callback should commit the draft");
            Equal(16, settings.Size);
            Equal(2d, settings.DurationSeconds);
            Equal("after.png", settings.OnImagePath);
            var persisted = AppSettings.LoadFrom(path);
            Equal(16, persisted.Size);
            Equal(2d, persisted.DurationSeconds);
            Equal("after.png", persisted.OnImagePath);
            window.Close();
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>永続化コールバックが失敗したとき、実行中設定へ下書きを反映しない。</summary>
    private static void FailedSettingsSaveDoesNotCommit()
    {
        var settings = new AppSettings { Size = 48, DurationSeconds = 1, OnImagePath = "saved.png", RunAtStartup = false };
        var window = new SettingsWindow(settings, _ => SettingsCommitCoordinator.Commit(
            null, () => throw new IOException("test save failure"), null));
        SetSettingsControl(window, "_size", "SelectedValue", 64);
        SetSettingsControl(window, "_onImage", "Text", "unsaved.png");
        True(!window.TryCommitDraft(), "failed persistence must keep the dialog open");
        Equal(48, settings.Size);
        Equal("saved.png", settings.OnImagePath);
        Equal(false, settings.RunAtStartup);
        Equal(SettingsCommitFailure.SettingsPersistence, window.LastCommitResult.Failure);
        True(!string.IsNullOrWhiteSpace(window.LastCommitResult.ToUserMessage()), "save failure should explain that the draft was not committed");
        window.Close();
    }

    /// <summary>自動起動登録に失敗したらJSON保存を呼ばず、先行変更を復元する。</summary>
    private static void StartupRegistrationFailureDoesNotSave()
    {
        var saveCalled = false;
        var rollbackCalled = false;
        var result = SettingsCommitCoordinator.Commit(
            () => throw new UnauthorizedAccessException("test registry denial"),
            () => saveCalled = true,
            () => rollbackCalled = true);
        True(!result.Succeeded, "failed registration must fail the whole settings commit");
        Equal(SettingsCommitFailure.StartupRegistration, result.Failure);
        True(!saveCalled, "settings must not be persisted after registration failure");
        True(rollbackCalled, "a possibly partial registration must be compensated");
        True(result.StartupRollbackSucceeded, "successful compensation should be reported");
    }

    /// <summary>自動起動登録後のJSON保存失敗で登録を保存前の状態へ戻す。</summary>
    private static void SettingsSaveFailureRestoresStartupRegistration()
    {
        var registration = "before";
        var result = SettingsCommitCoordinator.Commit(
            () => registration = "after",
            () => throw new IOException("test disk failure"),
            () => registration = "before");
        True(!result.Succeeded, "settings persistence failure must abort commit");
        Equal(SettingsCommitFailure.SettingsPersistence, result.Failure);
        Equal(false, result.SettingsPersisted);
        Equal("before", registration);
        True(result.StartupRollbackSucceeded, "registry should be restored before reporting failure");
    }

    /// <summary>起動登録の補償にも失敗した場合、通常の保存失敗と区別して警告する。</summary>
    private static void StartupRollbackFailureIsReported()
    {
        var result = SettingsCommitCoordinator.Commit(
            () => { },
            () => throw new IOException("test disk failure"),
            () => throw new UnauthorizedAccessException("test rollback denial"));
        Equal(SettingsCommitFailure.StartupRollback, result.Failure);
        True(!result.StartupRollbackSucceeded, "failed compensation must be explicit");
        True(result.ToUserMessage().Contains("現在の起動登録状態を確認", StringComparison.Ordinal),
            "the user must be told that registry state may need attention");
    }

    /// <summary>設定ダイアログは自動起動登録に失敗したドラフトを確定しない。</summary>
    private static void SettingsDialogStartupFailureDoesNotCommit()
    {
        var settings = new AppSettings { Size = 48, DurationSeconds = 2, RunAtStartup = false };
        var window = new SettingsWindow(settings, _ => SettingsCommitCoordinator.Commit(
            () => throw new UnauthorizedAccessException("test registry denial"),
            () => throw new InvalidOperationException("must not persist"),
            () => { }));
        SetSettingsControl(window, "_size", "SelectedValue", 64);
        SetSettingsControl(window, "_startup", "IsChecked", true);
        True(!window.TryCommitDraft(), "registration failure should keep the dialog open");
        Equal(48, settings.Size);
        Equal(false, settings.RunAtStartup);
        Equal(SettingsCommitFailure.StartupRegistration, window.LastCommitResult.Failure);
        window.Close();
    }

    /// <summary>既定値へのリセットでユーザー画像ファイル本体を書き換えない。</summary>
    private static void ResetDoesNotModifyCustomImage()
    {
        var customPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        var customBytes = new byte[] { 7, 19, 31, 43, 59 };
        try
        {
            File.WriteAllBytes(customPath, customBytes);
            var settings = new AppSettings { OnImagePath = customPath, OffImagePath = customPath };
            settings.RestoreDefaults();
            Equal(32, settings.Size);
            Equal(1d, settings.DurationSeconds);
            Equal<string?>(null, settings.OnImagePath);
            Equal<string?>(null, settings.OffImagePath);
            True(customBytes.SequenceEqual(File.ReadAllBytes(customPath)), "reset must leave the user's custom image file untouched");
        }
        finally
        {
            if (File.Exists(customPath)) File.Delete(customPath);
        }
    }

    /// <summary>全設定項目を保存後に読み直しても値と画像パスが一致する。</summary>
    private static void SettingsRoundTrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var expected = new AppSettings
            {
                Enabled = false,
                Size = 64,
                DurationSeconds = .5,
                ShowOnImeChange = false,
                ShowOnTextFocus = true,
                ShowOnWindowChange = false,
                RunAtStartup = true,
                OnImagePath = "custom-on.png",
                OffImagePath = "custom-off.png"
            };
            expected.SaveTo(path);
            var actual = AppSettings.LoadFrom(path);
            Equal(expected.Enabled, actual.Enabled);
            Equal(expected.Size, actual.Size);
            Equal(expected.DurationSeconds, actual.DurationSeconds);
            Equal(expected.ShowOnImeChange, actual.ShowOnImeChange);
            Equal(expected.ShowOnTextFocus, actual.ShowOnTextFocus);
            Equal(expected.ShowOnWindowChange, actual.ShowOnWindowChange);
            Equal(expected.RunAtStartup, actual.RunAtStartup);
            Equal(expected.OnImagePath, actual.OnImagePath);
            Equal(expected.OffImagePath, actual.OffImagePath);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>主設定が破損しても直前正常バックアップから復旧する。</summary>
    private static void SettingsRecoverFromBackup()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            new AppSettings { Size = 32, OnImagePath = "last-valid.png" }.SaveTo(path);
            new AppSettings { Size = 64, OnImagePath = "newer.png" }.SaveTo(path);
            File.WriteAllText(path, "{");
            var recovered = AppSettings.LoadFrom(path);
            Equal(32, recovered.Size);
            Equal("last-valid.png", recovered.OnImagePath);
            Equal(32, AppSettings.LoadFrom(path).Size);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>明示リセットが主ファイルとバックアップを削除し、新既定値を適用する。</summary>
    private static void ExplicitResetRemovesPersistedValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            new AppSettings { Size = 64 }.SaveTo(path);
            new AppSettings { Size = 32 }.SaveTo(path);
            AppSettings.ResetAt(path);
            True(!File.Exists(path), "reset must remove primary settings");
            True(!File.Exists(path + ".bak"), "reset must remove the backup so it cannot restore old values");
            Equal(32, AppSettings.LoadFrom(path).Size);
            Equal(1d, AppSettings.LoadFrom(path).DurationSeconds);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>破損設定をバックアップなしで既定値に置き換えないことを検証する。</summary>
    private static void UnrecoverableSettingsArePreserved()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            Directory.CreateDirectory(directory);
            const string invalidContent = "{ invalid settings";
            File.WriteAllText(path, invalidContent);
            try
            {
                _ = AppSettings.LoadFrom(path);
                throw new InvalidOperationException("Invalid saved settings must not silently become defaults.");
            }
            catch (InvalidDataException) { }
            Equal(invalidContent, File.ReadAllText(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>前面ルート内にあるUIAフォーカスHWNDを優先する。</summary>
    private static void AutomationFocusIsSelected()
    {
        var selected = FocusTargetSelector.Select(new IntPtr(1), new IntPtr(2), true, true,
            new IntPtr(3), true, new IntPtr(4), true, true);
        Equal(new IntPtr(2), selected.Window);
        Equal("UIAutomationFocusedElement", selected.Source);
    }

    /// <summary>UIA HWNDがない入力欄でGetGUIThreadInfoの候補を使う。</summary>
    private static void GuiFocusIsUsedWhenAutomationHandleIsMissing()
    {
        var selected = FocusTargetSelector.Select(new IntPtr(1), IntPtr.Zero, true, false,
            new IntPtr(2), true, IntPtr.Zero, false, false);
        Equal(new IntPtr(2), selected.Window);
        Equal("GetGUIThreadInfo", selected.Source);
    }

    /// <summary>直近WinEventのフォーカス候補をGUIフォーカスの後順位で使う。</summary>
    private static void RecentFocusEventIsUsed()
    {
        var selected = FocusTargetSelector.Select(new IntPtr(1), IntPtr.Zero, false, false,
            IntPtr.Zero, false, new IntPtr(3), true, true);
        Equal(new IntPtr(3), selected.Window);
        Equal("RecentWinEventFocus", selected.Source);
    }

    /// <summary>古い候補と別RootOwnerのHWNDを照会先にしない。</summary>
    private static void StaleOrForeignFocusIsRejected()
    {
        var stale = FocusTargetSelector.Select(new IntPtr(1), new IntPtr(2), true, false,
            new IntPtr(3), false, new IntPtr(4), true, false);
        Equal(new IntPtr(1), stale.Window);
        Equal("ForegroundWindowFallback", stale.Source);

        var foreign = FocusTargetSelector.Select(new IntPtr(1), new IntPtr(2), true, false,
            new IntPtr(3), false, new IntPtr(4), false, true);
        Equal(new IntPtr(1), foreign.Window);
        Equal("ForegroundWindowFallback", foreign.Source);
    }

    /// <summary>編集可能なUIA要素と現在キャレットを入力欄の根拠として受け入れる。</summary>
    private static void EditableFocusSignalsAreAccepted()
    {
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.Edit, false, null, false, null, true, false), "edit controls remain accepted even when their HWND is unavailable");
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.ComboBox, true, false, false, null, true, false), "editable combo box is accepted");
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.Unknown, false, null, false, null, true, true), "a current native caret covers custom editor controls");
    }

    /// <summary>ボタン等で残存キャレットがあっても非入力フォーカスを拒否する。</summary>
    private static void NonTextFocusIsRejected()
    {
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.NonTextControl, true, false, true, false, true, true), "a button or menu must not inherit a stale caret");
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.Unknown, false, null, false, null, true, false), "cell navigation without an editing caret is not typing focus");
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.ComboBox, true, true, false, null, true, false), "read-only combo boxes are not text input");
    }

    /// <summary>独自描画エディターではUIAのキーボードフォーカス性とGUIフォーカスを併用する。</summary>
    private static void CustomEditorFocusIsRecognized()
    {
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.Unknown, false, null, false, null,
            isKeyboardFocusable: true, hasCurrentCaret: false, hasCurrentGuiFocus: true),
            "a keyboard-focusable custom editor with current GUI focus is an input target");
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.NonTextControl, false, null, false, null,
            isKeyboardFocusable: true, hasCurrentCaret: false, hasCurrentGuiFocus: true),
            "known buttons and menus must not use the custom-editor fallback");
    }

    /// <summary>要求登録が遅いUIAプロバイダーの完了待ちをせず、結果だけを後から受け取ることを検証する。</summary>
    private static void AutomationRequestDoesNotBlockCaller()
    {
        using var queryStarted = new ManualResetEventSlim();
        using var releaseQuery = new ManualResetEventSlim();
        using var resultReceived = new ManualResetEventSlim();
        var worker = new AutomationFocusWorker(() =>
        {
            queryStarted.Set();
            releaseQuery.Wait(TimeSpan.FromSeconds(3));
            return SampleAutomationElement();
        }, _ => resultReceived.Set());
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            True(worker.Request(new AutomationFocusRequest(1, 2, new IntPtr(10), new IntPtr(11))), "request should be queued");
            watch.Stop();
            True(watch.Elapsed < TimeSpan.FromMilliseconds(500), "queuing must not wait for provider completion");
            True(queryStarted.Wait(TimeSpan.FromSeconds(2)), "the dedicated worker should start the provider call");
            True(!resultReceived.IsSet, "the result must remain pending while the provider is blocked");
        }
        finally
        {
            releaseQuery.Set();
            worker.Dispose();
        }
    }

    /// <summary>UIA応答が遅れている間も並列照会を始めず、未処理要求を最新一件にまとめる。</summary>
    private static void AutomationTimeoutStaysSingleFlight()
    {
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        using var twoResults = new CountdownEvent(2);
        var results = new List<AutomationFocusResult>();
        var resultLock = new object();
        var queryCount = 0;
        var activeCount = 0;
        var maximumConcurrency = 0;
        var worker = new AutomationFocusWorker(() =>
        {
            var call = Interlocked.Increment(ref queryCount);
            var concurrent = Interlocked.Increment(ref activeCount);
            UpdateMaximum(ref maximumConcurrency, concurrent);
            try
            {
                if (call == 1)
                {
                    firstStarted.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(3));
                }
                return SampleAutomationElement();
            }
            finally
            {
                Interlocked.Decrement(ref activeCount);
            }
        }, result =>
        {
            lock (resultLock) results.Add(result);
            twoResults.Signal();
        }, TimeSpan.FromMilliseconds(60));

        try
        {
            True(worker.Request(new AutomationFocusRequest(1, 4, new IntPtr(20), new IntPtr(21))), "first request should be accepted");
            True(firstStarted.Wait(TimeSpan.FromSeconds(2)), "the first call should become active");
            True(SpinWait.SpinUntil(() => worker.ActiveCall?.TimedOut == true, TimeSpan.FromSeconds(2)),
                "the UI-side watchdog should observe the timeout without cancelling the call");
            True(worker.Request(new AutomationFocusRequest(2, 4, new IntPtr(20), new IntPtr(21))), "second request should be queued");
            True(worker.Request(new AutomationFocusRequest(3, 4, new IntPtr(20), new IntPtr(21))), "newer request should replace the pending one");
            Equal(1, Volatile.Read(ref queryCount));
            Equal(1, Volatile.Read(ref maximumConcurrency));

            releaseFirst.Set();
            True(twoResults.Wait(TimeSpan.FromSeconds(2)), "the timed out call and latest pending request should complete");
            lock (resultLock)
            {
                Equal(2, results.Count);
                Equal(1L, results[0].Request.RequestId);
                Equal(AutomationFocusFailure.TimedOut, results[0].Failure);
                Equal(3L, results[1].Request.RequestId);
                Equal(AutomationFocusFailure.None, results[1].Failure);
            }
            Equal(2, Volatile.Read(ref queryCount));
            Equal(1, Volatile.Read(ref maximumConcurrency));
        }
        finally
        {
            releaseFirst.Set();
            worker.Dispose();
        }
    }

    /// <summary>COM/UIAプロバイダー例外を監視スレッド外へ伝えず、IME状態と異なる失敗として返す。</summary>
    private static void AutomationProviderExceptionIsContained()
    {
        using var resultReceived = new ManualResetEventSlim();
        AutomationFocusResult result = default;
        var worker = new AutomationFocusWorker(
            () => throw new InvalidOperationException("provider test failure"),
            value => { result = value; resultReceived.Set(); });
        try
        {
            True(worker.Request(new AutomationFocusRequest(1, 1, new IntPtr(30), new IntPtr(31))), "request should be accepted");
            True(resultReceived.Wait(TimeSpan.FromSeconds(2)), "provider exception should return a result");
            Equal(AutomationFocusFailure.ProviderException, result.Failure);
            Equal("InvalidOperationException", result.ExceptionType);
            True(!result.Element.Available, "failed UIA data must not be used as a focus target");
        }
        finally { worker.Dispose(); }
    }

    /// <summary>終了時にUIA呼び出しが停止中でも、Disposeが応答を待ち続けないことを確かめる。</summary>
    private static void AutomationShutdownDoesNotWait()
    {
        using var queryStarted = new ManualResetEventSlim();
        using var releaseQuery = new ManualResetEventSlim();
        using var queryReturned = new ManualResetEventSlim();
        var published = 0;
        var worker = new AutomationFocusWorker(() =>
        {
            queryStarted.Set();
            try { releaseQuery.Wait(TimeSpan.FromSeconds(3)); }
            finally { queryReturned.Set(); }
            return SampleAutomationElement();
        }, _ => Interlocked.Increment(ref published));

        True(worker.Request(new AutomationFocusRequest(1, 5, new IntPtr(40), new IntPtr(41))), "request should be accepted");
        True(queryStarted.Wait(TimeSpan.FromSeconds(2)), "provider call should start");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        worker.Dispose();
        watch.Stop();
        True(watch.Elapsed < TimeSpan.FromMilliseconds(250), "shutdown should signal and return without joining the provider thread");
        True(!worker.Request(new AutomationFocusRequest(2, 5, new IntPtr(40), new IntPtr(41))), "stopping workers must reject new requests");

        releaseQuery.Set();
        True(queryReturned.Wait(TimeSpan.FromSeconds(2)), "test provider should be released for clean test teardown");
        True(worker.Stopped.Wait(TimeSpan.FromSeconds(2)), "the background thread should exit after the blocked provider returns");
        Equal(0, Volatile.Read(ref published));
    }

    /// <summary>返却が遅れた結果を要求番号、フォーカス世代、前面ウィンドウの全てで拒否する。</summary>
    private static void StaleAutomationResultsAreRejected()
    {
        var request = new AutomationFocusRequest(12, 7, new IntPtr(50), new IntPtr(51));
        var result = new AutomationFocusResult(request, SampleAutomationElement(), AutomationFocusFailure.None, 10, null);
        True(!AutomationFocusResultPolicy.IsCurrent(result, 7, new IntPtr(50), new IntPtr(51), 12),
            "already applied request IDs are duplicates");
        True(!AutomationFocusResultPolicy.IsCurrent(result, 8, new IntPtr(50), new IntPtr(51), 10),
            "focus generation changes invalidate results");
        True(!AutomationFocusResultPolicy.IsCurrent(result, 7, new IntPtr(52), new IntPtr(51), 10),
            "foreground root changes invalidate results");
        True(!AutomationFocusResultPolicy.IsCurrent(result, 7, new IntPtr(50), new IntPtr(52), 10),
            "GUI focus changes invalidate results even inside the same foreground window");
        True(AutomationFocusResultPolicy.IsCurrent(result, 7, new IntPtr(50), new IntPtr(51), 10),
            "a newer result for the current root and generation is accepted");
    }

    /// <summary>ワーカー試験で使う、UIAオブジェクトを含まない編集可能要素の値スナップショット。</summary>
    private static AutomationFocusElement SampleAutomationElement() => new(
        true, new IntPtr(1), "TestProvider", "Edit", FocusControlKind.Edit,
        true, false, false, null, true);

    /// <summary>複数ワーカー照会の実測同時数の最大値を原子的に更新する。</summary>
    private static void UpdateMaximum(ref int maximum, int value)
    {
        while (true)
        {
            var current = Volatile.Read(ref maximum);
            if (current >= value || Interlocked.CompareExchange(ref maximum, value, current) == current)
                return;
        }
    }

    /// <summary>表計算セルの選択移動は抑止し、編集キャレットが出たときだけ入力扱いにする。</summary>
    private static void SpreadsheetCellSelectionIsSuppressed()
    {
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.SpreadsheetCell, false, null, false, null,
            isKeyboardFocusable: true, hasCurrentCaret: false, hasCurrentGuiFocus: true),
            "selecting or navigating a spreadsheet cell is not editing");
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.SpreadsheetCell, false, null, false, null,
            isKeyboardFocusable: true, hasCurrentCaret: true, hasCurrentGuiFocus: true),
            "an active native caret indicates in-cell editing");
    }

    /// <summary>文書UIAでは書込可能属性、キーボードフォーカス、キャレット補完を検証する。</summary>
    private static void DocumentRequiresWritableTextPattern()
    {
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.Document, false, null, true, false, true, false), "editable document controls can receive text");
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.Document, false, null, true, null, true, true), "a live caret supplements providers that omit the read-only attribute");
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.Document, false, null, true, true, true, true), "read-only documents cannot inherit a caret signal");
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.Document, false, null, true, false, false, false), "a document without keyboard focus is not an input target");
    }

    /// <summary>前面切替のみの操作と入力先不明状態でポップアップを抑止する。</summary>
    private static void PopupPolicySuppressesNonInputActions()
    {
        var settings = new AppSettings();
        var decision = PopupTriggerPolicy.Evaluate(settings, true, false, true, ImeState.On,
            stateChanged: true, textFocusTransition: true, foregroundWindowActivated: false);
        True(!decision.ShouldShow, "same-window buttons and menus must not trigger a popup");

        decision = PopupTriggerPolicy.Evaluate(settings, true, true, true, ImeState.Unknown,
            stateChanged: true, textFocusTransition: true, foregroundWindowActivated: true);
        True(!decision.ShouldShow, "unknown IME state must remain hidden");

        decision = PopupTriggerPolicy.Evaluate(settings, true, false, true, ImeState.On,
            stateChanged: false, textFocusTransition: false, foregroundWindowActivated: true);
        True(decision.ShouldShow && decision.WindowChange && !decision.TextFocus,
            "a successfully queried new active window triggers independently of text focus");
    }

    /// <summary>タスクバー面を切替先と誤認せず、IME状態を取得できても表示しない。</summary>
    private static void TaskbarActivationIsSuppressed()
    {
        True(ImeMonitor.IsTaskbarWindowClass("Shell_TrayWnd"), "primary taskbar must be excluded");
        True(ImeMonitor.IsTaskbarWindowClass("NotifyIconOverflowWindow"), "notification overflow must be excluded");
        True(ImeMonitor.IsTaskbarWindowClass("MultitaskingViewFrame"), "Alt+Tab switcher must be excluded");
        True(ImeMonitor.IsTaskbarWindowClass("#32768"), "transient menu windows must be excluded");
        True(!ImeMonitor.IsTaskbarWindowClass("CustomEditorWindow"), "ordinary application windows remain eligible");
    }

    /// <summary>ログ上限後も最新サンプルを記録し、直前内容を一世代退避する。</summary>
    private static void DiagnosticLogRotatesAndContinues()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "diagnostics.log");
        try
        {
            // 先行ログ単独では上限未満だが、次の行を足すと上限を超える長さにする。
            var previousLine = new string('P', 124) + Environment.NewLine;
            DiagnosticLog.AppendBounded(path, previousLine, 128);
            DiagnosticLog.AppendBounded(path, "latest\n", 128);
            Equal(previousLine, File.ReadAllText(path + ".1", System.Text.Encoding.UTF8));
            var current = File.ReadAllText(path, System.Text.Encoding.UTF8);
            True(current.Contains("LOG_ROTATED", StringComparison.Ordinal), "new log must identify the rotation");
            True(current.Contains("latest", StringComparison.Ordinal), "latest diagnostic must not be dropped");
            True(new FileInfo(path).Length <= 128, "new log should stay below its configured bound");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>入力欄フォーカス、IME切替、入力欄を伴う窓切替を維持する。</summary>
    private static void PopupPolicyKeepsRequiredInputTriggers()
    {
        var settings = new AppSettings();
        var decision = PopupTriggerPolicy.Evaluate(settings, true, true, true, ImeState.On,
            stateChanged: false, textFocusTransition: true, foregroundWindowActivated: false);
        True(decision.ShouldShow && decision.TextFocus, "entering a text input field should trigger");

        decision = PopupTriggerPolicy.Evaluate(settings, true, true, true, ImeState.Off,
            stateChanged: true, textFocusTransition: false, foregroundWindowActivated: false);
        True(decision.ShouldShow && decision.ImeChange, "IME changes inside a text input field should trigger");

        decision = PopupTriggerPolicy.Evaluate(settings, true, true, true, ImeState.On,
            stateChanged: false, textFocusTransition: false, foregroundWindowActivated: true);
        True(decision.ShouldShow && decision.WindowChange, "switching to a window with an active text input should trigger");
    }

    /// <summary>ポップアップ内容が背景を付けない透過PNG画像のみである。</summary>
    private static void PopupUsesRawImageContent()
    {
        var window = new IndicatorWindow();
        True(window.Content is Image, "popup content should be the image without a backplate element");
        Equal(System.Windows.Media.Brushes.Transparent, window.Background);
        window.Close();
    }

    /// <summary>テスト出力先からリポジトリのプロジェクトルートを見つける。</summary>
    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "IMESign.csproj"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not find the IMESign project root.");
    }

    /// <summary>設定画面の指定フィールドから画像ラベルを読むテスト用補助処理。</summary>
    private static string GetImageText(SettingsWindow window, string fieldName)
    {
        var field = typeof(SettingsWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing settings field {fieldName}.");
        return ((TextBox)field.GetValue(window)!).Text;
    }

    /// <summary>画面の非公開下書きインスタンスをテストから参照する。</summary>
    private static AppSettings GetDraft(SettingsWindow window) =>
        (AppSettings)(typeof(SettingsWindow).GetField("_draft", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window)
            ?? throw new InvalidOperationException("Missing settings draft."));

    /// <summary>モーダル画面を操作せず、テストから設定コントロール値を設定する。</summary>
    private static void SetSettingsControl(SettingsWindow window, string fieldName, string propertyName, object? value)
    {
        var field = typeof(SettingsWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing settings field {fieldName}.");
        var control = field.GetValue(window) ?? throw new InvalidOperationException($"Null settings field {fieldName}.");
        var property = control.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Missing property {propertyName}.");
        property.SetValue(control, value);
    }

    /// <summary>内部の画面反映処理を単体検証のために呼び出す。</summary>
    private static void InvokeSettingsMethod(SettingsWindow window, string methodName)
    {
        var method = typeof(SettingsWindow).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing settings method {methodName}.");
        method.Invoke(window, null);
    }

    /// <summary>画像パス欄の文字列を下書き値に変換する処理を検証する。</summary>
    private static void ReadImageSettings(SettingsWindow window)
    {
        var method = typeof(SettingsWindow).GetMethod("ReadValues", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing settings reader.");
        method.Invoke(window, null);
    }

    /// <summary>偽のネイティブ応答を使ってIME結果分類を通す。</summary>
    private static ImeStateReadResult Read(NativeMessageResponse response)
    {
        var api = new FakeImeWindowApi { Response = response };
        return new ImeStateReader(api).Read(new IntPtr(10));
    }

    /// <summary>期待値と実測値を比較し、差異時に簡潔な失敗情報を出す。</summary>
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    /// <summary>条件不成立をテスト例外として扱う。</summary>
    private static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Windows APIを呼ばずに成功値・失敗値・例外を注入するテスト用偽実装。</summary>
    private sealed class FakeImeWindowApi : IImeWindowApi
    {
        // 各フィールドはネイティブ境界で起こる成功・失敗・例外をテストから制御するための値。
        public IntPtr DefaultImeWindow { get; init; } = new(20);
        public NativeMessageResponse Response { get; init; } = new(true, IntPtr.Zero, 0);
        public Exception? GetWindowException { get; init; }
        public Exception? SendException { get; init; }
        public int GetWindowCalls { get; private set; }
        public int SendCalls { get; private set; }

        /// <summary>呼び出し回数を数えながら設定済み応答または例外を返す。</summary>
        public IntPtr GetDefaultImeWindow(IntPtr targetWindow)
        {
            GetWindowCalls++;
            if (GetWindowException is not null) throw GetWindowException;
            return DefaultImeWindow;
        }

        /// <summary>送信回数を数えながら設定済みメッセージ応答または例外を返す。</summary>
        public NativeMessageResponse SendGetOpenStatus(IntPtr imeWindow)
        {
            SendCalls++;
            if (SendException is not null) throw SendException;
            return Response;
        }
    }
}
