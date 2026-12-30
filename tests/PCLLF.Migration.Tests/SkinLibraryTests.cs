// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using PCLCS;
using PCLCS.Applications;

internal static class SkinLibraryTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("two skin library clients share local models, roles and atomic assignments", Local);
        yield return ("skin uploads, owned capes and texture downloads use isolated HTTP requests", Protocol);
        yield return ("malformed responses, failed saves and canceled appearance changes preserve the profile", Failures);
        yield return ("classic skin and cape pickers pin account and bytes across one bounded re-login", Picker);
        yield return ("switching account generations rejects late and queued skin writes from either client", Handoff);
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? expression = null) {
        if (!ok) throw new InvalidOperationException("Unexpected appearance transaction result for " + expression);
    }

    private static T Reject<T>(Action run) where T : Exception {
        try { run(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static readonly SkinLibraryTarget Player = new(AccountProvider.Microsoft, "Player", "1234567890abcdef1234567890abcdef", "");
    // Complete RGBA PNGs, with one zlib-compressed IDAT each. No desktop decoder is required.
    private static readonly byte[] Skin = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAAAmElEQVR4nO3QMREAIBDAsNeCWsThCWRkoEP2Xmftc382OkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAO0BavNSStezbI4AAAAASUVORK5CYII=");
    private static readonly byte[] Cape = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAEAAAAAgCAYAAACinX6EAAAAXElEQVR4nO3QMREAIBDAsNeCWsThCWRkoEP2Xmftc382OkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAK0BOkBrgA7QGqADtAboAO0BtG+pHt4C5icAAAAASUVORK5CYII=");
    private static readonly byte[] InvalidSize = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAGUlEQVR4nGNQ6jjznxLMMGrAqAGjBgwXAwCJVHUfN+IdDwAAAABJRU5ErkJggg==");

    private static void Decode(byte[] png) {
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var input = new MemoryStream(png, 41, length);
        using var decoder = new ZLibStream(input, CompressionMode.Decompress);
        var row = new byte[1 + 4 * width];
        for (int y = 0; y < height; y++) {
            decoder.ReadExactly(row);
            Check(row[0] == 0 && row[^1] == 255);
        }
        Check(decoder.ReadByte() == -1);
    }

    private static JObject Profile(string variant = "CLASSIC") => new() {
        ["id"] = Player.ProfileId, ["name"] = Player.Name,
        ["skins"] = new JArray(new JObject { ["state"] = "ACTIVE", ["variant"] = variant, ["url"] = "http://textures.minecraft.net/skin" }),
        ["capes"] = new JArray(
            new JObject { ["id"] = "one", ["alias"] = "First", ["state"] = "ACTIVE", ["url"] = "http://textures.minecraft.net/cape" },
            new JObject { ["id"] = "two", ["state"] = "INACTIVE", ["url"] = "http://untrusted.invalid/bad" })
    };

    private static HttpResponseMessage Reply(JObject value) => new(HttpStatusCode.OK) { Content = new StringContent(value.ToString()) };

    private sealed class Transport : HttpMessageHandler {
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> SendRequest =
            (_, _) => throw new InvalidOperationException("Unexpected HTTP request.");
        internal int Sent;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            Interlocked.Increment(ref Sent);
            Check(token.CanBeCanceled);
            return SendRequest(request, token);
        }
    }

    private sealed class Fixture : IDisposable {
        internal readonly LauncherSession Session = new();
        internal readonly Transport Network = new();
        private readonly HttpClient client;
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("PCLLF-Skins-");
        internal readonly SkinLibraryService Modern, Classic;
        internal readonly Dictionary<string, object> Cache = new() {
            ["CacheMsV2Name"] = Player.Name, ["CacheMsV2Uuid"] = Guid.Parse(Player.ProfileId).ToString("D"),
            ["CacheMsV2Access"] = "test-only", ["CacheMsV2OAuthRefresh"] = "test-refresh",
            ["CacheMsV2ProfileJson"] = Profile().ToString(Formatting.None)
        };
        internal string ProfileText => (string)Cache["CacheMsV2ProfileJson"];
        internal SkinLibraryTarget? Active = Player;
        internal Action? BeforeSave, Decoded;
        internal int Saves;
        internal readonly List<(string, Uri)> Addresses = [];
        internal string PathFor(string file) => Path.Combine(root.FullName, file);

        internal Fixture() {
            client = new(Network);
            Modern = Session.OpenSkinLibrary(PathFor("Library"), bytes => { Decode(bytes); Decoded?.Invoke(); }, client, client);
            Classic = Session.OpenSkinLibrary(PathFor("Library/."), _ => throw new Exception("A second decoder was retained."));
            Check(ReferenceEquals(Modern, Classic) && ReferenceEquals(Modern.Store, Classic.Store));
        }

        internal SkinLibraryAccounts View() => new() {
            ReadActive = () => Active,
            ReadProvider = () => Active?.Provider ?? AccountProvider.Offline,
            ReadOfflinePlayers = () => Active?.Provider == AccountProvider.Offline
                ? SkinLibraryService.OfflinePlayers("First¨ Second ¨first", "First") : [],
            OfflineUuid = OfflinePlayerUuid.GetDefault,
            ReadMicrosoft = () => new Dictionary<string, object>(Cache),
            SaveMicrosoft = (update, canceled) => {
                Check(Monitor.IsEntered(Session.Accounts.SyncRoot) && update.Keys.SequenceEqual(["CacheMsV2ProfileJson"]));
                BeforeSave?.Invoke();
                if (canceled()) throw new OperationCanceledException();
                Cache["CacheMsV2ProfileJson"] = update["CacheMsV2ProfileJson"];
                Saves++;
            },
            WriteSkinAddress = (id, address) => Addresses.Add((id, address))
        };

        public void Dispose() {
            client.Dispose();
            root.Delete(true);
        }
    }

    private static void Local() {
        using var f = new Fixture();
        var first = f.View();
        var second = f.View();
        f.Active = first.Offline("First");
        var other = second.Offline("Second");
        Check(first.ReadOfflinePlayers().SequenceEqual(["First", "Second"]) && second.Select(f.Active, "Second") == other);
        Reject<InvalidOperationException>(() => f.Session.OpenSkinLibrary(f.PathFor("Other"), Decode));
        File.WriteAllBytes(f.PathFor("test.png"), Skin);
        File.WriteAllBytes(f.PathFor("bad.png"), InvalidSize);
        var imported = f.Modern.Store.Import([f.PathFor("test.png"), f.PathFor("bad.png")]);
        Check(imported.Errors.Single().File == "bad.png");
        string id = imported.Entries.Single().Id;
        var cape = f.Classic.Store.ImportTexture("cloak", Cape, SkinTextureKind.Cape);
        f.Classic.Store.SetModel(id, SkinModel.Slim);
        Check(f.Modern.ApplySkinAsync(first, other, id).GetAwaiter().GetResult() is null);
        f.Classic.SetOfflineTexture(second, other, SkinTextureKind.Cape, cape.Id);
        var copy = f.Modern.ImportCurrent(first, other, "test", () => throw new Exception("Accessed another player's texture."));
        Check(copy.Model == SkinModel.Slim && copy.Id != id);
        var renamed = f.Classic.Store.Rename(id, "新 皮肤");
        Check(f.Modern.Store.GetOfflineAppearance(other.Name) == new OfflineSkinAppearance(renamed.Id, cape.Id));
        var launch = new SkinLibraryStore(f.Modern.Store.RootDirectory, Decode).ReadOfflineTextures(other.Name)!;
        Check(launch.Skin!.Png.SequenceEqual(Skin) && launch.Skin.Model == SkinModel.Slim && launch.Cape!.SequenceEqual(Cape));

        string path = Path.Combine(f.Modern.Store.RootDirectory, "OfflineAppearances.json");
        var original = File.ReadAllBytes(path);
        int revision = f.Modern.Store.OfflineAppearanceRevision;
        using var cancel = new CancellationTokenSource();
        f.Decoded = cancel.Cancel;
        Reject<OperationCanceledException>(() => f.Modern.ApplySkinAsync(first, other, copy.Id, cancel.Token).GetAwaiter().GetResult());
        f.Decoded = null;
        Reject<InvalidOperationException>(() => f.Classic.SetOfflineTexture(second, other with { ProfileId = "wrong" }, SkinTextureKind.Skin, null));
        Reject<ArgumentException>(() => f.Classic.SetOfflineTexture(second, other, SkinTextureKind.Skin, "../test.png"));
        f.Active = Player;
        Reject<InvalidOperationException>(() => f.Classic.SetOfflineTexture(second, other, SkinTextureKind.Skin, null));
        Check(File.ReadAllBytes(path).SequenceEqual(original) && f.Classic.Store.OfflineAppearanceRevision == revision);

        var auth = new SkinLibraryTarget(AccountProvider.Auth, "Site", Player.ProfileId, "https://example.invalid/site/api/yggdrasil?ignored=1");
        f.Active = auth;
        Check(f.Modern.ApplySkinAsync(first, auth, id).GetAwaiter().GetResult()?.AbsoluteUri == "https://example.invalid/site/user/closet");
        Check(SkinLibraryService.WardrobeFor(auth with { Server = "https://name@example.invalid/api/yggdrasil" }) is null);
        Check(f.Network.Sent == 0 && f.Saves == 0);
    }

    private static void Protocol() {
        using var f = new Fixture();
        var modern = f.View();
        var classic = f.View();
        var entry = f.Modern.Store.ImportTexture("Slim", Skin, model: SkinModel.Slim);
        f.Network.SendRequest = async (request, cancel) => {
            var uri = request.RequestUri!;
            if (uri.Host == "textures.minecraft.net") {
                Check(uri.AbsoluteUri == "https://textures.minecraft.net/cape" && request.Headers.Authorization is null);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Cape) };
            }
            Check(uri.GetLeftPart(UriPartial.Authority) == "https://api.minecraftservices.com" &&
                request.Headers.Authorization?.ToString() == "Bearer test-only");
            switch (request.Method.Method) {
                case "GET":
                    Check(uri.AbsolutePath == "/minecraft/profile");
                    return Reply(Profile());
                case "POST":
                    Check(uri.AbsolutePath == "/minecraft/profile/skins");
                    var parts = ((MultipartFormDataContent)request.Content!).ToArray();
                    Check(parts.Length == 2 && parts[0].Headers.ContentDisposition?.Name == "variant" &&
                        await parts[0].ReadAsStringAsync(cancel) == "slim" && parts[1].Headers.ContentType?.MediaType == "image/png" &&
                        parts[1].Headers.ContentDisposition?.FileName == "skin.png" && (await parts[1].ReadAsByteArrayAsync(cancel)).SequenceEqual(Skin));
                    return Reply(Profile("SLIM"));
                case "PUT":
                    Check(uri.AbsolutePath == "/minecraft/profile/capes/active" && request.Content?.Headers.ContentType?.MediaType == "application/json" &&
                        (string?)JObject.Parse(await request.Content.ReadAsStringAsync(cancel))["capeId"] == "two");
                    return new(HttpStatusCode.NoContent);
                case "DELETE":
                    Check(uri.AbsolutePath == "/minecraft/profile/capes/active" && request.Content is null);
                    return new(HttpStatusCode.NoContent);
                default: throw new Exception("Unexpected verb.");
            }
        };
        var capes = f.Modern.GetMicrosoftCapesAsync(modern, Player).GetAwaiter().GetResult();
        Check(capes.Count == 2 && capes[0].Active && capes[0].Name == "First" && capes[1].Texture is null);
        var original = f.Classic.ReadMicrosoftAppearance(Player)!;
        Check(ReferenceEquals(original.Capes, capes) && f.Classic.ReadMicrosoftAppearance(Player with { ProfileId = Guid.NewGuid().ToString() }) is null);
        Reject<NotSupportedException>(() => ((IList<MicrosoftCape>)capes)[0] = capes[1]);
        Check(f.Classic.DownloadCapeAsync(capes[0].Texture!).GetAwaiter().GetResult().SequenceEqual(Cape));
        Reject<ArgumentException>(() => f.Classic.DownloadCapeAsync(new Uri("http://untrusted.invalid/bad")).GetAwaiter().GetResult());
        Reject<InvalidOperationException>(() => f.Classic.ApplyMicrosoftCapeAsync(classic, Player, "unknown").GetAwaiter().GetResult());
        Check(f.Classic.ApplySkinAsync(classic, Player, entry.Id).GetAwaiter().GetResult() is null);
        Check(f.Addresses.Single() == (Player.ProfileId, new Uri("https://textures.minecraft.net/skin")));
        var updated = f.Modern.ApplyMicrosoftCapeAsync(modern, Player, "two").GetAwaiter().GetResult();
        Check(updated.Single(cape => cape.Active).Id == "two");
        Check(f.Classic.ApplyMicrosoftCapeAsync(classic, Player, null).GetAwaiter().GetResult().All(cape => !cape.Active));
        Check(SkinLibraryService.MicrosoftSkinModel(modern, Player.ProfileId) == SkinModel.Slim && f.Saves == 4 && f.Network.Sent == 5);
        var latest = f.Modern.ReadMicrosoftAppearance(Player)!;
        Check(latest.Revision > original.Revision && latest.Capes.All(cape => !cape.Active) && original.Capes[0].Active);
        f.Session.Accounts.Invalidate();
        Check(f.Modern.ReadMicrosoftAppearance(Player) is null);
    }

    private static void Failures() {
        using var f = new Fixture();
        var view = f.View();
        string before = f.ProfileText;
        var entry = f.Modern.Store.ImportTexture("First", Skin);
        using var stop = new CancellationTokenSource();
        void Upload() => f.Modern.ApplySkinAsync(view, Player, entry.Id, stop.Token).GetAwaiter().GetResult();
        using (var login = f.Session.Accounts.Begin(new(AccountProvider.Microsoft, "Other"))) {
            Reject<InvalidOperationException>(Upload);
            Check(!login.Token.IsCancellationRequested && f.Network.Sent == 0);
        }
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Redirect, HttpStatusCode.ServiceUnavailable }) {
            f.Network.SendRequest = (_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("private-content") });
            Exception failure = status == HttpStatusCode.Unauthorized ? Reject<InvalidOperationException>(Upload) : Reject<HttpRequestException>(Upload);
            Check(!failure.ToString().Contains("private-content") && !failure.ToString().Contains("test-only"));
        }
        foreach (var body in new[] { "{", "{\"id\":\"other\"}", "{\"id\":\"" + Player.ProfileId + "\",\"capes\":{}}",
            "{\"id\":\"other\",\"id\":\"" + Player.ProfileId + "\"}", Profile() + new string(' ', 256 * 1024) }) {
            f.Network.SendRequest = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            Reject<IOException>(Upload);
        }
        var noSkin = Profile();
        noSkin["skins"] = new JArray();
        f.Network.SendRequest = (_, _) => Task.FromResult(Reply(noSkin));
        Reject<IOException>(Upload);
        f.Network.SendRequest = (_, _) => Task.FromResult(Reply(Profile("SLIM")));
        f.BeforeSave = () => throw new IOException("Injected write failure");
        Reject<IOException>(Upload);
        f.BeforeSave = () => f.Cache["CacheMsV2Access"] = "replacement";
        Reject<OperationCanceledException>(Upload);
        f.BeforeSave = stop.Cancel;
        Reject<OperationCanceledException>(Upload);
        int sent = f.Network.Sent;
        Reject<OperationCanceledException>(Upload);
        Check(f.Network.Sent == sent && f.ProfileText == before && f.Saves == 0 && f.Addresses.Count == 0 &&
            f.Classic.ReadMicrosoftAppearance(Player) is null);
        f.Network.SendRequest = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InvalidSize) });
        Reject<IOException>(() => f.Modern.DownloadCapeAsync(new Uri("https://example.invalid/cape")).GetAwaiter().GetResult());
    }

    private static void Picker() {
        using var f = new Fixture();
        var client = f.View();
        var source = new SkinLibraryTexture((byte[])Skin.Clone(), SkinModel.Classic);
        int renewals = 0;
        Task<long> Renew(long generation, CancellationToken cancel) {
            Check(generation == f.Session.Accounts.Generation);
            using var attempt = f.Session.Accounts.Begin(new(AccountProvider.Microsoft, Player.Name), cancel);
            attempt.Commit(() => f.Cache["CacheMsV2Access"] = "renewed");
            // The retry must send the original selection, even if the caller discarded its copy.
            source.Png[0] = 0;
            renewals++;
            return Task.FromResult(attempt.Generation);
        }
        var edit = f.Classic.BeginMicrosoftEdit(client, Renew);
        Check(edit.ReadCachedCapes()!.Single(cape => cape.Active).Id == "one" && f.Network.Sent == 0);
        f.Network.SendRequest = async (request, cancel) => {
            Check(request.Method == HttpMethod.Post);
            var form = ((MultipartFormDataContent)request.Content!).ToArray();
            Check(await form[0].ReadAsStringAsync(cancel) == "classic" && (await form[1].ReadAsByteArrayAsync(cancel)).SequenceEqual(Skin));
            return request.Headers.Authorization?.Parameter == "renewed" ? Reply(Profile()) : new(HttpStatusCode.Unauthorized);
        };
        edit.UploadAsync(source).GetAwaiter().GetResult();
        Check(renewals == 1 && f.Network.Sent == 2 && edit.IsCurrent && f.Saves == 1 && f.Modern.Store.List().Count == 0);
        Reject<IOException>(() => edit.UploadAsync(new(InvalidSize, SkinModel.Slim)).GetAwaiter().GetResult());

        f.Network.SendRequest = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Reject<InvalidOperationException>(() => edit.SetCapeAsync("two").GetAwaiter().GetResult());
        Check(renewals == 2 && f.Network.Sent == 4 && f.Saves == 1);
        f.Network.SendRequest = (_, _) => Task.FromResult(Reply(new JObject { ["errorMessage"] = "rejected" }));
        Reject<IOException>(() => edit.SetCapeAsync("two").GetAwaiter().GetResult());
        Check(f.Saves == 1 && edit.ReadCachedCapes()!.Single(cape => cape.Active).Id == "one");

        // The account changes while the native cape picker or upload confirmation owns the dispatcher.
        var selected = SkinLibraryTarget.Profile(Player.Provider, Player.Name, Player.ProfileId, "", f.Session.Accounts.Generation)!;
        f.Session.Accounts.Invalidate();
        int sent = f.Network.Sent;
        Reject<OperationCanceledException>(() => f.Modern.ApplySkinAsync(client, selected, "no-longer-relevant.png").GetAwaiter().GetResult());
        Reject<OperationCanceledException>(() => edit.SetCapeAsync(null).GetAwaiter().GetResult());
        Reject<OperationCanceledException>(() => edit.ReadCachedCapes());
        Check(!edit.IsCurrent && f.Network.Sent == sent && f.Saves == 1);

        var staleRefresh = f.Modern.BeginMicrosoftEdit(client, (generation, cancel) => {
            var refreshed = Renew(generation, cancel);
            f.Session.Accounts.Invalidate();
            return refreshed;
        });
        f.Network.SendRequest = (_, _) => Task.FromResult(Reply(new JObject { ["errorMessage"] = "request requires user authentication" }));
        Reject<OperationCanceledException>(() => staleRefresh.RefreshAsync().GetAwaiter().GetResult());
        Check(!staleRefresh.IsCurrent && f.Network.Sent == sent + 1 && f.Saves == 1);
    }

    private static void Handoff() {
        foreach (bool switchAccount in new[] { false, true }) {
            using var f = new Fixture();
            Check(SynchronizationContext.Current is null);
            var first = f.View();
            var next = f.View();
            var entry = f.Modern.Store.ImportTexture("Slim", Skin, model: SkinModel.Slim);
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Network.SendRequest = (request, _) => request.Method == HttpMethod.Post
                ? pending.Task : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            var upload = f.Modern.ApplySkinAsync(first, Player, entry.Id);
            var equip = f.Classic.ApplyMicrosoftCapeAsync(next, Player, "two");
            using var stop = new CancellationTokenSource();
            var canceled = f.Classic.GetMicrosoftCapesAsync(next, Player, stop.Token);
            stop.Cancel();
            Reject<OperationCanceledException>(() => canceled.GetAwaiter().GetResult());
            Check(f.Network.Sent == 1 && !upload.IsCompleted && !equip.IsCompleted);
            if (switchAccount) {
                // An away-and-back switch can restore exactly the same name, UUID and token.
                f.Session.Accounts.Change(() => f.Active = null);
                f.Session.Accounts.Change(() => f.Active = Player);
            }
            pending.SetResult(Reply(Profile("SLIM")));
            if (switchAccount) {
                Reject<OperationCanceledException>(() => upload.GetAwaiter().GetResult());
                Reject<OperationCanceledException>(() => equip.GetAwaiter().GetResult());
                Check(f.Network.Sent == 1 && f.Saves == 0 && f.Addresses.Count == 0);
                f.Classic.ApplyMicrosoftCapeAsync(next, Player, "two").GetAwaiter().GetResult();
                Check(f.Saves == 1);
            } else {
                upload.GetAwaiter().GetResult();
                Check(equip.GetAwaiter().GetResult().Single(cape => cape.Active).Id == "two" &&
                    f.Network.Sent == 2 && f.Saves == 2 && SkinLibraryService.MicrosoftSkinModel(next, Player.ProfileId) == SkinModel.Slim);
            }
        }
    }
}
