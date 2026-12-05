using System.Text.Json;
using System.IO;

namespace IMESign;

/// <summary>ユーザー設定の保存形式と、初回起動時にだけ使う既定値をまとめる。</summary>
internal sealed class AppSettings
{
    /// <summary>インデント付きJSONを書き出す不変設定。保存ごとに再生成すると無駄な解析コストが出る。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    /// <summary>初回起動と明示リセットで共通して使う表示サイズ・時間の既定値。</summary>
    internal const int DefaultSize = 32;
    internal const double DefaultDurationSeconds = 1;

    // プロパティ初期値は設定ファイルがまだ存在しない場合と明示リセット時の既定値。
    // JSONに既存値があればデシリアライズ後にその値を維持し、Validateは許容範囲だけを整える。
    /// <summary>アプリ全体のポップアップ機能が有効か。初期状態では有効。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>表示幅・高さをDIPで表す。16/32/48/64を許可し、初回値は32。</summary>
    public int Size { get; set; } = DefaultSize;
    /// <summary>表示後に隠すまでの秒数。選択肢は0.5/1/2、初回値は1。</summary>
    public double DurationSeconds { get; set; } = DefaultDurationSeconds;
    /// <summary>文字入力可能なフォーカス中のIME ON/OFF変化で表示するか。</summary>
    public bool ShowOnImeChange { get; set; } = true;
    /// <summary>入力可能要素へフォーカスしたとき表示するか。</summary>
    public bool ShowOnTextFocus { get; set; } = true;
    /// <summary>IME状態を取得できた新しい前面アプリへ切り替えたとき表示するか。</summary>
    public bool ShowOnWindowChange { get; set; } = true;
    /// <summary>ユーザーサインイン後にWindowsのRun登録から起動するか。初期値は無効。</summary>
    public bool RunAtStartup { get; set; }
    /// <summary>IME ONに使うユーザーPNGパス。nullなら埋め込み標準画像。</summary>
    public string? OnImagePath { get; set; }
    /// <summary>IME OFFに使うユーザーPNGパス。nullなら埋め込み標準画像。</summary>
    public string? OffImagePath { get; set; }

    /// <summary>現在のWindowsユーザーに属する設定ファイルの場所を返す。</summary>
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IMESign", "settings.json");
    /// <summary>主設定ファイルに対応する退避先パスを作る。</summary>
    private static string BackupPath(string filePath) => filePath + ".bak";

    /// <summary>標準のユーザー設定ファイルから設定を読み込む。</summary>
    public static AppSettings Load() => LoadFrom(FilePath);

    /// <summary>指定ファイル、次にバックアップを読み、両方が壊れている場合は既定値で上書きせず失敗する。</summary>
    /// <param name="filePath">テスト時にも差し替え可能な設定ファイルパス。</param>
    /// <returns>検証済み設定。保存済みファイルがない場合のみ新しい既定設定。</returns>
    internal static AppSettings LoadFrom(string filePath)
    {
        var persistedFileFound = false;
        Exception? loadFailure = null;
        foreach (var candidate in new[] { filePath, BackupPath(filePath) })
        {
            if (!File.Exists(candidate)) continue;
            persistedFileFound = true;
            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(candidate)) ?? new AppSettings();
                settings.Validate();
                if (candidate != filePath)
                {
                    try { File.Copy(candidate, filePath, overwrite: true); }
                    catch (Exception ex) when (IsStorageException(ex))
                    {
                        DiagnosticLog.Write("SETTINGS_RECOVERY_COPY_FAILED", $"Exception={ex.GetType().Name}");
                    }
                }
                DiagnosticLog.Write("SETTINGS_LOAD_SUCCESS", $"Source={(candidate == filePath ? "Primary" : "Backup")}");
                return settings;
            }
            catch (Exception ex) when (IsStorageException(ex) || ex is JsonException)
            {
                loadFailure = ex;
                DiagnosticLog.Write("SETTINGS_LOAD_FAILED", $"Source={(candidate == filePath ? "Primary" : "Backup")} Exception={ex.GetType().Name}");
            }
        }
        if (persistedFileFound)
        {
            DiagnosticLog.Write("SETTINGS_LOAD_ABORTED", $"Reason=NoValidPersistedSettings Exception={loadFailure?.GetType().Name ?? "Unknown"}");
            throw new InvalidDataException("保存済み設定を読み込めず、バックアップからも復元できません。設定ファイルは初期化していません。", loadFailure);
        }
        DiagnosticLog.Write("SETTINGS_LOAD_DEFAULTS", "Reason=NoValidPersistedSettings");
        return new AppSettings();
    }

    /// <summary>標準位置へ現在の設定を原子的に保存し、直前の正常値をバックアップする。</summary>
    public void Save() => SaveTo(FilePath);

    /// <summary>指定位置へ一時ファイル経由で保存し、途中失敗によるJSON切断を避ける。</summary>
    /// <param name="filePath">保存対象。テストでは一時ディレクトリを使用する。</param>
    internal void SaveTo(string filePath)
    {
        Validate();
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        Directory.CreateDirectory(directory);
        var fullPath = Path.GetFullPath(filePath);
        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(temporaryPath, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (File.Exists(fullPath)) File.Copy(fullPath, BackupPath(fullPath), overwrite: true);
            File.Move(temporaryPath, fullPath, overwrite: true);
            DiagnosticLog.Write("SETTINGS_SAVE_SUCCESS", "AtomicReplace=true");
        }
        catch (Exception ex) when (IsStorageException(ex))
        {
            DiagnosticLog.Write("SETTINGS_SAVE_FAILED", $"Exception={ex.GetType().Name}");
            throw;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (Exception ex) when (IsStorageException(ex))
            {
                DiagnosticLog.Write("SETTINGS_TEMP_CLEANUP_FAILED", $"Exception={ex.GetType().Name}");
            }
        }
    }

    /// <summary>ユーザー設定とバックアップを明示的に削除し、次回ロードを初回状態にする。</summary>
    public static void Reset() => ResetAt(FilePath);

    /// <summary>指定した設定ファイルとバックアップを削除する。画面の下書きリセットとは別処理。</summary>
    /// <param name="filePath">削除対象となる設定ファイル。</param>
    internal static void ResetAt(string filePath)
    {
        foreach (var path in new[] { filePath, BackupPath(filePath) })
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (IsStorageException(ex))
            {
                DiagnosticLog.Write("SETTINGS_RESET_FAILED", $"Target={(path == filePath ? "Primary" : "Backup")} Exception={ex.GetType().Name}");
                throw;
            }
        }
        DiagnosticLog.Write("SETTINGS_RESET", "ExplicitReset=true");
    }

    /// <summary>このインスタンスを初期設定へ戻す。呼び出し元が保存するまで永続化はしない。</summary>
    public void RestoreDefaults()
    {
        Enabled = true;
        Size = DefaultSize;
        DurationSeconds = DefaultDurationSeconds;
        ShowOnImeChange = ShowOnTextFocus = ShowOnWindowChange = true;
        RunAtStartup = false;
        OnImagePath = OffImagePath = null;
    }

    /// <summary>古い設定形式も読み込めるよう、値を現行UIが扱う選択肢へ正規化する。</summary>
    private void Validate()
    {
        if (Size is not (16 or 32 or 48 or 64)) Size = DefaultSize;
        if (DurationSeconds is not (.5 or 1 or 2)) DurationSeconds = DefaultDurationSeconds;
        OnImagePath = string.IsNullOrWhiteSpace(OnImagePath) ? null : OnImagePath;
        OffImagePath = string.IsNullOrWhiteSpace(OffImagePath) ? null : OffImagePath;
    }

    /// <summary>設定ファイル操作で回復可能として扱う例外の種類を識別する。</summary>
    private static bool IsStorageException(Exception ex) => ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or NotSupportedException;
}
