using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace IMESign.Packaging;

/// <summary>Release発行物からPEデバッグ情報を除き、EXEとLICENSEの配布候補を作る。</summary>
internal static class Program
{
    // Windows x64のPEヘッダーを誤って別形式として加工しないよう、対象形式の識別値を定数化する。
    private const ushort Amd64Machine = 0x8664;
    private const ushort Pe32PlusMagic = 0x20B;
    private const int PeHeaderOffsetLocation = 0x3C;
    private const int PeDataDirectoryOffset = 112;
    private const int DebugDirectoryIndex = 6;
    private const int PeSectionHeaderSize = 40;
    private const int ImageDebugDirectorySize = 28;

    /// <summary>発行元と出力先を受け取り、配布用コピーだけを加工して候補ZIPを作る。</summary>
    /// <param name="args">発行フォルダー、新規作成する候補フォルダー、任意の軽量版指定。</param>
    /// <returns>成功時は0、不正な入力やI/O失敗時は1。</returns>
    private static int Main(string[] args)
    {
        if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--lite"))
        {
            Console.Error.WriteLine("使い方: Packaging <publish-directory> <new-release-directory> [--lite]");
            return 1;
        }

        try
        {
            var result = PrepareRelease(args[0], args[1], args.Length == 3);
            Console.WriteLine($"DebugMetadata={result.DebugMetadata}");
            Console.WriteLine($"BundleBytesVerified={result.BundleBytesVerified}");
            Console.WriteLine($"PackageDirectory={result.PackageDirectory}");
            Console.WriteLine($"ReleaseArchive={result.ArchivePath}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or OverflowException)
        {
            // 例外メッセージにローカルパスが含まれる場合があるため、型名だけを表示する。
            Console.Error.WriteLine($"配布パッケージを作成できません: {exception.GetType().Name}");
            return 1;
        }
    }

    /// <summary>発行済みEXEを一時領域へ複製し、デバッグ情報を除いてZIPへ格納する。</summary>
    /// <param name="publishDirectory">dotnet publishが作成したwin-x64出力先。</param>
    /// <param name="releaseDirectory">まだ存在しない最終候補フォルダー。</param>
    /// <param name="lightweight">ランタイム非同梱版として名前付けする場合true。</param>
    /// <returns>検証用に表示する出力先とPE処理結果。</returns>
    private static ReleaseResult PrepareRelease(string publishDirectory, string releaseDirectory, bool lightweight)
    {
        var publishPath = Path.GetFullPath(publishDirectory);
        var outputPath = Path.GetFullPath(releaseDirectory);
        var sourceExe = Path.Combine(publishPath, "IMESign.exe");
        var repositoryRoot = Path.GetFullPath(Environment.CurrentDirectory);
        var licensePath = Path.Combine(repositoryRoot, "LICENSE");

        if (!File.Exists(sourceExe)) throw new FileNotFoundException("発行済みIMESign.exeが見つかりません。");
        if (!File.Exists(licensePath)) throw new FileNotFoundException("作業ディレクトリ直下にLICENSEが見つかりません。");
        var notices = LocateRuntimeNotices(repositoryRoot);
        if (Directory.Exists(outputPath) || File.Exists(outputPath))
            throw new IOException("出力先がすでに存在します。既存ファイルを上書きしません。");

        // 元のpublish出力を保持するため、隣接する一時ディレクトリ内で全処理を完了してから移動する。
        var temporaryPath = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        // 実行ファイルの製品バージョンを使い、ZIP名と製品の表示版が食い違わないようにする。
        var fileVersion = FileVersionInfo.GetVersionInfo(sourceExe).ProductVersion;
        var versionText = fileVersion?.Split('+', 2)[0];
        if (!Version.TryParse(versionText, out var parsedVersion) || parsedVersion.Build < 0)
            throw new InvalidDataException("発行済み実行ファイルの製品バージョンを読み取れません。");
        var releaseVersion = parsedVersion.ToString(3);
        var packageSuffix = lightweight ? "-lite" : string.Empty;
        var packageName = $"IMESign-v{releaseVersion}-win-x64{packageSuffix}";
        var temporaryPackage = Path.Combine(temporaryPath, packageName);
        var temporaryArchive = Path.Combine(temporaryPath, packageName + ".zip");
        try
        {
            Directory.CreateDirectory(temporaryPackage);
            var packagedExe = Path.Combine(temporaryPackage, "IMESign.exe");
            File.Copy(sourceExe, packagedExe);
            File.Copy(licensePath, Path.Combine(temporaryPackage, "LICENSE"));
            CopyRuntimeNotices(notices, temporaryPackage);

            var sourceBytes = File.ReadAllBytes(sourceExe);
            var debugResult = RemovePeDebugDirectory(packagedExe);
            var bundleBytesVerified = VerifyOnlyDebugRangesChanged(sourceBytes, File.ReadAllBytes(packagedExe),
                debugResult.ClearedRanges);
            CreateArchive(temporaryPackage, temporaryArchive);
            Directory.Move(temporaryPath, outputPath);

            return new ReleaseResult(debugResult.DebugMetadata, bundleBytesVerified, Path.Combine(outputPath, packageName),
                Path.Combine(outputPath, packageName + ".zip"));
        }
        catch
        {
            // この処理で作った一時フォルダーだけを片付け、発行元や既存ファイルには触れない。
            if (Directory.Exists(temporaryPath)) Directory.Delete(temporaryPath, recursive: true);
            throw;
        }
    }

    /// <summary>Windows x64 PEのIMAGE_DIRECTORY_ENTRY_DEBUGと参照データを配布コピーから消す。</summary>
    /// <param name="executablePath">後処理対象の配布コピー。</param>
    /// <returns>実際に削除したか、元から存在しなかったかを表す固定ラベル。</returns>
    private static PeStripResult RemovePeDebugDirectory(string executablePath)
    {
        var data = File.ReadAllBytes(executablePath);
        if (data.Length < 256 || Encoding.ASCII.GetString(data, 0, 2) != "MZ")
            throw new InvalidDataException("入力ファイルはWindows実行ファイルではありません。");

        var peOffset = checked((int)ReadUInt32(data, PeHeaderOffsetLocation));
        EnsureRange(data, peOffset, 24);
        if (Encoding.ASCII.GetString(data, peOffset, 4) != "PE\0\0")
            throw new InvalidDataException("PEヘッダーの署名が正しくありません。");
        if (ReadUInt16(data, peOffset + 4) != Amd64Machine)
            throw new InvalidDataException("入力ファイルはWindows x64向けではありません。");

        var sectionCount = ReadUInt16(data, peOffset + 6);
        var optionalHeaderSize = ReadUInt16(data, peOffset + 20);
        var optionalHeaderOffset = checked(peOffset + 24);
        EnsureRange(data, optionalHeaderOffset, optionalHeaderSize);
        if (ReadUInt16(data, optionalHeaderOffset) != Pe32PlusMagic)
            throw new InvalidDataException("x64用PE32+ヘッダーを確認できません。");

        // 64ビットPEではデータディレクトリが112バイト後に始まり、Debugは7番目の項目。
        var debugEntryOffset = checked(optionalHeaderOffset + PeDataDirectoryOffset
            + (DebugDirectoryIndex * 8));
        EnsureRange(data, debugEntryOffset, 8);
        var debugRva = ReadUInt32(data, debugEntryOffset);
        var debugSize = ReadUInt32(data, debugEntryOffset + 4);
        if (debugRva == 0 && debugSize == 0) return new PeStripResult("DebugDirectoryAlreadyAbsent", []);
        if (debugRva == 0 || debugSize == 0 || debugSize % ImageDebugDirectorySize != 0)
            throw new InvalidDataException("PEデバッグディレクトリの範囲が不正です。");

        var sectionTableOffset = checked(optionalHeaderOffset + optionalHeaderSize);
        var debugFileOffset = MapRvaToFileOffset(data, sectionTableOffset, sectionCount, debugRva, debugSize);
        var clearedRanges = new List<ByteRange>
        {
            new(debugEntryOffset, 8),
            new(debugFileOffset, checked((int)debugSize))
        };
        for (var entryOffset = debugFileOffset; entryOffset < debugFileOffset + debugSize;
             entryOffset += ImageDebugDirectorySize)
        {
            // CodeViewなどの各記録はファイル位置を持つ。参照先にPDBパスが残るため、
            // デバッグ項目だけを境界検査して消し、実行コード・リソースは変更しない。
            var payloadSize = ReadUInt32(data, entryOffset + 16);
            var payloadOffset = ReadUInt32(data, entryOffset + 24);
            if (payloadSize == 0) continue;
            if (payloadOffset == 0 || payloadOffset + (ulong)payloadSize > (ulong)data.Length)
                throw new InvalidDataException("PEデバッグ情報がファイル範囲外を参照しています。");
            clearedRanges.Add(new ByteRange(checked((int)payloadOffset), checked((int)payloadSize)));
            Array.Clear(data, checked((int)payloadOffset), checked((int)payloadSize));
        }

        Array.Clear(data, debugFileOffset, checked((int)debugSize));
        Array.Clear(data, debugEntryOffset, 8);
        File.WriteAllBytes(executablePath, data);

        // PEヘッダーから参照を再読込し、除去後の状態が確実に保存されたことを確認する。
        var verify = File.ReadAllBytes(executablePath);
        if (ReadUInt32(verify, debugEntryOffset) != 0 || ReadUInt32(verify, debugEntryOffset + 4) != 0)
            throw new InvalidDataException("PEデバッグディレクトリの除去を確認できません。");
        return new PeStripResult("DebugDirectoryRemoved", clearedRanges);
    }

    /// <summary>後処理前後を比較し、変更箇所がPEデバッグ情報の範囲内だけか検証する。</summary>
    /// <param name="original">SDKが生成した元の単一ファイルバンドル。</param>
    /// <param name="processed">デバッグ参照を消した配布コピー。</param>
    /// <param name="allowedRanges">デバッグ情報としてゼロ化したバイト範囲。</param>
    /// <returns>同じ長さで、許可範囲外に差分がない場合はtrue。</returns>
    private static bool VerifyOnlyDebugRangesChanged(byte[] original, byte[] processed,
        IReadOnlyList<ByteRange> allowedRanges)
    {
        if (original.Length != processed.Length)
            throw new InvalidDataException("PE後処理で単一ファイルの長さが変化しました。");

        var orderedRanges = allowedRanges.OrderBy(range => range.Offset).ToArray();
        var rangeIndex = 0;
        for (var index = 0; index < original.Length; index++)
        {
            while (rangeIndex < orderedRanges.Length
                && index >= orderedRanges[rangeIndex].Offset + orderedRanges[rangeIndex].Length)
                rangeIndex++;

            if (original[index] == processed[index]) continue;
            if (rangeIndex >= orderedRanges.Length || index < orderedRanges[rangeIndex].Offset
                || processed[index] != 0)
                throw new InvalidDataException("許可されたPEデバッグ領域以外のバンドル内容が変化しました。");
        }

        return true;
    }

    /// <summary>.NETとWindows SDKのインストール位置から配布に必要なライセンス資料を探す。</summary>
    /// <param name="repositoryRoot">製品ライセンスの相対パスを解決するリポジトリ位置。</param>
    /// <returns>ZIPへ同梱する第三者ライセンス資料のコピー元一覧。</returns>
    private static List<NoticeFile> LocateRuntimeNotices(string repositoryRoot)
    {
        // 実行中のSDKツール自身のランタイムディレクトリを起点にするため、PC固有の絶対パスを埋め込まない。
        var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        var dotnetRoot = Directory.GetParent(runtimeDirectory)?.Parent?.Parent?.Parent?.FullName
            ?? throw new DirectoryNotFoundException(".NETインストール位置を特定できません。");
        var notices = new List<NoticeFile>
        {
            new(Path.Combine(dotnetRoot, "LICENSE.txt"), "LICENSES/DOTNET-LIBRARY-LICENSE.txt"),
            new(Path.Combine(dotnetRoot, "ThirdPartyNotices.txt"), "LICENSES/DOTNET-THIRD-PARTY-NOTICES.txt")
        };

        var kitsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits", "10", "Licenses");
        if (!Directory.Exists(kitsRoot))
            throw new DirectoryNotFoundException("Windows SDKのライセンス資料が見つかりません。");
        var newestKitLicense = Directory.GetDirectories(kitsRoot)
            .OrderByDescending(path => Version.TryParse(Path.GetFileName(path), out var version)
                ? version : new Version(0, 0))
            .FirstOrDefault();
        if (newestKitLicense is null)
            throw new DirectoryNotFoundException("Windows SDKのバージョン別ライセンス資料がありません。");

        notices.Add(new NoticeFile(Path.Combine(newestKitLicense, "sdk_license.rtf"),
            "LICENSES/WINDOWS-SDK-LICENSE.rtf"));
        notices.Add(new NoticeFile(Path.Combine(newestKitLicense, "sdk_third_party_notices.rtf"),
            "LICENSES/WINDOWS-SDK-THIRD-PARTY-NOTICES.rtf"));
        foreach (var notice in notices)
        {
            if (!File.Exists(notice.SourcePath))
                throw new FileNotFoundException($"配布に必要なライセンス資料がありません: {notice.ArchivePath}");
        }

        return notices;
    }

    /// <summary>外部ランタイムのライセンス文書を配布フォルダーのLICENSES以下へコピーする。</summary>
    /// <param name="notices">検出済みのコピー元とアーカイブ内パス。</param>
    /// <param name="packageDirectory">完成物を置くフォルダー。</param>
    private static void CopyRuntimeNotices(IEnumerable<NoticeFile> notices, string packageDirectory)
    {
        foreach (var notice in notices)
        {
            var destination = Path.Combine(packageDirectory, notice.ArchivePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(notice.SourcePath, destination);
        }
    }

    /// <summary>PEセクション表を使い、仮想アドレス範囲をファイル上のオフセットに変換する。</summary>
    /// <param name="data">解析中のPEファイル。</param>
    /// <param name="sectionTableOffset">最初のIMAGE_SECTION_HEADERの位置。</param>
    /// <param name="sectionCount">PEヘッダーに記録されたセクション数。</param>
    /// <param name="rva">デバッグディレクトリの相対仮想アドレス。</param>
    /// <param name="size">ディレクトリのバイト数。</param>
    /// <returns>ファイル内のディレクトリ先頭位置。</returns>
    private static int MapRvaToFileOffset(byte[] data, int sectionTableOffset, ushort sectionCount,
        uint rva, uint size)
    {
        for (var index = 0; index < sectionCount; index++)
        {
            var sectionOffset = checked(sectionTableOffset + (index * PeSectionHeaderSize));
            EnsureRange(data, sectionOffset, PeSectionHeaderSize);
            var virtualSize = ReadUInt32(data, sectionOffset + 8);
            var virtualAddress = ReadUInt32(data, sectionOffset + 12);
            var rawSize = ReadUInt32(data, sectionOffset + 16);
            var rawOffset = ReadUInt32(data, sectionOffset + 20);
            var mappedSize = Math.Max(virtualSize, rawSize);
            if (rva < virtualAddress || (ulong)rva + size > (ulong)virtualAddress + mappedSize) continue;

            var fileOffset = (ulong)rawOffset + (rva - virtualAddress);
            if (fileOffset + size > (ulong)data.Length)
                throw new InvalidDataException("PEセクションの範囲がファイル外を指しています。");
            return checked((int)fileOffset);
        }

        throw new InvalidDataException("PEデバッグディレクトリに対応するセクションがありません。");
    }

    /// <summary>配布フォルダー以下のEXE、製品ライセンス、ランタイム通知を再帰的にZIPへ格納する。</summary>
    /// <param name="packageDirectory">配布用ファイルを配置したフォルダー。</param>
    /// <param name="archivePath">新規作成するZIPのフルパス。</param>
    private static void CreateArchive(string packageDirectory, string archivePath)
    {
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        foreach (var file in Directory.GetFiles(packageDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(packageDirectory, file).Replace(Path.DirectorySeparatorChar, '/');
            archive.CreateEntryFromFile(file, relativePath, CompressionLevel.NoCompression);
        }
    }

    /// <summary>指定したファイル範囲が実際のバイト列内に収まるか確認する。</summary>
    /// <param name="data">PEファイル。</param>
    /// <param name="offset">読み取り開始位置。</param>
    /// <param name="length">必要なバイト数。</param>
    private static void EnsureRange(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)offset + length > data.Length)
            throw new InvalidDataException("PEヘッダーまたはセクションがファイル範囲外です。");
    }

    /// <summary>PEヘッダー内のリトルエンディアン16ビット値を読み取る。</summary>
    /// <param name="data">読み取り元のPEファイル全体。</param>
    /// <param name="offset">16ビット値が始まるファイル上の位置。</param>
    /// <returns>PE形式のリトルエンディアン16ビット値。</returns>
    private static ushort ReadUInt16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, sizeof(ushort)));

    /// <summary>PEヘッダー内のリトルエンディアン32ビット値を読み取る。</summary>
    /// <param name="data">読み取り元のPEファイル全体。</param>
    /// <param name="offset">32ビット値が始まるファイル上の位置。</param>
    /// <returns>PE形式のリトルエンディアン32ビット値。</returns>
    private static uint ReadUInt32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, sizeof(uint)));

    /// <summary>完成した候補の処理状態と配置先をまとめ、呼び出し元へ返す。</summary>
    /// <param name="DebugMetadata">PEデバッグ情報が除去済みか、元から存在しなかったかを示す固定ラベル。</param>
    /// <param name="BundleBytesVerified">バンドル本体の差分が許可範囲内だったことを表す検査結果。</param>
    /// <param name="PackageDirectory">展開して使う配布フォルダー。</param>
    /// <param name="ArchivePath">同じ内容を格納したZIPファイル。</param>
    private sealed record ReleaseResult(string DebugMetadata, bool BundleBytesVerified,
        string PackageDirectory, string ArchivePath);

    /// <summary>PEデバッグ領域の除去結果と、変更を許可したファイル範囲。</summary>
    /// <param name="DebugMetadata">デバッグ情報除去処理の結果ラベル。</param>
    /// <param name="ClearedRanges">ゼロ化したPEデバッグディレクトリおよび参照データの位置。</param>
    private sealed record PeStripResult(string DebugMetadata, IReadOnlyList<ByteRange> ClearedRanges);

    /// <summary>バイナリ内の開始位置と長さを表し、許可した差分範囲の照合に使う。</summary>
    /// <param name="Offset">ファイル先頭からのバイト位置。</param>
    /// <param name="Length">範囲に含むバイト数。</param>
    private sealed record ByteRange(int Offset, int Length);

    /// <summary>配布元ファイルとZIP内での相対パスの組み合わせ。</summary>
    /// <param name="SourcePath">ビルド環境からコピーするライセンス資料の場所。</param>
    /// <param name="ArchivePath">ZIP内でユーザーに見せる相対パス。</param>
    private sealed record NoticeFile(string SourcePath, string ArchivePath);
}
