// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using static PCLLF.Desktop.Backend.LibraryFiles;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed record Transfer(int Done, int Total, string Label)
{
    // Some producers report percentages or phases. Only file batches know their remaining count.
    public int? RemainingFiles { get; init; }
    public bool CountsFiles { get; init; }
    // Producers opt in with a stable phase name. Label alone may be a different file on each report.
    public string? Stage { get; init; }
    internal static Transfer Phase(string label) => new(0, 0, label) { Stage = label };
}
public sealed record Fetch(string Url, string Target, string Hash, long? Size = null)
{
    internal string? CurseForgeFileId { get; init; }
    internal long? MaximumBytes { get; init; }
    // A verified MMC release has an exact size and its own archive cap.
    // Keep the default 1 GiB ceiling for unbounded or ordinary requests.
    internal bool VerifiedManagedArchive { get; init; }
    internal long ReadBudget => Math.Min(Size ?? (1L << 30), Math.Min(MaximumBytes ?? (1L << 30),
        VerifiedManagedArchive ? PCLLF.MMCC.Core.MmcPlatformOriginCodec.MaximumPackageBytes : 1L << 30));
}

public static partial class Downloads
{
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(12),
        AllowAutoRedirect = false, UseCookies = false
    }) { MaxResponseContentBufferSize = 32 << 20, Timeout = TimeSpan.FromSeconds(90) };

    // Retain the desktop allowlist and no-redirect client for all bounded Core reads.
    static readonly LauncherContentDownload Content = new(Client);
    static Downloads() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork/1.8.3 (github.com/DDZmumo/PCL-Living-Fork)");

    public static Uri Trusted(string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
            uri.Host is not ("piston-meta.mojang.com" or "piston-data.mojang.com" or "libraries.minecraft.net" or
                "resources.download.minecraft.net" or "meta.fabricmc.net" or "maven.fabricmc.net" or
                "meta.quiltmc.org" or "launchermeta.mojang.com" or
                "bmclapi2.bangbang93.com" or "optifine.net" or
                "api.modrinth.com" or "cdn.modrinth.com" or "api.github.com" or "launcher.mojang.com") &&
            !MavenLibrary.IsRepository(uri) && !IsOptiFabricArchive(uri) &&
            !(uri.Host == "bmclapi2.mcsw.io" && Regex.IsMatch(uri.AbsolutePath, @"\A/download/[a-f0-9]{40}\z") &&
                uri.Query == "" && uri.Fragment == ""))
            throw new IOException("下载地址不属于受支持的来源。");
        return uri;
    }

    internal static async Task<T> RetryTransfer<T>(Func<Task<T>> read, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return await read().ConfigureAwait(false); }
            catch (Exception error) when (InstanceInstaller.CanRetryDownload(error, attempt, token) ||
                error is TimeoutException && attempt < 3 && !token.IsCancellationRequested)
            {
                await Task.Delay(100 * attempt, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("下载超时，请稍后重试。");
            }
        }
    }

    public static async Task<JToken> Json(string url, CancellationToken token) =>
        JToken.Parse(await RetryTransfer(() => Content.FetchTextAsync(Trusted(url).AbsoluteUri, 32 << 20, token), token));

    internal static Task<string> TextAsync(string url, int size, CancellationToken token) =>
        RetryTransfer(() => Content.FetchTextAsync(Trusted(url).AbsoluteUri, size, token), token);

    public static Uri ProjectIcon(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var image) &&
            image is { Scheme: "https", IsDefaultPort: true, Host: "mediafilez.forgecdn.net" or "media.forgecdn.net" or "edge.forgecdn.net",
                Query.Length: 0, Fragment.Length: 0, UserInfo.Length: 0 } &&
            Regex.IsMatch(image.AbsolutePath, @"\A/(avatars|avatars/thumbnails)/[0-9/]{1,48}[a-zA-Z0-9_-]{1,100}\.(png|jpeg|jpg|webp)\z",
                RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)) return new UriBuilder(image) { Host = "mediafilez.forgecdn.net" }.Uri;
        var uri = Trusted(url);
        if (uri.Host != "cdn.modrinth.com" || !uri.AbsolutePath.StartsWith("/data/", StringComparison.Ordinal))
            throw new IOException("无效的项目图标地址。");
        return uri;
    }

    public static async Task<byte[]> ReadIcon(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return await Content.FetchAsync(ProjectIcon(url).AbsoluteUri, 2 << 20, timeout.Token);
    }

    static HashAlgorithmName Algorithm(string hash) => hash.Length switch
    {
        40 => HashAlgorithmName.SHA1, 64 => HashAlgorithmName.SHA256, 128 => HashAlgorithmName.SHA512,
        _ => throw new IOException("缺少可用的校验值。")
    };

    internal static async Task<bool> Valid(Fetch file, string path, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || file.Size is { } expected && expected != info.Length ||
            file.MaximumBytes is { } limit && info.Length > limit) return false;
        using var stream = File.OpenRead(path);
        var bytes = await CryptographicOperations.HashDataAsync(Algorithm(file.Hash), stream, token);
        DesktopTransfer.Read(stream.Position);
        return (file.MaximumBytes is not { } max || stream.Position <= max) &&
            Convert.ToHexString(bytes).Equals(file.Hash, StringComparison.OrdinalIgnoreCase);
    }

    public static Task GetAsync(Fetch file, CancellationToken token) => GetAsync(file, token, new(1));

    private static async Task GetAsync(Fetch file, CancellationToken token, DesktopTransfer.DownloadPool pool)
    {
        var uri = file.CurseForgeFileId is { } id ? CurseForgePackFiles.Cdn(file.Url, id) : Trusted(file.Url);
        _ = Algorithm(file.Hash);
        var sources = GameFileCandidates(uri, file.Hash, fileSource);
        await RetryTransfer(() => TrySources(sources, url => DownloadOnce(file, url, token, pool), token), token)
            .ConfigureAwait(false);
    }

    private static async Task<bool> DownloadOnce(Fetch file, Uri uri, CancellationToken token, DesktopTransfer.DownloadPool pool)
    {
        if (await Valid(file, file.Target, token)) return false;
        if (File.Exists(file.Target)) throw new IOException($"文件校验不符，已保留原文件，请移走后重试：{file.Target}");
        Directory.CreateDirectory(Path.GetDirectoryName(file.Target)!);
        token.ThrowIfCancellationRequested();
        var temp = file.Target + "." + Guid.NewGuid().ToString("N");
        bool created = false;
        try
        {
            using (pool.Begin())
            using (var limit = DownloadBandwidth.Shared.BeginTransfer(token, TimeSpan.FromMinutes(8)))
            {
                await limit.Checkpoint().ConfigureAwait(false);
                using var response = await GameMirror.GetFile(Client, uri, file.Hash, limit.Token);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                created = true;
                var buffer = new byte[65536];
                long left = file.ReadBudget;
                while (true)
                {
                    await limit.Checkpoint().ConfigureAwait(false);
                    int n = await stream.ReadAsync(buffer.AsMemory(0, limit.ReadSize(buffer.Length)), limit.Token);
                    if (n == 0) break;
                    DesktopTransfer.Downloaded(n);
                    if ((left -= n) < 0) throw new InvalidDataException("下载文件超出声明大小。");
                    await limit.PaceAsync(n);
                    await limit.Checkpoint().ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(0,n), limit.Token);
                    DesktopTransfer.Written(n);
                }
                await limit.Checkpoint(complete: true).ConfigureAwait(false);
            }
            if (!await Valid(file, temp, token)) throw new InvalidDataException("下载校验失败：" + Path.GetFileName(file.Target));
            token.ThrowIfCancellationRequested();
            File.Move(temp, file.Target);
            created = false;
            return true;
        }
        finally { if (created) File.Delete(temp); }
    }

    public static Task Batch(IEnumerable<Fetch> files, int workers, IProgress<Transfer> progress, CancellationToken token) =>
        Batch(files, workers, progress, token, "校验和下载文件");

    internal static async Task Batch(IEnumerable<Fetch> files, int workers, IProgress<Transfer> progress, CancellationToken token,
        string stage)
    {
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var targets = new Dictionary<string, Fetch>(comparer);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(file.Target);
            if (targets.TryGetValue(path, out var prior) && (!string.Equals(prior.Hash, file.Hash, StringComparison.OrdinalIgnoreCase) ||
                prior.Size.HasValue && file.Size.HasValue && prior.Size != file.Size))
                throw new InvalidDataException("下载清单中存在同名但内容不同的文件：" + Path.GetFileName(path));
            if (prior == null) targets[path] = file;
            else targets[path] = (prior.Size == null ? file : prior) with {
                MaximumBytes = prior.MaximumBytes is { } a && file.MaximumBytes is { } b
                    ? Math.Min(a, b) : prior.MaximumBytes ?? file.MaximumBytes
            };
        }
        var queue = targets.Values.ToArray();
        if (queue.Length > 0)
            progress.Report(new(0, queue.Length, "正在校验和下载文件") { RemainingFiles = queue.Length, CountsFiles = true, Stage = stage });
        int parallelism = Math.Clamp(workers, 1, 12);
        var pool = new DesktopTransfer.DownloadPool(parallelism);
        int done = 0;
        var reporting = new object();
        await Parallel.ForEachAsync(queue, new ParallelOptions { MaxDegreeOfParallelism = parallelism,
            CancellationToken = token }, async (f, ct) => {
                await GetAsync(f, ct, pool);
                lock (reporting)
                {
                    int count = ++done;
                    if (count == queue.Length || count % Math.Max(1, queue.Length / 200) == 0)
                        progress.Report(new(count, queue.Length, Path.GetFileName(f.Target))
                            { RemainingFiles = queue.Length - count, CountsFiles = true, Stage = stage });
                }
            });
    }

    private static async Task<JToken[]> Manifest(CancellationToken token)
    {
        var manifest = await Json(MojangManifest, token);
        return manifest["versions"]!.ToArray();
    }

    public static async Task<JToken[]> Versions(CancellationToken token) =>
        (await Manifest(token)).Where(v => (string?)v["type"] == "release" && InstanceService.SupportedRelease((string)v["id"]!)).ToArray();

    public static Task<Release[]> BrowseVersions(CancellationToken token) =>
        BrowseFrom(listSource, async (url, ct) =>
        {
            if (url != MirrorManifest) return await Json(url, ct).ConfigureAwait(false);
            var bytes = await GameMirror.ReadMetadata(Client, new(url), null, ct).ConfigureAwait(false);
            return JToken.Parse(System.Text.Encoding.UTF8.GetString(bytes));
        }, token);

    private static async Task<JObject> ReadVersion(string url, string hash, CancellationToken token)
    {
        var sources = GameFileCandidates(Trusted(url), hash, fileSource);
        return await RetryTransfer(() => TrySources(sources, async candidate =>
        {
            var bytes = await GameMirror.ReadMetadata(Client, candidate, hash, token).ConfigureAwait(false);
            return JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
        }, token), token).ConfigureAwait(false);
    }

    public static async Task SaveJar(Release release, string path, bool server, CancellationToken token)
    {
        release = await ResolveRelease(release.Id, release, Manifest, token).ConfigureAwait(false);
        var json = await ReadVersion(release.Url, release.Hash, token);
        var file = json["downloads"]?[server ? "server" : "client"] ?? throw new IOException("该版本没有此下载。");
        await GetAsync(new((string)file["url"]!, path, (string)file["sha1"]!, (long?)file["size"]), token);
    }

    public static async Task<string[]> Loaders(string version, CancellationToken token)
        => (await FabricVersions(version, token)).Select(row => row.Version).ToArray();

    public static async Task<FabricVersion[]> FabricVersions(string version, CancellationToken token)
    {
        var rows = await Json("https://meta.fabricmc.net/v2/versions/loader/" + Uri.EscapeDataString(version), token);
        token.ThrowIfCancellationRequested();
        return ParseFabricVersions(rows);
    }

    internal static FabricVersion[] ParseFabricVersions(JToken rows) => rows
        .Where(v => v["launcherMeta"]?["mainClass"] switch {
            JObject main => (string?)main["client"] == FabricMain,
            JValue main => (string?)main == FabricMain, _ => true
        })
        .Select(v => new FabricVersion((string?)v["loader"]?["version"] ?? "", (bool?)v["loader"]?["stable"] == true))
        .Where(row => ValidLoader(row.Version)).DistinctBy(row => row.Version).ToArray();

    private const string FabricMain = "net.fabricmc.loader.impl.launch.knot.KnotClient";
    private static bool ValidLoader(string loader) => Regex.IsMatch(loader, @"\A[0-9][0-9A-Za-z.+_-]{0,63}\z");

    internal static void ValidateFabricProfile(JToken profile, string version, string loader)
    {
        if ((string?)profile["mainClass"] != FabricMain || (string?)profile["inheritsFrom"] != version ||
            profile["libraries"] is not JArray libraries ||
            !libraries.Select(entry => (string?)entry["name"])
                .Where(name => name?.StartsWith("net.fabricmc:fabric-loader:", StringComparison.Ordinal) == true)
                .SequenceEqual(new[] { "net.fabricmc:fabric-loader:" + loader }))
            throw new InvalidDataException("Fabric 配置与所选 Minecraft 或加载器版本不符。");
    }

    internal static void VerifyFabricApi(string stage, string version, string loader, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Resolve nested JARs with the same rules as launch. No Java has been selected or probed yet.
        var report = DependencyReview.Inspect(Child(stage, "mods"), "fabric", loader, version, null, token);
        if (!report.Mods.Any(m => m.Enabled && m.Id is "fabric-api" or "fabric"))
            throw new InvalidDataException("下载的文件缺少 Fabric API 组件信息。");
        if (report.NeedsDecision)
        {
            var details = report.Issues.Where(i => i.Error).Select(i => i.Message).Take(3);
            throw new InvalidDataException($"无法确认 Fabric API 与 Minecraft {version}、Fabric {loader} 兼容，请重新选择组件。" +
                (report.Incomplete ? "组件信息不完整。" : "") + string.Join(Environment.NewLine, details));
        }
    }

    public static string NewTarget(string root, string name)
    {
        if (!Path.IsPathFullyQualified(root) || File.Exists(root)) throw new IOException("请选择有效的游戏目录。");
        InstanceInstaller.ValidateName(name);
        var target = Child(root, "versions/" + Leaf(name));
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("同名实例已存在，请更改版本名称。");
        if (target.Contains(Path.PathSeparator)) throw new IOException($"游戏路径不能含有类路径分隔符 {Path.PathSeparator}。");
        return target;
    }

    public static Task Install(string root, string name, string version, string? fabric, int workers,
        IProgress<Transfer> progress, CancellationToken token, bool repair = false, string? pack = null, bool isolated = true,
        Release? selected = null, CatalogFile? fabricApi = null, LoaderComponent? component = null,
        string? optiFine = null, OptiFabricRelease? optiFabric = null, bool manualOrigins = false,
        IJavaDiscoverySource? javaSource = null) =>
        InstallCore(null, root, name, version, fabric, workers, progress, token, repair, pack, isolated, selected,
            fabricApi, component, optiFine, optiFabric, manualOrigins, javaSource);

    internal static async Task InstallCore(DesktopBundle? bundle, string root, string name, string version, string? fabric, int workers,
        IProgress<Transfer> progress, CancellationToken token, bool repair = false, string? pack = null, bool isolated = true,
        Release? selected = null, CatalogFile? fabricApi = null, LoaderComponent? component = null,
        string? optiFine = null, OptiFabricRelease? optiFabric = null, bool manualOrigins = false,
        IJavaDiscoverySource? javaSource = null, PlatformPackInstall? content = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("请选择游戏目录。");
        void CheckAccess()
        {
            if (bundle != null) { bundle.CheckInstall(root, name, pack); return; }
            if (!repair) PackGuard.ThrowIfLocked(PackFeature.Create);
            if (pack != null) PackGuard.ThrowIfLocked(PackFeature.Import);
            if (!repair && (fabric != null || component != null || optiFine != null)) PackGuard.ThrowIfLocked(PackFeature.Loader);
            if (fabricApi != null || optiFabric != null) PackGuard.ThrowIfLocked(PackFeature.Mods);
        }
        CheckAccess();
        ValidateOptiFabricSelection(version, fabric, component, optiFine, optiFabric, manualOrigins);
        if (fabric != null && component != null || repair && (component != null || optiFine != null) ||
            optiFine != null && (pack != null || (component != null || fabric != null) && !isolated))
            throw new InvalidDataException("组件组合无效，请重新选择。");
        if (fabric != null) component = new("Fabric", fabric);
        if (component != null && (!SupportsComponent(version, component.Name) || !ValidLoader(component.Version)))
            throw new InvalidDataException("当前游戏版本不支持所选加载器。");
        if (pack != null && repair) throw new InvalidOperationException("整合包必须安装到新实例。");
        if (fabricApi != null && (fabric == null || !isolated || repair || pack != null ||
            fabricApi.ProjectId != Catalog.FabricApiProjectId || !fabricApi.GameVersions.Contains(version) ||
            !fabricApi.Loaders.Contains("Fabric") || !fabricApi.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请选择与游戏版本匹配的 Fabric API，并安装到新的隔离 Fabric 实例。");
        var folder = repair ? Child(root, "versions/" + Leaf(name)) : NewTarget(root, name);
        var repairTarget = repair ? RepairTarget.Capture(folder, name, version, fabric, token) : null;
        progress.Report(Transfer.Phase("正在校验 Minecraft 版本信息"));
        var release = await ResolveRelease(version, selected, Manifest, token).ConfigureAwait(false);
        if (!release.Installable || release.Id != version ||
            !(InstanceService.SupportedRelease(version) || Release.SupportedSnapshot(version)) ||
            Trusted(release.Url).Host is not ("piston-meta.mojang.com" or "launchermeta.mojang.com"))
            throw new InvalidDataException("所选版本与当前安装请求不符。");
        var json = await ReadVersion(release.Url, release.Hash, token);
        if ((string?)json["id"] != version || (string?)json["mainClass"] != "net.minecraft.client.main.Main" ||
            json["libraries"] is not JArray || (json["arguments"]?["jvm"] is not JArray || json["arguments"]?["game"] is not JArray) &&
            string.IsNullOrWhiteSpace((string?)json["minecraftArguments"]))
            throw new InvalidDataException("无法安装此版本的启动配置。");
        progress.Report(Transfer.Phase("正在解析游戏依赖"));
        var tasks = new List<Fetch>();
        if (json["logging"]?["client"]?["file"] is JObject log)
            tasks.Add(GameFilePreparation.Official(log, Child(root, "assets/log_configs/" + Leaf((string)log["id"]!))));
        var index = json["assetIndex"] ?? throw new InvalidDataException("缺少游戏资源索引。");
        var indexName = await GameFilePreparation.IndexNameAsync(root, json, token);
        var indexPath = Child(root, "assets/indexes/" + indexName + ".json");
        progress.Report(Transfer.Phase("正在读取资源索引"));
        await GetAsync(GameFilePreparation.Official(index, indexPath), token);
        await GameFilePreparation.AddAssetsAsync(root, indexPath, tasks, true, token);
        token.ThrowIfCancellationRequested();
        var stage = Child(root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var owner = DirectoryBinding.Capture(stage);
        bool published = false;
        try
        {
            if (fabricApi != null)
            {
                progress.Report(Transfer.Phase("正在下载并检查 Fabric API"));
                var api = new Fetch(fabricApi.Url, Child(stage, "mods/" + Leaf(fabricApi.Name)), fabricApi.Hash, fabricApi.Size);
                await GetAsync(api, token);
                owner.Validate();
                VerifyFabricApi(stage, version, fabric!, token);
            }
            if (optiFabric != null)
            {
                progress.Report(Transfer.Phase("正在下载并检查 OptiFabric"));
                await InstallOptiFabric(stage, version, fabric!, optiFabric, token);
                owner.Validate();
            }
            var client = GameFilePreparation.Official(json["downloads"]!["client"]!, Child(stage, name + ".jar"));
            bool missing = repairTarget == null || !File.Exists(repairTarget.Client);
            if (missing)
            {
                progress.Report(Transfer.Phase("下载 Minecraft 主文件"));
                await GetAsync(client, token);
            }
            else if (!await Valid(client, repairTarget!.Client, token))
                throw new IOException($"客户端校验不符，已保留原文件，请移走后重试：{repairTarget.Client}");
            owner.Validate();
            var clientPath = missing ? client.Target : repairTarget!.Client;
            if (component != null) await AddLoader(json, version, component, root, clientPath, workers, progress, token, javaSource: javaSource);
            if (optiFine != null) await AddOptiFine(root, json, version, component, optiFine, stage, clientPath, workers, progress, token, javaSource: javaSource);
            json["pcllfIsolated"] = isolated || pack != null;
            progress.Report(Transfer.Phase("解析支持库与系统组件"));
            await GameFilePreparation.AddLibrariesAsync(InstallationProfile(root, name, json), tasks, true, token);
            await Batch(tasks, workers, progress, token, "校验和下载游戏文件");
            token.ThrowIfCancellationRequested();
            owner.Validate();
            if (repairTarget != null)
            {
                progress.Report(Transfer.Phase("正在核对补全结果"));
                repairTarget.Finish(missing ? client.Target : null, token);
                return;
            }
            if (content is { CurseForge: true }) await content.ApplyCurseForge(stage, name, workers, progress, token);
            else if (pack != null) await Modpacks.Populate(pack, stage, name, workers, progress, token);
            content?.RecordOrigin(stage, token);
            token.ThrowIfCancellationRequested();
            progress.Report(Transfer.Phase("正在写入实例配置"));
            await File.WriteAllTextAsync(Child(stage, name + ".json"), json.ToString(), token);
            Directory.CreateDirectory(Child(root, "versions"));
            if (NewTarget(root, name) != folder) throw new IOException("安装目录已变化。");
            owner.Validate();
            token.ThrowIfCancellationRequested();
            CheckAccess();
            bundle?.WriteReceipt(stage);
            Directory.Move(stage, folder);
            published = true;
        }
        finally
        {
            if (!published && Directory.Exists(stage))
            {
                owner.Validate();
                Directory.Delete(stage, true);
            }
        }
    }

    // Never recreate a deleted repair target or publish a client into a different
    // instance after a long assets transfer. Existing clients are read-only.
    internal sealed class RepairTarget
    {
        private readonly DirectoryBinding folder;
        private readonly string name;
        private readonly JObject manifest;
        public string Client { get; }

        private RepairTarget(DirectoryBinding folder, string name, JObject manifest)
        {
            this.folder = folder;
            this.name = name;
            this.manifest = manifest;
            Client = Child(folder.LogicalPath, name + ".jar");
        }

        public static RepairTarget Capture(string path, string name, string version, string? fabric, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var folder = DirectoryBinding.Capture(path);
            InstalledGameService.VerifyOrdinaryInstance(path, token);
            _ = Child(path, name + ".json");
            var json = InstanceService.Read(path, name);
            if ((string?)json["id"] != version || (string?)json["pcllfFabric"] != fabric || json["inheritsFrom"] != null)
                throw new IOException("实例已变化，请刷新列表后重新检查。");
            return new(folder, name, json);
        }

        public void Finish(string? replacement, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            folder.Validate();
            InstalledGameService.VerifyOrdinaryInstance(folder.LogicalPath, token);
            _ = Child(folder.LogicalPath, name + ".json");
            _ = Child(folder.LogicalPath, name + ".jar");
            if (!JToken.DeepEquals(manifest, InstanceService.Read(folder.LogicalPath, name)))
                throw new IOException("补全期间实例配置已变化，已保留原文件。");
            if (replacement == null && !File.Exists(Client))
                throw new IOException("补全期间客户端已被移走，请重新检查。");
            token.ThrowIfCancellationRequested();
            if (replacement != null) File.Move(replacement, Client);
        }
    }
}
