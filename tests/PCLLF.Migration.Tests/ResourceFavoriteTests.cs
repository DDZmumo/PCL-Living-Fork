using PCLCS;

internal static partial class ResourceFavoriteTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("session-scoped favorites share pending operations and reject canceled or stale writes", SharedCommands);
        yield return ("favorite captures merge exact local and cached versions without guessing", CaptureCompatibility);
        yield return ("favorite sharing resolves only missing identities and requires approval for partial results", ShareResolution);
        yield return ("resource favorites use platform project identities and preserve Modrinth case", Identity);
        yield return ("resource favorites retain every supported resource category and offline metadata", Metadata);
        yield return ("resource favorites combine source tag exact cached version and loader filters without guessing Drops", Filters);
        yield return ("resource favorites verify version-loader pairs and flag unverified project-level tags", VersionLoaderCompatibility);
        yield return ("resource pack search preserves the 512x+ tag across query decoding", ResourcePackSearchTags);
        yield return ("CurseForge fallback URLs split file IDs at the last three digits", CurseForgeDownloadUrls);
        yield return ("Modrinth datapack detection preserves dual categories across search, batch projects and single project payloads", ModrinthDataPackCategories);
        yield return ("resource favorites persist one project across versions and never rewrite legacy settings", Persistence);
        yield return ("resource favorites preserve the snapshot for unchanged reloads and see updated metadata", ReloadSameSnapshot);
        yield return ("resource favorites reject damaged stores and preserve the last good snapshot", Corruption);
        yield return ("resource favorites publish only after successful atomic persistence", SaveFailure);
        yield return ("resource favorites remove selections in one save and retain concurrent additions", BatchRemoval);
        yield return ("resource favorites serialize concurrent stores without losing projects", ConcurrentStores);
        yield return ("resource favorites support overlapping groups without changing legacy projects", Groups);
        yield return ("resource favorite groups merge imports atomically and keep existing offline data", GroupImports);
        yield return ("resource favorite groups retain the last good document after invalid edits or failed writes", GroupFailures);
        yield return ("resource favorites refuse overflow and malformed project identities", Limits);
    }
    private static ResourceFavorite Project(string id = "AbCd1234", ResourceTypes type = ResourceTypes.Mod, ResourcePlatforms platform = ResourcePlatforms.Modrinth, string name = "Fixture project") =>
        ResourceFavorite.FromMetadata(new JObject {
            ["Platform"] = (int)platform, ["Types"] = (int)type, ["Id"] = id, ["Slug"] = "fixture-slug", ["RawName"] = name,
            ["Description"] = "Offline fixture description", ["LastUpdate"] = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), ["DownloadCount"] = 123,
            ["Tags"] = new JArray("fixture"), ["Drops"] = new JArray(21), ["Website"] = "https://example.invalid/project"
        }, new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc));
    private static void ResourcePackSearchTags() {
        foreach (var (category, resolution) in new[] { ("398", "512x+"), ("393", "16x") }) {
            var request = new ResourceSearchRequestData<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(
                ResourceTypes.ResourcePack, new(), 15) { Tag = $"{category}/{resolution}" };
            var uri = new Uri(request.GetModrinthAddress("a+b", false));
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var facets = JArray.Parse(query["facets"]!);
            Check((string?)facets[1]![0] == $"categories:'{resolution}'" && query["query"] == "a+b",
                $"Modrinth lost the resolution or search text in {uri}");
            var curseForge = new Uri(request.GetCurseForgeAddress(null, false));
            Check(System.Web.HttpUtility.ParseQueryString(curseForge.Query)["categoryId"] == category,
                "CurseForge should receive only the numeric resource pack category.");
        }
    }
    private static void CurseForgeDownloadUrls() {
        var services = new ResourceVersionServices { MirrorUrl = value => value, DebugMode = () => false, ImageRoot = () => "" };
        var file = new JObject {
            ["gameId"] = 432, ["modId"] = 306612, ["displayName"] = "Fixture", ["fileName"] = "test.jar",
            ["fileDate"] = "2026-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1,
            ["fileLength"] = 1, ["hashes"] = new JArray(), ["gameVersions"] = new JArray("1.20.1")
        };
        foreach (var (id, url, expected) in new[] {
            ("9999999", "", "https://edge.forgecdn.net/files/9999/999/test.jar"),
            ("10000000", "", "https://edge.forgecdn.net/files/10000/0/test.jar"),
            ("10000007", "", "https://edge.forgecdn.net/files/10000/7/test.jar"),
            ("10406712", (string?)null, "https://edge.forgecdn.net/files/10406/712/test.jar"),
            ("123456789", "  \t", "https://edge.forgecdn.net/files/123456/789/test.jar"),
            ("9999999999", "", "https://edge.forgecdn.net/files/9999999/999/test.jar"),
            ("12345678901234567001", "", "https://edge.forgecdn.net/files/12345678901234567/1/test.jar"),
            (new string('9', 64), "", $"https://edge.forgecdn.net/files/{new string('9', 61)}/999/test.jar"),
            ("10406712", "https://example.invalid/test.jar", "https://example.invalid/test.jar")
        }) {
            file["id"] = JToken.Parse(id);
            file["downloadUrl"] = url;
            var version = ResourceVersionRules.FromPlatformJson(file, ResourceTypes.Mod, () => new ResourceVersionModel(services));
            Check(version.DownloadUrls!.Contains(expected), $"Expected {expected} for CurseForge file {id}");
        }
        foreach (long size in new[] { 1024L, (long)int.MaxValue, (long)int.MaxValue + 1, 5L << 30 }) {
            file["fileLength"] = size;
            var version = ResourceVersionRules.FromPlatformJson(file, ResourceTypes.Mod, () => new ResourceVersionModel(services));
            JObject cache = version.ToCacheJson();
            Check(cache.ContainsKey("Size") == (size <= int.MaxValue) && cache.ContainsKey("Size64") == (size > int.MaxValue),
                "Large version metadata must stay readable by older cache clients.");
            var restored = ResourceVersionRules.FromCacheJson<ResourceVersionModel, ResourceReleaseTypes>(cache, () => new ResourceVersionModel(services));
            Check(restored.Size == size && restored.ToDownloadDescriptor("test.jar").Size == size, "File size truncated on cache reload.");
            cache.Remove("Size");
            cache.Remove("Size64");
            Check(ResourceVersionRules.FromCacheJson<ResourceVersionModel, ResourceReleaseTypes>(cache, () => new ResourceVersionModel(services)).Size == -1,
                "An absent file size must remain unknown.");
        }
        file["downloadUrl"] = null;
        foreach (string invalid in new[] { new string('9', 65), new string('0', 10000), "1234/567" }) {
            file["id"] = invalid;
            try { ResourceVersionRules.FromPlatformJson(file, ResourceTypes.Mod, () => new ResourceVersionModel(services)); }
            catch (FormatException) { continue; }
            throw new InvalidOperationException("Invalid CurseForge file ID accepted");
        }
    }
    private static void Identity() {
        Check(ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, "AbCd1234", out var mixed), "Valid project rejected");
        Check(ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, "abcd1234", out var lower) && mixed != lower, "Modrinth IDs lost case");
        Check(ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.CurseForge, "000123", out var cf) && cf.ProjectId == "123", "Numeric provider identity not canonical");
        Check(ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, "123", out var mr) && cf != mr, "Providers were merged");
        foreach (string invalid in new[] { "", " ", "a.jar", "file/path", " project", "https://modrinth.com/x" })
            Check(!ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, invalid, out _), "Filename/path became a project ID");
        Check(!ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Any, "123", out _) && !ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.CurseForge, "version", out _), "Unknown provider accepted");
    }
    private static void Metadata() {
        ResourceTypes[] kinds = { ResourceTypes.Mod, ResourceTypes.ModPack, ResourceTypes.Map, ResourceTypes.DataPack, ResourceTypes.ResourcePack, ResourceTypes.Shader };
        foreach (var kind in kinds) {
            ResourceFavorite entry = Project(type: kind);
            Check(entry.Matches(kind, "OFFLINE") && entry.Matches(null, "modrinth") && !entry.Matches(kind, "missing"), "Category/search metadata lost");
            JObject json = entry.ProjectJson; json["RawName"] = "changed";
            Check(entry.Name == "Fixture project", "Caller mutated stored metadata");
        }
        Check(Project(type: ResourceTypes.ModOrDataPack).Matches(ResourceTypes.DataPack, null), "Multi-category project missing");
        Check(Project(type: ResourceTypes.ModOrDataPack).Identity == Project(type: ResourceTypes.Mod).Identity, "Category split project identity");
        JObject translated = Project().ProjectJson; translated["FavoriteDisplayName"] = "离线中文名称";
        var bilingual = ResourceFavorite.FromMetadata(translated, DateTime.UtcNow);
        Check(bilingual.Matches(null, "中文名称") && bilingual.Matches(null, "Fixture project"), "Displayed and platform names must both remain searchable offline");
    }
    private static void Persistence() {
        using Scope scope = new();
        string legacy = Path.Combine(scope.Root, "Setup.ini"); File.WriteAllText(legacy, "UiModFavorite:Alpha.jar|Beta.jar\r\nKeep:保留\r\n");
        byte[] previous = File.ReadAllBytes(legacy);
        ResourceFavoriteStore store = new(scope.File);
        ResourceFavorite project = Project();
        Check(store.TryToggle(project, out bool saved, out _) && saved, "Add failed");
        var snapshot = store.Snapshot;
        for (int i = 0; i < 5000; i++) Check(store.Contains(project.Identity) && ReferenceEquals(snapshot, store.Snapshot), "Read reparsed/replaced snapshot");
        ResourceFavoriteStore otherInstance = new(scope.File);
        Check(otherInstance.Snapshot.Count == 1 && otherInstance.Contains(project.Identity) && otherInstance.Snapshot[0].Description == project.Description, "Global/offline restore failed");
        var anotherVersion = Project(name: "Same project newer version");
        Check(otherInstance.TryToggle(anotherVersion, out saved, out _) && !saved && otherInstance.Snapshot.Count == 0, "Another file/version created a second favorite");
        Check(store.Reload() && store.Snapshot.Count == 0, "Reload missed external changes");
        Check(File.ReadAllBytes(legacy).SequenceEqual(previous), "Legacy filename favorites/settings were rewritten");
        Check(!Directory.EnumerateFiles(scope.Root, "*.tmp").Any(), "Atomic temporary file leaked");
    }

    private static void ReloadSameSnapshot() {
        using Scope scope = new();
        var writer = new ResourceFavoriteStore(scope.File);
        Check(writer.TryToggle(Project(), out _, out _), "Unable to seed the favorites reader fixture");
        var reader = new ResourceFavoriteStore(scope.File);
        Check(!reader.TryGetCachedSnapshot(out var cold, out _) && cold.Count == 0,
            "Reading the cached view loaded an on-disk snapshot");
        Check(reader.Reload() && reader.TryGetCachedSnapshot(out _, out _), "Explicit reload did not publish the snapshot");
        var first = reader.Snapshot;
        Check(reader.Reload() && ReferenceEquals(first, reader.Snapshot), "Unchanged reload replaced the snapshot");
        var disk = JObject.Parse(File.ReadAllText(scope.File));
        disk["Projects"]![0]!["Project"]!["RawName"] = "New metadata";
        File.WriteAllText(scope.File, disk.ToString());
        Check(reader.Reload() && !ReferenceEquals(first, reader.Snapshot) && reader.Snapshot.Single().Name == "New metadata",
            "Reload missed a metadata change without an identity change");
    }
    private static void Filters() {
        JObject json = Project().ProjectJson;
        json["Drops"] = new JArray(210); json["KnownGameVersions"] = new JArray("1.21.1", "25w10a"); json["ModLoaders"] = (int)(ModLoaders.Fabric | ModLoaders.Forge);
        ResourceFavorite entry = ResourceFavorite.FromMetadata(json, DateTime.UtcNow);
        Check(new ResourceFavoriteFilter { Category = ResourceTypes.Mod, Name = "fixture", Source = ResourcePlatforms.Modrinth, Tag = "fixture", GameVersion = "1.21.1", Loader = ModLoaders.Fabric }.Matches(entry), "Combined cached metadata filter missed a project");
        Check(!new ResourceFavoriteFilter { GameVersion = "1.21.11" }.Matches(entry) && !new ResourceFavoriteFilter { GameVersion = "1.21" }.Matches(entry), "A coarse Drop was treated as exact patch compatibility");
        Check(!new ResourceFavoriteFilter { Source = ResourcePlatforms.CurseForge }.Matches(entry) && !new ResourceFavoriteFilter { Tag = "other" }.Matches(entry), "Source/tag filters were ignored");
        Check(new ResourceFavoriteFilter { GameVersion = "25w10a" }.Matches(entry), "Known snapshots were discarded");
        json.Remove("KnownGameVersions"); json.Remove("ModLoaders");
        var unknown = ResourceFavorite.FromMetadata(json, DateTime.UtcNow);
        Check(new ResourceFavoriteFilter().Matches(unknown) && !new ResourceFavoriteFilter { GameVersion = "1.21.1" }.Matches(unknown) && !new ResourceFavoriteFilter { Loader = ModLoaders.Fabric }.Matches(unknown), "Unknown compatibility was guessed or excluded from unfiltered browsing");
        Check(!ResourceFavoriteFilter.IsGameVersionLabel("AbCd1234") && !ResourceFavoriteFilter.IsGameVersionLabel("12345678") && !ResourceFavoriteFilter.IsGameVersionLabel("1.21 预览版") && ResourceFavoriteFilter.IsGameVersionLabel("26.1"), "Version IDs or a coarse preview label were accepted as exact game versions");
    }

    private static ResourceProjectServices TestProjectServices() {
        var versionServices = new ResourceVersionServices { MirrorUrl = value => value, DebugMode = () => false, ImageRoot = () => "" };
        return new ResourceProjectServices {
            ReadVersion = (json, type) => ResourceVersionRules.FromPlatformJson(json, type, () => new ResourceVersionModel(versionServices)),
            StoreCache = _ => { }, MirrorUrl = value => value, AllDrops = () => new List<int>(), ImageRoot = () => "", Info = _ => { },
            WikiEntries = () => Array.Empty<WikiEntry>()
        };
    }

    private static void VersionLoaderCompatibility() {
        var services = TestProjectServices();
        var versionServices = new ResourceVersionServices { MirrorUrl = value => value, DebugMode = () => false, ImageRoot = () => "" };
        ResourceVersionModel MrVersion(string id, string gameVersion, params string[] loaders) =>
            ResourceVersionRules.FromPlatformJson(new JObject {
                ["id"] = id, ["project_id"] = "AANobbMI", ["name"] = "Sodium " + id, ["version_number"] = id,
                ["date_published"] = "2025-01-01T00:00:00Z", ["version_type"] = "release", ["downloads"] = 10,
                ["game_versions"] = new JArray(gameVersion), ["loaders"] = new JArray(loaders), ["dependencies"] = new JArray(),
                ["files"] = new JArray(new JObject {
                    ["filename"] = $"sodium-{id}.jar", ["url"] = $"https://cdn.modrinth.com/data/AANobbMI/{id}.jar",
                    ["size"] = 1024, ["primary"] = true, ["hashes"] = new JObject { ["sha1"] = new string('a', 40) }
                })
            }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices));

        // 1. Modrinth /search payload for Sodium: project-level tags only (no file-level version-loader pairs yet).
        var sodiumSearch = new ResourceProjectModel(new JObject {
            ["project_id"] = "AANobbMI", ["slug"] = "sodium", ["title"] = "Sodium", ["description"] = "Modern rendering engine",
            ["project_type"] = "mod", ["date_modified"] = "2025-01-01T00:00:00Z", ["downloads"] = 1000,
            ["categories"] = new JArray("fabric", "neoforge", "optimization"), ["versions"] = new JArray("1.20.1", "1.21.1")
        }, services);
        using Scope scope = new();
        var store = new ResourceFavoriteStore(scope.File);
        Check(store.TryToggle(ResourceFavorite.FromMetadata(sodiumSearch.ToJson(), DateTime.UtcNow), out bool saved, out _) && saved, "Could not save Sodium search favorite");
        var unverified = new ResourceFavoriteStore(scope.File).Snapshot.Single();
        Check(unverified.KnownVersionLoaders.Count == 0, "Search-only Modrinth project invented file-level version pairs");
        var filter1201Neo = new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.20.1", Loader = ModLoaders.NeoForge };
        var filter1201Fab = new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.20.1", Loader = ModLoaders.Fabric };
        var filter1211Neo = new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.21.1", Loader = ModLoaders.NeoForge };
        var filter1201Forge = new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.20.1", Loader = ModLoaders.Forge };
        Check(filter1201Neo.Evaluate(unverified) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1201Fab.Evaluate(unverified) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1211Neo.Evaluate(unverified) == ResourceFavoriteCompatibilityState.Unverified &&
            !filter1201Neo.Matches(unverified, false, includeUnverified: false),
            "Project-level-only Sodium tags were treated as exact pair matches instead of Unverified");
        Check(filter1201Forge.Evaluate(unverified) == ResourceFavoriteCompatibilityState.Mismatch && !filter1201Forge.Matches(unverified),
            "Unsupported project loader matched");
        Check(new ResourceFavoriteFilter { GameVersion = "1.20.1" }.Evaluate(unverified) == ResourceFavoriteCompatibilityState.Exact &&
            new ResourceFavoriteFilter { Loader = ModLoaders.NeoForge }.Evaluate(unverified) == ResourceFavoriteCompatibilityState.Exact,
            "Single-axis filters should remain exact matches");

        // 2. File-level Sodium versions: 1.20.1 + Fabric, 1.21.1 + Fabric/NeoForge, NO 1.20.1 + NeoForge.
        var versions = new[] {
            MrVersion("v1", "1.20.1", "fabric"),
            MrVersion("v2", "1.21.1", "neoforge"),
            MrVersion("v3", "1.21.1", "fabric")
        };
        var pairs = ResourceFavorite.BuildVersionLoaders(versions);
        Check(filter1201Fab.Evaluate(unverified, verifiedVersionLoaders: pairs) == ResourceFavoriteCompatibilityState.Exact &&
            filter1211Neo.Evaluate(unverified, verifiedVersionLoaders: pairs) == ResourceFavoriteCompatibilityState.Exact &&
            filter1201Neo.Evaluate(unverified, verifiedVersionLoaders: pairs) == ResourceFavoriteCompatibilityState.Mismatch,
            "Cached file-level versions did not reject Sodium 1.20.1 + NeoForge");
        JObject verifiedJson = sodiumSearch.ToJson();
        ResourceFavorite.WriteVersionLoaders(verifiedJson, pairs);
        using Scope verifiedScope = new();
        var verifiedStore = new ResourceFavoriteStore(verifiedScope.File);
        Check(verifiedStore.TryToggle(ResourceFavorite.FromMetadata(verifiedJson, DateTime.UtcNow), out saved, out _) && saved, "Could not save verified Sodium favorite");
        var verified = new ResourceFavoriteStore(verifiedScope.File).Snapshot.Single();
        Check(!verified.KnownVersionLoadersPartial &&
            verified.KnownVersionLoaders["1.20.1"] == ModLoaders.Fabric &&
            verified.KnownVersionLoaders["1.21.1"] == (ModLoaders.Fabric | ModLoaders.NeoForge),
            "Verified version-loader matrix was lost during store round-trip");
        Check(filter1201Fab.Evaluate(verified) == ResourceFavoriteCompatibilityState.Exact && filter1201Fab.Matches(verified) &&
            filter1211Neo.Evaluate(verified) == ResourceFavoriteCompatibilityState.Exact && filter1211Neo.Matches(verified) &&
            filter1201Neo.Evaluate(verified) == ResourceFavoriteCompatibilityState.Mismatch && !filter1201Neo.Matches(verified),
            "Verified Sodium favorite still matched 1.20.1 + NeoForge or lost 1.20.1 + Fabric / 1.21.1 + NeoForge");
        var roundTrippedProject = new ResourceProjectModel(verified.ProjectJson, services);
        Check(roundTrippedProject.KnownVersionLoaders["1.20.1"] == ModLoaders.Fabric &&
            roundTrippedProject.KnownVersionLoaders["1.21.1"] == (ModLoaders.Fabric | ModLoaders.NeoForge),
            "ResourceProjectModel cache round-trip lost KnownVersionLoaders");

        // 3. Partial local file evidence (1.20.1 + Fabric) alongside broader project tags (1.21.1 + NeoForge).
        JObject partialJson = sodiumSearch.ToJson();
        ResourceFavorite.WriteVersionLoaders(partialJson, new Dictionary<string, ModLoaders>(StringComparer.Ordinal) { ["1.20.1"] = ModLoaders.Fabric }, partial: true);
        var partial = ResourceFavorite.FromMetadata(partialJson, DateTime.UtcNow);
        Check(partial.KnownVersionLoadersPartial &&
            filter1201Fab.Evaluate(partial) == ResourceFavoriteCompatibilityState.Exact &&
            filter1211Neo.Evaluate(partial) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1201Neo.Evaluate(partial) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1201Forge.Evaluate(partial) == ResourceFavoriteCompatibilityState.Unverified &&
            new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.19.4", Loader = ModLoaders.Forge }.Evaluate(partial) == ResourceFavoriteCompatibilityState.Mismatch,
            "Partial local file evidence must verify its known pair without ruling out other loaders on a known version");

        // 4. CurseForge latestFiles + latestFilesIndexes are summary subsets (non-exhaustive), so known pairs are
        // Exact while omitted pairs stay Unverified until a complete /files fetch is cached.
        var cfProject = new ResourceProjectModel(new JObject {
            ["id"] = 394468, ["slug"] = "sodium", ["name"] = "Sodium", ["summary"] = "CF fixture",
            ["links"] = new JObject { ["websiteUrl"] = "https://www.curseforge.com/minecraft/mc-mods/sodium" },
            ["dateReleased"] = "2025-01-01T00:00:00Z", ["downloadCount"] = 100, ["logo"] = new JObject(), ["categories"] = new JArray(),
            ["latestFiles"] = new JArray(new JObject {
                ["id"] = 1001, ["gameId"] = 432, ["modId"] = 394468, ["displayName"] = "Sodium 1.20.1", ["fileName"] = "sodium-1.20.1.jar",
                ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
                ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/1001/sodium.jar",
                ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.20.1", "Fabric")
            }),
            ["latestFilesIndexes"] = new JArray(
                new JObject { ["gameVersion"] = "1.20.1", ["fileId"] = 1001, ["modLoader"] = 4 },
                new JObject { ["gameVersion"] = "1.21.1", ["fileId"] = 1002, ["modLoader"] = 6 })
        }, services);
        var cfEntry = ResourceFavorite.FromMetadata(cfProject.ToJson(), DateTime.UtcNow);
        Check(cfEntry.KnownVersionLoadersPartial &&
            filter1201Fab.Evaluate(cfEntry) == ResourceFavoriteCompatibilityState.Exact &&
            filter1211Neo.Evaluate(cfEntry) == ResourceFavoriteCompatibilityState.Exact &&
            filter1201Neo.Evaluate(cfEntry) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1201Forge.Evaluate(cfEntry) == ResourceFavoriteCompatibilityState.Unverified &&
            new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.19.4", Loader = ModLoaders.Forge }.Evaluate(cfEntry) == ResourceFavoriteCompatibilityState.Mismatch,
            "CurseForge latestFiles/latestFilesIndexes summary should mark known pairs Exact and unknown loaders on known versions Unverified");
        var cfFullFiles = new[] {
            ResourceVersionRules.FromPlatformJson(new JObject {
                ["id"] = 1001, ["gameId"] = 432, ["modId"] = 394468, ["displayName"] = "Sodium 1.20.1", ["fileName"] = "sodium-1.20.1.jar",
                ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
                ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/1001/sodium.jar",
                ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.20.1", "Fabric")
            }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices)),
            ResourceVersionRules.FromPlatformJson(new JObject {
                ["id"] = 1002, ["gameId"] = 432, ["modId"] = 394468, ["displayName"] = "Sodium 1.21.1", ["fileName"] = "sodium-1.21.1.jar",
                ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
                ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/1002/sodium.jar",
                ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.21.1", "NeoForge")
            }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices))
        };
        var cfFullPairs = ResourceFavorite.BuildVersionLoaders(cfFullFiles, out bool cfFullPartial);
        Check(!cfFullPartial &&
            filter1201Fab.Evaluate(cfEntry, verifiedVersionLoaders: cfFullPairs, verifiedVersionLoadersPartial: cfFullPartial) == ResourceFavoriteCompatibilityState.Exact &&
            filter1211Neo.Evaluate(cfEntry, verifiedVersionLoaders: cfFullPairs, verifiedVersionLoadersPartial: cfFullPartial) == ResourceFavoriteCompatibilityState.Exact &&
            filter1201Neo.Evaluate(cfEntry, verifiedVersionLoaders: cfFullPairs, verifiedVersionLoadersPartial: cfFullPartial) == ResourceFavoriteCompatibilityState.Mismatch,
            "Complete cached CurseForge /files list should authoritatively reject absent version-loader pairs");

        var cfLegacyIndex = new ResourceProjectModel(new JObject {
            ["id"] = 394469, ["slug"] = "legacy-cf", ["name"] = "Legacy CF", ["summary"] = "CF legacy index fixture",
            ["links"] = new JObject { ["websiteUrl"] = "https://www.curseforge.com/minecraft/mc-mods/legacy-cf" },
            ["dateReleased"] = "2025-01-01T00:00:00Z", ["downloadCount"] = 100, ["logo"] = new JObject(), ["categories"] = new JArray(),
            ["latestFiles"] = new JArray(),
            ["latestFilesIndexes"] = new JArray(
                new JObject { ["gameVersion"] = "1.20.1", ["fileId"] = 2001, ["modLoader"] = 4 },
                new JObject { ["gameVersion"] = "1.21.1", ["fileId"] = 2002 })
        }, services);
        var cfLegacyEntry = ResourceFavorite.FromMetadata(cfLegacyIndex.ToJson(), DateTime.UtcNow);
        Check(cfLegacyEntry.KnownVersionLoadersPartial &&
            filter1201Fab.Evaluate(cfLegacyEntry) == ResourceFavoriteCompatibilityState.Exact &&
            new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.21.1", Loader = ModLoaders.Fabric }.Evaluate(cfLegacyEntry) == ResourceFavoriteCompatibilityState.Unverified,
            "CurseForge index without modLoader should degrade to partial compatibility rather than falsely excluding it");

        // All-unattributed CurseForge project (known game versions, zero loader attribution):
        // WriteVersionLoaders must keep KnownVersionLoadersPartial = true for empty pair maps and Evaluate must return Unverified.
        var cfAllUnattributed = new ResourceProjectModel(new JObject {
            ["id"] = 394471, ["slug"] = "legacy-unattributed", ["name"] = "Legacy Unattributed", ["summary"] = "All files lack loader tags",
            ["links"] = new JObject { ["websiteUrl"] = "https://www.curseforge.com/minecraft/mc-mods/legacy-unattributed" },
            ["dateReleased"] = "2019-01-01T00:00:00Z", ["downloadCount"] = 50, ["logo"] = new JObject(), ["categories"] = new JArray(),
            ["latestFiles"] = new JArray(new JObject {
                ["id"] = 4001, ["gameId"] = 432, ["modId"] = 394471, ["displayName"] = "Legacy 1.12.2", ["fileName"] = "legacy-1.12.2.jar",
                ["fileDate"] = "2019-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
                ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/4001/legacy.jar",
                ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.12.2")
            }),
            ["latestFilesIndexes"] = new JArray(new JObject { ["gameVersion"] = "1.12.2", ["fileId"] = 4001 })
        }, services);
        JObject cfAllUnattributedJson = cfAllUnattributed.ToJson();
        Check(cfAllUnattributed.KnownVersionLoaders.Count == 0 && cfAllUnattributed.KnownVersionLoadersPartial &&
            cfAllUnattributed.ModLoaders == ModLoaders.None &&
            cfAllUnattributedJson["KnownVersionLoaders"] is null &&
            cfAllUnattributedJson["KnownVersionLoadersPartial"]?.Type == JTokenType.Boolean &&
            cfAllUnattributedJson["KnownVersionLoadersPartial"]!.ToObject<bool>(),
            "WriteVersionLoaders dropped KnownVersionLoadersPartial for an all-unattributed CurseForge project");
        using Scope unattributedScope = new();
        var unattributedStore = new ResourceFavoriteStore(unattributedScope.File);
        Check(unattributedStore.TryToggle(ResourceFavorite.FromMetadata(cfAllUnattributedJson, DateTime.UtcNow), out saved, out _) && saved,
            "Could not save all-unattributed CurseForge favorite");
        var cfAllUnattributedEntry = new ResourceFavoriteStore(unattributedScope.File).Snapshot.Single();
        var filter1122Forge = new ResourceFavoriteFilter { Category = ResourceTypes.Mod, GameVersion = "1.12.2", Loader = ModLoaders.Forge };
        Check(cfAllUnattributedEntry.KnownVersionLoaders.Count == 0 && cfAllUnattributedEntry.KnownVersionLoadersPartial &&
            cfAllUnattributedEntry.ModLoaders == ModLoaders.None &&
            filter1122Forge.Evaluate(cfAllUnattributedEntry) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1122Forge.Matches(cfAllUnattributedEntry) &&
            filter1201Forge.Evaluate(cfAllUnattributedEntry) == ResourceFavoriteCompatibilityState.Mismatch,
            "All-unattributed CurseForge favorite was excluded instead of remaining Unverified for its known version");

        // Unattributed CurseForge cached file (valid gameVersion, ModLoaders.None) marks BuildVersionLoaders partial -> Unverified instead of Mismatch.
        var unattributedFile = ResourceVersionRules.FromPlatformJson(new JObject {
            ["id"] = 3001, ["gameId"] = 432, ["modId"] = 394470, ["displayName"] = "Legacy 1.12.2", ["fileName"] = "legacy-1.12.2.jar",
            ["fileDate"] = "2019-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
            ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/3001/legacy.jar",
            ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.12.2")
        }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices));
        var attributedFile = ResourceVersionRules.FromPlatformJson(new JObject {
            ["id"] = 3002, ["gameId"] = 432, ["modId"] = 394470, ["displayName"] = "Modern 1.20.1", ["fileName"] = "modern-1.20.1.jar",
            ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
            ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/3002/modern.jar",
            ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.20.1", "Fabric")
        }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices));
        Check(unattributedFile.DownloadAvailable && unattributedFile.ModLoaders == ModLoaders.None,
            "Legacy CurseForge fixture should be downloadable with unattributed ModLoaders.None");
        var cachedOnly = new ResourceVersionListCache<ResourceVersionModel>();
        var oldMetadata = Project("394470", platform: ResourcePlatforms.CurseForge).ProjectJson;
        oldMetadata["KnownGameVersions"] = new JArray("1.20.1");
        oldMetadata["ModLoaders"] = (int)ModLoaders.Fabric;
        var oldFavorite = ResourceFavorite.FromMetadata(oldMetadata, DateTime.UtcNow);
        cachedOnly.Store(ResourceProjectKey.Get(ResourcePlatforms.CurseForge, "394470"), [unattributedFile]);
        var cachedSnapshot = cachedOnly.Snapshot(out _);
        Check(filter1122Forge.EvaluateCached(oldFavorite, cachedSnapshot) == ResourceFavoriteCompatibilityState.Unverified &&
            new ResourceFavoriteFilter { GameVersion = "1.12.2" }.EvaluateCached(oldFavorite, cachedSnapshot) == ResourceFavoriteCompatibilityState.Exact &&
            new ResourceFavoriteFilter { Loader = ModLoaders.Forge }.EvaluateCached(oldFavorite, cachedSnapshot) == ResourceFavoriteCompatibilityState.Unverified,
            "Unknown loader must not discard a version seen only in a cached file");
        var onlyUnattributedPairs = ResourceFavorite.BuildVersionLoaders(new[] { unattributedFile }, out bool onlyUnattributedPartial);
        Check(onlyUnattributedPairs.Count == 0 && onlyUnattributedPartial &&
            filter1122Forge.Evaluate(cfAllUnattributedEntry, verifiedVersionLoaders: onlyUnattributedPairs, verifiedVersionLoadersPartial: onlyUnattributedPartial) == ResourceFavoriteCompatibilityState.Unverified &&
            filter1201Forge.Evaluate(cfAllUnattributedEntry, verifiedVersionLoaders: onlyUnattributedPairs, verifiedVersionLoadersPartial: onlyUnattributedPartial) == ResourceFavoriteCompatibilityState.Mismatch,
            "All-unattributed cached CurseForge files must remain Unverified for known versions");
        var cachedPartialPairs = ResourceFavorite.BuildVersionLoaders(new[] { attributedFile, unattributedFile }, out bool cachedPartial);
        JObject legacyProjectJson = Project("394470", platform: ResourcePlatforms.CurseForge).ProjectJson;
        legacyProjectJson["KnownGameVersions"] = new JArray("1.12.2", "1.20.1");
        legacyProjectJson["ModLoaders"] = (int)(ModLoaders.Forge | ModLoaders.Fabric);
        var legacyProjectEntry = ResourceFavorite.FromMetadata(legacyProjectJson, DateTime.UtcNow);
        Check(cachedPartial &&
            filter1201Fab.Evaluate(legacyProjectEntry, verifiedVersionLoaders: cachedPartialPairs, verifiedVersionLoadersPartial: cachedPartial) == ResourceFavoriteCompatibilityState.Exact &&
            filter1122Forge.Evaluate(legacyProjectEntry, verifiedVersionLoaders: cachedPartialPairs, verifiedVersionLoadersPartial: cachedPartial) == ResourceFavoriteCompatibilityState.Unverified,
            "Unattributed cached CurseForge files must remain Unverified rather than degrading to Mismatch");

        // 5. ResourceVersionListCache.Revision tracks Store / InvalidateProject / Clear mutations.
        var versionListCache = new ResourceVersionListCache<ResourceVersionModel>();
        long rev0 = versionListCache.Revision;
        Check(!versionListCache.TryGetValue(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), out _) && versionListCache.Revision == rev0,
            "Cache miss unexpectedly changed ResourceVersionListCache.Revision");
        versionListCache.Store(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), new List<ResourceVersionModel> { versions[0] });
        long rev1 = versionListCache.Revision;
        Check(rev1 > rev0 && versionListCache.TryGetValue(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), out _) && versionListCache.Revision == rev1,
            "Store did not advance Revision or TryGetValue mutated Revision");
        versionListCache.InvalidateProject("AbsentId");
        Check(versionListCache.Revision == rev1, "Invalidating an absent project unexpectedly advanced Revision");
        versionListCache.InvalidateProject("AANobbMI");
        long rev2 = versionListCache.Revision;
        Check(rev2 > rev1, "InvalidateProject did not advance Revision");
        versionListCache.Clear();
        Check(versionListCache.Revision == rev2, "Clearing an empty cache unexpectedly advanced Revision");
        versionListCache.Store(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), new List<ResourceVersionModel> { versions[0] });
        long rev3 = versionListCache.Revision;
        versionListCache.Clear();
        Check(versionListCache.Revision > rev3, "Clear did not advance Revision");

        // 6. Malformed KnownVersionLoaders and undefined loader bitmasks outside ModLoaders.All must be rejected.
        foreach (JToken bad in new JToken[] { "broken", new JObject { ["1.20.1"] = "fabric" }, new JObject { ["1.20.1"] = -1 }, new JObject { ["1.20.1"] = 33 }, new JObject { ["1.20.1"] = 8 }, new JObject { ["1.20.1"] = 9999999999999L } }) {
            JObject invalid = Project().ProjectJson;
            invalid["KnownVersionLoaders"] = bad;
            bool rejected = false;
            try { _ = ResourceFavorite.FromMetadata(invalid, DateTime.UtcNow); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, $"Malformed KnownVersionLoaders metadata ({bad}) was accepted");
        }
        foreach (JToken badMask in new JToken[] { -1, 33, 8, 9999999999999L }) {
            JObject invalid = Project().ProjectJson;
            invalid["ModLoaders"] = badMask;
            bool rejected = false;
            try { _ = ResourceFavorite.FromMetadata(invalid, DateTime.UtcNow); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, $"Invalid ModLoaders bitmask ({badMask}) was accepted by FromMetadata");
        }
        foreach (int badMask in new[] { -1, 33, 8 }) {
            JObject cachedInvalid = Project().ProjectJson;
            cachedInvalid["ModLoaders"] = badMask;
            cachedInvalid["KnownVersionLoaders"] = new JObject { ["1.20.1"] = badMask };
            var cachedProject = new ResourceProjectModel(cachedInvalid, services);
            Check(cachedProject.ModLoaders == ModLoaders.None && cachedProject.KnownVersionLoaders.Count == 0,
                $"ResourceProjectModel cache deserialization accepted invalid loader bitmask {badMask}");
        }
    }

    private static void ModrinthDataPackCategories() {
        var services = TestProjectServices();
        (string Source, JObject Payload)[] terralithPayloads = {
            ("/search", new JObject {
                ["project_id"] = "8oi3bsk5", ["slug"] = "terralith", ["title"] = "Terralith", ["description"] = "Overworld worldgen overhaul",
                ["project_type"] = "mod", ["date_modified"] = "2025-01-01T00:00:00Z", ["downloads"] = 5000000,
                ["categories"] = new JArray("datapack", "fabric", "forge", "neoforge", "quilt", "worldgen"),
                ["versions"] = new JArray("1.20.1", "1.21.1")
            }),
            ("/projects", new JObject {
                ["id"] = "8oi3bsk5", ["slug"] = "terralith", ["title"] = "Terralith", ["description"] = "Overworld worldgen overhaul",
                ["project_type"] = "mod", ["updated"] = "2025-01-01T00:00:00Z", ["downloads"] = 5000000,
                ["categories"] = new JArray("worldgen"),
                ["loaders"] = new JArray("datapack", "fabric", "forge", "neoforge", "quilt"),
                ["game_versions"] = new JArray("1.20.1", "1.21.1"), ["versions"] = new JArray("VerId123")
            }),
            ("/project", new JObject {
                ["id"] = "8oi3bsk5", ["slug"] = "terralith", ["title"] = "Terralith", ["description"] = "Overworld worldgen overhaul",
                ["project_type"] = "mod", ["updated"] = "2025-01-01T00:00:00Z", ["downloads"] = 5000000,
                ["categories"] = new JArray("worldgen"),
                ["loaders"] = new JArray("datapack", "fabric", "forge", "neoforge"),
                ["game_versions"] = new JArray("1.20.1", "1.21.1"), ["versions"] = new JArray("VerId123")
            })
        };
        var modFilter = new ResourceFavoriteFilter { Category = ResourceTypes.Mod };
        var dataPackFilter = new ResourceFavoriteFilter { Category = ResourceTypes.DataPack };
        foreach (var (source, payload) in terralithPayloads) {
            var project = new ResourceProjectModel(payload, services);
            Check(project.Types == ResourceTypes.ModOrDataPack, $"Terralith {source} lost dual ModOrDataPack type (got {project.Types})");
            Check((project.ModLoaders & (ModLoaders.Forge | ModLoaders.Fabric | ModLoaders.NeoForge)) == (ModLoaders.Forge | ModLoaders.Fabric | ModLoaders.NeoForge),
                $"Terralith {source} lost ModLoaders");
            using Scope scope = new();
            var store = new ResourceFavoriteStore(scope.File);
            Check(store.TryToggle(ResourceFavorite.FromMetadata(project.ToJson(), DateTime.UtcNow), out bool saved, out _) && saved, $"Could not save Terralith {source}");
            var reloaded = new ResourceFavoriteStore(scope.File).Snapshot.Single();
            Check(modFilter.Matches(reloaded) && dataPackFilter.Matches(reloaded),
                $"Terralith {source} favorite did not match both Mod and DataPack categories after reload");
        }

        var pureDataPack = new ResourceProjectModel(new JObject {
            ["id"] = "PureDp01", ["slug"] = "pure-dp", ["title"] = "Pure DataPack", ["description"] = "DataPack only",
            ["project_type"] = "mod", ["updated"] = "2025-01-01T00:00:00Z", ["downloads"] = 10,
            ["categories"] = new JArray("worldgen"), ["loaders"] = new JArray("datapack"), ["game_versions"] = new JArray("1.21.1")
        }, services);
        Check(pureDataPack.Types == ResourceTypes.DataPack && pureDataPack.ModLoaders == ModLoaders.None,
            "Pure Modrinth datapack via loaders was not classified as DataPack only");

        // project_type: "datapack" without "datapack" in loaders/categories must still classify as DataPack (and preserve dual ModOrDataPack when mod loaders exist).
        var typeOnlyDataPack = new ResourceProjectModel(new JObject {
            ["id"] = "TypeDp01", ["slug"] = "type-only-dp", ["title"] = "Type Only DataPack", ["description"] = "DataPack via project_type",
            ["project_type"] = "datapack", ["updated"] = "2025-01-01T00:00:00Z", ["downloads"] = 10,
            ["categories"] = new JArray("worldgen"), ["loaders"] = new JArray(), ["game_versions"] = new JArray("1.21.1")
        }, services);
        var typeOnlyEntry = ResourceFavorite.FromMetadata(typeOnlyDataPack.ToJson(), DateTime.UtcNow);
        Check(typeOnlyDataPack.Types == ResourceTypes.DataPack && typeOnlyDataPack.ModLoaders == ModLoaders.None &&
            dataPackFilter.Matches(typeOnlyEntry) && !modFilter.Matches(typeOnlyEntry),
            "Modrinth payload with project_type 'datapack' without datapack loader/category was misclassified");

        var dualTypeDataPack = new ResourceProjectModel(new JObject {
            ["id"] = "TypeDp02", ["slug"] = "dual-type-dp", ["title"] = "Dual Type DataPack", ["description"] = "DataPack + Fabric",
            ["project_type"] = "DataPack", ["updated"] = "2025-01-01T00:00:00Z", ["downloads"] = 10,
            ["categories"] = new JArray("worldgen"), ["loaders"] = new JArray("fabric"), ["game_versions"] = new JArray("1.21.1")
        }, services);
        var dualTypeEntry = ResourceFavorite.FromMetadata(dualTypeDataPack.ToJson(), DateTime.UtcNow);
        Check(dualTypeDataPack.Types == ResourceTypes.ModOrDataPack && dualTypeDataPack.ModLoaders == ModLoaders.Fabric &&
            dataPackFilter.Matches(dualTypeEntry) && modFilter.Matches(dualTypeEntry),
            "Modrinth payload with project_type 'datapack' and mod loaders lost dual ModOrDataPack category");

        var pureMod = new ResourceProjectModel(new JObject {
            ["id"] = "PureMd01", ["slug"] = "pure-mod", ["title"] = "Pure Mod", ["description"] = "Mod only",
            ["project_type"] = "mod", ["updated"] = "2025-01-01T00:00:00Z", ["downloads"] = 10,
            ["categories"] = new JArray("optimization"), ["loaders"] = new JArray("fabric", "neoforge"), ["game_versions"] = new JArray("1.21.1")
        }, services);
        Check(pureMod.Types == ResourceTypes.Mod && !pureMod.Types.HasFlag(ResourceTypes.DataPack),
            "Pure Modrinth mod unexpectedly gained DataPack type");

        // Dual-classified Modrinth version with datapack + mod loaders must retain ModOrDataPack so DataPack detail view is non-empty.
        var versionServices = new ResourceVersionServices { MirrorUrl = value => value, DebugMode = () => false, ImageRoot = () => "" };
        var dualVersion = ResourceVersionRules.FromPlatformJson(new JObject {
            ["id"] = "terralith-v1", ["project_id"] = "8oi3bsk5", ["name"] = "Terralith 2.5", ["version_number"] = "2.5",
            ["date_published"] = "2025-01-01T00:00:00Z", ["version_type"] = "release", ["downloads"] = 100,
            ["game_versions"] = new JArray("1.21.1"), ["loaders"] = new JArray("datapack", "fabric", "forge", "neoforge"),
            ["dependencies"] = new JArray(),
            ["files"] = new JArray(new JObject {
                ["filename"] = "Terralith_1.21_v2.5.zip", ["url"] = "https://cdn.modrinth.com/data/8oi3bsk5/t.zip",
                ["size"] = 2048, ["primary"] = true, ["hashes"] = new JObject { ["sha1"] = new string('b', 40) }
            })
        }, ResourceTypes.ModOrDataPack, () => new ResourceVersionModel(versionServices));
        Check(dualVersion.ResourceType == ResourceTypes.ModOrDataPack && (dualVersion.ResourceType & ResourceTypes.DataPack) != 0 && (dualVersion.ResourceType & ResourceTypes.Mod) != 0,
            "Dual Modrinth datapack+mod version lost DataPack flag");

        // Downloadable mod version lacking any valid game-version label must mark BuildVersionLoaders partial,
        // and StoreIfNewer must reject out-of-order stale version fetches.
        var missingVersionLabel = ResourceVersionRules.FromPlatformJson(new JObject {
            ["id"] = 4001, ["gameId"] = 432, ["modId"] = 394470, ["displayName"] = "NoGameVersion", ["fileName"] = "nover.jar",
            ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
            ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/4001/nover.jar",
            ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("Fabric")
        }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices));
        var validLabeled = ResourceVersionRules.FromPlatformJson(new JObject {
            ["id"] = 4002, ["gameId"] = 432, ["modId"] = 394470, ["displayName"] = "Labeled", ["fileName"] = "ok.jar",
            ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["fileLength"] = 100,
            ["hashes"] = new JArray(), ["downloadUrl"] = "https://edge.forgecdn.net/files/4002/ok.jar",
            ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.20.1", "Fabric")
        }, ResourceTypes.Mod, () => new ResourceVersionModel(versionServices));
        _ = ResourceFavorite.BuildVersionLoaders(new[] { validLabeled, missingVersionLabel }, out bool unlabeledPartial);
        Check(unlabeledPartial, "Downloadable mod file lacking valid game-version labels must mark pair map partial");

        var versionCache = new ResourceVersionListCache<ResourceVersionModel>();
        string cacheKey = ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "8oi3bsk5");
        var olderResponse = versionCache.GetOrFetch(cacheKey, () => {
            versionCache.GetOrFetch(cacheKey, () => new List<ResourceVersionModel> { dualVersion });
            return new List<ResourceVersionModel> { validLabeled };
        });
        Check(olderResponse.Single() == dualVersion, "The older caller must receive the newer cached result");
        var snapshot = versionCache.Snapshot(out var revision);
        versionCache.InvalidateProject("8oi3bsk5");
        Check(versionCache.Revision != revision && snapshot[cacheKey].Single() == dualVersion,
            "An in-progress render must retain one consistent cache revision");
        foreach (bool clear in new[] { true, false }) {
            try {
                versionCache.GetOrFetch(cacheKey, () => {
                    if (clear) versionCache.Clear(); else versionCache.InvalidateProject("8oi3bsk5");
                    return [validLabeled];
                });
                throw new InvalidOperationException("Invalidated versions were returned to a downloader");
            } catch (OperationCanceledException) { }
            Check(!versionCache.TryGetValue(cacheKey, out _), "An invalidated response repopulated the cache");
        }
        versionCache.GetOrFetch(cacheKey, () => {
            try { versionCache.GetOrFetch(cacheKey, () => throw new IOException("newer fetch failed")); }
            catch (IOException) { }
            return [validLabeled];
        });
        Check(versionCache.TryGetValue(cacheKey, out var earlier) && earlier.Single() == validLabeled,
            "A failed later fetch discarded an earlier successful response");
        versionCache.Store(cacheKey, new List<ResourceVersionModel> { dualVersion });
        Check(versionCache.TryGetValue(cacheKey, out var cachedLatest) && cachedLatest.Single().Id == "terralith-v1", "Stale fetch overwrote fresher version list");
    }
    private static void Corruption() {
        using Scope scope = new(); ResourceFavoriteStore store = new(scope.File); var project = Project();
        Check(store.TryToggle(project, out _, out _), "Seed failed"); var before = store.Snapshot;
        byte[] valid = File.ReadAllBytes(scope.File);
        foreach (string corrupted in new[] { "broken", "{\"Schema\":2,\"Projects\":[]}", "{\"Schema\":1,\"Projects\":[{}]}", "{\"Schema\":1,\"Schema\":1,\"Projects\":[]}" }) {
            File.WriteAllText(scope.File, corrupted); byte[] bytes = File.ReadAllBytes(scope.File);
            Check(!store.Reload() && store.LoadError is not null && ReferenceEquals(before, store.Snapshot), "Corruption cleared the last good cache");
            Check(!store.TryToggle(project, out bool saved, out var error) && saved && error is not null && File.ReadAllBytes(scope.File).SequenceEqual(bytes), "Corruption was silently overwritten");
            var cold = new ResourceFavoriteStore(scope.File);
            Check(cold.Snapshot.Count == 0 && cold.LoadError is not null && !cold.TryToggle(Project("Other123"), out _, out _), "Cold corrupt store became writable");
        }
        File.WriteAllBytes(scope.File, valid);
        Check(store.Reload() && store.LoadError is null && store.Contains(project.Identity), "Repaired store could not reload");
    }
    private static void SaveFailure() {
        using Scope scope = new(); var seed = new ResourceFavoriteStore(scope.File);
        Check(seed.TryToggle(Project(), out _, out _), "Seed failed"); byte[] previous = File.ReadAllBytes(scope.File);
        var store = new ResourceFavoriteStore(scope.File, (_, _) => throw new IOException("synthetic atomic save failure"));
        var snapshot = store.Snapshot; int changes = 0; store.Changed += (_, _) => changes++;
        Check(!store.TryToggle(Project("Other123"), out bool added, out var error) && !added && error is IOException, "Failed add reported success");
        Check(!store.TryToggle(Project(), out bool removed, out _) && removed, "Failed removal cleared state");
        Check(changes == 0 && ReferenceEquals(snapshot, store.Snapshot) && File.ReadAllBytes(scope.File).SequenceEqual(previous), "Failed write published changes");
        // A real filesystem replacement failure must also leave the cache untouched.
        string directory = Path.Combine(scope.Root, "directory.json"); Directory.CreateDirectory(directory);
        var realFailure = new ResourceFavoriteStore(directory);
        Check(!realFailure.TryToggle(Project(), out _, out _) && realFailure.Snapshot.Count == 0, "Real atomic write failure reported success");
    }
    private static void BatchRemoval() {
        using Scope scope = new();
        var first = Project("123");
        var second = Project("123", platform: ResourcePlatforms.CurseForge);
        var kept = Project("Keep123", ResourceTypes.Shader);
        var added = Project("New123");
        var otherStore = new ResourceFavoriteStore(scope.File);
        foreach (var project in new[] { first, second, kept })
            Check(otherStore.TryToggle(project, out bool saved, out _) && saved, "Batch removal seed failed");

        int writes = 0, changes = 0;
        var store = new ResourceFavoriteStore(scope.File, (path, json) => {
            string staged = Path.Combine(scope.Root, "staged.json");
            File.WriteAllText(staged, json);
            File.Move(staged, path, overwrite: true);
            writes++;
        });
        store.Changed += (_, _) => changes++;
        Check(store.Snapshot.Count == 3, "Expected a snapshot from before the other writer added its favorite");
        Check(otherStore.TryToggle(added, out bool addedToStore, out _) && addedToStore, "Other store could not add a favorite");
        ResourceFavoriteIdentity[] selection = [first.Identity, second.Identity, first.Identity];
        Check(store.TryRemove(selection, out int removed, out var error) && error is null && removed == 2, "Batch removal did not remove both distinct project identities");
        Check(writes == 1 && changes == 1 && store.Snapshot.Select(entry => entry.Identity).SequenceEqual(new[] { added.Identity, kept.Identity }),
            "Batch removal published a partial state or lost the unrelated favorite from the other store");
        byte[] savedFile = File.ReadAllBytes(scope.File);
        Check(store.TryRemove(selection, out removed, out error) && removed == 0 && error is null && writes == 1 &&
            File.ReadAllBytes(scope.File).SequenceEqual(savedFile), "Removing an absent selection rewrote the store");

        var failing = new ResourceFavoriteStore(scope.File, (_, _) => throw new IOException("synthetic batch save failure"));
        var snapshot = failing.Snapshot;
        Check(!failing.TryRemove([added.Identity, kept.Identity], out removed, out error) && removed == 0 && error is IOException &&
            ReferenceEquals(snapshot, failing.Snapshot) && File.ReadAllBytes(scope.File).SequenceEqual(savedFile),
            "Failed batch removal changed the original file or published a partially removed snapshot");
    }
    private static void Groups() {
        using Scope scope = new();
        var first = Project("123");
        var second = Project("123", platform: ResourcePlatforms.CurseForge);
        var store = new ResourceFavoriteStore(scope.File);
        Check(store.TryToggle(first, out _, out _) && store.TryToggle(second, out _, out _), "Seed failed");
        byte[] legacy = File.ReadAllBytes(scope.File);
        var reader = new ResourceFavoriteStore(scope.File);
        var previous = reader.Snapshot;
        Check(reader.Groups.Count == 0 && reader.InGroup("", first.Identity) && reader.InGroup(null, second.Identity)
            && !reader.InGroup("", Project("Absent").Identity) && File.ReadAllBytes(scope.File).SequenceEqual(legacy),
            "A legacy read altered the file, hid an existing favorite or included a missing one");

        store.CreateGroup("  Test  ", [first.Identity, first.Identity]);
        Check(reader.Reload() && !ReferenceEquals(reader.Snapshot, previous) && reader.Groups.Single().Name == "Test"
            && reader.Groups.Single().Members.Single() == first.Identity && reader.InGroup("TEST", first.Identity)
            && !reader.InGroup("", first.Identity) && reader.InGroup("", second.Identity), "Group-only change lost a platform key or retained a stale view");
        var stable = reader.Snapshot;
        Check(reader.Reload() && ReferenceEquals(reader.Snapshot, stable), "Unchanged groups invalidated the list");
        store.CreateGroup("联机");
        reader.SetGroupMembers("联机", [first.Identity, second.Identity, Project("Gone").Identity], true);
        store.RenameGroup("Test", "TEST");
        Check(store.InGroup("联机", first.Identity) && store.InGroup("TEST", first.Identity)
            && store.Groups.Single(group => group.Name == "联机").Members.Count == 2, "Concurrent changes or overlapping memberships were lost");
        reader.SetGroupMembers("联机", [first.Identity], false);
        Check(!reader.InGroup("", first.Identity) && !reader.InGroup("联机", first.Identity), "Other memberships were cleared");
        store.DeleteGroup("test");
        Check(store.InGroup("", first.Identity) && store.Contains(first.Identity), "Deleting the last group removed a favorite");
        Check(store.TryToggle(second, out bool saved, out _) && !saved && reader.Reload() && reader.Groups.Single().Members.Count == 0,
            "Unfavoriting left a stale member or deleted an empty group");
        reader.SetGroupMembers("联机", [first.Identity], true);
        Check(store.TryRemove([first.Identity], out int count, out _) && count == 1 && reader.Reload()
            && reader.Groups.Single().Members.Count == 0 && reader.Snapshot.Count == 0, "Batch removal left stale memberships");
    }

    private static void GroupImports() {
        using Scope scope = new();
        int writes = 0;
        var store = new ResourceFavoriteStore(scope.File, (path, json) => { writes++; File.WriteAllText(path, json); });
        var first = Project("ProjectA");
        var second = Project("Projecta");
        var third = Project("Third");
        store.ImportGroup("A", [first, second, first]);
        Check(writes == 1 && store.Groups.Single().Members.Count == 2 && store.Snapshot.Count == 2, "Import was not atomic or merged case-sensitive IDs");
        var before = store.Snapshot;
        store.ImportGroup("a", [Project("ProjectA", name: "Changed")]);
        Check(writes == 1 && ReferenceEquals(store.Snapshot, before) && store.Snapshot.First().Name == first.Name,
            "Import replaced existing metadata or rewrote an unchanged group");
        store.ImportGroup("", [third, first]);
        Check(writes == 2 && store.InGroup("", third.Identity) && store.InGroup("A", first.Identity), "Default import changed existing memberships");
        store.ImportGroup("B", [first]);
        store.ImportGroup("b", [third]);
        var reader = new ResourceFavoriteStore(scope.File);
        Check(writes == 4 && reader.Groups.Count == 2 && reader.InGroup("A", first.Identity) && reader.InGroup("B", first.Identity)
            && reader.InGroup("B", third.Identity) && !reader.InGroup("", third.Identity), "Import lost an existing group");
    }

    private static void GroupFailures() {
        using Scope scope = new();
        var store = new ResourceFavoriteStore(scope.File);
        var first = Project();
        store.ImportGroup("First", [first]);
        store.CreateGroup("Other");
        var previous = store.Snapshot;
        var groups = store.Groups;
        byte[] valid = File.ReadAllBytes(scope.File);
        foreach (string name in new[] { "", " ", "GROUP\nBREAK", "默认收藏夹", "全部收藏", "ALL favorites", "default Folder", new string('x', 65) }) {
            try { store.CreateGroup(name); throw new InvalidDataException("Invalid group name accepted"); }
            catch (ArgumentException) { }
        }
        try { store.RenameGroup("Other", " FIRST "); throw new InvalidDataException("Duplicate name accepted"); }
        catch (InvalidOperationException) { }
        Check(ReferenceEquals(store.Groups, groups) && File.ReadAllBytes(scope.File).SequenceEqual(valid), "Failed rename changed memberships");

        var failing = new ResourceFavoriteStore(scope.File, (_, _) => throw new IOException("synthetic save failure"));
        var snapshot = failing.Snapshot;
        try { failing.ImportGroup("Other", [Project("New")]); throw new InvalidOperationException("Failed import returned success"); }
        catch (IOException) { }
        Check(ReferenceEquals(snapshot, failing.Snapshot) && !failing.Contains(Project("New").Identity)
            && File.ReadAllBytes(scope.File).SequenceEqual(valid), "Failed import published partial results");
        foreach (var malformed in new[] {
            new JObject { ["First"] = new JArray("missing") },
            new JObject { ["A"] = new JArray(), ["a"] = new JArray() },
            new JObject { ["First"] = new JArray(first.Identity.ToString(), first.Identity.ToString()) }
        }) {
            var data = JObject.Parse(File.ReadAllText(scope.File));
            data["Groups"] = malformed;
            File.WriteAllText(scope.File, data.ToString());
            var damaged = File.ReadAllBytes(scope.File);
            Check(!store.Reload() && !store.TryToggle(first, out _, out _) && ReferenceEquals(previous, store.Snapshot)
                && ReferenceEquals(groups, store.Groups) && damaged.SequenceEqual(File.ReadAllBytes(scope.File)),
                "Malformed groups were silently rewritten");
        }
    }

    private static void ConcurrentStores() {
        using Scope scope = new();
        var first = new ResourceFavoriteStore(scope.File); var second = new ResourceFavoriteStore(scope.File);
        Parallel.For(0, 24, i => {
            var store = i % 2 == 0 ? first : second;
            Check(store.TryToggle(Project("P" + i), out bool saved, out _) && saved, "Concurrent save failed");
        });
        Check(first.Reload() && first.Snapshot.Count == 24 && new ResourceFavoriteStore(scope.File).Snapshot.Count == 24, "Concurrent projects were lost");
        Parallel.For(0, 24, i => Check(new ResourceFavoriteStore(scope.File).TryToggle(Project("Same1234"), out _, out _), "Concurrent same-project toggle failed"));
        Check(first.Reload() && first.Snapshot.Count == 24, "Same project toggles produced duplicates");
    }
    private static void Limits() {
        using Scope scope = new();
        JArray projects = new(Enumerable.Range(0, ResourceFavoriteStore.MaxCount).Select(i => new JObject { ["SavedAt"] = DateTime.UtcNow, ["Project"] = Project("P" + i).ProjectJson }));
        File.WriteAllText(scope.File, new JObject { ["Schema"] = 1, ["Projects"] = projects }.ToString()); byte[] original = File.ReadAllBytes(scope.File);
        var store = new ResourceFavoriteStore(scope.File);
        Check(store.Snapshot.Count == ResourceFavoriteStore.MaxCount && !store.TryToggle(Project("TooMany1"), out _, out _) && File.ReadAllBytes(scope.File).SequenceEqual(original), "Overflow altered the file");
        Check(store.TryToggle(Project("P1"), out bool saved, out _) && !saved, "Count limit prevented removal");
    }
    private sealed class Scope : IDisposable {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "PclResourceFavorites-" + Guid.NewGuid().ToString("N"));
        internal string File => Path.Combine(Root, "favorites.json");
        internal Scope() => Directory.CreateDirectory(Root);
        public void Dispose() { if (Path.GetDirectoryName(Root) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(Root), "^PclResourceFavorites-[a-f0-9]{32}$")) throw new InvalidOperationException("Unexpected fixture root"); Directory.Delete(Root, true); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
