// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record Transfer(int Done, int Total, string Label);
public sealed record Fetch(string Url, string Target, string Hash, long? Size = null);

public static class Downloads
{
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(12),
        AllowAutoRedirect = false
    }) { MaxResponseContentBufferSize = 32 << 20, Timeout = TimeSpan.FromSeconds(90) };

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

    public static async Task<JToken> Json(string url, CancellationToken token) =>
        JToken.Parse(await Client.GetStringAsync(Trusted(url), token));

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
        using var response = await Client.GetAsync(ProjectIcon(url), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(2 << 20, timeout.Token);
        return await response.Content.ReadAsByteArrayAsync(timeout.Token);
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
        return Convert.ToHexString(bytes).Equals(file.Hash, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task GetAsync(Fetch file, CancellationToken token)
    {
        var uri = Trusted(file.Url);
        _ = Algorithm(file.Hash);
        if (await Valid(file, file.Target, token)) return;
        if (File.Exists(file.Target)) throw new IOException($"文件校验不符，已保留原文件，请移走后重试：{file.Target}");
        Directory.CreateDirectory(Path.GetDirectoryName(file.Target)!);
        var temp = file.Target + "." + Guid.NewGuid().ToString("N");
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMinutes(8));
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            using (var stream = await response.Content.ReadAsStreamAsync(limit.Token))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long left = Math.Min(file.Size ?? (1L << 30), 1L << 30);
                int n;
                while ((n = await stream.ReadAsync(buffer, limit.Token)) > 0)
                {
                    if ((left -= n) < 0) throw new IOException("下载文件超出声明大小。");
                    await output.WriteAsync(buffer.AsMemory(0,n), limit.Token);
                }
            }
            if (!await Valid(file, temp, token)) throw new IOException("下载校验失败：" + Path.GetFileName(file.Target));
            File.Move(temp, file.Target);
        }
        finally { File.Delete(temp); }
    }

    public static async Task Batch(IEnumerable<Fetch> files, int workers, IProgress<Transfer> progress, CancellationToken token)
    {
        var queue = files.DistinctBy(f => f.Target).ToArray();
        int done = 0;
        await Parallel.ForEachAsync(queue, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(workers, 1, 12),
            CancellationToken = token }, async (f, ct) => {
                await GetAsync(f, ct);
                int count = Interlocked.Increment(ref done);
                if (count == queue.Length || count % Math.Max(1, queue.Length / 200) == 0)
                    progress.Report(new(count, queue.Length, Path.GetFileName(f.Target)));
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
        var bytes = await Client.GetByteArrayAsync(Trusted(url), token);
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
    {
        var rows = await Json("https://meta.fabricmc.net/v2/versions/loader/" + Uri.EscapeDataString(version), token);
        return rows.Select(v => (string)v["loader"]!["version"]!).Take(60).ToArray();
    }

    static Fetch FromManifest(JToken meta, string target) => new((string)meta["url"]!, target, (string)meta["sha1"]!, (long?)meta["size"]);

    static async Task AddFabric(JObject json, string version, string loader, CancellationToken token)
    {
        if (!Regex.IsMatch(loader, @"\A[0-9A-Za-z.+_-]+\z")) throw new InvalidDataException("无效的 Fabric 版本。");
        var profile = await Json($"https://meta.fabricmc.net/v2/versions/loader/{version}/{loader}/profile/json", token);
        if ((string?)profile["mainClass"] != "net.fabricmc.loader.impl.launch.knot.KnotClient")
            throw new InvalidDataException("该 Fabric 配置不受支持。");
        var libs = new JArray();
        foreach (var item in profile["libraries"]!)
        {
            var parts = ((string)item["name"]!).Split(':');
            if (parts.Length != 3 || parts.Any(v => !Regex.IsMatch(v, @"\A[0-9A-Za-z.+_-]+\z")))
                throw new InvalidDataException("不支持的 Fabric 依赖坐标。");
            var path = $"{parts[0].Replace('.', '/')}/{parts[1]}/{parts[2]}/{parts[1]}-{parts[2]}.jar";
            var url = "https://maven.fabricmc.net/" + path;
            var hash = (string?)item["sha1"] ?? (await Client.GetStringAsync(Trusted(url + ".sha1"), token)).Trim();
            libs.Add(new JObject { ["name"] = item["name"], ["downloads"] = new JObject { ["artifact"] = new JObject {
                ["url"] = url, ["path"] = path, ["sha1"] = hash } } });
        }
        foreach (var lib in json["libraries"]!) libs.Add(lib);
        json["libraries"] = libs;
        json["mainClass"] = profile["mainClass"];
        json["pcllfFabric"] = loader;
        foreach (var arg in profile["arguments"]!["jvm"]!)
            if (arg.ToString().StartsWith("-DFabricMcEmu=", StringComparison.Ordinal)) ((JArray)json["arguments"]!["jvm"]!).Add(arg);
    }

    public static async Task Install(string root, string name, string version, string? fabric, int workers,
        IProgress<Transfer> progress, CancellationToken token, bool repair = false, string? pack = null, bool isolated = true)
    {
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("请选择游戏目录。");
        if (pack != null && repair) throw new InvalidOperationException("整合包必须安装到新实例。");
        var folder = Child(root, "versions/" + Leaf(name));
        if (Directory.Exists(folder) && !repair) throw new IOException("同名实例已存在。");
        var release = (await Versions(token)).FirstOrDefault(v => (string?)v["id"] == version) ??
            throw new InvalidDataException("官方目录中没有这个正式版。");
        var json = await ReadVersion((string)release["url"]!, (string)release["sha1"]!, token);
        if (fabric != null) await AddFabric(json, version, fabric, token);
        json["pcllfIsolated"] = isolated || pack != null;
        var tasks = new List<Fetch>();
        foreach (var lib in json["libraries"]!)
        {
            if (!LaunchPlan.IncludesLibrary(lib, PCLLF.Desktop.Platform.DesktopTarget.Current)) continue;
            var artifact = lib["downloads"]?["artifact"];
            if (artifact != null) tasks.Add(FromManifest(artifact, Child(root, "libraries/" + (string)artifact["path"]!)));
        }
        if (json["logging"]?["client"]?["file"] is JObject log)
            tasks.Add(FromManifest(log, Child(root, "assets/log_configs/" + (string)log["id"]!)));
        var index = json["assetIndex"]!;
        var indexPath = Child(root, "assets/indexes/" + (string)index["id"]! + ".json");
        await GetAsync(FromManifest(index, indexPath), token);
        var assets = (JObject)JObject.Parse(await File.ReadAllTextAsync(indexPath, token))["objects"]!;
        foreach (var pair in assets)
        {
            if (pair.Key.Contains("/sounds/music/") || pair.Key.Contains("/sounds/records/")) continue;
            var hash = (string)pair.Value!["hash"]!;
            var relative = hash[..2] + "/" + hash;
            tasks.Add(new Fetch("https://resources.download.minecraft.net/" + relative,
                Child(root, "assets/objects/" + relative), hash, (long?)pair.Value["size"]));
        }
        var stage = repair ? folder : Child(root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            tasks.Add(FromManifest(json["downloads"]!["client"]!, Child(stage, name + ".jar")));
            await Batch(tasks, workers, progress, token);
            if (repair) return;
            if (pack != null) await Modpacks.Populate(pack, stage, name, workers, progress, token);
            token.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(Child(stage, name + ".json"), json.ToString(), token);
            Directory.CreateDirectory(Child(root, "versions"));
            Directory.Move(stage, folder);
        }
        finally { if (!repair && Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
}
