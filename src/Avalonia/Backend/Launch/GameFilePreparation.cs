// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

/// <summary>Prepare only the files described by the selected version. Repairs never
/// replace an installed loader, another version's asset index, or modified libraries.</summary>
public static class GameFilePreparation
{
    internal static string AssetName(JObject metadata) =>
        Leaf((string?)metadata["assetIndex"]?["id"] ?? (string?)metadata["assets"] ?? "legacy");

    internal static async Task<string> IndexNameAsync(string root, JObject metadata, CancellationToken token)
    {
        var name = AssetName(metadata);
        if (metadata["assetIndex"] is not JObject index || (string?)index["sha1"] is not { Length: 40 } hash ||
            !hash.All(Uri.IsHexDigit) || (string?)index["url"] == null) return name;
        var path = Child(root, $"assets/indexes/{name}.json");
        string alternate = "pcllf-" + hash.ToLowerInvariant();
        // Mojang can republish the same numeric id. Use a content-specific id
        // if the launcher already found an index belonging to a different release.
        if (File.Exists(Child(root, $"assets/indexes/{alternate}.json"))) return alternate;
        if (!File.Exists(path)) return name;
        try { await InstalledGameService.VerifyFileAsync(path, (long?)index["size"], hash, token).ConfigureAwait(false); }
        catch (InvalidDataException) { return alternate; }
        return name;
    }

    internal static Fetch Official(JToken source, string path)
    {
        var address = (string?)source["url"];
        var digest = (string?)source["sha1"];
        long? size = (long?)source["size"];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo != "" ||
            uri.Host is not ("piston-meta.mojang.com" or "piston-data.mojang.com" or "launcher.mojang.com" or
                "launchermeta.mojang.com" or "libraries.minecraft.net") ||
            digest is not { Length: 40 } || !digest.All(Uri.IsHexDigit) || size is < 0 or > (1L << 30))
            throw new InvalidDataException($"缺少受信任的下载地址或校验值：{Path.GetFileName(path)}");
        return new(uri.AbsoluteUri, path, digest, size);
    }

    internal static async Task AddAssetsAsync(string root, string indexPath, List<Fetch> tasks, bool verify,
        CancellationToken token)
    {
        if (new FileInfo(indexPath).Length > 32L << 20) throw new InvalidDataException("资源索引过大。");
        var document = JObject.Parse(await File.ReadAllTextAsync(indexPath, token).ConfigureAwait(false));
        if (document["objects"] is not JObject assets || assets.Count > 100_000)
            throw new InvalidDataException("资源索引格式无效。");
        foreach (var pair in assets)
        {
            token.ThrowIfCancellationRequested();
            if (pair.Key.Contains("/sounds/music/", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Contains("/sounds/records/", StringComparison.OrdinalIgnoreCase)) continue;
            if ((string?)pair.Value?["hash"] is not { Length: 40 } hash || !hash.All(Uri.IsHexDigit) ||
                (long?)pair.Value?["size"] is not { } size || size is < 0 or > (512L << 20))
                throw new InvalidDataException("资源索引中存在无效的文件散列或大小。");
            var relative = hash[..2] + "/" + hash;
            var path = Child(root, "assets/objects/" + relative);
            if (!verify && new FileInfo(path) is { Exists: true } file && file.Length == size) continue;
            tasks.Add(new Fetch("https://resources.download.minecraft.net/" + relative, path, hash, size));
        }
    }

    internal static async Task AddLibrariesAsync(DesktopGameProfile profile, List<Fetch> tasks,
        bool verify, CancellationToken token)
    {
        var instance = profile.Game;
        var libraries = LaunchPlan.ResolveLibraries(profile, DesktopTarget.Current, token);
        foreach (var file in libraries)
        {
            token.ThrowIfCancellationRequested();
            if (!verify && File.Exists(file.LocalPath)) continue;
            if (!string.IsNullOrEmpty(file.Url) && !string.IsNullOrEmpty(file.SHA1))
            {
                var entry = MavenLibrary.Download(file, instance.Root);
                if (entry != null) tasks.Add(entry);
                else if (!File.Exists(file.LocalPath)) throw new IOException($"缺少支持库，且来源未获验证：{file.OriginalName}");
            }
            else if (!File.Exists(file.LocalPath))
            {
                var entry = await MavenLibrary.ResolveMissingAsync(file, instance.Root, token).ConfigureAwait(false);
                if (entry == null) throw new FileNotFoundException("缺少支持库，请修复加载器：" + file.OriginalName);
                tasks.Add(entry);
            }
        }
    }

    public static async Task PrepareAsync(Instance instance, int workers, IProgress<Transfer> progress,
        CancellationToken token, bool verify = false, bool includeAssets = true, IJavaDiscoverySource? javaSource = null)
    {
        if (!instance.HasDataDirectory) throw new IOException("请选择完整的普通实例。");
        token.ThrowIfCancellationRequested();
        var root = DirectoryBinding.Capture(instance.Root);
        var directory = DirectoryBinding.Capture(instance.Folder);
        InstalledGameService.VerifyOrdinaryInstance(instance.Folder, token);
        var profile = DesktopGameProfile.Reopen(instance, token);
        var metadata = profile.Metadata;
        _ = profile.MainClass();
        void Validate()
        {
            token.ThrowIfCancellationRequested();
            root.Validate();
            directory.Validate();
            InstalledGameService.VerifyOrdinaryInstance(instance.Folder, token);
            if (!JToken.DeepEquals(metadata, DesktopGameProfile.Reopen(instance, token).Metadata))
                throw new IOException("补全期间实例配置已改变。");
        }
        if (metadata["downloads"]?["client"] is JObject client && (verify || !File.Exists(instance.ClientFile)))
        {
            var target = DirectoryBinding.Capture(instance.ClientFolder);
            if (File.Exists(instance.ClientFile))
                await InstalledGameService.VerifyFileAsync(instance.ClientFile, (long?)client["size"], (string?)client["sha1"], token)
                    .ConfigureAwait(false);
            else
            {
                // Do not let a stale job recreate a deleted version directory.
                var path = Child(instance.Root, ".client-" + Guid.NewGuid().ToString("N"));
                try
                {
                    progress.Report(Transfer.Phase("补全游戏主文件"));
                    await Downloads.GetAsync(Official(client, path), token).ConfigureAwait(false);
                    Validate();
                    target.Validate();
                    File.Move(path, instance.ClientFile);
                }
                finally { if (File.Exists(path)) { root.Validate(); File.Delete(path); } }
            }
        }
        await Downloads.RepairInstallerAsync(profile, verify, workers, progress, Validate, token, javaSource).ConfigureAwait(false);
        List<Fetch> tasks = [];
        progress.Report(Transfer.Phase("检查游戏支持库"));
        await AddLibrariesAsync(profile, tasks, verify, token).ConfigureAwait(false);
        if (metadata["logging"]?["client"]?["file"] is JObject log && (string?)log["id"] is { } id)
        {
            string path = Child(instance.Root, "assets/log_configs/" + Leaf(id));
            if (verify || !File.Exists(path)) tasks.Add(Official(log, path));
        }
        string indexName = await IndexNameAsync(instance.Root, metadata, token).ConfigureAwait(false);
        string indexPath = Child(instance.Root, $"assets/indexes/{indexName}.json");
        if (metadata["assetIndex"] is JObject index && (string?)index["url"] != null)
        {
            Validate();
            await Downloads.GetAsync(Official(index, indexPath), token).ConfigureAwait(false);
            if (includeAssets) await AddAssetsAsync(instance.Root, indexPath, tasks, verify, token).ConfigureAwait(false);
        }
        if (tasks.Count > 0)
        {
            Validate();
            await Downloads.Batch(tasks, workers, progress, token, "补全游戏文件").ConfigureAwait(false);
        }
        Validate();
    }
}
