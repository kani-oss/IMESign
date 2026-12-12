using IMESign;
using System.Collections.Concurrent;
using System.Diagnostics;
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
            ("applied UIA cache is bound to its GUI focus context", AutomationCacheContextMustMatch),
            ("discarded UIA context is not reused when the original HWND returns", AutomationCacheIsNotRevived),
            ("late UIA from another GUI HWND does not discard current cache", LateOtherContextResultPreservesCache),
            ("GUI focus change before generation update cannot poison spreadsheet selection", EarlyGuiFocusChangeDoesNotPoisonSelection),
            ("spreadsheet cell selection is not input focus even with a caret", SpreadsheetCellSelectionIsSuppressed),
            ("known spreadsheet selection suppresses repeated weak fallbacks", SpreadsheetSelectionFallbackRemainsSuppressed),
            ("fresh editable UIA and changed HWND identity override spreadsheet cache", SpreadsheetFreshInputAndHwndReuseAreHandled),
            ("fresh UnknownWithCaret is suppressed but an explicit same-HWND Edit wins", SpreadsheetUnknownCaretAndFreshEditAreSeparated),
            ("same-HWND same-type editable controls are distinguished by transient UIA identity", SameTypeInputIdentityCreatesTransition),
            ("an unadopted UIA RuntimeId query cannot erase an accepted target change", StaleRuntimeIdQueriesUseAcceptedBaseline),
            ("text document needs writable TextPattern and keyboard focus", DocumentRequiresWritableTextPattern),
            ("non-input focus and unknown IME state never request a popup", PopupPolicySuppressesNonInputActions),
            ("taskbar and transient menu surfaces cannot trigger window-change popups", TaskbarActivationIsSuppressed),
            ("diagnostic log continues after bounded rotation", DiagnosticLogRotatesAndContinues),
            ("diagnostic queue is bounded and never waits when full", DiagnosticQueueIsBounded),
            ("diagnostic timing uses monotonic stopwatch ticks", DiagnosticTimingUsesStopwatch),
            ("diagnostic file failures are isolated from monitoring", DiagnosticFileFailureIsIsolated),
#if IMESIGN_ENABLE_DIAGNOSTICS
            ("diagnostic support types are compiled into the diagnostic build", DiagnosticSupportTypesMatchBuildFlavor),
#else
            ("diagnostic support types are excluded from the standard build", DiagnosticSupportTypesMatchBuildFlavor),
#endif
            ("event and UIA evaluations respect a shared 50ms rate limit", ExtraEvaluationRateLimitIsShared),
            ("fast IME polling pauses at defined thresholds and resumes by reason", FastImePauseAndResumeRules),
            ("fast IME state transitions synchronize both baselines only after safety validation", FastImeStateSynchronizesBaselines),
            ("distinct UIA results reevaluate once without tying to request count", DistinctUiaResultsAreReevaluated),
            ("UIA follow-up cannot chain requests and fast polling needs a fresh confirmed target", FollowUpAndFastPollingAreGuarded),
            ("Focused Unknown Focused keeps the confirmed focus and suppresses a duplicate popup", UnknownFocusDoesNotCreateTransition),
            ("confirmed focus loss followed by input focus creates one transition", ConfirmedFocusLossAndRegainCreatesTransition),
            ("a real input target change resets the previous focus state", InputTargetChangeCreatesTransition),
            ("a WinEvent alone cannot repeat a popup for the same input element", WinEventNeedsConfirmedFocusChange),
            ("fresh UIA confirmation does not repeat a fallback popup", FreshUiaDoesNotRepeatFallbackTransition),
            ("temporary UIA loss preserves NotFocused against a same-context caret fallback", UiaLossDoesNotRegainFocusFromCaretAlone),
            ("temporary UIA loss preserves Focused and does not repeat a popup", UiaLossPreservesFocusedState),
            ("a current foreground focus event can confirm caret fallback after focus loss", CurrentFocusEventConfirmsCaretFallback),
            ("stale or internal focus events cannot confirm caret fallback", StaleFocusEventCannotConfirmCaretFallback),
            ("a strong UIA recovery consumes a pending focus loss exactly once", StrongUiaRecoveryConsumesPendingFocusLoss),
            ("fresh unknown UIA may still use its current caret fallback", FreshUnknownUiaKeepsCaretFallback),
            ("context entry and UIA recovery work when UIA is unavailable", FallbackContextEntryAndUiaRecoveryWork),
            ("Unknown suppresses IME display but preserves its baseline for revalidation", UnknownFocusPreservesImeChange),
#if IMESIGN_ENABLE_DIAGNOSTICS
            ("RuntimeId comparison distinguishes changes from unavailable values", RuntimeIdComparisonIsTriState),
            ("changed RuntimeId schedules an input target reevaluation", RuntimeIdChangeAffectsEvaluation),
            ("window relation diagnostics keep unknown distinct from mismatch", DiagnosticWindowRelationsDistinguishUnknown),
            ("later periodic suppression preserves the accepted render measurement", LaterSuppressionPreservesRenderMeasurement),
            ("replacement ends the previous render measurement", RenderReplacementEndsPreviousMeasurement),
            ("stale render notification cannot complete a newer request", StaleRenderNotificationCannotCompleteNewRequest),
            ("render measurement end records missing notification reason", RenderEndRecordsMissingNotificationReason),
            ("event batches preserve first and last timestamps for sample latency", EventBatchPreservesBounds),
            ("diagnostic class names use a strict known-class allowlist", DiagnosticClassNamesUseAllowlist),
            ("diagnostic window aliases are stable, bounded, and thread safe", DiagnosticWindowAliasesAreStableAndBounded),
            ("WinEvent diagnostics use bounded nonblocking storage and count drops", DiagnosticWinEventBufferIsBounded),
            ("diagnostic log sequences follow accepted queue order and expose drops", DiagnosticLogSequenceTracksAcceptedRows),
#endif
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
        Equal("1.0.1", typeof(App).Assembly.GetName().Version?.ToString(3));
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
        var request = new AutomationFocusRequest(12, 7, new IntPtr(50), new IntPtr(51))
        {
            GuiFocusThreadId = 20,
            GuiFocusProcessId = 30
        };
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
        True(AutomationFocusResultPolicy.IsCurrentInGuiFocusContext(result, 7,
                new IntPtr(50), new IntPtr(51), true, 20, 30, 10),
            "a UIA result also requires matching GUI HWND owner identity");
        True(!AutomationFocusResultPolicy.IsCurrentInGuiFocusContext(result, 7,
                new IntPtr(50), new IntPtr(51), true, 21, 30, 10),
            "an in-flight result cannot apply after the same numeric HWND is reused");
    }

    /// <summary>GUIフォーカスの取得不能とHWND・所有者の不一致を区別し、キャッシュ再利用条件を検証する。</summary>
    private static void AutomationCacheContextMustMatch()
    {
        var hwndA = new IntPtr(50);
        var hwndB = new IntPtr(51);
        True(AutomationFocusCachePolicy.Compare(hwndA, 7, 8, hwndA, true, 7, 8)
            == AutomationFocusCacheContext.Match,
            "same HWND and owner identity may reuse the cache");
        True(AutomationFocusCachePolicy.Compare(hwndA, 7, 8, hwndB, true, 7, 8)
            == AutomationFocusCacheContext.Mismatch,
            "a different HWND invalidates the cache even before generation changes");
        True(AutomationFocusCachePolicy.Compare(hwndA, 7, 8, hwndA, true, 9, 8)
            == AutomationFocusCacheContext.Mismatch,
            "same numeric HWND with a different thread detects reuse");
        True(AutomationFocusCachePolicy.Compare(hwndA, 7, 8, IntPtr.Zero, false, 0, 0)
            == AutomationFocusCacheContext.Unavailable,
            "temporary GUI focus loss is indeterminate rather than a window mismatch");
        True(AutomationFocusCachePolicy.Compare(IntPtr.Zero, 0, 0, hwndA, true, 7, 8)
            == AutomationFocusCacheContext.Unavailable,
            "a newly available GUI focus cannot be paired with an unscoped old result");
        True(AutomationFocusCachePolicy.Compare(IntPtr.Zero, 0, 0, IntPtr.Zero, false, 0, 0)
            == AutomationFocusCacheContext.Match,
            "applications that consistently expose no GUI focus can still use UIA");
        True(AutomationFocusCachePolicy.Compare(hwndA, 0, 0, hwndA, true, 7, 8)
            == AutomationFocusCacheContext.Unavailable,
            "missing request identity does not silently validate a reusable HWND");
    }

    /// <summary>HWND不一致で破棄したUIA値が元のHWNDへ戻っただけで復活しないことを検証する。</summary>
    private static void AutomationCacheIsNotRevived()
    {
        var tracker = new AutomationFocusCacheContextTracker();
        var request = new AutomationFocusRequest(7, 3, new IntPtr(40), new IntPtr(50))
        {
            GuiFocusThreadId = 5,
            GuiFocusProcessId = 6
        };
        tracker.Apply(request);
        True(tracker.Observe(new IntPtr(51), true, 5, 6, latestIssuedRequestId: 8)
            == AutomationFocusCacheContext.Mismatch,
            "a changed GUI focus discards the applied cache");
        True(!tracker.CanApply(request with { RequestId = 8 }),
            "a UIA request already in flight at discard time cannot restore the cache");
        True(tracker.Observe(new IntPtr(50), true, 5, 6, latestIssuedRequestId: 8)
            == AutomationFocusCacheContext.Discarded,
            "returning to the original HWND cannot revive a discarded result");
        True(tracker.Apply(request with { RequestId = 9 }),
            "a request started after discard can establish a new cache context");
        True(tracker.Observe(new IntPtr(50), true, 5, 6, latestIssuedRequestId: 9)
            == AutomationFocusCacheContext.Match,
            "only a newly applied UIA result restores cache use");
    }

    /// <summary>遅延した別HWNDの要求結果を拒否し、現行HWND向けの新しいキャッシュを保つ。</summary>
    private static void LateOtherContextResultPreservesCache()
    {
        var root = new IntPtr(40);
        var currentHwnd = new IntPtr(50);
        var otherHwnd = new IntPtr(51);
        var activeCache = new AutomationFocusCacheContextTracker();
        activeCache.Apply(new AutomationFocusRequest(20, 3, root, currentHwnd)
        {
            GuiFocusThreadId = 5,
            GuiFocusProcessId = 6
        });

        var delayedRequest = new AutomationFocusRequest(21, 3, root, otherHwnd)
        {
            GuiFocusThreadId = 5,
            GuiFocusProcessId = 6
        };
        var delayedResult = new AutomationFocusResult(delayedRequest,
            SampleAutomationElement(), AutomationFocusFailure.None, 1, null);
        True(!AutomationFocusResultPolicy.IsCurrent(delayedResult, 3, root, currentHwnd, 20),
            "a delayed W016 result cannot be adopted while W014 is current");
        True(activeCache.Observe(currentHwnd, true, 5, 6, latestIssuedRequestId: 21)
            == AutomationFocusCacheContext.Match,
            "rejecting the unrelated result leaves the current W014 cache usable");
    }

    /// <summary>サンプル1264～1266と1276～1277を模し、世代更新前のフォーカス移動で選択記憶が汚染されないことを検証する。</summary>
    private static void EarlyGuiFocusChangeDoesNotPoisonSelection()
    {
        var root = new IntPtr(100);
        var excelCell = new IntPtr(104);
        var transientChild = new IntPtr(106);
        var cacheContext = AutomationFocusCachePolicy.Compare(excelCell, 20, 30,
            transientChild, true, 20, 30);
        True(cacheContext == AutomationFocusCacheContext.Mismatch,
            "GUI focus may move before WinEvent advances the generation");

        var selections = new SpreadsheetSelectionContextTracker();
        var initialSelection = selections.Observe(root, excelCell, 20, 30,
            true, true, true, true, false, false, false, false);
        True(initialSelection.IsSelectionContext && selections.HasRegistration,
            "sample 1265 fresh DataItem registers the real W014 selection context");

        // 不一致キャッシュはUnavailableとして扱うため、W016へ誤登録せず既存のW014記憶を保つ。
        var transientUnknown = selections.Observe(root, transientChild, 20, 30,
            true, false, false, false, false, false, false, false);
        True(!transientUnknown.IsSelectionContext && selections.HasRegistration,
            "sample 1266 stale DataItem cannot replace the W014 selection with W016");

        var returnedFallback = selections.Observe(root, excelCell, 20, 30,
            true, true, false, false, false, false, false, true);
        True(returnedFallback.SuppressCaretFallback,
            "sample 1276 return to W014 suppresses the weak fallback until fresh UIA arrives");

        var unverifiableIdentity = selections.Observe(root, excelCell, 0, 0,
            false, true, false, false, false, false, false, true);
        True(unverifiableIdentity.SuppressCaretFallback && selections.HasRegistration,
            "temporary owner-ID lookup failure preserves the one-entry selection guard");

        var duplicatePolicy = PopupTriggerPolicy.Evaluate(new AppSettings(), true,
            textInputFocused: false, imeStateChangeEligible: false, targetAvailable: true,
            ImeState.Off, stateChanged: false, textFocusTransition: false,
            foregroundWindowActivated: false);
        True(!duplicatePolicy.ShouldShow,
            "cached selection memory alone is not permission to show an IME-change popup");

        var imeTransition = PopupTriggerPolicy.Evaluate(new AppSettings(), true,
            textInputFocused: false, imeStateChangeEligible: true, targetAvailable: true,
            ImeState.On, stateChanged: true, textFocusTransition: false,
            foregroundWindowActivated: false);
        True(imeTransition.ShouldShow && imeTransition.ImeChange,
            "a fresh confirmed spreadsheet selection still permits an IME-change popup");

        var freshEdit = selections.Observe(root, excelCell, 20, 30,
            true, true, true, false, true, false, false, false);
        True(!freshEdit.SuppressCaretFallback && !selections.HasRegistration,
            "fresh editable UIA on the same HWND overrides remembered cell selection");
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
        var selected = TextInputFocusClassifier.ClassifyObservation(true, FocusControlKind.SpreadsheetCell,
            false, null, false, null, true, true, true);
        Equal(InputFocusStatus.NotFocused, selected.Status);
        Equal(InputFocusEvidence.UiaSpreadsheetSelection, selected.Evidence);
        True(selected.IsSpreadsheetSelection, "DataItem remains a selection even when Excel exposes a caret");
        True(!TextInputFocusClassifier.CanAcceptText(FocusControlKind.SpreadsheetCell, false, null, false, null,
            isKeyboardFocusable: true, hasCurrentCaret: true, hasCurrentGuiFocus: true),
            "a DataItem caret alone cannot turn selection navigation into a text focus");
        True(TextInputFocusClassifier.CanAcceptText(FocusControlKind.Edit, false, null, false, null,
            isKeyboardFocusable: true, hasCurrentCaret: true, hasCurrentGuiFocus: true),
            "a fresh explicit Edit remains an input target");
    }

    /// <summary>既知のセル選択へ戻った後、複数回のUIA欠落やイベントが続いても弱いfallbackを抑止する。</summary>
    private static void SpreadsheetSelectionFallbackRemainsSuppressed()
    {
        var tracker = new SpreadsheetSelectionContextTracker();
        var registered = tracker.Observe(new IntPtr(1), new IntPtr(3), 4, 5,
            true, true, true, true, false, false, false, false);
        True(registered.IsSelectionContext && registered.ShouldLog, "fresh DataItem registers the selection context");

        for (var index = 0; index < 5; index++)
        {
            var held = tracker.Observe(new IntPtr(1), new IntPtr(3), 4, 5,
                true, true, false, false, false, false, false, true);
            True(held.IsSelectionContext && held.SuppressCaretFallback,
                "same root, HWND identity and related caret keep the known selection suppressed");
        }
        True(tracker.HasRegistration, "fallback use does not consume and erase the safety record");
    }

    /// <summary>同一HWNDのfresh Editを優先し、PID/スレッドが変わったHWND再利用は古い選択記憶から分離する。</summary>
    private static void SpreadsheetFreshInputAndHwndReuseAreHandled()
    {
        var tracker = new SpreadsheetSelectionContextTracker();
        tracker.Observe(new IntPtr(11), new IntPtr(13), 14, 15,
            true, true, true, true, false, false, false, false);

        var freshEdit = tracker.Observe(new IntPtr(11), new IntPtr(13), 14, 15,
            true, true, true, false, true, false, false, false);
        True(!freshEdit.SuppressCaretFallback && !freshEdit.IsSelectionContext,
            "a fresh editable UIA result wins over the same-HWND cell selection memory");
        True(!tracker.HasRegistration,
            "a same-HWND edit consumes the stale selection memory after fresh UIA confirms editing");

        var editingHwndTracker = new SpreadsheetSelectionContextTracker();
        editingHwndTracker.Observe(new IntPtr(11), new IntPtr(13), 14, 15,
            true, true, true, true, false, false, false, false);
        var differentEditHwnd = editingHwndTracker.Observe(new IntPtr(11), new IntPtr(16), 17, 18,
            true, true, true, false, true, false, false, false);
        True(!differentEditHwnd.SuppressCaretFallback && editingHwndTracker.HasRegistration,
            "an edit in its own child HWND is allowed while the cell selection is retained for return");
        var returnedSelection = editingHwndTracker.Observe(new IntPtr(11), new IntPtr(13), 14, 15,
            true, true, false, false, false, false, false, true);
        True(returnedSelection.SuppressCaretFallback,
            "returning from a different edit HWND still recognizes the prior selection");

        var reusedTracker = new SpreadsheetSelectionContextTracker();
        reusedTracker.Observe(new IntPtr(11), new IntPtr(13), 14, 15,
            true, true, true, true, false, false, false, false);
        var reused = reusedTracker.Observe(new IntPtr(11), new IntPtr(13), 24, 25,
            true, true, false, false, false, false, false, true);
        True(!reused.SuppressCaretFallback && !reusedTracker.HasRegistration,
            "a reused HWND with a different process/thread identity invalidates the old entry");
    }

    /// <summary>キャッシュ済みセル選択と一致するfresh UnknownWithCaretは抑止し、Editは優先する。</summary>
    private static void SpreadsheetUnknownCaretAndFreshEditAreSeparated()
    {
        var tracker = new SpreadsheetSelectionContextTracker();
        tracker.Observe(new IntPtr(21), new IntPtr(23), 24, 25,
            true, true, true, true, false, false, false, false);

        var unknown = tracker.Observe(new IntPtr(21), new IntPtr(23), 24, 25,
            true, true, true, false, false, true, false, false);
        True(unknown.SuppressCaretFallback && unknown.IsSelectionContext,
            "a fresh Unknown/Pane with caret cannot undo the same known DataItem selection");

        var edit = tracker.Observe(new IntPtr(21), new IntPtr(23), 24, 25,
            true, true, true, false, true, false, false, false);
        True(!edit.SuppressCaretFallback && !edit.IsSelectionContext,
            "a fresh explicit editable element remains authoritative on the same HWND");
    }

    /// <summary>同じHWND・同型のEdit間でもRuntimeId差分と有効イベントがあれば入力遷移を認める。</summary>
    private static void SameTypeInputIdentityCreatesTransition()
    {
        var tracker = new InputFocusStateTracker();
        var now = Stopwatch.GetTimestamp();
        var context = new InputFocusContext(1, new IntPtr(41), new IntPtr(42), new IntPtr(43));
        var edit = SampleAutomationElement() with
        {
            ControlKind = FocusControlKind.Edit,
            ControlType = "ControlType.Edit",
            RuntimeIdComparison = AutomationRuntimeIdComparison.Baseline
        };
        tracker.Observe(InputFocusStatus.Focused, context, false, true, edit, now);

        var changedIdentity = edit with { RuntimeIdComparison = AutomationRuntimeIdComparison.Changed };
        var moved = tracker.Observe(new InputFocusObservation(InputFocusStatus.Focused,
                InputFocusEvidence.UiaInputElement), context with { Generation = 2 },
            focusEventBelongs: true, automationIsFresh: true, automation: changedIdentity,
            nowTimestamp: now + 1);
        True(moved.Transition,
            "the same Edit class and writable pattern can still identify a different UIA field");
        True(moved.UiaElementChanged, "RuntimeId comparison contributes only a changed/unavailable state");
    }

    /// <summary>破棄されたUIA queryの後でも、次の採用結果を前回適用済み要素と比較する。</summary>
    private static void StaleRuntimeIdQueriesUseAcceptedBaseline()
    {
        var accepted = AutomationRuntimeIdPolicy.Compare(null, [1, 10]);
        var discarded = AutomationRuntimeIdPolicy.Compare(accepted.Next, [2, 20]);
        Equal(AutomationRuntimeIdComparison.Changed, discarded.Status);
        // このqueryは古い世代として破棄された想定で、InputFocusStateTrackerには渡さない。
        var nextQuery = AutomationRuntimeIdPolicy.Compare(discarded.Next, [2, 20]);
        Equal(AutomationRuntimeIdComparison.Unchanged, nextQuery.Status);

        var tracker = new InputFocusStateTracker();
        var now = Stopwatch.GetTimestamp();
        var context = new InputFocusContext(1, new IntPtr(51), new IntPtr(52), new IntPtr(53));
        var first = SampleAutomationElement() with
        {
            ControlType = "ControlType.Edit",
            ControlKind = FocusControlKind.Edit,
            RuntimeIdFingerprint = accepted.Next
        };
        tracker.Observe(InputFocusStatus.Focused, context, false, true, first, now);

        var nextField = first with
        {
            RuntimeIdComparison = nextQuery.Status,
            RuntimeIdFingerprint = nextQuery.Next
        };
        var moved = tracker.Observe(new InputFocusObservation(InputFocusStatus.Focused,
                InputFocusEvidence.UiaInputElement), context with { Generation = 2 },
            focusEventBelongs: true, automationIsFresh: true, automation: nextField,
            nowTimestamp: now + 1);
        True(moved.Transition && moved.UiaElementChanged,
            "the newly applied fingerprint is compared with the last applied input element");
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

        decision = PopupTriggerPolicy.Evaluate(settings, true,
            textInputFocused: false, imeStateChangeEligible: true, targetAvailable: true,
            ImeState.On, stateChanged: true, textFocusTransition: false, foregroundWindowActivated: false);
        True(decision.ShouldShow && decision.ImeChange && !decision.TextFocus,
            "a confirmed spreadsheet selection retains IME-state-change display without becoming text focus");

        decision = PopupTriggerPolicy.Evaluate(settings, true,
            textInputFocused: false, imeStateChangeEligible: false, targetAvailable: true,
            ImeState.On, stateChanged: true, textFocusTransition: false, foregroundWindowActivated: false);
        True(!decision.ShouldShow,
            "buttons and other non-input controls do not inherit spreadsheet-only IME eligibility");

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
#if IMESIGN_ENABLE_DIAGNOSTICS
            True(current.Contains("LogSeq=ROTATION", StringComparison.Ordinal),
                "rotation metadata must be explicitly outside the numeric sequence");
#endif
            True(current.Contains("latest", StringComparison.Ordinal), "latest diagnostic must not be dropped");
            True(new FileInfo(path).Length <= 128, "new log should stay below its configured bound");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    /// <summary>診断キューが定数上限を守り、満杯時に呼び出し元を待たせない。</summary>
    private static void DiagnosticQueueIsBounded()
    {
        Equal(1024, DiagnosticLog.QueueCapacity);
        Equal(4096, DiagnosticLog.MaximumLineCharacters);
        Equal(2 * 1024 * 1024L, DiagnosticLog.MaximumBytes);
        Equal(1, DiagnosticLog.MaximumGenerations);
        Equal(8L * 1024 * 1024, DiagnosticLog.MaximumQueuedCharacterBytes);
        Equal(4L * 1024 * 1024, DiagnosticLog.MaximumTotalFileBytes);
        Equal(500, DiagnosticLog.ShutdownDrainMilliseconds);
        using var queue = new BlockingCollection<string>(1);
        True(DiagnosticLog.TryEnqueue(queue, "first"), "first item should fit");
        var started = Stopwatch.GetTimestamp();
        True(!DiagnosticLog.TryEnqueue(queue, "second"), "full queue must drop instead of blocking");
        True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1), "full queue should return promptly");
    }

    /// <summary>経過時間計測に壁時計でなくStopwatchの単調時計を利用する。</summary>
    /// <summary>WinEventとUIA追加評価が同じ50ms上限を使うことを境界値で確認する。</summary>
    private static void ExtraEvaluationRateLimitIsShared()
    {
        var start = Stopwatch.GetTimestamp();
        var early = start + Stopwatch.Frequency / 100;
        var due = start + Stopwatch.Frequency / 20;
        True(!ImeSchedulingPolicy.IsExtraEvaluationDue(start, early), "25ms must be coalesced");
        True(ImeSchedulingPolicy.IsExtraEvaluationDue(start, due), "50ms must be eligible");
        True(ImeSchedulingPolicy.IsExtraEvaluationDue(0, early), "first event is evaluated immediately");
        var lastEvent = start + Stopwatch.Frequency / 100;
        Equal(TimeSpan.FromMilliseconds(40), ImeSchedulingPolicy.RemainingExtraEvaluationDelay(start, lastEvent));
    }

    /// <summary>短周期照会の遅延・失敗閾値と停止理由別の再開条件を確認する。</summary>
    private static void FastImePauseAndResumeRules()
    {
        True(!ImeSchedulingPolicy.ShouldPauseForSlowQueries(1), "one slow query is tolerated");
        True(ImeSchedulingPolicy.ShouldPauseForSlowQueries(2), "two slow queries pause polling");
        True(!ImeSchedulingPolicy.ShouldPauseForFailures(2), "two failures are tolerated");
        True(ImeSchedulingPolicy.ShouldPauseForFailures(3), "three consecutive failures pause polling");
        True(!ImeSchedulingPolicy.MayResume(FastImePollingPauseReason.SlowQueries, 4, 4, true, true),
            "a full sample in the same generation cannot immediately resume after slow queries");
        True(ImeSchedulingPolicy.MayResume(FastImePollingPauseReason.SlowQueries, 4, 5, true, true),
            "a new generation can resume after full confirmation");
        True(!ImeSchedulingPolicy.MayResume(FastImePollingPauseReason.TargetNotConfirmed, 4, 4, false, true),
            "target drift requires a confirming full sample");
        True(ImeSchedulingPolicy.MayResume(FastImePollingPauseReason.ConsecutiveFailures, 4, 4, true, true),
            "a successful full sample can resume after query failures");
        True(!ImeSchedulingPolicy.MayResume(FastImePollingPauseReason.Shutdown, 4, 5, true, true),
            "shutdown never resumes");
    }

    /// <summary>安全確認済みのOn/Off変化だけを両基準値へ反映し、総合サンプルの重複表示を防ぐ。</summary>
    private static void FastImeStateSynchronizesBaselines()
    {
        var target = new IntPtr(101);
        const long generation = 12;
        var fast = ImeState.Off;
        var shared = ImeState.Off;
        True(ImeSchedulingPolicy.TryCommitFastImeState(true, ImeState.On, target, target,
            generation, generation, ref fast, ref shared, out var changed),
            "a confirmed fast-poll transition should commit");
        True(changed, "Off to On is a transition");
        Equal(ImeState.On, fast);
        Equal(ImeState.On, shared);
        var aggregateSettings = new AppSettings
        {
            ShowOnImeChange = true,
            ShowOnTextFocus = false,
            ShowOnWindowChange = false
        };
        var nextAggregate = PopupTriggerPolicy.Evaluate(aggregateSettings, true, true, true,
            ImeState.On, shared != ImeState.On, false, false);
        True(!nextAggregate.ShouldShow,
            "the next aggregate sample sees no state transition and cannot request a duplicate popup");

        True(ImeSchedulingPolicy.TryCommitFastImeState(true, ImeState.Off, target, target,
            generation, generation, ref fast, ref shared, out changed),
            "the reverse confirmed transition should also commit");
        True(changed, "On to Off is a transition");
        Equal(ImeState.Off, fast);
        Equal(ImeState.Off, shared);

        var settings = new AppSettings
        {
            ShowOnImeChange = false,
            ShowOnTextFocus = false,
            ShowOnWindowChange = false
        };
        True(ImeSchedulingPolicy.TryCommitFastImeState(true, ImeState.On, target, target,
            generation, generation, ref fast, ref shared, out changed) && changed,
            "known state is committed independently from display preferences");
        var suppressed = PopupTriggerPolicy.Evaluate(settings, true, true, true,
            ImeState.On, changed, false, false);
        True(!suppressed.ShouldShow, "disabled IME-change display remains suppressed");
        Equal(ImeState.On, fast);
        Equal(ImeState.On, shared);
        True(ImeSchedulingPolicy.TryCommitFastImeState(true, ImeState.On, target, target,
            generation, generation, ref fast, ref shared, out changed) && !changed,
            "the following aggregate observation must not repeat a suppressed transition");

        AssertFastImeCommitRejected(ImeState.Unknown, true, target, target, generation, generation,
            "Unknown must not update either baseline");
        AssertFastImeCommitRejected(ImeState.Off, false, target, target, generation, generation,
            "failed safety validation must not update either baseline");
        AssertFastImeCommitRejected(ImeState.Off, true, target, new IntPtr(102), generation, generation,
            "a changed target must not update either baseline");
        AssertFastImeCommitRejected(ImeState.Off, true, IntPtr.Zero, IntPtr.Zero, generation, generation,
            "a missing target must not update either baseline");
        AssertFastImeCommitRejected(ImeState.Off, true, target, target, generation, generation + 1,
            "a changed generation must not update either baseline");
    }

    /// <summary>無効な短周期照会結果・対象・世代では両基準値が不変であることを確認する。</summary>
    private static void AssertFastImeCommitRejected(ImeState state, bool safetyPassed,
        IntPtr queriedTarget, IntPtr currentTarget, long queriedGeneration, long currentGeneration,
        string message)
    {
        var fast = ImeState.On;
        var shared = ImeState.On;
        True(!ImeSchedulingPolicy.TryCommitFastImeState(safetyPassed, state, queriedTarget,
            currentTarget, queriedGeneration, currentGeneration, ref fast, ref shared, out var changed), message);
        True(!changed, $"{message}: rejected result must not report a transition");
        True(fast == ImeState.On, $"{message}: fast baseline must remain unchanged");
        True(shared == ImeState.On, $"{message}: shared baseline must remain unchanged");
    }

    /// <summary>同一世代の同一UIA結果を抑止し、後続の意味ある変更だけを評価する。</summary>
    private static void DistinctUiaResultsAreReevaluated()
    {
        var first = new AutomationFocusElement(true, new IntPtr(10), "Test", "Edit",
            FocusControlKind.Edit, true, false, false, null, true);
        var same = first with { Source = "Test" };
        var changed = first with { Window = new IntPtr(11) };
        True(!ImeSchedulingPolicy.IsNewUiaResult(7, same, 7, first), "same semantic snapshot is suppressed");
        True(ImeSchedulingPolicy.IsNewUiaResult(7, changed, 7, first), "later changed snapshot is reevaluated");
        True(ImeSchedulingPolicy.IsNewUiaResult(8, first, 7, first), "a new generation is reevaluated");
    }

    /// <summary>UIA結果起点の要求連鎖を防ぎ、短周期IME照会の入口条件を確認する。</summary>
    private static void FollowUpAndFastPollingAreGuarded()
    {
        True(!ImeSchedulingPolicy.ShouldRequestUia(ImeEvaluationTrigger.UiaResult, true,
            3, new IntPtr(2), new IntPtr(3), 2, new IntPtr(1), new IntPtr(3), true, true),
            "UIA follow-up must never request UIA again");
        True(ImeSchedulingPolicy.ShouldRequestUia(ImeEvaluationTrigger.WinEvent, true,
            3, new IntPtr(2), new IntPtr(3), 2, new IntPtr(1), new IntPtr(3), false, false),
            "a changed generation and root need fresh UIA data");
        True(ImeSchedulingPolicy.CanStartFastImePolling(true, true, true, true, true, true, true, true),
            "all confirmed conditions permit lightweight polling");
        True(!ImeSchedulingPolicy.CanStartFastImePolling(true, false, true, true, true, true, true, true),
            "unknown IME state cannot start lightweight polling");
        True(!ImeSchedulingPolicy.CanStartFastImePolling(true, true, true, true, true, false, true, true),
            "expired UIA data cannot start lightweight polling");
        True(!ImeSchedulingPolicy.CanStartFastImePolling(true, true, true, false, true, true, true, true),
            "missing target cannot start lightweight polling");
    }

    /// <summary>単調時刻で経過時間を測り、壁時計変更の影響を受けないことを確認する。</summary>
    /// <summary>UIA期限切れのUnknownが同一対象の確定Focused状態を壊さない。</summary>
    private static void UnknownFocusDoesNotCreateTransition()
    {
        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(1, new IntPtr(20), new IntPtr(21), new IntPtr(22));
        var edit = SampleAutomationElement();
        var now = Stopwatch.GetTimestamp();
        True(tracker.Observe(InputFocusStatus.Focused, context, false, true, edit, now).Transition,
            "initially confirmed input context can display once");
        var unknown = tracker.Observe(InputFocusStatus.Unknown, context, false, false,
            AutomationFocusElement.Unavailable("Expired"), now + 1);
        True(!unknown.Transition, "Unknown must suppress display");
        True(unknown.Confirmed == InputFocusStatus.Focused,
            "Unknown must not overwrite the prior confirmed focus state");
        var fallback = tracker.Observe(InputFocusStatus.Unknown,
            context with { Target = new IntPtr(99), TargetConfirmed = false }, false, false,
            AutomationFocusElement.Unavailable("Expired"), now + 2);
        True(!fallback.ContextChanged,
            "an unconfirmed fallback target during UIA expiry must not replace the confirmed target");
        var restored = tracker.Observe(InputFocusStatus.Focused, context, false, true, edit, now + 3);
        True(!restored.Transition, "the same UIA element returning after expiry is not a new focus entry");
        Equal(InputFocusStatus.Focused, restored.PreviousConfirmed);
        True(!ImeSchedulingPolicy.CanStartFastImePolling(true, true,
                fallback.Observed == InputFocusStatus.Focused, true, true, true, true, true),
            "Unknown must not satisfy the 100ms polling eligibility check");
    }

    /// <summary>確定したフォーカス喪失後の入力復帰は新しい遷移として一度だけ扱う。</summary>
    private static void ConfirmedFocusLossAndRegainCreatesTransition()
    {
        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(4, new IntPtr(30), new IntPtr(31), new IntPtr(32));
        var now = Stopwatch.GetTimestamp();
        var nonText = SampleAutomationElement() with
        {
            ControlType = "ControlType.Button",
            ControlKind = FocusControlKind.NonTextControl
        };
        Equal(InputFocusStatus.NotFocused,
            tracker.Observe(InputFocusStatus.NotFocused, context, false, true, nonText, now).Confirmed);
        var regained = tracker.Observe(InputFocusStatus.Focused, context, false, true,
            SampleAutomationElement(), now + 1);
        True(regained.Transition, "a confirmed loss followed by Focused is a real entry");
        Equal(InputFocusTransitionReason.ConfirmedFocusRegained, regained.Reason);
    }

    /// <summary>前面・GUIフォーカス・入力対象の実変化では以前の確定状態を引き継がない。</summary>
    private static void InputTargetChangeCreatesTransition()
    {
        var tracker = new InputFocusStateTracker();
        var now = Stopwatch.GetTimestamp();
        var first = new InputFocusContext(1, new IntPtr(40), new IntPtr(41), new IntPtr(42));
        tracker.Observe(InputFocusStatus.Focused, first, false, true, SampleAutomationElement(), now);
        var next = first with
        {
            Target = new IntPtr(43),
            GuiFocus = new IntPtr(44),
            ForegroundWindow = new IntPtr(45)
        };
        var changed = tracker.Observe(InputFocusStatus.Focused, next, false, true,
            SampleAutomationElement() with { Window = new IntPtr(2) }, now + 1);
        True(changed.ContextChanged, "a real target or GUI focus change starts a new context");
        True(changed.Transition, "a validated input field in a new context can display");
        Equal(InputFocusTransitionReason.ConfirmedContextChanged, changed.Reason);
    }

    /// <summary>WinEventだけでは再表示せず、同一HWND内の新しいUIA入力要素は確認後に利用する。</summary>
    private static void WinEventNeedsConfirmedFocusChange()
    {
        var now = Stopwatch.GetTimestamp();
        var context = new InputFocusContext(1, new IntPtr(50), new IntPtr(51), new IntPtr(52));
        var edit = SampleAutomationElement();
        var sameElementTracker = new InputFocusStateTracker();
        sameElementTracker.Observe(InputFocusStatus.Focused, context, false, true, edit, now);
        var eventOnly = sameElementTracker.Observe(InputFocusStatus.Focused,
            context with { Generation = 2 }, true, true, edit, now + 1);
        True(!eventOnly.Transition, "a WinEvent with unchanged confirmed UIA focus is insufficient");
        var enterCommit = PopupTriggerPolicy.Evaluate(new AppSettings(), true,
            textInputFocused: eventOnly.Confirmed == InputFocusStatus.Focused,
            targetAvailable: true, state: ImeState.On, stateChanged: false,
            textFocusTransition: eventOnly.Transition, foregroundWindowActivated: false);
        True(!enterCommit.ShouldShow,
            "an Enter-like commit with unchanged IME state and same input target is not an independent trigger");

        var changedElementTracker = new InputFocusStateTracker();
        changedElementTracker.Observe(InputFocusStatus.Focused, context, false, true, edit, now);
        var eventPending = changedElementTracker.Observe(InputFocusStatus.Unknown,
            context with { Generation = 2 }, true, false,
            AutomationFocusElement.Unavailable("AwaitingCurrentGeneration"), now + 2);
        True(!eventPending.Transition, "event arrival before a fresh UIA result remains suppressed");
        var newInput = edit with
        {
            ControlType = "ControlType.ComboBox",
            ControlKind = FocusControlKind.ComboBox,
            HasValuePattern = true,
            ValueIsReadOnly = false
        };
        var confirmedMove = changedElementTracker.Observe(InputFocusStatus.Focused,
            context with { Generation = 2 }, false, true, newInput, now + 3);
        True(confirmedMove.Transition, "a fresh changed input element validates the focus event");
        Equal(InputFocusTransitionReason.FocusEventAndUiaElementChanged, confirmedMove.Reason);
    }

    /// <summary>fallback受入れ直後の同一前面・GUIコンテキストにおける新鮮UIA追認を二重表示にしない。</summary>
    private static void FreshUiaDoesNotRepeatFallbackTransition()
    {
        var tracker = new InputFocusStateTracker();
        var now = Stopwatch.GetTimestamp();
        var priorContext = new InputFocusContext(3, new IntPtr(30), new IntPtr(31),
            new IntPtr(32), new IntPtr(30));
        tracker.Observe(InputFocusStatus.Focused, priorContext, false, true,
            SampleAutomationElement() with { Window = new IntPtr(32) }, now);
        var fallbackContext = priorContext with { Target = new IntPtr(33) };
        var fallback = new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback);
        var first = tracker.Observe(fallback, fallbackContext, false, false,
            AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + 1);
        True(first.Transition, "a context entry can use the existing caret fallback");

        var returnedTargetContext = fallbackContext with { Target = new IntPtr(34) };
        var freshUnknown = new AutomationFocusElement(true, new IntPtr(33), "UIAutomationFocusedElement",
            "ControlType.Pane", FocusControlKind.Unknown, false, null, false, null, false);
        var confirmation = tracker.Observe(
            new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.UiaUnknownWithCaret),
            returnedTargetContext, false, true, freshUnknown, now + 2);
        True(!confirmation.Transition, "fresh unknown UIA on the same foreground GUI context is only confirmation");
        Equal(InputFocusTransitionReason.DuplicateFallbackConfirmationSuppressed, confirmation.Reason);

        var changedField = returnedTargetContext with { Target = new IntPtr(35) };
        var eventAndElementChange = tracker.Observe(
            new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.UiaInputElement),
            changedField, true, true, SampleAutomationElement() with { Window = new IntPtr(35) }, now + 3);
        True(eventAndElementChange.Transition,
            "a later fresh explicit input element and correlated focus event can still represent another field");
    }

    /// <summary>同一コンテキストのUIA一時欠落が、キャレットだけで確認済み入力不可を覆さないことを検証する。</summary>
    private static void UiaLossDoesNotRegainFocusFromCaretAlone()
    {
        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(1, new IntPtr(60), new IntPtr(61), new IntPtr(62));
        var now = Stopwatch.GetTimestamp();
        var readOnlyDocument = SampleAutomationElement() with
        {
            ControlType = "ControlType.Document",
            ControlKind = FocusControlKind.Document,
            HasValuePattern = false,
            ValueIsReadOnly = null,
            HasTextPattern = true,
            TextIsReadOnly = true
        };
        var notFocused = tracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            readOnlyDocument, now);
        Equal(InputFocusStatus.NotFocused, notFocused.Confirmed);

        var fallback = new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback);
        for (var index = 1; index <= 4; index++)
        {
            var held = tracker.Observe(fallback, context, false, false,
                AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + index);
            Equal(InputFocusStatus.Focused, held.Observed);
            Equal(InputFocusEvidence.CaretFallback, held.Evidence);
            Equal(InputFocusStatus.NotFocused, held.PreviousConfirmed);
            Equal(InputFocusStatus.NotFocused, held.Confirmed);
            True(!held.Transition, "same-context UIA loss and caret alone cannot create a focus transition");
            Equal(InputFocusStateUpdateReason.FallbackPreservedPriorState, held.StateUpdateReason);
            var popup = PopupTriggerPolicy.Evaluate(new AppSettings(), true,
                held.Confirmed == InputFocusStatus.Focused, true, ImeState.On,
                stateChanged: false, textFocusTransition: held.Transition, foregroundWindowActivated: false);
            True(!popup.ShouldShow, "raw caret fallback does not reach the text-focus display policy");
        }

        var recovered = tracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            readOnlyDocument, now + 5);
        Equal(InputFocusStatus.NotFocused, recovered.Confirmed);
        True(!recovered.Transition, "the read-only UIA result resumes without a transition");
    }

    /// <summary>UIA欠落中は確認済みFocusedも維持し、同じ入力中に再表示を要求しないことを検証する。</summary>
    private static void UiaLossPreservesFocusedState()
    {
        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(1, new IntPtr(70), new IntPtr(71), new IntPtr(72));
        var now = Stopwatch.GetTimestamp();
        tracker.Observe(InputFocusStatus.Focused, context, false, true, SampleAutomationElement(), now);
        var fallback = new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback);
        var held = tracker.Observe(fallback, context, false, false,
            AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + 1);
        Equal(InputFocusStatus.Focused, held.PreviousConfirmed);
        Equal(InputFocusStatus.Focused, held.Confirmed);
        True(!held.Transition, "a fallback in an already-focused context is not a new entry");
        Equal(InputFocusStateUpdateReason.FallbackPreservedPriorState, held.StateUpdateReason);
        var popup = PopupTriggerPolicy.Evaluate(new AppSettings(), true,
            held.Confirmed == InputFocusStatus.Focused, true, ImeState.On,
            stateChanged: true, textFocusTransition: held.Transition, foregroundWindowActivated: false);
        True(popup.ShouldShow && popup.ImeChange,
            "an IME state change remains visible while the confirmed input focus is retained");
    }

    /// <summary>既知の入力不可から、現世代の前面フォーカスイベントとキャレットで再入力を確認できることを検証する。</summary>
    private static void CurrentFocusEventConfirmsCaretFallback()
    {
        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(1, new IntPtr(80), new IntPtr(81), new IntPtr(82));
        var now = Stopwatch.GetTimestamp();
        var nonText = SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl };
        tracker.Observe(InputFocusStatus.NotFocused, context, false, true, nonText, now);

        var nextGeneration = context with { Generation = 2 };
        var fallback = new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback);
        var regained = tracker.Observe(fallback, nextGeneration, true, false,
            AutomationFocusElement.Unavailable("AwaitingCurrentGeneration"), now + 1);
        True(regained.Transition, "a current event plus current caret can confirm same-context input entry");
        Equal(InputFocusStatus.Focused, regained.Confirmed);
        Equal(InputFocusStateUpdateReason.FallbackAcceptedForFocusEvent, regained.StateUpdateReason);
        Equal(InputFocusTransitionReason.FocusEventAndConfirmedFocusRegained, regained.Reason);
    }

    /// <summary>古いイベントと入力開始を裏付けない内部イベントが代替根拠を確定しないことを検証する。</summary>
    private static void StaleFocusEventCannotConfirmCaretFallback()
    {
        var context = new InputFocusContext(1, new IntPtr(90), new IntPtr(91), new IntPtr(92));
        var fallback = new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback);
        var unavailable = AutomationFocusElement.Unavailable("NoCurrentAutomationResult");
        var now = Stopwatch.GetTimestamp();

        var staleTracker = new InputFocusStateTracker();
        staleTracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl }, now);
        staleTracker.Observe(InputFocusStatus.Unknown, context with { Generation = 2 }, true, false,
            unavailable, now + 1);
        var expired = staleTracker.Observe(fallback, context with { Generation = 2 }, false, false,
            unavailable, now + Stopwatch.Frequency);
        Equal(InputFocusStatus.NotFocused, expired.Confirmed);
        True(!expired.Transition, "an event older than the retention window is discarded");

        var internalEventTracker = new InputFocusStateTracker();
        internalEventTracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl }, now);
        var internalEvent = internalEventTracker.Observe(fallback, context, true, false,
            unavailable, now + 1);
        Equal(InputFocusStatus.NotFocused, internalEvent.Confirmed);
        True(!internalEvent.Transition, "an event without a new focus generation is not accepted as input entry");

        var unrelatedEventTracker = new InputFocusStateTracker();
        unrelatedEventTracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl }, now);
        var unrelatedEventIsRejected = InputFocusStateTracker.CanConfirmFocusEvent(
            belongsToForeground: true, caretBelongsToForeground: true,
            matchesGuiFocus: false, matchesCaret: false);
        True(!unrelatedEventIsRejected,
            "a foreground event unrelated to the current GUI focus and caret is not corroborating evidence");
        var unrelatedEvent = unrelatedEventTracker.Observe(fallback, context with { Generation = 2 },
            unrelatedEventIsRejected, false, unavailable, now + 1);
        Equal(InputFocusStatus.NotFocused, unrelatedEvent.Confirmed);
        True(!unrelatedEvent.Transition, "an unrelated internal foreground event cannot confirm input entry");
    }

    /// <summary>強いUIA復帰が保留中の既知フォーカス喪失を消費し、後着イベントで再表示しないことを検証する。</summary>
    private static void StrongUiaRecoveryConsumesPendingFocusLoss()
    {
        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(1, new IntPtr(110), new IntPtr(111), new IntPtr(112));
        var now = Stopwatch.GetTimestamp();
        var nonText = SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl };
        tracker.Observe(InputFocusStatus.NotFocused, context, false, true, nonText, now);

        var nextGeneration = context with { Generation = 2 };
        tracker.Observe(InputFocusStatus.Unknown, nextGeneration, false, false,
            AutomationFocusElement.Unavailable("AwaitingCurrentGeneration"), now + 1);
        var recovered = tracker.Observe(InputFocusStatus.Focused, nextGeneration, false, true,
            SampleAutomationElement(), now + 2);
        True(recovered.Transition, "fresh writable UIA confirms the real input entry");
        Equal(InputFocusStatus.Focused, recovered.Confirmed);

        var laterEvent = tracker.Observe(
            new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback),
            nextGeneration, true, false, AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + 3);
        True(!laterEvent.Transition, "a later event cannot replay an already-confirmed focus entry");
        Equal(InputFocusStatus.Focused, laterEvent.Confirmed);
    }

    /// <summary>新鮮UIAのUnknown要素に対する既存キャレット補完を一時欠落扱いで止めないことを検証する。</summary>
    private static void FreshUnknownUiaKeepsCaretFallback()
    {
        var observation = TextInputFocusClassifier.ClassifyObservation(true,
            FocusControlKind.Unknown, false, null, false, null, false, true, true);
        Equal(InputFocusStatus.Focused, observation.Status);
        Equal(InputFocusEvidence.UiaUnknownWithCaret, observation.Evidence);

        var tracker = new InputFocusStateTracker();
        var context = new InputFocusContext(1, new IntPtr(120), new IntPtr(121), new IntPtr(122));
        var now = Stopwatch.GetTimestamp();
        var unknownElement = SampleAutomationElement() with
        {
            ControlKind = FocusControlKind.Unknown,
            ControlType = "ControlType.Custom"
        };
        tracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl }, now);
        var result = tracker.Observe(observation, context, false, true, unknownElement, now + 1);
        True(result.Transition,
            "a fresh UIA observation with an unknown control type and current caret retains existing fallback behavior");

        var guiOnlyObservation = TextInputFocusClassifier.ClassifyObservation(true,
            FocusControlKind.Unknown, false, null, false, null, true, false, true);
        Equal(InputFocusStatus.Focused, guiOnlyObservation.Status);
        Equal(InputFocusEvidence.UiaUnknownWithGuiFocus, guiOnlyObservation.Evidence);
        var guiTracker = new InputFocusStateTracker();
        guiTracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl }, now);
        var guiResult = guiTracker.Observe(guiOnlyObservation, context, false, true,
            unknownElement, now + 1);
        True(guiResult.Transition,
            "fresh UIA keyboard-focus evidence plus current GUI focus retains the existing fallback");

        var unavailableGuiTracker = new InputFocusStateTracker();
        unavailableGuiTracker.Observe(InputFocusStatus.NotFocused, context, false, true,
            SampleAutomationElement() with { ControlKind = FocusControlKind.NonTextControl }, now);
        var unavailableGuiFallback = unavailableGuiTracker.Observe(
            new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.GuiFocusFallback),
            context, false, false, AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + 1);
        Equal(InputFocusStatus.NotFocused, unavailableGuiFallback.Confirmed);
        True(!unavailableGuiFallback.Transition,
            "GUI fallback from an unavailable UIA result alone cannot replace confirmed NotFocused");
    }

    /// <summary>起動・前面コンテキスト進入時の恒常的UIA利用不能と、情報不足からのUIA回復を検証する。</summary>
    private static void FallbackContextEntryAndUiaRecoveryWork()
    {
        var tracker = new InputFocusStateTracker();
        var firstContext = new InputFocusContext(1, new IntPtr(100), new IntPtr(101), new IntPtr(102));
        var now = Stopwatch.GetTimestamp();
        var fallback = new InputFocusObservation(InputFocusStatus.Focused, InputFocusEvidence.CaretFallback);
        var startup = tracker.Observe(fallback, firstContext, false, false,
            AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now);
        True(startup.Transition, "startup context entry accepts current caret evidence when UIA is unavailable");
        Equal(InputFocusStateUpdateReason.FallbackAcceptedForContextEntry, startup.StateUpdateReason);

        var ongoing = tracker.Observe(fallback, firstContext, false, false,
            AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + 1);
        True(!ongoing.Transition, "permanently unavailable UIA does not cause repeated display in the same context");
        Equal(InputFocusStatus.Focused, ongoing.Confirmed);

        var nextContext = firstContext with
        {
            ForegroundWindow = new IntPtr(103),
            ForegroundRoot = new IntPtr(104),
            GuiFocus = new IntPtr(105),
            Generation = 2
        };
        var foregroundEntry = tracker.Observe(fallback, nextContext, false, false,
            AutomationFocusElement.Unavailable("NoCurrentAutomationResult"), now + 2);
        True(foregroundEntry.Transition, "a real foreground and GUI focus change opens a new input context");

        var unknownTracker = new InputFocusStateTracker();
        var unknown = unknownTracker.Observe(InputFocusStatus.Unknown, firstContext, false, false,
            AutomationFocusElement.Unavailable("NoFocusedElement"), now);
        Equal(InputFocusStatus.Unknown, unknown.Confirmed);
        var recovered = unknownTracker.Observe(InputFocusStatus.Focused, firstContext, false, true,
            SampleAutomationElement(), now + 1);
        True(recovered.Transition, "a fresh writable UIA result can recover from Unknown");
        Equal(InputFocusStatus.Focused, recovered.Confirmed);
    }

    /// <summary>Unknown中はIME表示を抑止しつつ、状態変化を再検証後に評価できるようにする。</summary>
    private static void UnknownFocusPreservesImeChange()
    {
        var settings = new AppSettings
        {
            ShowOnImeChange = true,
            ShowOnTextFocus = false,
            ShowOnWindowChange = false
        };
        var baseline = ImeState.Off;
        var current = ImeState.On;
        True(!ImeSchedulingPolicy.MayCommitImeBaseline(InputFocusStatus.Unknown),
            "Unknown must not consume the last confirmed IME baseline");
        var changedWhileUnknown = current != baseline;
        var suppressed = PopupTriggerPolicy.Evaluate(settings, true, false, true,
            current, changedWhileUnknown, false, false);
        True(!suppressed.ShouldShow, "Unknown focus still suppresses display");
        True(baseline == ImeState.Off, "the shared baseline remains stable during Unknown");

        True(ImeSchedulingPolicy.MayCommitImeBaseline(InputFocusStatus.Focused),
            "a later confirmed focus may commit the baseline");
        var resumed = PopupTriggerPolicy.Evaluate(settings, true, true, true,
            current, current != baseline, false, false);
        True(resumed.ShouldShow && resumed.ImeChange,
            "a state change observed during Unknown remains available after focus is confirmed");
    }

    private static void DiagnosticTimingUsesStopwatch()
    {
        var started = Stopwatch.GetTimestamp();
        Thread.SpinWait(1000);
        var ended = Stopwatch.GetTimestamp();
        True(ended >= started, "monotonic timestamp should not move backwards");
        True(Stopwatch.GetElapsedTime(started, ended) >= TimeSpan.Zero, "elapsed time should be non-negative");
    }

    /// <summary>不正なログパスが失敗結果になり、呼び出し側へ例外を漏らさない。</summary>
    private static void DiagnosticFileFailureIsIsolated()
    {
        True(!DiagnosticLog.TryAppendSafely("bad\0diagnostics.log", "line\n", 128),
            "an invalid file path should be reported as a contained failure");
    }

    /// <summary>ビルド構成に応じて診断専用のID管理・イベント・採番型が含まれるか確認する。</summary>
    private static void DiagnosticSupportTypesMatchBuildFlavor()
    {
        var assembly = typeof(ImeMonitor).Assembly;
        var identitiesPresent = assembly.GetType("IMESign.DiagnosticWindowIdentity") is not null;
        var eventsPresent = assembly.GetType("IMESign.DiagnosticWinEventBuffer") is not null;
        var sequencerPresent = assembly.GetType("IMESign.DiagnosticLogQueueWriter") is not null;
#if IMESIGN_ENABLE_DIAGNOSTICS
        True(identitiesPresent && eventsPresent && sequencerPresent,
            "diagnostic build must contain its explicitly enabled instrumentation types");
#else
        True(!identitiesPresent && !eventsPresent && !sequencerPresent,
            "standard build must not contain diagnostic-only instrumentation types");
#endif
    }

#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>描画購読を置換・抑止・終了したとき静的イベントから解除する。</summary>
    /// <summary>RuntimeIdが変化・一致・未取得の各状態を混同しないことを確認する。</summary>
    private static void RuntimeIdComparisonIsTriState()
    {
        var baseline = AutomationRuntimeIdPolicy.Compare(null, [11, 21]);
        Equal(AutomationRuntimeIdComparison.Baseline, baseline.Status);
        var same = AutomationRuntimeIdPolicy.Compare(baseline.Next, [11, 21]);
        Equal(AutomationRuntimeIdComparison.Unchanged, same.Status);
        var changed = AutomationRuntimeIdPolicy.Compare(same.Next, [11, 22]);
        Equal(AutomationRuntimeIdComparison.Changed, changed.Status);
        var unavailable = AutomationRuntimeIdPolicy.Compare(changed.Next, null);
        Equal(AutomationRuntimeIdComparison.Unavailable, unavailable.Status);
        Equal<AutomationRuntimeIdFingerprint?>(null, unavailable.Next);
        var oversized = AutomationRuntimeIdPolicy.Compare(changed.Next,
            Enumerable.Range(0, AutomationRuntimeIdPolicy.MaximumComponents + 1).ToArray());
        Equal(AutomationRuntimeIdComparison.Unavailable, oversized.Status);
        Equal<AutomationRuntimeIdFingerprint?>(null, oversized.Next);
    }

    /// <summary>同じRuntimeIdは再評価せず、実際の要素識別子変化はUIA再評価へ反映する。</summary>
    private static void RuntimeIdChangeAffectsEvaluation()
    {
        var first = new AutomationFocusElement(true, new IntPtr(10), "Test", "Edit",
            FocusControlKind.Edit, true, false, false, null, true)
        { RuntimeIdComparison = AutomationRuntimeIdComparison.Baseline };
        var sameElement = first with { RuntimeIdComparison = AutomationRuntimeIdComparison.Changed };
        True(ImeSchedulingPolicy.IsNewUiaResult(9, sameElement, 9, first),
            "a changed transient element identity must schedule the current focus reevaluation");
    }

    /// <summary>HWND関係が判定不能な場合に、別Rootという不一致へ誤分類しないことを確認する。</summary>
    private static void DiagnosticWindowRelationsDistinguishUnknown()
    {
        Equal(DiagnosticWindowRelation.Unknown,
            DiagnosticWindowRelationPolicy.Classify(false, false, false, false, false));
        Equal(DiagnosticWindowRelation.ParentChild,
            DiagnosticWindowRelationPolicy.Classify(true, false, true, true, true));
        Equal(DiagnosticWindowRelation.SameRootSeparateWindow,
            DiagnosticWindowRelationPolicy.Classify(true, false, false, true, true));
        Equal(DiagnosticWindowRelation.DifferentRoot,
            DiagnosticWindowRelationPolicy.Classify(true, false, false, true, false));
        Equal(DiagnosticWindowRelation.Unknown,
            DiagnosticWindowRelationPolicy.Classify(true, false, false, false, false));
    }

#if IMESIGN_ENABLE_DIAGNOSTICS
    /// <summary>既知クラスだけを記録し、未知の文字列や個人情報風文字列を固定値に置換する。</summary>
    private static void DiagnosticClassNamesUseAllowlist()
    {
        Equal("_WwG", DiagnosticWindowIdentity.FilterClassName("_WwG"));
        Equal("EXCEL7", DiagnosticWindowIdentity.FilterClassName("EXCEL7"));
        Equal("Other", DiagnosticWindowIdentity.FilterClassName("CustomerDocumentWindow"));
        Equal("Other", DiagnosticWindowIdentity.FilterClassName("private-user@example.test"));
        Equal("Other", DiagnosticWindowIdentity.FilterClassName(null));
    }

    /// <summary>同一HWNDの並行別名が一致し、登録上限後は件数と世代を制限する。</summary>
    private static void DiagnosticWindowAliasesAreStableAndBounded()
    {
        var identities = new DiagnosticWindowIdentity();
        var aliases = new string[32];
        Parallel.For(0, aliases.Length, index =>
            aliases[index] = identities.Get(new IntPtr(0x1234), false).Id);
        True(aliases.All(alias => alias == aliases[0]), "concurrent reads must return one stable alias");

        for (var index = 1; index <= DiagnosticWindowIdentity.Capacity; index++)
        {
            _ = identities.Get(new IntPtr(0x1234), false);
            _ = identities.Get(new IntPtr(0x2000 + index), false);
        }
        Equal(aliases[0], identities.Get(new IntPtr(0x1234), false).Id);
        var snapshot = identities.Snapshot();
        Equal(DiagnosticWindowIdentity.Capacity, snapshot.Count);
        True(snapshot.EvictedCount > 0, "bounded registry must report evictions");
        True(snapshot.Generation > 0, "evictions must advance the registry generation");
    }

    /// <summary>イベントバッファ満杯時に新規行を捨て、破棄総数を次回サンプルへ返す。</summary>
    private static void DiagnosticWinEventBufferIsBounded()
    {
        var buffer = new DiagnosticWinEventBuffer();
        for (var index = 1; index <= DiagnosticWinEventBuffer.Capacity; index++)
            True(buffer.TryAdd(index, 0x8005, new IntPtr(index), -4, 0, 1, (uint)index, index),
                "event should fit before capacity");
        True(!buffer.TryAdd(DiagnosticWinEventBuffer.Capacity + 1, 0x8005, IntPtr.Zero,
            -4, 0, 1, 257, 257), "full buffer must reject without waiting");

        var drained = new DiagnosticWinEvent[DiagnosticWinEventBuffer.Capacity];
        var result = buffer.DrainTo(drained);
        Equal(DiagnosticWinEventBuffer.Capacity, result.Count);
        Equal(1L, result.DroppedTotal);
        Equal(1L, drained[0].EventId);
        Equal((long)DiagnosticWinEventBuffer.Capacity, drained[^1].EventId);
    }

    /// <summary>受理行だけを連番化し、キュー満杯後の累積欠落数を次行へ載せる。</summary>
    private static void DiagnosticLogSequenceTracksAcceptedRows()
    {
        using var queue = new BlockingCollection<string>(1);
        var writer = new DiagnosticLogQueueWriter("test-run");
        True(writer.TryEnqueue(queue, "time\tFIRST\tValue=1\n"), "first row should be accepted");
        True(!writer.TryEnqueue(queue, "time\tDROPPED\tValue=2\n"), "full queue should not wait");
        var first = queue.Take();
        True(first.Contains("LogSeq=1", StringComparison.Ordinal), "first accepted row should use sequence one");
        True(writer.TryEnqueue(queue, "time\tTHIRD\tValue=3\n"), "row should fit after drain");
        var third = queue.Take();
        True(third.Contains("LogSeq=2", StringComparison.Ordinal), "rejected row must not consume a sequence");
        True(third.Contains("DroppedBefore=1", StringComparison.Ordinal), "next row must expose the dropped row");
        var snapshot = writer.Snapshot();
        Equal(2L, snapshot.Sequence);
        Equal(1L, snapshot.Dropped);
        var finalNotice = writer.CreateFinalDropNotice(snapshot.Dropped);
        True(finalNotice is not null && finalNotice.Contains("LogSeq=3", StringComparison.Ordinal),
            "final drop notice should continue the accepted sequence");
        True(finalNotice!.Contains("DroppedBefore=1", StringComparison.Ordinal),
            "final notice should expose losses even without a later queue row");
    }
#endif

    /// <summary>既存遷移条件と同じ優先順で、診断理由が入力状態・対象・WinEventを示す。</summary>

    private static void LaterSuppressionPreservesRenderMeasurement()
    {
        var window = new IndicatorWindow();
        var timestamp = Stopwatch.GetTimestamp();
        window.StartRenderNotification(1, 1, timestamp);
        True(window.IsRenderNotificationSubscribed, "accepted display should subscribe");
        // 250ms後の別サンプルで表示抑止になっても、先行要求の計測を終了しない。
        True(!window.EndRenderNotification(2, "DisplaySuppressed"), "unrelated suppressed ID must not cancel the active display");
        True(window.IsRenderNotificationSubscribed, "render measurement should remain subscribed");
        window.StopDiagnostics();
        True(!window.IsRenderNotificationSubscribed, "shutdown should unsubscribe");
        window.Close();
    }

    /// <summary>別の表示要求による置換で古いDisplayIdだけが終了することを確認する。</summary>
    private static void RenderReplacementEndsPreviousMeasurement()
    {
        var window = new IndicatorWindow();
        var timestamp = Stopwatch.GetTimestamp();
        window.StartRenderNotification(1, 10, timestamp);
        window.StartRenderNotification(2, 11, timestamp);
        Equal("DisplayId=10 Notified=False Reason=Replaced", window.LastRenderTermination);
        Equal(11L, window.ActiveRenderDisplayId);
        True(window.IsRenderNotificationSubscribed, "new request should retain its subscription");
        window.StopDiagnostics();
        window.Close();
    }

    /// <summary>古いイベントデリゲートが新しい表示要求へ通知を誤帰属しないことを確認する。</summary>
    private static void StaleRenderNotificationCannotCompleteNewRequest()
    {
        var window = new IndicatorWindow();
        var timestamp = Stopwatch.GetTimestamp();
        window.StartRenderNotification(1, 20, timestamp);
        var field = typeof(IndicatorWindow).GetField("_renderHandler", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var staleHandler = (EventHandler)field.GetValue(window)!;
        window.StartRenderNotification(2, 21, timestamp);
        staleHandler(window, EventArgs.Empty);
        Equal(21L, window.ActiveRenderDisplayId);
        True(window.IsRenderNotificationSubscribed, "stale callback must not detach the current request");
        window.StopDiagnostics();
        window.Close();
    }

    /// <summary>通知未取得時にDisplayIdと終了理由が記録されることを確認する。</summary>
    private static void RenderEndRecordsMissingNotificationReason()
    {
        var window = new IndicatorWindow();
        window.StartRenderNotification(3, 30, Stopwatch.GetTimestamp());
        // Dispatcherが停止していた場合でも、再開後にタイマーTickが処理される経路を直接実行する。
        var timerTick = typeof(IndicatorWindow).GetMethod("OnHideTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        timerTick.Invoke(window, [null, EventArgs.Empty]);
        Equal("DisplayId=30 Notified=False Reason=Timeout", window.LastRenderTermination);
        True(!window.IsRenderNotificationSubscribed, "timeout should unsubscribe");
        window.Close();
    }

    /// <summary>複数イベントをまとめても最初と最後のID・時刻・件数を保持する。</summary>
    private static void EventBatchPreservesBounds()
    {
        long firstId = 0, firstTimestamp = 0, lastId = 0, lastTimestamp = 0;
        var count = 0;
        DiagnosticEventBatchPolicy.Add(ref firstId, ref firstTimestamp, ref lastId, ref lastTimestamp,
            ref count, 10, 100);
        DiagnosticEventBatchPolicy.Add(ref firstId, ref firstTimestamp, ref lastId, ref lastTimestamp,
            ref count, 11, 200);
        Equal(10L, firstId);
        Equal(100L, firstTimestamp);
        Equal(11L, lastId);
        Equal(200L, lastTimestamp);
        Equal(2, count);
        Equal(150L, 250L - firstTimestamp);
        Equal(50L, 250L - lastTimestamp);
    }
#endif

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
