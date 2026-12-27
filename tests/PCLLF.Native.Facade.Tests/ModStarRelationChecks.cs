// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class ModStarRelationChecks {
    internal static void Run(FixtureEnvironment environment) {
        TrimIdleResponses();
        Modrinth().GetAwaiter().GetResult();
        CurseForge().GetAwaiter().GetResult();
        OlderFileAndRetry().GetAwaiter().GetResult();
        SearchPages().GetAwaiter().GetResult();
        ProgressiveLookup().GetAwaiter().GetResult();
        MirrorFallback().GetAwaiter().GetResult();
        if (Environment.GetEnvironmentVariable("PCLLF_STAR_REPLAY") is { Length: > 0 } path)
            Replay(JObject.Parse(System.IO.File.ReadAllText(path))).GetAwaiter().GetResult();
        if (Environment.GetEnvironmentVariable("PCLLF_STAR_PUBLIC_VERSION") is { Length: > 0 and <= 64 } id &&
            Environment.GetEnvironmentVariable("PCLLF_STAR_PREVIEW") is { Length: > 0 } destination) {
            var parts = id.Split('/');
            if (parts.Length == 1 && id.All(char.IsAsciiLetterOrDigit)) PublicVersion(environment, id, destination);
            else if (parts.Length == 2 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)))
                PublicVersion(environment, parts[1], destination, parts[0]);
            else throw new ArgumentException("Expected a Modrinth version or CurseForge project/file pair.");
        }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS star map: exact file edges, pins, progressive batches, paging, loader/game matching, mirror outage, offline and cancellation.");
    }

    private static void TrimIdleResponses() {
        var cache = (Dictionary<string, (long Until, string Text)>)Native.Field(typeof(ModStarRelations), "Cache").GetValue(null)!;
        var key = Guid.NewGuid().ToString("N");
        var versions = ResourceVersion.ProjectFilesCache;
        lock (cache) {
            cache[key] = (long.MinValue, "expired");
            cache[key + "-current"] = (long.MaxValue, "cached");
        }
        try {
            var result = versions.GetOrFetch(key, () => { ModDependencyInspector.TrimIdleMemory(); return new List<ResourceVersion>(); });
            ModDependencyInspector.TrimIdleMemory();
            Native.Check(versions.TryGetValue(key, out var stored) && ReferenceEquals(result, stored),
                "Idle cleanup invalidated an active fetch or offline version list.");
            lock (cache) Native.Check(!cache.ContainsKey(key) && cache.ContainsKey(key + "-current"),
                "Idle cleanup must release only expired star map responses.");
        } finally {
            versions.InvalidateProject(key);
            lock (cache) { cache.Remove(key); cache.Remove(key + "-current"); }
        }
    }

    // An optional local capture of public platform responses, keyed by full request URL.
    // No thumbnail or network requests are made when replaying the captured graph.
    private static async Task Replay(JObject fixture) {
        var file = ResourceVersion.FromPlatformJson((JObject)fixture["file"]!, ResourceTypes.Mod);
        var project = new ResourceProject((JObject)fixture["project"]!);
        var responses = (JObject)fixture["responses"]!;
        Task<JToken> Read(string url, CancellationToken _) => Task.FromResult(responses[url]
            ?? throw new InvalidOperationException("Missing captured URL " + url));
        var full = await ModStarRelations.QueryAsync(project, file, [], Read, default);
        var network = ModStarNetwork.ForVersion(project, file, _ => null, full.Relations);
        var all = network.Select(network.Origin, 100);
        Native.Check(!full.Incomplete && all.Total == (int)fixture["total"]!, "Wrong replay count.");
        var failed = await ModStarRelations.QueryAsync(project, file, [], (_, _) => throw new HttpRequestException(), default);
        var basic = ModStarNetwork.ForVersion(project, file, _ => null, failed.Relations);
        int direct = basic.Select(basic.Origin, 100).Total;
        Native.Check(failed.Incomplete && direct == (int)fixture["offline"]!, "Missing or invented nodes on outage.");
        Console.WriteLine($"PASS offline replay {file.FileName}: full {all.Total}, provider down {direct} with incomplete status.");
    }

    // Opt-in network smoke test, using a public Modrinth version or CurseForge project/file.
    private static void PublicVersion(FixtureEnvironment environment, string version, string destination, string? cfId = null) {
        using var scope = new VisualAssetChecks.Scope(environment, "public-star");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(14), MaxResponseContentBufferSize = 3 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork/1.0");
        bool cf = cfId != null;
        string endpoint = cf ? "https://mod.mcimirror.top/curseforge/v1/mods/" : "https://api.modrinth.com/v2/";
        JObject Get(string relative) {
            var json = JObject.Parse(client.GetStringAsync(endpoint + relative).GetAwaiter().GetResult());
            return cf ? (JObject)json["data"]! : json;
        }
        var file = ResourceVersion.FromPlatformJson(Get(cf ? cfId + "/files/" + version : "version/" + version), ResourceTypes.Mod);
        var id = file.ProjectId!;
        Native.Check(id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit) && (!cf || id == cfId), "Wrong project ID.");
        var data = Get(cf ? id : "project/" + id);
        var project = new ResourceProject(new JObject {
            ["Platform"] = (int)(cf ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth), ["Id"] = id, ["RawName"] = data[cf ? "name" : "title"],
            ["Types"] = (int)ResourceTypes.Mod, ["LastUpdate"] = DateTime.UnixEpoch,
            ["LogoUrl"] = cf ? data["logo"]?["thumbnailUrl"] : data["icon_url"], ["DownloadCount"] = 0, ["Tags"] = new JArray()
        });
        var owner = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            Left = -30000, Top = -30000, Width = 970, Height = 570 };
        var prior = ModBase.PathTemp;
        try {
            ModBase.PathTemp = scope.Root + Path.DirectorySeparatorChar;
            var dialog = new ModStarDialog(project, [file]);
            var root = new Border { Background = new SolidColorBrush(Color.FromRgb(29, 30, 34)), Child = dialog,
                Padding = new Thickness(18) };
            root.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
            root.Resources[PCL.GlassTheme.ResourceKey] = PCL.GlassTheme.For(true);
            var theme = new PCL.GlassPageResources(root);
            owner.Content = root;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            owner.Show();
            theme.ApplyPalette();
            owner.UpdateLayout();
            var map = dialog.Children.OfType<ModStarMap>().Single();
            var scene = (Canvas)Native.Get(map, "scene")!;
            string previous = "";
            void WaitForFill() => VisualAssetChecks.Pump(() => {
                var current = scene.Children.OfType<Border>().Select(n => (ModStarNetwork.Node)n.Tag).ToArray();
                string status = $"{current.Length}/{map.TotalNodes} nodes, limit {map.NodeLimit}: {string.Join(", ", current.Take(4).Select(n => n.Name))}";
                if (status != previous) Console.WriteLine($"  {elapsed.ElapsedMilliseconds} ms {previous = status}");
                return !map.IsSearching;
            }, "automatic public relation lookup", 40000);
            WaitForFill();
            int Save(string suffix) {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int loaded = 0;
                VisualAssetChecks.Pump(() => {
                    loaded = scene.Children.OfType<Border>().Count(b => ((DockPanel)b.Child).Children[0] is Border { Background: ImageBrush });
                    return loaded >= scene.Children.OfType<Border>().Count() || clock.Elapsed.TotalSeconds > 12;
                }, "thumbnail rendering", 17000);
                var nodes = scene.Children.OfType<Border>().ToArray();
                int total = map.TotalNodes;
                Native.Check(nodes.Length == Math.Min(total, map.NodeLimit), "Public overview did not respect the node limit.");
                Console.WriteLine($"Public download stars: {project.RawName} {version}, {nodes.Length}/{total} nodes and {loaded} thumbnails.");
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth,
                    (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                VisualAssetChecks.Save(bitmap, Path.Combine(destination, (cf ? "public-curseforge" : "public-modrinth") + suffix + ".png"));
                return total;
            }
            int count = Save("");
            Native.Check(count > 1 + (file.RequiredDependencyReferences?.Count ?? file.Dependencies.Count),
                "No verified additional mods were shown.");
            if (Environment.GetEnvironmentVariable("PCLLF_STAR_RAISE_LIMIT") == "1") {
                ((ComboBox)Native.Get(map, "limit")!).SelectedItem = 100;
                WaitForFill();
                Native.Check(Save("-100") >= count, "Raising the limit lost previously verified neighbors.");
            }
        } finally {
            owner.Close();
            VisualAssetChecks.Drain();
            ModBase.PathTemp = prior;
        }
    }

    private static ResourceProjectModel Project(ResourcePlatforms platform) => new(new JObject {
        ["Platform"] = (int)platform, ["Id"] = "100", ["RawName"] = "privateAlias",
        ["Types"] = (int)ResourceTypes.Mod, ["LastUpdate"] = DateTime.UnixEpoch,
        ["DownloadCount"] = 0, ["Tags"] = new JArray()
    }, new ResourceProjectServices { StoreCache = _ => { } });

    private static ResourceVersion File(string owner, string id, string provider, string? pin = null) => new() {
        ProjectId = owner, Id = id, ResourceType = ResourceTypes.Mod,
        RequiredDependencyReferences = [new(provider, pin)]
    };

    private static async Task Modrinth() {
        const ResourcePlatforms platform = ResourcePlatforms.Modrinth;
        var root = Project(platform);
        var selected = File("100", "200", "Lib", "Pinned");
        var cache = new Dictionary<string, List<ResourceVersion>> {
            [ResourceProjectKey.Get(platform, "Cached")] = [File("Cached", "abc", "Lib", "Pinned")],
            [ResourceProjectKey.Get(platform, "WrongPin")] = [File("WrongPin", "abc", "Lib", "Other")],
            [ResourceProjectKey.Get(platform, "100")] = [File("100", "other", "WrongLibrary")],
            [ResourceProjectKey.Get(platform, "WrongKey")] = [File("WrongOwner", "abc", "Lib")],
            [ResourceProjectKey.Get(ResourcePlatforms.CurseForge, "300")] = [File("300", "400", "100")]
        };
        var offline = await ModStarRelations.QueryAsync(root, selected, cache, (_, _) => throw new HttpRequestException(), default);
        Native.Check(offline.Incomplete && offline.Relations.Count == 2 && offline.Relations.Any(e => e.OwnerId == "Cached" && e.ProviderId == "Lib"),
            "Offline graph mixed providers, files or dependency pins.");

        int requests = 0;
        Task<JToken> Fetch(string url, CancellationToken _) {
            requests++;
            var uri = new Uri(url);
            Native.Check(uri.Host == "api.modrinth.com" && !url.Contains("privateAlias"), "Sent non-platform data.");
            object Payload() => uri.AbsolutePath switch {
                "/v2/project/100" => new { id = "100", project_type = "mod", title = "Primary" },
                "/v2/project/Lib" => new { id = "Lib", project_type = "mod", title = "Common API" },
                "/v2/search" => new { hits = new[] {
                    new { project_id = "Sibling", project_type = "mod", title = "Extension", latest_version = "Right", icon_url = "https://cdn.modrinth.com/data/Sibling/icon.png" },
                    new { project_id = "Noise", project_type = "mod", title = "Same name", latest_version = "Wrong", icon_url = "file:///invalid" }
                } },
                "/v2/versions" => new object[] {
                    new { id = "Right", project_id = "Sibling", dependencies = new[] {
                        new { project_id = "Lib", dependency_type = "required", version_id = "Pinned" },
                        new { project_id = "100", dependency_type = "incompatible", version_id = "200" } } },
                    new { id = "Wrong", project_id = "OtherOwner", dependencies = new[] { new { project_id = "Lib", dependency_type = "required" } } },
                    new { id = "200", project_id = "100", dependencies = new[] {
                        new { project_id = "Extra", dependency_type = "optional" },
                        new { project_id = "Different", dependency_type = "required" } } }
                },
                _ => throw new Exception("Unexpected star-map query")
            };
            return Task.FromResult(JToken.FromObject(Payload()));
        }
        var edges = (await ModStarRelations.QueryAsync(root, selected, cache, Fetch, default)).Relations;
        Native.Check(requests == 6 && edges.Count == 4 && edges.Any(e => e.OwnerId == "Sibling" && e.ProviderId == "Lib" &&
            !e.Related && e.Owner?.RawName == "Extension" && e.Owner.LogoUrl != null && e.Provider?.RawName == "Common API" &&
            e.Source.Contains("Right")) && edges.Any(e => e.OwnerId == "100" && e.ProviderId == "Extra" && e.Related),
            "Search hits were mistaken for dependencies or the exact API version was lost.");
        var graph = ModStarNetwork.ForVersion(root, selected, _ => null, edges);
        var shown = graph.Select(graph.Origin, 20);
        Native.Check(shown.Nodes.Any(n => n.Name == "Extension") && shown.Nodes.Any(n => n.Name == "Common API"),
            "The shared prerequisite did not connect the second-hop project.");
        int before = requests;
        var mismatched = await ModStarRelations.QueryAsync(root, File("other", "200", "Lib"), cache, Fetch, default);
        Native.Check(mismatched.Relations.Count == 0 && requests == before, "A mismatched root version contacted the provider.");
        using var cancel = new CancellationTokenSource();
        try {
            await ModStarRelations.QueryAsync(root, selected, cache, (_, token) => {
                cancel.Cancel();
                return Task.FromCanceled<JToken>(token);
            }, cancel.Token);
            throw new InvalidOperationException("Caller cancellation was swallowed.");
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    private static async Task CurseForge() {
        var root = Project(ResourcePlatforms.CurseForge);
        Task<JToken> Fetch(string url, CancellationToken _) {
            var uri = new Uri(url);
            Native.Check(uri.Host == "mod.mcimirror.top" && !url.Contains("privateAlias"), "Unexpected mirror request.");
            object result = uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal)
                ? new object[] {
                    new { id = 300, name = "Second", gameId = 432, classId = 6, latestFiles = new[] {
                        new { id = 301, modId = 300, gameId = 432, dependencies = new[] {
                            new { modId = 101, relationType = 3 }, new { modId = 100, relationType = 2 } } } } },
                    new { id = 400, name = "Other game", gameId = 123, classId = 6, latestFiles = new[] {
                        new { id = 401, modId = 400, gameId = 123, dependencies = new[] { new { modId = 101, relationType = 3 } } } } }
                }
                : new { id = uri.Segments[^1], name = "Library", gameId = 432, classId = 6 };
            return Task.FromResult<JToken>(new JObject { ["data"] = JToken.FromObject(result) });
        }
        var edges = (await ModStarRelations.QueryAsync(root, File("100", "200", "101"), [], Fetch, default)).Relations;
        Native.Check(edges.Count == 3 && edges.Any(e => e.OwnerId == "300" && e.ProviderId == "101" && !e.Related) &&
            edges.Any(e => e.OwnerId == "300" && e.ProviderId == "100" && e.Related),
            "CurseForge required and optional relations were not distinguished.");
    }

    private static async Task OlderFileAndRetry() {
        var root = Project(ResourcePlatforms.CurseForge);
        var selected = File("100", "200", "101");
        int fileCalls = 0, attempt = 0;
        object FileData(int id, int owner, int dependency) => new { id, modId = owner, gameId = 432,
            dependencies = new[] { new { modId = dependency, relationType = 2 } } };
        Task<JToken> Fetch(string url, CancellationToken _) {
            var path = new Uri(url).AbsolutePath;
            object result;
            if (path.EndsWith("/100/files/200", StringComparison.Ordinal)) {
                fileCalls++;
                if (attempt == 1) throw new HttpRequestException("selected file unavailable on retry");
                result = FileData(200, attempt == 2 ? 999 : 100, 102);
            } else if (path.EndsWith("/search", StringComparison.Ordinal)) {
                if (attempt == 0) throw new HttpRequestException("first search unavailable");
                result = new[] { new { id = 303, name = "Add-on", gameId = 432, classId = 6,
                    latestFiles = new[] { FileData(304, 303, 100) } } };
            } else {
                result = new { id = path.Split('/')[^1], name = "Root", gameId = 432, classId = 6,
                    latestFiles = new[] { FileData(attempt == 3 ? 200 : 201, 100, 103) } };
            }
            return Task.FromResult<JToken>(new JObject { ["data"] = JToken.FromObject(result) });
        }
        bool Optional(IReadOnlyList<ModStarNetwork.Relation> edges) =>
            edges.Any(e => e is { OwnerId: "100", ProviderId: "102", Related: true });
        var first = await ModStarRelations.QueryAsync(root, selected, [], Fetch, default);
        Native.Check(first.Incomplete && fileCalls == 1 && Optional(first.Relations) &&
            first.Relations.All(e => e.ProviderId != "103"), "An older file lost its exact optional dependency.");
        attempt = 1;
        var retry = await ModStarRelations.QueryAsync(root, selected, [], Fetch, default, batch =>
            Native.Check(Optional(batch), "A progressive retry discarded the prior file."), first);
        Native.Check(retry.Incomplete && fileCalls == 2 && Optional(retry.Relations) &&
            retry.Relations.Any(e => e.OwnerId == "303"), "The first-page retry either skipped its sources or lost evidence.");
        attempt = 2;
        var invalid = await ModStarRelations.QueryAsync(root, selected, [], Fetch, default);
        Native.Check(invalid.Incomplete && !Optional(invalid.Relations), "Accepted a mismatched file owner.");
        attempt = 3;
        var latest = await ModStarRelations.QueryAsync(root, selected, [], Fetch, default);
        Native.Check(!latest.Incomplete && fileCalls == 3 && latest.Relations.Any(e => e.ProviderId == "103"),
            "Fetched the selected file twice or missed an existing latestFiles entry.");
    }

    private static async Task SearchPages() {
        var root = Project(ResourcePlatforms.CurseForge);
        var file = File("100", "200", "101");
        file.ModLoaders = ModLoaders.Fabric;
        file.ExactGameVersions = ["26.4", "26.4.1"];
        int calls = 0;
        Task<JToken> Fetch(string url, CancellationToken _) {
            calls++;
            var uri = new Uri(url);
            Native.Check(!url.Contains("privateAlias") && uri.Host == "mod.mcimirror.top", "Non-platform search data.");
            object Item(int id, string loader, string game, int provider, int? owner = null) => new {
                id, name = $"Independent title {id}", gameId = 432, classId = 6, latestFiles = new[] {
                    new { id = id + 1, modId = owner ?? id, gameId = 432, gameVersions = new[] { game, loader },
                        dependencies = new[] { new { modId = provider, relationType = 3 } } }
                }
            };
            object result;
            if (!uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
                result = new { id = uri.Segments[^1], name = "Lib", gameId = 432, classId = 6,
                    latestFiles = new[] { new { id = 200, modId = 100, gameId = 432, dependencies = Array.Empty<object>() } } };
            else if (uri.Query.Contains("searchFilter=")) result = Array.Empty<object>();
            else {
                Native.Check(uri.Query.Contains("gameVersion=26.4&modLoaderType=4"), "Missing exact release/loader filter.");
                result = uri.Query.Contains("index=0")
                    ? new[] { Item(301, "Fabric", "26.4", 101), Item(302, "Forge", "26.4", 101),
                        Item(303, "Fabric", "1.19", 101), Item(304, "Fabric", "26.4", 999), Item(305, "Fabric", "26.4", 101, 999) }
                        .Concat(Enumerable.Repeat(Item(301, "Fabric", "26.4", 101), 31)).ToArray()
                    : new[] { Item(306, "Fabric", "26.4", 100), Item(301, "Fabric", "26.4", 101) };
            }
            return Task.FromResult<JToken>(new JObject { ["data"] = JToken.FromObject(result) });
        }
        var first = await ModStarRelations.QueryAsync(root, file, [], Fetch, default);
        Native.Check(first.NextOffset == 36 && first.Relations.Count == 2 && first.Relations.Any(e =>
            e.OwnerId == "301" && e.Provider?.RawName == "Lib"), "Wrong game, owner or loader slipped into a shared dependency.");
        int before = calls;
        var second = await ModStarRelations.QueryAsync(root, file, [], Fetch, default, previous: first);
        Native.Check(calls == before + 1 && second.NextOffset < 0 && second.Relations.Count == 3 &&
            second.Relations.Any(e => e.OwnerId == "306" && e.ProviderId == "100") &&
            second.Relations.Any(e => e.OwnerId == "301" && e.Provider?.RawName == "Lib"),
            "Pagination repeated the name searches, lost metadata or duplicated a neighbor.");
        int retries = 0;
        var recovered = await ModStarRelations.QueryAsync(root, file, [], (url, token) =>
            ++retries == 1 ? throw new HttpRequestException("Gateway", null, HttpStatusCode.BadGateway) : Fetch(url, token),
            default, previous: first);
        Native.Check(!recovered.Incomplete && retries == 2 && recovered.Relations.Count == second.Relations.Count,
            "A temporary gateway failure required a click or lost prior results.");
        int limited = 0;
        var throttled = await ModStarRelations.QueryAsync(root, file, [], (_, _) => {
            limited++;
            throw new HttpRequestException("Rate limit", null, HttpStatusCode.TooManyRequests);
        }, default, previous: first);
        Native.Check(throttled.Incomplete && limited == 1, "Retried a rate-limited lookup.");
        var end = await ModStarRelations.QueryAsync(root, file, [], async (url, token) => {
            var data = await Fetch(url, token);
            data["pagination"] = new JObject { ["totalCount"] = 36 };
            return data;
        }, default);
        Native.Check(end.NextOffset < 0, "A full last page ignored the provider count.");
        var another = await ModStarRelations.QueryAsync(root, File("100", "205", "102"), [], Fetch, default, previous: first);
        Native.Check(another.Relations.Count == 1 && another.Relations[0].ProviderId == "102",
            "A continuation from a different selected file contaminated this graph.");
    }

    private static async Task ProgressiveLookup() {
        var root = Project(ResourcePlatforms.Modrinth);
        var file = File("100", "200", "Lib", "Pin");
        file.ModLoaders = ModLoaders.NeoForge;
        file.ExactGameVersions = ["1.21.1"];
        var slow = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<JToken> Fetch(string url, CancellationToken _) {
            var uri = new Uri(url);
            if (uri.AbsolutePath == "/v2/project/100") return slow.Task;
            object Payload() {
                if (uri.AbsolutePath == "/v2/project/Lib") return new { id = "Lib", project_type = "mod", title = "Resolved library" };
                if (uri.AbsolutePath == "/v2/search") {
                    if (uri.Query.Contains("query=")) return new { hits = Array.Empty<object>() };
                    string facets = Uri.UnescapeDataString(uri.Query);
                    Native.Check(facets.Contains("categories:neoforge") && facets.Contains("versions:1.21.1"),
                        "Missing Modrinth target facets.");
                    return new { hits = new[] {
                        new { project_id = "Good", project_type = "mod", title = "Unrelated title", latest_version = "GoodFile" },
                        new { project_id = "Noise", project_type = "mod", title = "Wrong pin", latest_version = "BadFile" }
                    } };
                }
                if (uri.AbsolutePath != "/v2/versions") throw new InvalidOperationException(url);
                return new[] { ("Good", "Pin"), ("Noise", "Other") }.Select(p => new {
                    id = p.Item1 == "Good" ? "GoodFile" : "BadFile", project_id = p.Item1,
                    loaders = new[] { "neoforge" }, game_versions = new[] { "1.21.1" },
                    dependencies = new[] { new { project_id = "Lib", dependency_type = "required", version_id = p.Item2 } }
                });
            }
            return Task.FromResult(JToken.FromObject(Payload()));
        }
        var early = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var query = ModStarRelations.QueryAsync(root, file, [], Fetch, default, batch => {
            if (batch.Any(e => e.OwnerId == "Good" && e.Provider?.RawName == "Resolved library")) early.TrySetResult(true);
        });
        try {
            await early.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Native.Check(!query.IsCompleted, "Delayed root was not actually pending.");
        } finally { slow.TrySetException(new HttpRequestException("Synthetic offline response.")); }
        var result = await query;
        Native.Check(result.Incomplete && result.Relations.Count == 2 && result.Relations.All(e => e.OwnerId != "Noise"),
            "A slow failed search erased good results, lost the warning, or bypassed a pinned version.");
    }

    private sealed class MirrorOutage : HttpMessageHandler {
        public int OfficialCalls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            if (request.RequestUri!.Host == "api.curseforge.com") {
                OfficialCalls++;
                Native.Check(request.RequestUri.AbsoluteUri == "https://api.curseforge.com/v1/mods/101" &&
                    request.Headers.GetValues("x-api-key").Single() == "fixture", "Unexpected signed request.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
            }
            Native.Check(!request.Headers.Contains("x-api-key"), "Sent a signed request to a non-official host.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        }
    }

    private static async Task MirrorFallback() {
        const string mirror = "https://mod.mcimirror.top/curseforge/v1/mods/101";
        var handler = new MirrorOutage();
        using var client = new HttpClient(handler);
        var text = await ModStarRelations.RequestAsync(client, mirror, r => r.Headers.Add("x-api-key", "fixture"), default);
        Native.Check(text == "ok" && handler.OfficialCalls == 1, "Mirror outage did not fall back to the official endpoint.");
        foreach (string url in new[] { mirror, "https://api.modrinth.com/v2/project/101" }) {
            try {
                await ModStarRelations.RequestAsync(client, url, _ => Native.Check(url == mirror, "Signing for another platform."), default);
                throw new InvalidOperationException("Missing credentials should preserve the endpoint failure.");
            } catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadGateway) { }
        }
        Native.Check(handler.OfficialCalls == 1, "Sent an unauthenticated fallback.");
    }
}
