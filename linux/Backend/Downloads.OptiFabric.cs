// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record OptiFabricRelease
{
    internal OptiFabricRelease(string game, int id, string name, string hash, long size)
    {
        Game = game;
        FileId = id;
        FileName = name;
        Hash = hash;
        Size = size;
    }

    public string Game { get; }
    public int FileId { get; }
    public string FileName { get; }
    public string Version => FileName["optifabric-".Length..^4];
    public string Hash { get; }
    internal long Size { get; }
    internal string Url => FormattableString.Invariant($"https://mediafilez.forgecdn.net/files/{FileId / 1000}/{FileId % 1000}/{FileName}");
}

public static partial class Downloads
{
    // The project and file IDs constrain the URL. Never use a mirror-provided
    // download URL directly or send the project API header to a file server.
    private const string BridgeName = @"optifabric-[0-9][a-zA-Z0-9.+_-]{0,63}\.jar";

    internal static bool IsOptiFabricArchive(Uri uri) =>
        uri.Host == "mediafilez.forgecdn.net" && uri.Query == "" && uri.Fragment == "" &&
        Regex.IsMatch(uri.AbsolutePath, @"\A/files/[1-9][0-9]{0,6}/[0-9]{1,3}/" + BridgeName + @"\z");

    internal static OptiFabricRelease[] ParseOptiFabric(JToken json, string game)
    {
        if (!SupportsComponent(game, "OptiFabric") || json["data"] is not JArray rows || rows.Count > 500) return [];
        var result = new List<OptiFabricRelease>();
        foreach (var row in rows.OfType<JObject>())
        {
            if (row.Value<int?>("modId") != MinecraftDownloadSources.OptiFabricProject ||
                row.Value<bool?>("isAvailable") != true || row.Value<int?>("id") is not int id || id < 1000 ||
                row.Value<string>("fileName") is not string name || !Regex.IsMatch(name, @"\A" + BridgeName + @"\z") ||
                row.Value<long?>("fileLength") is not long size || size is < 1 or > 4 << 20 ||
                row["gameVersions"] is not JArray supported || !supported.Values<string>().Contains(game) ||
                !supported.Values<string>().Contains("Fabric") || row["hashes"] is not JArray hashes) continue;
            var hash = hashes.OfType<JObject>().FirstOrDefault(h => h.Value<int?>("algo") == 1)?.Value<string>("value");
            if (hash is not { Length: 40 } || !hash.All(Uri.IsHexDigit)) continue;
            var file = new OptiFabricRelease(game, id, name, hash, size);
            if (!Uri.TryCreate(row.Value<string>("downloadUrl"), UriKind.Absolute, out var url) ||
                url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Host is not ("edge.forgecdn.net" or "mediafilez.forgecdn.net" or "media.forgecdn.net") ||
                url.AbsolutePath != new Uri(file.Url).AbsolutePath) continue;
            result.Add(file);
        }
        return result.DistinctBy(f => f.FileId).OrderByDescending(f => f.FileId).ToArray();
    }

    public static async Task<OptiFabricRelease[]> OptiFabricVersions(string game, CancellationToken token)
    {
        if (!SupportsComponent(game, "OptiFabric")) return [];
        string api = "https://api.curseforge.com/v1/mods/" +
            MinecraftDownloadSources.OptiFabricProject.ToString(CultureInfo.InvariantCulture) + "/files?pageSize=500";
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            string? key = Environment.GetEnvironmentVariable("PCL_CURSEFORGE_API_KEY");
            return await Task.Run(() =>
            {
                var response = ModDependencyTransport.DefaultRequest(api, HttpMethod.Get, null, stop.Token,
                    (url, request) =>
                    {
                        request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/1.0");
                        if (url == api && !string.IsNullOrWhiteSpace(key)) request.Headers.Add("x-api-key", key);
                    }, (code, retry) => new(code, retry), () => !string.IsNullOrWhiteSpace(key));
                return ParseOptiFabric(response, game);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("读取 OptiFabric 版本列表超时。"); }
    }

    internal static void ValidateOptiFabricSelection(string game, string? fabric, LoaderComponent? component,
        string? optiFine, OptiFabricRelease? bridge, bool manualOrigins)
    {
        if (optiFine != null && !AllowsOptiFine(game, component?.Name ?? (fabric == null ? null : "Fabric")))
            throw new InvalidDataException("已选加载器不支持此版本的 OptiFine。");
        if (fabric == null || optiFine == null)
        {
            if (bridge != null || manualOrigins || optiFine != null && component?.Name == "Fabric")
                throw new InvalidDataException("请先选择 Fabric 和 OptiFine。");
            return;
        }
        if (NeedsOptiFabricOrigins(game) && manualOrigins && bridge == null) return;
        if (bridge?.Game != game || !SupportsComponent(game, "OptiFabric") || manualOrigins)
            throw new InvalidDataException("请先选择兼容的 OptiFabric 版本。");
    }

    private static async Task InstallOptiFabric(string stage, string game, string loader, OptiFabricRelease file,
        CancellationToken token)
    {
        await GetAsync(new(file.Url, Child(stage, "mods/" + Leaf(file.FileName)), file.Hash, file.Size), token)
            .ConfigureAwait(false);
        var review = DependencyReview.Inspect(Child(stage, "mods"), "fabric", loader, game, null, token);
        if (!review.Mods.Any(m => m.Enabled && m.Id == "optifabric") || review.NeedsDecision)
            throw new InvalidDataException("无法确认 OptiFabric 与所选组件兼容，请重新选择。" +
                string.Join(Environment.NewLine, review.Issues.Where(i => i.Error).Select(i => i.Message).Take(3)));
    }
}
