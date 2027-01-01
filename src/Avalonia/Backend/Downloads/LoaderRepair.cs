// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public static partial class Downloads
{
    internal static bool IsInstallerLibrary(string path) => path.EndsWith(".jar", StringComparison.Ordinal) &&
        (path.StartsWith("net/minecraft/client/", StringComparison.Ordinal) ||
         path.StartsWith("net/minecraftforge/", StringComparison.Ordinal) ||
         path.StartsWith("net/neoforged/", StringComparison.Ordinal) ||
         path.StartsWith("optifine/", StringComparison.OrdinalIgnoreCase));

    internal static bool IsGeneratedSrg(string path)
    {
        // This is a processor output, with no upstream artifact digest. The
        // legacy remapper writes the current time into every ZIP entry.
        string[] parts = path.Split('/');
        return parts.Length == 5 && parts[0] == "net" && parts[1] == "minecraft" && parts[2] == "client" &&
            parts[4] == "client-" + parts[3] + "-srg.jar";
    }

    internal static string SrgContents(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = LauncherWorkspace.OpenRegularFile(path);
        if (file.Length is <= 0 or > (256L << 20)) throw new InvalidDataException("SRG 支持库大小无效。");
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count is <= 0 or > 65536) throw new InvalidDataException("SRG 支持库文件数无效。");
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var names = new HashSet<string>(StringComparer.Ordinal);
        long remaining = 512L << 20;
        Span<byte> header = stackalloc byte[16];
        var buffer = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.FullName.Length is 0 or > 2048 || !names.Add(entry.FullName) ||
                    entry.Length < 0 || (remaining -= entry.Length) < 0)
                    throw new InvalidDataException("SRG 支持库包含重复或过大的文件。");
                byte[] name = Encoding.UTF8.GetBytes(entry.FullName);
                BinaryPrimitives.WriteInt32LittleEndian(header, name.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header[4..], entry.ExternalAttributes);
                BinaryPrimitives.WriteInt64LittleEndian(header[8..], entry.Length);
                sum.AppendData(header);
                sum.AppendData(name);
                using var input = entry.Open();
                for (long left = entry.Length; left > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(left, buffer.Length);
                    input.ReadExactly(buffer, 0, count);
                    sum.AppendData(buffer, 0, count);
                    left -= count;
                }
                if (input.ReadByte() != -1) throw new InvalidDataException("SRG 支持库内容长度无效。");
            }
            return Convert.ToHexStringLower(sum.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static async Task<bool> MissingInstallerFiles(DesktopGameProfile profile, bool verify, CancellationToken token)
    {
        var game = profile.Game;
        string folder = Child(game.Root, "libraries");
        if (profile.Metadata["pcllfInstallerFiles"] is JArray receipts)
        {
            if (receipts.Count is 0 or > 4096) throw new InvalidDataException("安装器文件记录无效。");
            bool missing = false;
            foreach (var item in receipts)
            {
                token.ThrowIfCancellationRequested();
                if (item.Value<string>("path") is not { Length: <= 512 } path || !IsInstallerLibrary(path) ||
                    item.Value<string>("sha256") is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit) ||
                    item.Value<long?>("size") is not { } size || size is <= 0 or > (1L << 30))
                    throw new InvalidDataException("安装器文件校验记录无效。");
                var file = Child(folder, path);
                if (!File.Exists(file)) { missing = true; continue; }
                if (new FileInfo(file).Length != size || verify && !await Valid(new("", file, hash, size), file, token).ConfigureAwait(false))
                {
                    if (IsGeneratedSrg(path) && item.Value<string>("entrySha256") is { Length: 64 } content &&
                        SrgContents(file, token) == content) continue;
                    throw new IOException("加载器支持库校验不符，已保留原文件：" + Path.GetFileName(path));
                }
            }
            return missing;
        }

        // WPF installations predate receipts. Do not infer a general dependency
        // list from names; only known client processor outputs are absent from
        // their class path. The version/loader is checked again against the catalogue.
        if (game.Component is not { } loader || !Version.TryParse(game.Version, out var mc) ||
            !Version.TryParse(loader.Version.Split('-')[0], out var number)) return false;
        bool Absent(string coordinate) => !File.Exists(Child(folder, MavenLibrary.Coordinate(coordinate)));
        if (loader.Name == "NeoForge" && mc.Major >= 26)
            return Absent("net.neoforged:minecraft-client-patched:" + loader.Version) ||
                Absent("net.neoforged:neoforge:" + loader.Version + ":universal");
        if (loader.Name == "NeoForge" && mc >= new Version(1, 20, 2) && number.Major is 20 or 21)
            return Absent("net.neoforged:neoforge:" + loader.Version + ":client") ||
                Absent("net.neoforged:neoforge:" + loader.Version + ":universal");
        if (loader.Name == "Forge" && number.Major is >= 37 and <= 55)
        {
            var variant = game.Version + "-" + loader.Version;
            return Absent("net.minecraftforge:forge:" + variant + ":client") ||
                Absent("net.minecraftforge:forge:" + variant + ":universal") ||
                Absent("net.minecraftforge:fmlcore:" + variant);
        }
        return false;
    }

    internal static async Task RepairInstallerAsync(DesktopGameProfile profile, bool verify, int workers,
        IProgress<Transfer> progress, Action validate, CancellationToken token, IJavaDiscoverySource? javaSource)
    {
        if (!await MissingInstallerFiles(profile, verify, token).ConfigureAwait(false)) return;
        var game = profile.Game;
        var loader = game.Component;
        if (loader?.Name is not ("Forge" or "NeoForge") && (loader != null || game.HasLoader || game.OptiFineFile == null))
            throw new InvalidDataException("无法确认缺失文件所属的加载器。");
        validate();
        // Never run a processor, Java path, download URL or JAR named by the
        // local profile. Rebuild a clean installation from the official catalogues.
        progress.Report(Transfer.Phase("重新获取加载器安装信息"));
        var release = (await BrowseVersions(token).ConfigureAwait(false)).SingleOrDefault(r => r.Installable && r.Id == game.Version)
            ?? throw new IOException("无法确认加载器对应的原版游戏。");
        var vanilla = await ReadVersion(release.Url, release.Hash, token).ConfigureAwait(false);
        if (vanilla.Value<string>("id") != game.Version || vanilla["downloads"]?["client"] is not JObject client)
            throw new InvalidDataException("游戏主文件的来源无法核实。");
        var original = GameFilePreparation.Official(client, game.ClientFile);
        if (!await Valid(original, game.ClientFile, token).ConfigureAwait(false))
            throw new IOException("当前游戏主文件与官方版本不同，未运行安装器。");
        if (loader != null)
        {
            var versions = await ComponentVersions(game.Version, loader.Name, token).ConfigureAwait(false);
            if (!versions.Any(row => row.Version == loader.Version))
                throw new IOException("未找到已安装的加载器版本，已保留原实例。");
            validate();
            await AddLoader(vanilla, game.Version, loader, game.Root, game.ClientFile, workers, progress, token,
                validate, javaSource).ConfigureAwait(false);
        }
        else
        {
            await AddOptiFine(game.Root, vanilla, game.Version, null, game.OptiFineFile!, game.Folder,
                game.ClientFile, workers, progress, token, validate, javaSource).ConfigureAwait(false);
        }
        validate();
        if (await MissingInstallerFiles(profile, verify, token).ConfigureAwait(false))
            throw new IOException("加载器未能生成全部支持库，请在实例设置中检查组件版本。");
    }
}
