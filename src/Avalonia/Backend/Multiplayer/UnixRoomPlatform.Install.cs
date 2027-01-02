// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using PCL;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

internal sealed partial class UnixRoomPlatform
{
    private const long MaxExecutable = 96L * 1024 * 1024;

    private DirectoryBinding CheckDirectory()
    {
        if (Directory.CreateDirectory(directory).LinkTarget != null || new FileInfo(Receipt).LinkTarget != null)
            throw new IOException("陶瓦组件路径包含链接，请检查组件目录。");
        return DirectoryBinding.Capture(directory);
    }

    private async Task InstallAsync(Installed previous, TerracottaRelease release, IProgress<Transfer>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows() || mac != OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("此平台未提供对应架构的联机组件。");
        if (release.SystemName != SystemName || release.Architecture != Cpu ||
            !TerracottaComponent.IsValidVersion(release.Version) || !TerracottaComponent.IsSha256(release.ArchiveHash) ||
            release.Size is <= 0 or > TerracottaComponent.MaximumArchiveSize ||
            !release.Sources.SequenceEqual([Source(release.Version)]) ||
            release.Version != previous.Version && TerracottaUpdates.Compare(release.Version, previous.Version) <= 0)
            throw new InvalidDataException("陶瓦更新来源或版本不匹配。");
        CheckSelection(previous);
        var root = CheckDirectory();
        string target = Binary(release);
        if (new FileInfo(target).LinkTarget != null) throw new IOException("陶瓦目标文件包含链接。");
        string temp = Path.Combine(directory, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var stage = DirectoryBinding.Capture(temp);
        try
        {
            string archive = Path.Combine(temp, release.ArchiveName);
            await RoomDownload.SaveAsync(http, release, archive, release.Sources.Single(), progress, token)
                .ConfigureAwait(false);
            progress?.Report(Transfer.Phase("正在校验陶瓦联机组件…"));
            var bytes = await File.ReadAllBytesAsync(archive, token).ConfigureAwait(false);
            var binary = await ExtractAsync(release, bytes, token).ConfigureAwait(false);
            var installed = new Installed(release.Version, release.Size, release.ArchiveHash, binary.Length,
                Convert.ToHexString(SHA256.HashData(binary)));
            string file = Path.Combine(temp, release.ExecutableName);
            await File.WriteAllBytesAsync(file, binary, token).ConfigureAwait(false);
            DesktopTransfer.Written(binary.Length);
            File.SetUnixFileMode(file, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
            string receipt = Path.Combine(temp, "selected.json");
            bool change = release.Version != previous.Version;
            if (change) await File.WriteAllBytesAsync(receipt, JsonSerializer.SerializeToUtf8Bytes(installed), token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            root.Validate();
            stage.Validate();
            CheckSelection(previous);
            if (new FileInfo(Receipt).LinkTarget != null || new FileInfo(target).LinkTarget != null)
                throw new IOException("陶瓦组件目标已变化。");
            File.Move(file, target, overwrite: true);
            // Only a new version needs a receipt switch. A failed switch leaves
            // the existing version, SHA and executable intact.
            if (change) File.Move(receipt, Receipt, overwrite: true);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("下载陶瓦联机组件超时，请稍后重试。");
        }
        finally
        {
            stage.Validate();
            Directory.Delete(temp, recursive: true);
        }
    }

    internal static async Task<byte[]> ExtractAsync(TerracottaRelease release, byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length != release.Size || Convert.ToHexString(SHA256.HashData(bytes)) != release.ArchiveHash)
            throw new InvalidDataException("陶瓦安装包校验失败。");
        using var archive = new TarReader(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress));
        var entry = await archive.GetNextEntryAsync(cancellationToken: token).ConfigureAwait(false);
        if (entry?.Name != release.ExecutableName || entry.DataStream == null ||
            entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
            entry.Length is < 64 or > MaxExecutable) throw new InvalidDataException("陶瓦安装包格式不匹配。");
        byte[] binary = new byte[entry.Length];
        await entry.DataStream.ReadExactlyAsync(binary, token).ConfigureAwait(false);
        bool valid = (release.SystemName, release.Architecture) switch
        {
            ("linux", "x86_64") => binary is [0x7f, 69, 76, 70, 2, 1, 1, ..] &&
                BinaryPrimitives.ReadUInt16LittleEndian(binary.AsSpan(16)) is 2 or 3 &&
                BinaryPrimitives.ReadUInt16LittleEndian(binary.AsSpan(18)) == 62,
            ("macos", "arm64") => binary is [0xcf, 0xfa, 0xed, 0xfe, 12, 0, 0, 1, ..] &&
                BinaryPrimitives.ReadUInt32LittleEndian(binary.AsSpan(12)) == 2,
            _ => false
        };
        if (!valid || release.ExecutableHash is { } hash && Convert.ToHexString(SHA256.HashData(binary)) != hash)
            throw new InvalidDataException("陶瓦程序校验失败或架构不匹配。");
        return binary;
    }
}
