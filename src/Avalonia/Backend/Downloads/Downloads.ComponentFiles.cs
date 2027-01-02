// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// A file-only operation never chooses an instance, runs a processor or invokes Java.
public sealed record ComponentFile(string Game, string Name, string Version, LoaderComponent? WithLoader = null)
{
    public string FileName => Name == "OptiFine" ? Leaf(Version) :
        Leaf(Path.GetFileName(Downloads.ForgeInstallerUrl(Game, new(Name, Version))));

    public string ChangeLog => Name == "OptiFine"
        ? "https://optifine.net/changelog?f=" + Uri.EscapeDataString(Leaf(Version))
        : Downloads.ForgeInstallerUrl(Game, new(Name, Version))[..^"-installer.jar".Length] + "-changelog.txt";
}

public static partial class Downloads
{
    public static Task SaveComponent(ComponentFile selection, string target, IProgress<Transfer> progress,
        CancellationToken token) => SaveComponentCore(selection, target, progress, token, FetchComponent);

    internal static async Task SaveComponentCore(ComponentFile selection, string target, IProgress<Transfer> progress,
        CancellationToken token, Func<ComponentFile, string, IProgress<Transfer>, CancellationToken, Task> fetch)
    {
        token.ThrowIfCancellationRequested();
        PackGuard.ThrowIfLocked(PackFeature.Loader);
        if (selection.Name is not ("Forge" or "NeoForge" or "OptiFine") ||
            !SupportsComponent(selection.Game, selection.Name) || !Path.IsPathFullyQualified(target) ||
            !target.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请为支持的组件选择 .jar 文件。");
        var parent = DirectoryBinding.Capture(Path.GetDirectoryName(target)!);
        string output = Child(parent.LogicalPath, Leaf(Path.GetFileName(target)));
        if (Path.Exists(output)) throw new IOException("目标文件已存在，请选择其他名称。");
        var stage = DirectoryBinding.Capture(Directory.CreateDirectory(
            Child(parent.LogicalPath, ".component-" + Guid.NewGuid().ToString("N"))).FullName);
        try
        {
            string file = Child(stage.LogicalPath, "component.jar");
            progress.Report(Transfer.Phase("核对组件版本"));
            await fetch(selection, file, progress, token).ConfigureAwait(false);
            parent.Validate();
            stage.Validate();
            if (new FileInfo(file) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 67108864 })
                throw new InvalidDataException("组件文件无效。");
            if (selection.Name != "OptiFine") CheckInstaller(selection, file);
            token.ThrowIfCancellationRequested();
            PackGuard.ThrowIfLocked(PackFeature.Loader);
            File.Move(file, output, overwrite: false);
        }
        finally
        {
            parent.Validate();
            stage.Validate();
            Directory.Delete(stage.LogicalPath, true);
        }
    }

    private static async Task FetchComponent(ComponentFile item, string file, IProgress<Transfer> progress, CancellationToken token)
    {
        if (item.Name == "OptiFine")
        {
            var versions = await OptiFineVersions(item.Game, item.WithLoader, token).ConfigureAwait(false);
            if (!versions.Any(entry => entry.Version == item.Version) || !KnownOptiFine().TryGetValue(item.Version, out var digest))
                throw new InvalidDataException("此 OptiFine 与所选版本不匹配。");
            progress.Report(Transfer.Phase("下载并校验 OptiFine"));
            await DownloadOptiFine(item.Version, file, digest, token).ConfigureAwait(false);
            return;
        }
        var releases = await ComponentVersions(item.Game, item.Name, token).ConfigureAwait(false);
        if (!releases.Any(entry => entry.Version == item.Version))
            throw new InvalidDataException("官方目录中没有与所选游戏版本匹配的加载器。");
        string url = ForgeInstallerUrl(item.Game, new(item.Name, item.Version));
        var hash = (await TextAsync(url + ".sha256", 512, token).ConfigureAwait(false)).Trim();
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("安装器未提供有效的 SHA-256 校验值。");
        progress.Report(Transfer.Phase("下载并校验 " + item.Name));
        await GetAsync(new Fetch(url, file, hash) { MaximumBytes = 64L << 20 }, token).ConfigureAwait(false);
    }

    private static void CheckInstaller(ComponentFile item, string file)
    {
        using var archive = ZipFile.OpenRead(file);
        var profile = InstallerJson(archive, "install_profile.json");
        if (item.Name == "Forge" && profile["install"] is JObject legacy && profile["versionInfo"] is JObject version)
        {
            var forge = (MinecraftForgeVersionEntry)ForgeEntry(item.Game, new(item.Name, item.Version));
            if (legacy.Value<string>("minecraft") != item.Game ||
                legacy.Value<string>("path") != "net.minecraftforge:forge:" + item.Game + "-" + forge.FileVersion ||
                version.Value<string>("inheritsFrom") is { } parent && parent != item.Game)
                throw new InvalidDataException("旧版 Forge 清单与选择的版本不符。");
            return;
        }
        var info = InstallerJson(archive, "version.json");
        if (profile.Value<string>("minecraft") != item.Game || info.Value<string>("inheritsFrom") != item.Game ||
            string.IsNullOrEmpty(info.Value<string>("id")) || profile.Value<string>("version") != info.Value<string>("id"))
            throw new InvalidDataException("安装器与所选游戏版本不符。");
    }
}
