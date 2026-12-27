// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Net;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Native.Facade.Tests;

internal static class NeuroCatalogChecks
{
    const string Endpoint = "https://api.neurokaraoke.com/api/songs";
    const string Untrusted = "https://catalog-fixture.invalid/unrequested";

    // Do not reference the edition's types at compile time. Only the isolated
    // theme preview invokes these checks, always using an injected handler.
    internal static void Verify(Action<string> log)
    {
        Task.Run(VerifyAsync).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        log("PASS offline NeuroKaraoke catalogue: validated relative audio paths, paging, identity, artist mapping, cancellation and error handling.");
    }

    internal static HttpMessageHandler FakeCatalog()
    {
        string[] names = ["夏日信号", "夜色回声", "双星轨迹", "青空来信", "星光电台", "深海航线", "粉蓝约定", "旅途记录"];
        string[] singers = ["Neuro v1", "Evil", "Neuro & Evil", "Neuro"];
        var rows = Enumerable.Range(0, 80).Select(i => {
            string title = names[i % names.Length] + (i < names.Length ? "" : $" {i + 1:00}");
            string performer = singers[i % singers.Length];
            string artist = i % 3 == 0 ? (performer == "Neuro v1" ? "Neuro" : performer) : "星光工作室";
            var row = Song(i, title, new JArray(performer), new JArray(artist));
            row["absolutePath"] = i % 5 == 0 ? $"uploads/legacy {i}.mp3" : $"audio/song {i}.mp3";
            row["duration"] = 80 + i % 40;
            row["playCount"] = 112 + i * 29;
            row["streamDate"] = new DateTime(2026, 1, 1, 3, 0, 0, DateTimeKind.Utc).AddDays(-i);
            return row;
        }).ToArray();
        return new Mock((page, size, _) => Page(rows, page, Math.Min(size, 32)));
    }

    static async Task VerifyAsync()
    {
        var first = Song(0, "  夏日信号  ", new JArray("Neuro v1"), new JArray("Neuro"));
        first["streamDate"] = "2026-01-01T03:00:00";
        first["duration"] = 80;
        first["playCount"] = 112;
        first["audioUrl"] = first["lyricsUrl"] = first["thumbnailUrl"] = Untrusted;
        first["absolutePath"] = "audio/夏日信号 (Evil.v1).mp3";
        var guest = Song(3, "路过信号", new JArray("Guest", JValue.CreateNull(), 5), "Neuro");
        guest["absolutePath"] = "https://evil.invalid/audio/guest.mp3";
        guest["duration"] = -2;
        guest["streamDate"] = "invalid";
        guest["playCount"] = "invalid";
        JObject[] rows = [
            first, Song(1, "双星轨迹", "Neuro & Evil", "Guest"), Song(2, "夜色回声", "Evil", "Neuro"),
            guest, new() { ["id"] = Id(4), ["title"] = "简略记录" },
            Song(0, "重复记录", "Evil", "Guest"), Song(5, "相遇", new JArray("Neuro-sama", "Evil Neuro"), "Evil"),
            new() { ["id"] = "invalid", ["title"] = "无效 ID" }, new() { ["id"] = Id(6) },
            new() { ["id"] = Guid.Empty.ToString(), ["title"] = "空 ID" }
        ];
        rows[1]["absolutePath"] = "/uploads/legacy.mp3";
        var transport = new Mock((page, _, _) => Page(rows, page, 5));
        var actual = await Read(transport);
        object? Field(int i, string name) => Native.Property(actual[i].GetType(), name).GetValue(actual[i]);
        Native.Check(transport.Calls == 2 && actual.Length == 6 &&
            Enumerable.Range(0, 6).All(i => (Guid)Field(i, "Id")! == Guid.Parse(Id(i))),
            "Server-capped pagination lost the second page, kept duplicate IDs or accepted invalid records.");
        Native.Check((string?)Field(0, "Title") == "夏日信号" && (string?)Field(0, "Performer") == "Neuro v1" &&
            (string?)Field(0, "Artist") == "Neuro" && (int)Field(0, "Duration")! == 80 &&
            (int)Field(0, "Plays")! == 112 && (DateTime?)Field(0, "Date") == new DateTime(2026, 1, 1, 3, 0, 0),
            "The first record's metadata did not survive the duplicate.");
        Native.Check(Enumerable.Range(0, 6).Select(i => Field(i, "Singer")?.ToString())
                .SequenceEqual(new[] { "Neuro", "Duet", "Evil", "Local", "Local", "Duet" }) &&
            Enumerable.Range(0, 6).Select(i => (bool)Field(i, "Original")!)
                .SequenceEqual(new[] { true, false, false, false, false, true }),
            "An original artist was mistaken for a performer, or a duet/unknown artist was misclassified.");
        Native.Check((int)Field(3, "Duration")! == 0 && (int)Field(3, "Plays")! == 0 && Field(3, "Date") == null &&
            (string?)Field(4, "Artist") == "" && (string?)Field(4, "Performer") == "" &&
            actual.All(item => !item.ToString()!.Contains(Untrusted, StringComparison.Ordinal)) &&
            (string?)Field(0, "AudioPath") == "audio/%E5%A4%8F%E6%97%A5%E4%BF%A1%E5%8F%B7%20(Evil.v1).mp3" &&
            (string?)Field(1, "AudioPath") == "uploads/legacy.mp3" && Field(3, "AudioPath") == null,
            "Unexpected defaults for optional metadata, or a media URL leaked into the song record.");

        var preview = await Read(FakeCatalog());
        Native.Check(preview.Length == 80 && (string?)Native.Property(preview[1].GetType(), "Title").GetValue(preview[1]) == "夜色回声",
            "The paged music preview catalogue is incomplete.");
        await Reject("HTTP 404", _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await Reject("redirect", _ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Untrusted) } });
        await Reject("non-JSON content type", _ => Reply("{}", "text/html"));
        await Reject("malformed JSON", _ => Reply("{"));
        await Reject("missing list", _ => Reply("""{"totalCount":0}"""));
        await Reject("oversized count", _ => Reply("""{"items":[],"totalCount":10001}"""));
        await Reject("wrong page", _ => Page(rows, 1, 5));
        await Reject("repeated records", page => Page([first, first], page, 1), 2);
        await Reject("empty continuation", _ => Reply("""{"page":0,"pageSize":1,"totalCount":1,"items":[]}"""));

        using var cancel = new CancellationTokenSource();
        var interrupted = new Mock((page, _, token) => {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The request did not receive cancellation.");
        });
        try {
            await Read(interrupted, cancel.Token);
            throw new InvalidOperationException("A cancelled catalogue request succeeded.");
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested && interrupted.Calls == 1) { }
    }

    static async Task<object[]> Read(HttpMessageHandler handler, CancellationToken token = default)
    {
        var type = Native.Type("PCL.NeuroCatalogClient");
        using var client = (IDisposable)Activator.CreateInstance(type, Native.Flags, null, [handler], null)!;
        var task = (Task)Native.Call(type, "ReadAsync", client, token)!;
        await task.ConfigureAwait(false);
        return ((Array)Native.Property(task.GetType(), "Result").GetValue(task)!).Cast<object>().ToArray();
    }

    static async Task Reject(string reason, Func<int, HttpResponseMessage> response, int expectedCalls = 1)
    {
        var transport = new Mock((page, _, _) => response(page));
        try {
            await Read(transport);
            throw new InvalidOperationException($"Catalogue accepted {reason}.");
        } catch (Exception e) when (e is HttpRequestException or InvalidDataException or System.Text.Json.JsonException) {
            Native.Check(transport.Calls == expectedCalls, $"Unexpected request count for {reason}.");
        }
    }

    static string Id(int i) => new Guid(i + 1, 0, 0, new byte[8]).ToString("D");
    static JObject Song(int id, string title, JToken performers, JToken artists) => new() {
        ["id"] = Id(id), ["title"] = title, ["coverArtists"] = performers, ["originalArtists"] = artists
    };

    static HttpResponseMessage Page(JObject[] rows, int page, int size) => Reply(new JObject {
        ["page"] = page, ["pageSize"] = size, ["totalCount"] = rows.Length,
        ["items"] = new JArray(rows.Skip(page * size).Take(size)), ["next"] = Untrusted
    }.ToString(Formatting.None));

    static HttpResponseMessage Reply(string body, string type = "application/json") =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };

    sealed class Mock(Func<int, int, CancellationToken, HttpResponseMessage> handler) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Native.Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri == Endpoint &&
                request.Content?.Headers.ContentType?.MediaType == "application/json" && request.Headers.Authorization == null &&
                !request.Headers.Contains("Cookie"), "The catalogue requested a media URL, external origin or authenticated resource.");
            var body = JObject.Parse(await request.Content!.ReadAsStringAsync(token).ConfigureAwait(false));
            Native.Check(body.Count == 4 && body["page"]?.Type == JTokenType.Integer &&
                body["pageSize"]?.Type == JTokenType.Integer && (int)body["pageSize"]! is > 0 and <= 10000 &&
                (string?)body["sortBy"] == "KaraokeDate" && body["sortDesc"]?.Type == JTokenType.Boolean &&
                (bool)body["sortDesc"]!, "Unexpected public catalogue request body.");
            int page = (int)body["page"]!;
            Native.Check(Calls == 1 ? page == 0 : page >= 0 && page <= Calls - 1, "The first catalogue request must be page zero.");
            return handler(page, (int)body["pageSize"]!, token);
        }
    }
}
