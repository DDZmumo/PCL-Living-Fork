// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using Relation = PCLCS.ModStarNetwork.Relation;

namespace PCL;

/// <summary>Find other projects whose actual files name this project or one of its prerequisites.
/// A search hit is only a candidate. Names, wiki aliases and shared tags never create an edge.</summary>
internal static class ModStarRelations {
    // A 100-node overview may need more than five pages of candidates. Always bound
    // the number of requests, even when a provider keeps returning a full page.
    private const int NameSamples = 24, PageSize = 36, MaxPages = 10, MaxEdges = 128;
    private const string Modrinth = "https://api.modrinth.com/v2/";
    // The launcher's public CurseForge mirror requires no account or API key.
    private const string CurseForge = "https://mod.mcimirror.top/curseforge/v1/mods/";
    private const string Official = "https://api.curseforge.com/v1/mods/";
    private static readonly Lazy<HttpClient> Client = new(() => new HttpClient(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
    }) {
        MaxResponseContentBufferSize = 3 * 1024 * 1024,
        DefaultRequestHeaders = { { "User-Agent", "PCL-Living-Fork/1.0 (https://github.com/DDZmumo/PCL-Living-Fork)" } }
    });
    private static readonly SemaphoreSlim Slots = new(3);
    private static readonly Dictionary<string, (long Until, string Text)> Cache = new(StringComparer.Ordinal);

    internal static void TrimExpired(long now) {
        lock (Cache) {
            foreach (var key in Cache.Where(pair => pair.Value.Until <= now).Select(pair => pair.Key).ToArray())
                Cache.Remove(key);
        }
    }

    internal sealed record Page(IReadOnlyList<Relation> Relations, bool Incomplete = false, int NextOffset = -1,
        string? FileKey = null);
    internal delegate Task<Page> Loader(ResourceProject project, ResourceVersion version, Page? previous,
        Action<IReadOnlyList<Relation>> publish, CancellationToken token);

    internal static Task<Page> LoadAsync(ResourceProject project, ResourceVersion version, Page? previous,
        Action<IReadOnlyList<Relation>> publish, CancellationToken token) =>
        QueryAsync(project, version, previous is null or { Incomplete: true } ? ResourceVersion.ProjectFilesCache.Snapshot() : [],
            ReadAsync, token, publish, previous);

    private static async Task<JToken> ReadAsync(string url, CancellationToken token) {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try {
            long now = Environment.TickCount64;
            string? saved;
            lock (Cache) saved = Cache.TryGetValue(url, out var hit) && hit.Until > now ? hit.Text : null;
            if (saved != null) return JToken.Parse(saved);
            string text = await RequestAsync(Client.Value, url, request =>
                ModSecret.SecretHeadersSign(request.RequestUri!.AbsoluteUri, ref request), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = JToken.Parse(text);
            // Keep a small bounded response cache for version changes. Never touch installation metadata.
            if (text.Length <= 512 * 1024 && result is JArray or JObject) {
                lock (Cache) {
                    if (Cache.Count >= 16) Cache.Remove(Enumerable.MinBy(Cache, entry => entry.Value.Until).Key);
                    Cache[url] = (now + 300_000, text);
                }
            }
            return result;
        } finally { Slots.Release(); }
    }

    // The public mirror can fail independently of the platform. Use the normal launcher
    // signer only on a new official request. Never attach credentials to the shared client.
    internal static async Task<string> RequestAsync(HttpClient client, string url, Action<HttpRequestMessage> sign,
        CancellationToken token) {
        try { return await client.GetStringAsync(url, token).ConfigureAwait(false); }
        catch (HttpRequestException ex) when (url.StartsWith(CurseForge, StringComparison.Ordinal) &&
            (ex.StatusCode is null || TemporaryFailure(ex.StatusCode))) {
            token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, Official + url[CurseForge.Length..]);
            sign(request);
            if (!request.Headers.Contains("x-api-key")) throw;
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }
    }

    private static bool Valid(ResourcePlatforms platform, string? value) =>
        ResourceFavoriteIdentity.TryCreate(platform, value, out var identity) && identity.ProjectId == value;

    private static bool TemporaryFailure(HttpStatusCode? code) => code is HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout or HttpStatusCode.InternalServerError;

    private static bool ValidFile(ResourcePlatforms platform, string? value) => platform == ResourcePlatforms.CurseForge
        ? value is { Length: > 0 and <= 64 } && value[0] != '0' && value.All(char.IsAsciiDigit)
        : Valid(platform, value);

    private static string? Field(JObject data, string key) =>
        data[key] is JValue { Type: JTokenType.String or JTokenType.Integer } value ? value.ToString() : null;

    private sealed record FileSample(ResourceProjectModelData Owner, JObject File);
    private sealed record SamplesFor(ResourceProjectModelData? Seed, List<FileSample> Files, bool HasMore = false,
        bool Incomplete = false);
    private sealed record Target(string Game, ModLoaders Loader) {
        public static Target? From(ResourceVersion version) {
            // Only send an exact, public Minecraft release label and a known loader. Never infer
            // either from filenames, translated labels, user notes, paths or a project-wide union.
            var game = version.ExactGameVersions?.FirstOrDefault(v => v is { Length: > 0 and <= 24 } &&
                v.All(c => char.IsAsciiDigit(c) || c == '.') && McVersion.IsStandardFormat(v));
            return game != null && version.ModLoaders is ModLoaders.Fabric or ModLoaders.Forge or ModLoaders.NeoForge or ModLoaders.LiteLoader
                ? new Target(game, version.ModLoaders) : null;
        }

        public bool Matches(JObject file, bool cf) {
            var versions = file[cf ? "gameVersions" : "game_versions"] as JArray;
            var loaders = cf ? versions : file["loaders"] as JArray;
            return versions?.OfType<JValue>().Any(v => v.Type == JTokenType.String && v.ToString() == Game) == true &&
                loaders?.OfType<JValue>().Any(v => v.Type == JTokenType.String &&
                    string.Equals(v.ToString(), Loader.ToString(), StringComparison.OrdinalIgnoreCase)) == true;
        }
    }

    internal static async Task<Page> QueryAsync(ResourceProjectModelData project, ResourceVersion version,
        IEnumerable<KeyValuePair<string, List<ResourceVersion>>> cached,
        Func<string, CancellationToken, Task<JToken>> fetch, CancellationToken token,
        Action<IReadOnlyList<Relation>>? publish = null, Page? previous = null) {
        token.ThrowIfCancellationRequested();
        var platform = project.Platform;
        if (project.Id is not { } root || !Valid(platform, root) || !ValidFile(platform, version.Id) ||
            version.ProjectId != root || (project.Types & ResourceTypes.Mod) == 0) return new([], true);
        string fileKey = ResourceProjectKey.Get(platform, root) + "/" + version.Id;
        if (previous?.FileKey != fileKey) previous = null;
        var declared = version.RequiredDependencyReferences;
        var providers = (declared?.Select(d => d.ProjectId) ?? version.Dependencies)
            .Where(id => Valid(platform, id) && id != root).Cast<string>().Distinct(StringComparer.Ordinal).Take(64).ToArray();
        var anchors = providers.Append(root).ToHashSet(StringComparer.Ordinal);
        var models = new Dictionary<string, ResourceProjectModelData>(StringComparer.Ordinal) { [root] = project };
        var edges = new Dictionary<(string, string), Relation>();
        var pins = declared?.Where(d => !string.IsNullOrEmpty(d.VersionId)).ToLookup(d => d.ProjectId, d => d.VersionId);
        int revision = 0;
        IReadOnlyList<Relation> Snapshot() => edges.Values.Select(e => e with {
            Owner = models.GetValueOrDefault(e.OwnerId), Provider = models.GetValueOrDefault(e.ProviderId)
        }).ToArray();

        void Record(string owner, string provider, string? pin, string file, bool optional, bool local, JObject? details = null) {
            if (provider == owner || !Valid(platform, provider)) return;
            if (owner == root) {
                if (file != version.Id || (!optional && !anchors.Contains(provider))) return;
            } else if (!anchors.Contains(provider)) return;
            if (pins != null && pins.Contains(owner) && !pins[owner].Contains(file)) return;
            if (pin is { Length: > 0 } && (provider == root && pin != version.Id ||
                pins != null && pins.Contains(provider) && !pins[provider].Contains(pin))) return;
            var key = (owner, provider);
            if (edges.TryGetValue(key, out var old)) {
                if (!old.Related || optional) return;
            } else if (edges.Count >= MaxEdges) return;
            string source = LauncherText.Format(local ? "{0} · 已缓存文件 {1}" : "{0} · 平台文件 {1}", platform, file);
            if (details != null) {
                // State the file's own game and loader, even on a cross-version name-search hit.
                bool curse = platform == ResourcePlatforms.CurseForge;
                var games = details[curse ? "gameVersions" : "game_versions"] as JArray;
                var loaders = curse ? games : details["loaders"] as JArray;
                var game = games?.OfType<JValue>().Select(v => v.ToString()).FirstOrDefault(v =>
                    v.Length <= 24 && McVersion.IsStandardFormat(v) && v.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'));
                var loader = loaders?.OfType<JValue>().Select(v => v.ToString()).FirstOrDefault(v =>
                    v.ToLowerInvariant() is "fabric" or "forge" or "neoforge" or "quilt" or "liteloader");
                if (game != null) source += " · " + game;
                if (loader != null) source += " · " + loader;
            }
            if (optional) source += " · " + LauncherText.Get("可选依赖");
            edges[key] = new Relation(owner, provider, source, optional);
            revision++;
        }
        foreach (var provider in providers) Record(root, provider, null, version.Id!, false, true);
        int published = revision;
        if (previous != null) {
            // The dialog drops this page whenever the selected file changes.
            foreach (var e in previous.Relations) {
                edges[(e.OwnerId, e.ProviderId)] = e;
                if (e.Owner != null) models[e.OwnerId] = e.Owner;
                if (e.Provider != null) models[e.ProviderId] = e.Provider;
            }
        }
        foreach (var pair in cached) {
            token.ThrowIfCancellationRequested();
            foreach (var file in pair.Value) {
                if (file.ProjectId is not { } owner || owner == root || !Valid(platform, owner) ||
                    pair.Key != ResourceProjectKey.Get(platform, owner) || !ValidFile(platform, file.Id) ||
                    (file.ResourceType & ResourceTypes.Mod) == 0 || file.RequiredDependencyReferences is null) continue;
                foreach (var reference in file.RequiredDependencyReferences)
                    if (reference.ProjectId is { } provider) Record(owner, provider, reference.VersionId, file.Id!, false, true);
            }
        }
        if (published != revision) {
            publish?.Invoke(Snapshot());
            published = revision;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        bool incomplete = false;
        async Task<JToken?> Get(string url) {
            try {
                try {
                    return await fetch(url, budget.Token).ConfigureAwait(false);
                } catch (HttpRequestException error) when (TemporaryFailure(error.StatusCode)) {
                    // A single retry within the same page budget. Do not retry 4xx, including rate limits.
                    await Task.Delay(450, budget.Token).ConfigureAwait(false);
                    return await fetch(url, budget.Token).ConfigureAwait(false);
                }
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or JsonException or TimeoutException) { }
            return null;
        }

        // Consume completed responses serially. Even a very slow search must not hold up the
        // prerequisite's name or a different, already verified, group of neighbors.
        bool cf = platform == ResourcePlatforms.CurseForge;
        var pending = new List<Task<SamplesFor>>();
        // An incomplete first page is evidence, not a continuation. Seed the graph with
        // its confirmed edges above, then retry the first-page sources from offset zero.
        if (previous is null or { Incomplete: true }) {
            foreach (string id in providers.Take(2).Append(root))
                pending.Add(ProjectAsync(platform, id, root, version.Id!, Get));
        }
        int offset = previous is { Incomplete: false } ? previous.NextOffset : 0;
        int next = -1;
        if (offset >= 0 && offset < PageSize * MaxPages && Target.From(version) is { } target)
            pending.Add(SearchAsync(platform, root, version.Id!, null, target, offset, Get));
        while (pending.Count != 0) {
            var completed = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(completed);
            var sample = await completed.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            incomplete |= sample.Incomplete;
            if (sample.Seed is { Id: { } id } seed) {
                if (id != root) { models[id] = seed; revision++; }
                pending.Add(SearchAsync(platform, root, version.Id!, seed, null, 0, Get));
            }
            if (sample.HasMore && offset + PageSize < PageSize * MaxPages) next = offset + PageSize;
            foreach (var (owner, file) in sample.Files) {
                string? fileId = Field(file, "id");
                if (Field(file, cf ? "modId" : "project_id") != owner.Id || !ValidFile(platform, fileId) ||
                    cf && Field(file, "gameId") != "432" || file["dependencies"] is not JArray dependencies) continue;
                models.TryAdd(owner.Id!, owner);
                foreach (var dep in dependencies.OfType<JObject>()) {
                    string? kind = Field(dep, cf ? "relationType" : "dependency_type");
                    if (cf ? kind is not ("2" or "3") : kind is not ("optional" or "required")) continue;
                    if (Field(dep, cf ? "modId" : "project_id") is not { } provider) continue;
                    Record(owner.Id!, provider, cf ? null : Field(dep, "version_id"), fileId!, kind is "2" or "optional", false, file);
                }
            }
            if (published != revision && pending.Count > 0) {
                publish?.Invoke(Snapshot());
                published = revision;
            }
        }
        token.ThrowIfCancellationRequested();
        return new(Snapshot(), incomplete, edges.Count < MaxEdges ? next : -1, fileKey);
    }

    private static async Task<SamplesFor> ProjectAsync(ResourcePlatforms platform, string id, string root, string selected,
        Func<string, Task<JToken?>> get) {
        bool cf = platform == ResourcePlatforms.CurseForge;
        var response = await get(cf ? CurseForge + id : Modrinth + "project/" + id).ConfigureAwait(false) as JObject;
        var seed = Model(platform, cf ? response?["data"] as JObject : response);
        var files = new List<FileSample>();
        if (seed?.Id != id) return new(null, files, Incomplete: true);
        if (id == root && cf) {
            bool Matches(JObject? f) => f != null && Field(f, "id") == selected && Field(f, "modId") == root &&
                Field(f, "gameId") == "432" && f["dependencies"] is JArray;
            var exact = (response?["data"]?["latestFiles"] as JArray)?.OfType<JObject>().FirstOrDefault(Matches);
            if (exact == null) {
                var detail = await get($"{CurseForge}{root}/files/{selected}").ConfigureAwait(false) as JObject;
                exact = detail?["data"] as JObject;
                if (!Matches(exact)) return new(seed, files, Incomplete: true);
            }
            files.Add(new FileSample(seed, exact!));
        }
        return new(seed, files);
    }

    private static async Task<SamplesFor> SearchAsync(ResourcePlatforms platform, string root, string selected,
        ResourceProjectModelData? seed, Target? target, int offset, Func<string, Task<JToken?>> get) {
        bool cf = platform == ResourcePlatforms.CurseForge;
        int limit = target == null ? NameSamples : PageSize;
        string url;
        if (target != null) {
            // A mod need not mention a library in its name. Search one page of candidates, then
            // check the owner, exact file's loader/game and its dependency IDs before drawing.
            string facets = Uri.EscapeDataString(new JArray(new JArray("project_type:mod"),
                new JArray("categories:" + target.Loader.ToString().ToLowerInvariant()),
                new JArray("versions:" + target.Game)).ToString(Formatting.None));
            url = cf ? $"{CurseForge}search?gameId=432&classId=6&gameVersion={target.Game}&modLoaderType={Resource.ToCurseForgeModLoaderType(target.Loader)}&pageSize={limit}&sortField=3&sortOrder=desc&index={offset}"
                : $"{Modrinth}search?limit={limit}&facets={facets}&index=downloads&offset={offset}";
        } else {
            // Never send local paths, aliases or notes. The name comes from the platform response.
            string query = Uri.EscapeDataString(seed!.RawName!);
            url = cf ? $"{CurseForge}search?gameId=432&classId=6&pageSize={limit}&searchFilter={query}"
                : $"{Modrinth}search?limit={limit}&facets=%5B%5B%22project_type%3Amod%22%5D%5D&query={query}";
        }
        var results = await get(url).ConfigureAwait(false) as JObject;
        if (results?[cf ? "data" : "hits"] is not JArray hits) return new(null, [], Incomplete: true);
        var files = new List<FileSample>();
        var versions = new Dictionary<string, ResourceProjectModelData>(StringComparer.Ordinal);
        if (seed?.Id == root && !cf) versions[selected] = seed;
        foreach (var hit in hits.OfType<JObject>().Take(limit)) {
            var model = Model(platform, hit);
            if (model is null || model.Id == root) continue;
            if (cf) {
                if (hit["latestFiles"] is JArray list)
                    files.AddRange(list.OfType<JObject>().Take(32).Select(f => new FileSample(model, f)));
            } else if (Field(hit, "latest_version") is { } file && Valid(platform, file))
                versions.TryAdd(file, model);
        }
        if (versions.Count > 0) {
            string ids = Uri.EscapeDataString(new JArray(versions.Keys).ToString(Formatting.None));
            if (await get(Modrinth + "versions?ids=" + ids).ConfigureAwait(false) is not JArray rows)
                return new(null, [], Incomplete: true);
            foreach (var row in rows.OfType<JObject>())
                if (Field(row, "id") is { } file && versions.TryGetValue(file, out var owner))
                    files.Add(new FileSample(owner, row));
        }
        if (target != null) files.RemoveAll(f => !target.Matches(f.File, cf));
        string? total = cf ? (results["pagination"] is JObject pagination ? Field(pagination, "totalCount") : null)
            : Field(results, "total_hits");
        bool last = int.TryParse(total, out int count) && count <= offset + hits.Count;
        return new(null, files, target != null && hits.Count >= limit && !last);
    }

    private static ResourceProjectModelData? Model(ResourcePlatforms platform, JObject? data) {
        if (data == null) return null;
        bool cf = platform == ResourcePlatforms.CurseForge;
        if (cf ? Field(data, "gameId") != "432" || Field(data, "classId") != "6" : Field(data, "project_type") != "mod") return null;
        string? id = Field(data, "project_id") ?? Field(data, "id");
        string? name = Field(data, cf ? "name" : "title");
        if (!Valid(platform, id) || string.IsNullOrWhiteSpace(name) || name.Length > 150 || name.Any(char.IsControl)) return null;
        string? logo = cf ? (data["logo"] as JObject)?["thumbnailUrl"]?.ToString() : Field(data, "icon_url");
        if (!Uri.TryCreate(logo, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            (cf ? !uri.Host.EndsWith(".forgecdn.net", StringComparison.Ordinal) : uri.Host != "cdn.modrinth.com")) logo = null;
        return new ResourceProjectModel(new JObject {
            ["Platform"] = (int)platform, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = id, ["RawName"] = name,
            ["Slug"] = Field(data, "slug"), ["LogoUrl"] = logo, ["Tags"] = new JArray(),
            ["LastUpdate"] = DateTime.UnixEpoch, ["DownloadCount"] = 0
        }, new ResourceProjectServices { StoreCache = _ => { } });
    }
}
