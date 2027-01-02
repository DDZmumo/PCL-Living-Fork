// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public enum GameDownloadSource { Official, OfficialFirst, MirrorFirst }

public sealed partial class WorkspaceData
{
    public GameDownloadSource GameFilesSource { get; set; }
    public GameDownloadSource GameListSource { get; set; }

    public void ApplyDownloadSettings()
    {
        DownloadBandwidth.Shared.SetLimit(DownloadLimitKiB);
        Downloads.SetSources(GameFilesSource, GameListSource);
    }
}

public static partial class Downloads
{
    private const string MojangManifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string MirrorManifest = "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json";
    private static volatile GameDownloadSource fileSource;
    private static volatile GameDownloadSource listSource;

    internal static void SetSources(GameDownloadSource files, GameDownloadSource list)
    {
        fileSource = Enum.IsDefined(files) ? files : GameDownloadSource.Official;
        listSource = Enum.IsDefined(list) ? list : GameDownloadSource.Official;
    }

    // Preserve the upstream digest and path. Do not forward arbitrary query strings,
    // login requests, community API keys or unsigned metadata to a mirror.
    internal static Uri[] GameFileCandidates(Uri origin, string hash, GameDownloadSource mode)
    {
        if (mode is not (GameDownloadSource.MirrorFirst or GameDownloadSource.OfficialFirst) ||
            origin is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } ||
            origin.IdnHost is not ("piston-meta.mojang.com" or "piston-data.mojang.com" or "launcher.mojang.com" or
                "launchermeta.mojang.com" or "resources.download.minecraft.net" or "libraries.minecraft.net") ||
            hash.Length is not (40 or 64 or 128) || !hash.All(char.IsAsciiHexDigit)) return [origin];
        var policy = new MinecraftDownloadSources(new() { SettingInteger = _ => mode == GameDownloadSource.MirrorFirst ? 0 : 2 });
        string url = origin.AbsoluteUri;
        var urls = origin.IdnHost switch
        {
            "resources.download.minecraft.net" => policy.DlSourceAssetsGet(url),
            "libraries.minecraft.net" => policy.DlSourceLibraryGet(url),
            _ => policy.DlSourceLauncherOrMetaGet(url)
        };
        var mirrors = urls.Select(value => new Uri(value)).Where(value => value is
            { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Host: "bmclapi2.bangbang93.com" });
        return (mode == GameDownloadSource.MirrorFirst ? mirrors.Append(origin) : mirrors.Prepend(origin)).Distinct().ToArray();
    }

    internal static async Task<T> TrySources<T>(Uri[] urls, Func<Uri, Task<T>> read, CancellationToken token)
    {
        for (int i = 0; ; i++)
        {
            token.ThrowIfCancellationRequested();
            try { return await read(urls[i]).ConfigureAwait(false); }
            catch (Exception e) when (i + 1 < urls.Length && !token.IsCancellationRequested &&
                e is HttpRequestException or OperationCanceledException or TimeoutException or InvalidDataException
                    or Newtonsoft.Json.JsonException or System.Net.Http.HttpIOException)
            { /* Discard an incomplete response. Retry the next source with the original digest. */ }
        }
    }

    internal static Task<Release[]> BrowseFrom(GameDownloadSource source, Func<string, CancellationToken, Task<JToken>> read,
        CancellationToken token)
    {
        Uri[] urls = source switch
        {
            GameDownloadSource.OfficialFirst => [new(MojangManifest), new(MirrorManifest)],
            GameDownloadSource.MirrorFirst => [new(MirrorManifest), new(MojangManifest)],
            _ => [new(MojangManifest)]
        };
        return TrySources(urls, async url =>
        {
            var document = await read(url.AbsoluteUri, token).ConfigureAwait(false);
            if (document is not JObject obj || obj["versions"] is not JArray { Count: > 0 and <= 20000 } rows)
                throw new InvalidDataException("游戏版本列表无效。");
            bool mirror = url.AbsoluteUri == MirrorManifest;
            var parsed = new List<Release>(rows.Count);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row is not JObject entry || entry.Value<string>("id") is not { Length: > 0 and <= 128 } id ||
                    id.Any(c => char.IsControl(c) || c is '/' or '\\') || entry["releaseTime"] == null ||
                    entry["type"]?.Type != JTokenType.String) throw new InvalidDataException("游戏版本条目无效。");
                Release release;
                try { release = Release.Parse(entry); }
                catch (Exception e) when (e is FormatException or ArgumentException or InvalidCastException)
                { throw new InvalidDataException("游戏版本条目无效。", e); }
                // A mirror can supply the menu, never a download URL, pin or installer profile.
                parsed.Add(mirror ? release with { Url = "", Hash = "", FromMirror = true } : release);
            }
            return parsed.OrderByDescending(v => v.Time).ToArray();
        }, token);
    }

    internal static async Task<Release> ResolveRelease(string version, Release? selected,
        Func<CancellationToken, Task<JToken[]>> official, CancellationToken token)
    {
        if (selected != null && selected.Id != version) throw new InvalidDataException("游戏版本已更改。");
        if (selected is { FromMirror: false }) return selected;
        var matches = (await official(token).ConfigureAwait(false)).Where(row => (string?)row["id"] == version).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("无法在 Minecraft 官方目录中唯一确认这个游戏版本。");
        return Release.Parse(matches[0]);
    }
}
