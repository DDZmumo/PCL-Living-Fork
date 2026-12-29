// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using ResourceVersion = PCLCS.ResourceVersionModel;
using Relation = PCLCS.ModStarNetwork.Relation;

namespace PCLLF.Mac;

// Protocol and evidence policy from LF modern ModStarRelations. The app uses
// its own bounded, per-origin transport. Continuations carry only the current
// offset. The Swift session retains earlier verified edges for this exact file.
internal static class ModStarCatalog {
    internal const int PageSize = 36, MaxPages = 10;
    private const int NameSamples = 24, MaxEdges = 128;
    private const string Modrinth = "https://api.modrinth.com/v2/";
    private const string CurseForge = "https://api.curseforge.com/v1/mods/";
    internal sealed record Page(IReadOnlyList<Relation> Relations, bool Incomplete = false, int NextOffset = -1,
        string? FileKey = null);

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
        Func<string, CancellationToken, Task<JToken>> fetch, CancellationToken token,
        int start = 0) {
        token.ThrowIfCancellationRequested();
        var platform = project.Platform;
        if (project.Id is not { } root || !Valid(platform, root) || !ValidFile(platform, version.Id) ||
            version.ProjectId != root || (project.Types & ResourceTypes.Mod) == 0) return new([], true);
        string fileKey = ResourceProjectKey.Get(platform, root) + "/" + version.Id;
        var declared = version.RequiredDependencyReferences;
        var providers = (declared?.Select(d => d.ProjectId) ?? version.Dependencies)
            .Where(id => Valid(platform, id) && id != root).Cast<string>().Distinct(StringComparer.Ordinal).Take(64).ToArray();
        var anchors = providers.Append(root).ToHashSet(StringComparer.Ordinal);
        var models = new Dictionary<string, ResourceProjectModelData>(StringComparer.Ordinal) { [root] = project };
        var edges = new Dictionary<(string, string), Relation>();
        var pins = declared?.Where(d => !string.IsNullOrEmpty(d.VersionId)).ToLookup(d => d.ProjectId, d => d.VersionId);
        IReadOnlyList<Relation> Snapshot() => edges.Values.Select(e => e with {
            Owner = models.GetValueOrDefault(e.OwnerId), Provider = models.GetValueOrDefault(e.ProviderId)
        }).ToArray();

        void Record(string owner, string provider, string? pin, string file, bool optional, JObject? details = null) {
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
            string source = $"{platform} · 平台文件 {file}";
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
            if (optional) source += " · " + "可选依赖";
            edges[key] = new Relation(owner, provider, source, optional);
        }
        foreach (var provider in providers) Record(root, provider, null, version.Id!, false);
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
        if (start == 0) {
            foreach (string id in providers.Take(2).Append(root))
                pending.Add(ProjectAsync(platform, id, root, version.Id!, Get));
        }
        int offset = start;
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
                if (id != root) models[id] = seed;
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
                    Record(owner.Id!, provider, cf ? null : Field(dep, "version_id"), fileId!, kind is "2" or "optional", file);
                }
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

    internal static ResourceProjectModelData? Model(ResourcePlatforms platform, JObject? data) {
        if (data == null || data.ContainsKey("Tags")) return null;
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
