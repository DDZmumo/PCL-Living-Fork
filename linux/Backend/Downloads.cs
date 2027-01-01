// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using static PCLLF.Desktop.Backend.LibraryFiles;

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
public sealed record Fetch(string Url, string Target, string Hash, long? Size = null);

public static class Downloads
{
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(12),
        AllowAutoRedirect = false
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
                "api.modrinth.com" or "cdn.modrinth.com" or "api.github.com" or "launcher.mojang.com"))
            throw new IOException("下载地址不属于受支持的来源。");
        return uri;
    }

    internal static async Task<T> RetryTransfer<T>(Func<Task<T>> read, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return await read().ConfigureAwait(false); }
            catch (Exception error) when (InstanceInstaller.CanRetryDownload(error, attempt, token))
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

    public static Uri ProjectIcon(string url)
    {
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

    static async Task<bool> Valid(Fetch file, string path, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || file.Size is { } expected && expected != info.Length) return false;
        using var stream = File.OpenRead(path);
        var bytes = await CryptographicOperations.HashDataAsync(Algorithm(file.Hash), stream, token);
        DesktopTransfer.Read(stream.Position);
        return Convert.ToHexString(bytes).Equals(file.Hash, StringComparison.OrdinalIgnoreCase);
    }

    public static Task GetAsync(Fetch file, CancellationToken token) => GetAsync(file, token, new(1));

    private static Task GetAsync(Fetch file, CancellationToken token, DesktopTransfer.DownloadPool pool) =>
        RetryTransfer(() => DownloadOnce(file, token, pool), token);

    private static async Task<bool> DownloadOnce(Fetch file, CancellationToken token, DesktopTransfer.DownloadPool pool)
    {
        var uri = Trusted(file.Url);
        _ = Algorithm(file.Hash);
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
            using (var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, limit.Token))
            {
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                created = true;
                var buffer = new byte[65536];
                long left = Math.Min(file.Size ?? (1L << 30), 1L << 30);
                int n;
                while ((n = await stream.ReadAsync(buffer.AsMemory(0, limit.ReadSize(buffer.Length)), limit.Token)) > 0)
                {
                    DesktopTransfer.Downloaded(n);
                    if ((left -= n) < 0) throw new IOException("下载文件超出声明大小。");
                    await limit.PaceAsync(n);
                    await output.WriteAsync(buffer.AsMemory(0,n), limit.Token);
                    DesktopTransfer.Written(n);
                }
            }
            if (!await Valid(file, temp, token)) throw new IOException("下载校验失败：" + Path.GetFileName(file.Target));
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
            if (prior?.Size == null) targets[path] = file;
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
        var manifest = await Json("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", token);
        return manifest["versions"]!.ToArray();
    }

    public static async Task<JToken[]> Versions(CancellationToken token) =>
        (await Manifest(token)).Where(v => (string?)v["type"] == "release" && InstanceService.IsModern((string)v["id"]!)).ToArray();

    public static async Task<Release[]> BrowseVersions(CancellationToken token) =>
        (await Manifest(token)).Select(Release.Parse).OrderByDescending(v => v.Time).ToArray();

    private static async Task<JObject> ReadVersion(string url, string hash, CancellationToken token)
    {
        var bytes = await RetryTransfer(() => Client.GetByteArrayAsync(Trusted(url), token), token);
        if (!Convert.ToHexString(SHA1.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("版本清单校验失败。");
        return JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
    }

    public static async Task SaveJar(Release release, string path, bool server, CancellationToken token)
    {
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

    static Fetch FromManifest(JToken meta, string target) => new((string)meta["url"]!, target, (string)meta["sha1"]!, (long?)meta["size"]);

    static async Task AddFabric(JObject json, string version, string loader, CancellationToken token)
    {
        if (!ValidLoader(loader)) throw new InvalidDataException("无效的 Fabric 版本。");
        var profile = await Json($"https://meta.fabricmc.net/v2/versions/loader/{version}/{loader}/profile/json", token);
        ValidateFabricProfile(profile, version, loader);
        var libs = new JArray();
        foreach (var item in profile["libraries"]!)
        {
            token.ThrowIfCancellationRequested();
            var parts = ((string)item["name"]!).Split(':');
            if (parts.Length != 3 || parts.Any(v => !Regex.IsMatch(v, @"\A[0-9A-Za-z.+_-]+\z")))
                throw new InvalidDataException("不支持的 Fabric 依赖坐标。");
            var path = $"{parts[0].Replace('.', '/')}/{parts[1]}/{parts[2]}/{parts[1]}-{parts[2]}.jar";
            var url = "https://maven.fabricmc.net/" + path;
            var hash = (string?)item["sha1"] ??
                (await RetryTransfer(() => Client.GetStringAsync(Trusted(url + ".sha1"), token), token)).Trim();
            libs.Add(new JObject { ["name"] = item["name"], ["downloads"] = new JObject { ["artifact"] = new JObject {
                ["url"] = url, ["path"] = path, ["sha1"] = hash } } });
        }
        foreach (var lib in json["libraries"]!) libs.Add(lib);
        json["libraries"] = libs;
        json["mainClass"] = profile["mainClass"];
        json["pcllfFabric"] = loader;
        foreach (var arg in profile["arguments"]?["jvm"] as JArray ?? new JArray())
            if (arg.ToString().StartsWith("-DFabricMcEmu=", StringComparison.Ordinal)) ((JArray)json["arguments"]!["jvm"]!).Add(arg);
    }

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

    public static async Task Install(string root, string name, string version, string? fabric, int workers,
        IProgress<Transfer> progress, CancellationToken token, bool repair = false, string? pack = null, bool isolated = true,
        Release? selected = null, CatalogFile? fabricApi = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("请选择游戏目录。");
        if (pack != null && repair) throw new InvalidOperationException("整合包必须安装到新实例。");
        if (fabricApi != null && (fabric == null || !isolated || repair || pack != null ||
            fabricApi.ProjectId != Catalog.FabricApiProjectId || !fabricApi.GameVersions.Contains(version) ||
            !fabricApi.Loaders.Contains("Fabric") || !fabricApi.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请选择与游戏版本匹配的 Fabric API，并安装到新的隔离 Fabric 实例。");
        var folder = repair ? Child(root, "versions/" + Leaf(name)) : NewTarget(root, name);
        var repairTarget = repair ? RepairTarget.Capture(folder, name, version, fabric, token) : null;
        progress.Report(Transfer.Phase("正在校验 Minecraft 版本信息"));
        var release = selected ?? (await BrowseVersions(token)).FirstOrDefault(v => v.Id == version) ??
            throw new InvalidDataException("官方目录中没有这个正式版。");
        if (!release.Installable || release.Id != version || !InstanceService.IsModern(version))
            throw new InvalidDataException("所选版本与当前安装请求不符。");
        var json = await ReadVersion(release.Url, release.Hash, token);
        if ((string?)json["id"] != version || json["arguments"]?["jvm"] is not JArray || json["arguments"]?["game"] is not JArray)
            throw new InvalidDataException("无法安装此版本的启动配置。");
        progress.Report(Transfer.Phase(fabric == null ? "正在解析游戏依赖" : "正在获取 Fabric 组件"));
        if (fabric != null) await AddFabric(json, version, fabric, token);
        json["pcllfIsolated"] = isolated || pack != null;
        var tasks = new List<Fetch>();
        foreach (var lib in json["libraries"]!)
        {
            token.ThrowIfCancellationRequested();
            if (!LaunchPlan.IncludesLibrary(lib, PCLLF.Desktop.Platform.DesktopTarget.Current)) continue;
            var artifact = lib["downloads"]?["artifact"];
            if (artifact != null) tasks.Add(FromManifest(artifact, Child(root, "libraries/" + (string)artifact["path"]!)));
        }
        if (json["logging"]?["client"]?["file"] is JObject log)
            tasks.Add(FromManifest(log, Child(root, "assets/log_configs/" + (string)log["id"]!)));
        var index = json["assetIndex"]!;
        var indexPath = Child(root, "assets/indexes/" + (string)index["id"]! + ".json");
        progress.Report(Transfer.Phase("正在读取资源索引"));
        await GetAsync(FromManifest(index, indexPath), token);
        var assets = (JObject)JObject.Parse(await File.ReadAllTextAsync(indexPath, token))["objects"]!;
        foreach (var pair in assets)
        {
            token.ThrowIfCancellationRequested();
            if (pair.Key.Contains("/sounds/music/") || pair.Key.Contains("/sounds/records/")) continue;
            var hash = (string)pair.Value!["hash"]!;
            var relative = hash[..2] + "/" + hash;
            tasks.Add(new Fetch("https://resources.download.minecraft.net/" + relative,
                Child(root, "assets/objects/" + relative), hash, (long?)pair.Value["size"]));
        }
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
                var component = new Fetch(fabricApi.Url, Child(stage, "mods/" + Leaf(fabricApi.Name)), fabricApi.Hash, fabricApi.Size);
                await GetAsync(component, token);
                owner.Validate();
                VerifyFabricApi(stage, version, fabric!, token);
            }
            var client = FromManifest(json["downloads"]!["client"]!, Child(stage, name + ".jar"));
            bool missing = repairTarget == null || !File.Exists(repairTarget.Client);
            if (missing) tasks.Add(client);
            else if (!await Valid(client, repairTarget!.Client, token))
                throw new IOException($"客户端校验不符，已保留原文件，请移走后重试：{repairTarget.Client}");
            await Batch(tasks, workers, progress, token, "校验和下载游戏文件");
            token.ThrowIfCancellationRequested();
            owner.Validate();
            if (repairTarget != null)
            {
                progress.Report(Transfer.Phase("正在核对补全结果"));
                repairTarget.Finish(missing ? client.Target : null, token);
                return;
            }
            if (pack != null) await Modpacks.Populate(pack, stage, name, workers, progress, token);
            token.ThrowIfCancellationRequested();
            progress.Report(Transfer.Phase("正在写入实例配置"));
            await File.WriteAllTextAsync(Child(stage, name + ".json"), json.ToString(), token);
            Directory.CreateDirectory(Child(root, "versions"));
            if (NewTarget(root, name) != folder) throw new IOException("安装目录已变化。");
            owner.Validate();
            token.ThrowIfCancellationRequested();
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
