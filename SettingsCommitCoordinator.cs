using System.IO;

namespace IMESign;

/// <summary>設定確定処理がどの段階で失敗したかを画面へ伝える。</summary>
internal enum SettingsCommitFailure
{
    /// <summary>すべての必要な保存処理が成功した。</summary>
    None,
    /// <summary>Windows起動時の登録変更に失敗し、設定保存へ進まなかった。</summary>
    StartupRegistration,
    /// <summary>設定ファイルの保存に失敗したが、起動登録の復元は成功した。</summary>
    SettingsPersistence,
    /// <summary>起動登録または設定保存が失敗し、元の起動登録状態へ戻せなかった。</summary>
    StartupRollback
}

/// <summary>保存成否と起動登録の復元成否を分離した、設定確定処理の結果。</summary>
/// <param name="Succeeded">必要な処理がすべて成功したか。</param>
/// <param name="Failure">失敗した段階。成功時はNone。</param>
/// <param name="SettingsPersisted">設定ファイルへ新しい値を書き込めたか。</param>
/// <param name="StartupRollbackSucceeded">変更済み起動登録を元に戻せたか。</param>
/// <param name="ExceptionType">診断用の例外型名。例外本文や設定値は含まない。</param>
internal sealed record SettingsCommitResult(
    bool Succeeded,
    SettingsCommitFailure Failure,
    bool SettingsPersisted,
    bool StartupRollbackSucceeded,
    string? ExceptionType)
{
    /// <summary>保存が成功した結果を作る。</summary>
    public static SettingsCommitResult Success() => new(true, SettingsCommitFailure.None, true, true, null);

    /// <summary>起動登録の状態を取得できず、何も変更しなかった結果を作る。</summary>
    /// <param name="exception">失敗したAPIの例外。表示用には型名だけを使う。</param>
    public static SettingsCommitResult StartupRegistrationFailed(Exception exception) =>
        new(false, SettingsCommitFailure.StartupRegistration, false, true, exception.GetType().Name);

    /// <summary>設定保存失敗を、起動登録復元の成否とともに表す。</summary>
    /// <param name="exception">設定ファイル保存の例外。</param>
    /// <param name="rollbackSucceeded">起動登録を元の値へ戻せたか。</param>
    /// <param name="rollbackException">復元にも失敗した場合の例外。</param>
    public static SettingsCommitResult PersistenceFailed(Exception exception, bool rollbackSucceeded, Exception? rollbackException = null) =>
        new(false,
            rollbackSucceeded ? SettingsCommitFailure.SettingsPersistence : SettingsCommitFailure.StartupRollback,
            false,
            rollbackSucceeded,
            rollbackException is null
                ? exception.GetType().Name
                : $"{exception.GetType().Name}/{rollbackException.GetType().Name}");

    /// <summary>設定画面に保存状態を誤認させない日本語の説明を返す。</summary>
    public string ToUserMessage() => Failure switch
    {
        SettingsCommitFailure.StartupRegistration =>
            "Windows起動時の登録に失敗しました。設定は保存されておらず、変更前の値のままです。",
        SettingsCommitFailure.SettingsPersistence =>
            "設定ファイルの保存に失敗しました。変更は確定していません。Windows起動時の登録は元の状態に戻しました。",
        SettingsCommitFailure.StartupRollback =>
            "起動登録または設定保存に失敗し、Windows起動時の登録も元に戻せませんでした。設定変更は確定していません。現在の起動登録状態を確認してください。",
        _ => string.Empty
    };
}

/// <summary>起動登録と設定ファイルを順序付けて更新し、後段失敗時に先行変更を補償する。</summary>
internal static class SettingsCommitCoordinator
{
    /// <summary>
    /// 起動登録を必要時だけ更新したあと設定を保存する。どちらかが失敗したら設定を確定せず、
    /// 起動登録に先行変更があれば呼び出し元の復元処理を実行する。
    /// </summary>
    /// <param name="applyStartupRegistration">変更が必要な場合の登録処理。nullなら登録状態は変えない。</param>
    /// <param name="persistSettings">設定ファイルを保存する処理。</param>
    /// <param name="rollbackStartupRegistration">先行登録を元の状態へ戻す処理。</param>
    /// <returns>保存と補償の結果。復元失敗も独立した失敗として返す。</returns>
    public static SettingsCommitResult Commit(
        Action? applyStartupRegistration,
        Action persistSettings,
        Action? rollbackStartupRegistration)
    {
        if (applyStartupRegistration is not null)
        {
            try
            {
                applyStartupRegistration();
            }
            catch (Exception exception) when (IsExpectedStorageFailure(exception))
            {
                var rollback = TryRollback(rollbackStartupRegistration);
                return rollback is null
                    ? SettingsCommitResult.StartupRegistrationFailed(exception)
                    : SettingsCommitResult.PersistenceFailed(exception, false, rollback);
            }
        }

        try
        {
            persistSettings();
            return SettingsCommitResult.Success();
        }
        catch (Exception exception) when (IsExpectedStorageFailure(exception))
        {
            var rollback = TryRollback(rollbackStartupRegistration);
            return SettingsCommitResult.PersistenceFailed(exception, rollback is null, rollback);
        }
    }

    /// <summary>補償処理が失敗しても元の保存例外を失わないよう、復元例外だけを返す。</summary>
    private static Exception? TryRollback(Action? rollback)
    {
        if (rollback is null) return null;
        try
        {
            rollback();
            return null;
        }
        catch (Exception exception) when (IsExpectedStorageFailure(exception))
        {
            return exception;
        }
    }

    /// <summary>ファイル・レジストリ操作で利用者へ結果を返せる既知の失敗群。</summary>
    private static bool IsExpectedStorageFailure(Exception exception) => exception is IOException
        or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException
        or NotSupportedException or InvalidOperationException;
}
