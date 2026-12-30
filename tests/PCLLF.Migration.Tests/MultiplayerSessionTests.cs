// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PCLCS.Applications;
using JsonSerializer = System.Text.Json.JsonSerializer;

internal static class MultiplayerSessionTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("Terracotta has one helper across overlapping subscribers, a single command gate and escaped IPC",
            () => Sharing().GetAwaiter().GetResult());
        yield return ("Terracotta rejects stale reads and invalid commands and recovers from connection loss",
            () => Recovery().GetAwaiter().GetResult());
        yield return ("Terracotta drains failed startup and ignores late completion after cancellation and shutdown",
            () => Cancellation().GetAwaiter().GetResult());
        yield return ("Terracotta component changes are exclusive and final exit preserves only live game rooms",
            () => ExitPolicy().GetAwaiter().GetResult());
        yield return ("Terracotta cleans up real isolated child processes on startup failure, cancellation and stop",
            () => Processes().GetAwaiter().GetResult());
    }

    private static void Check(bool result, string message) {
        if (!result) throw new InvalidOperationException(message);
    }

    private static async Task Succeeded(Task<TerracottaResult> command) {
        var result = await command;
        Check(result == TerracottaResult.Succeeded, "Unexpected Terracotta result: " + result);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TerracottaRoom Room(string state, long index) => new(state, index, null, null, null, null);

    private sealed class Helper : HttpMessageHandler {
        public readonly ConcurrentQueue<string> Routes = new();
        public int Starts, Disposals;
        public int Stops => Routes.Count(route => route == "/panic?peaceful=true");
        public volatile TerracottaRoom State = Room("waiting", 1);
        public Func<string, Task<HttpResponseMessage>?>? Override;
        public Task<TerracottaConnection> Start(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Starts);
            return Task.FromResult(new TerracottaConnection(new HttpClient(this) {
                BaseAddress = new Uri("http://127.0.0.1:28437/")
            }));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            string path = request.RequestUri!.PathAndQuery;
            Check(request.RequestUri.Host == "127.0.0.1" && request.Method == HttpMethod.Get, "Nonlocal IPC.");
            Routes.Enqueue(path);
            return Override?.Invoke(path) ?? Task.FromResult(path == "/state" ? Reply(State) : new HttpResponseMessage());
        }

        public static HttpResponseMessage Reply(TerracottaRoom room) => new() {
            Content = new StringContent(JsonSerializer.Serialize(room))
        };

        protected override void Dispose(bool disposing) {
            if (disposing) Interlocked.Increment(ref Disposals);
            base.Dispose(disposing);
        }
    }

    private static async Task Sharing() {
        var launcher = new LauncherSession();
        var session = launcher.Multiplayer;
        var helper = new Helper();
        int retired = 0, live = 0;
        void Before() => Interlocked.Increment(ref retired);
        void After() => Interlocked.Increment(ref live);
        session.Changed += Before;
        var entered = Signal();
        var release = Signal();
        async Task<TerracottaConnection> Start(CancellationToken token) {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return await helper.Start(token);
        }
        var first = session.EnableAsync(Start);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            session.Changed += After;
            session.Changed -= Before;
            Check(ReferenceEquals(launcher.Multiplayer, session) && retired == 1 &&
                session.ReadSnapshot().Operation == TerracottaOperation.Enable, "Lost a pending startup.");
            var others = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => session.EnableAsync(Start))))
                .WaitAsync(TimeSpan.FromSeconds(5));
            Check(others.All(value => value == TerracottaResult.Rejected), "Another shell restarted the helper.");
            release.SetResult();
            await Succeeded(first);
            Check(live == 1 && retired == 1 && helper.Starts == 1 &&
                await session.EnableAsync(Start) == TerracottaResult.Rejected && helper.Stops == 0, "Double start or stale callback.");
            const string code = "U/YNZE-U61D-2206-HXRG", player = "测试 A&B";
            helper.Override = path => {
                if (path.StartsWith("/state/guesting?")) helper.State = Room("guest-starting", 2) with { Difficulty = "TOUGH" };
                if (path == "/state/ide") helper.State = Room("waiting", 4);
                if (path.StartsWith("/state/scanning?")) helper.State = Room("host-ok", 5) with {
                    Code = code, Players = [new TerracottaPlayer(player, "fixture", "HOST")]
                };
                return null;
            };
            await Succeeded(session.JoinAsync(" " + code + " ", player));
            Check(session.ReadSnapshot().Difficulty == "TOUGH" && !session.ReadSnapshot().CanChangeComponent,
                "Guest negotiation did not survive the handoff.");
            session.Changed -= After;
            int count = live;
            helper.State = Room("guest-ok", 3) with { Address = "127.0.0.1:25565" };
            // The room must progress even during the gap between the two views.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (session.ReadSnapshot().Room?.Index == 2) await Task.Delay(15, deadline.Token);
            Check(live == count && retired == 1 && session.ReadSnapshot() is
                { HasActiveRoom: true, Difficulty: "TOUGH", ShareValue: "127.0.0.1:25565" }, "Detached observer or lost guest state.");
            await Succeeded(session.LeaveAsync());
            Check(session.ReadSnapshot().Difficulty is null, "Lobby retained old guest difficulty.");
            await Succeeded(session.CreateAsync(player));
            Check(session.ReadSnapshot() is { IsHost: true, ShareValue: code, Room.Players: [{ Name: player }] },
                "Host details not published.");
            Check(helper.Routes.Where(route => route != "/state").SequenceEqual([
                "/state/guesting?room=" + Uri.EscapeDataString(code) + "&player=" + Uri.EscapeDataString(player),
                "/state/ide", "/state/scanning?player=" + Uri.EscapeDataString(player)
            ]), "Room or player altered in transit.");
        } finally {
            release.TrySetResult();
            await session.ShutdownAsync(false);
        }
        Check(helper.Stops == 1 && helper.Disposals == 1, "Final shutdown did not release exactly once.");
    }

    private static async Task Recovery() {
        var session = new LauncherSession().Multiplayer;
        var helper = new Helper();
        var entered = Signal();
        var late = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            await Succeeded(session.EnableAsync(helper.Start));
            Check(await session.JoinAsync("  ", null) == TerracottaResult.Failed &&
                !helper.Routes.Any(route => route.Contains("guesting")), "Empty room sent upstream.");
            helper.Override = path => path.StartsWith("/state/guesting?")
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)) : null;
            Check(await session.JoinAsync("U/invalid", null) == TerracottaResult.Failed &&
                session.ReadSnapshot().Failure is { Operation: TerracottaOperation.Join } && session.ReadSnapshot().IsIdle,
                "Join rejected without a recoverable error.");
            helper.Override = path => {
                if (path == "/state" && entered.TrySetResult()) return late.Task;
                if (path == "/state/scanning") helper.State = Room("host-scanning", 2);
                return null;
            };
            var poll = session.RefreshAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Succeeded(session.CreateAsync(null));
            late.SetResult(Helper.Reply(Room("exception", 999)));
            await poll;
            Check(session.ReadSnapshot() is { Room.State: "host-scanning", Failure: null }, "Stale poll defeated a newer command.");
            helper.State = Room("waiting", 1);
            await session.RefreshAsync();
            Check(session.ReadSnapshot().IsHost, "Session regressed to an older index.");
            helper.Override = path => path == "/state" ? Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")) : null;
            for (int i = 0; i < 5; ++i) await session.RefreshAsync();
            Check(helper.Stops == 1 && helper.Disposals == 1 && session.ReadSnapshot() is
                { Room: null, Failure.Operation: TerracottaOperation.Disable }, "Connection loss did not reap the helper.");
            var next = new Helper();
            await Succeeded(session.EnableAsync(next.Start));
            Check(session.ReadSnapshot() is { Room.Index: 1, Failure: null }, "Fresh helper inherited the previous index or error.");
            var detached = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            next.Override = path => path == "/state" ? detached.Task : null;
            var oldRead = session.RefreshAsync();
            try {
                await Succeeded(session.DisableAsync());
                var replacement = new Helper { State = Room("guest-connecting", 1) };
                await Succeeded(session.EnableAsync(replacement.Start));
                detached.SetResult(Helper.Reply(Room("host-ok", 999)));
                await oldRead;
                Check(session.ReadSnapshot().Room?.State == "guest-connecting" && next.Disposals == 1,
                    "Late helper response replaced the new connection.");
            } finally { detached.TrySetCanceled(); }
        } finally {
            late.TrySetCanceled();
            await session.ShutdownAsync(false);
        }
    }

    private static async Task Cancellation() {
        var session = new LauncherSession().Multiplayer;
        var broken = new Helper { Override = path => path == "/state"
            ? Task.FromResult(new HttpResponseMessage { Content = new StringContent("{}") }) : null };
        Check(await session.EnableAsync(broken.Start) == TerracottaResult.Failed && broken.Stops == 1 &&
            broken.Disposals == 1 && session.ReadSnapshot().Room is null, "Malformed startup retained the process.");
        foreach (bool shutdown in new[] { false, true }) {
            using var cancel = new CancellationTokenSource();
            var entered = Signal();
            var release = Signal();
            var helper = new Helper();
            var startup = session.EnableAsync(async _ => {
                entered.SetResult();
                await release.Task; // Simulate a provider completing after its cancellation was requested.
                return await helper.Start(default);
            }, cancel.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task? finish = shutdown ? session.ShutdownAsync(true) : null;
            if (!shutdown) cancel.Cancel();
            Check(finish is not { IsCompleted: true }, "Shutdown did not drain an in-flight start.");
            release.SetResult();
            Check(await startup == TerracottaResult.Canceled, "A late result was accepted.");
            if (finish is not null) await finish.WaitAsync(TimeSpan.FromSeconds(5));
            Check(helper.Stops == 1 && helper.Disposals == 1 && session.ReadSnapshot().Room is null,
                "Late helper leaked after cancellation.");
        }
        Check(await session.EnableAsync(broken.Start) == TerracottaResult.Rejected && broken.Starts == 1,
            "Shutdown let a new helper start.");

        var owner = new LauncherSession().Multiplayer;
        var late = new Helper();
        var armed = Signal();
        var canceled = Signal();
        var work = owner.EnableAsync(async token => {
            using var registration = token.Register(() => {
                canceled.SetResult();
                throw new IOException("installer cancellation failed");
            });
            armed.SetResult();
            await canceled.Task;
            return await late.Start(default);
        });
        await armed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await owner.ShutdownAsync(false).WaitAsync(TimeSpan.FromSeconds(5));
        Check(await work == TerracottaResult.Canceled && late.Stops == 1 && late.Disposals == 1,
            "A failed cancellation callback prevented process cleanup.");
    }

    private static async Task ExitPolicy() {
        foreach (string state in new[] { "host-scanning", "host-starting", "host-ok", "guest-connecting",
            "guest-starting", "guest-ok", "waiting", "exception" }) {
            var session = new LauncherSession().Multiplayer;
            var helper = new Helper { State = Room(state, 1) };
            await Succeeded(session.EnableAsync(helper.Start));
            bool keep = state is not ("waiting" or "exception");
            if (keep) {
                Check(await session.ChangeComponentAsync(TerracottaOperation.Repair, _ => Task.CompletedTask)
                    == TerracottaResult.Rejected, "Repair stopped a live room.");
                Check(await session.ChangeComponentAsync(TerracottaOperation.Uninstall, _ => Task.CompletedTask)
                    == TerracottaResult.Rejected, "Silent uninstall stopped a live room.");
            }
            var finish = session.ShutdownAsync(true);
            Check(ReferenceEquals(finish, session.ShutdownAsync(false)), "Two shutdown owners.");
            await finish;
            Check(helper.Stops == (keep ? 0 : 1) && helper.Disposals == 1, "Incorrect exit policy for " + state);
        }
        var owner = new LauncherSession().Multiplayer;
        var component = new Helper { State = Room("host-ok", 3) };
        await Succeeded(owner.EnableAsync(component.Start));
        var entered = Signal();
        var release = Signal();
        var change = owner.ChangeComponentAsync(TerracottaOperation.Uninstall, async token => {
            entered.SetResult();
            await release.Task.WaitAsync(token);
        }, leaveRoom: true);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(component.Stops == 1 && await owner.EnableAsync(component.Start) == TerracottaResult.Rejected,
                "Startup overlapped a component mutation.");
            release.SetResult();
            await Succeeded(change);
        } finally {
            release.TrySetResult();
            await owner.ShutdownAsync(false);
        }
    }

    private static async Task Processes() {
        foreach (string mode in new[] { "cancel", "wrong-version", "stop", "stubborn", "keep" }) {
            var root = Directory.CreateTempSubdirectory("lf-terracotta-");
            var session = new LauncherSession().Multiplayer;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string runtime = Path.Combine(root.FullName, "data");
            string pid = Path.Combine(runtime, "fixture.pid");
            Process? child = null;
            try {
                var start = Program.CreateChildStartInfo(["--terracotta-child", mode]);
                var enable = session.EnableAsync(token => TerracottaConnection.StartAsync(root.FullName, start,
                    "0.4.2", token, OperatingSystem.IsWindows() ? new PCLCS.Platform.WindowsLauncherPlatform() : null), deadline.Token);
                while (!File.Exists(pid) && !enable.IsCompleted) await Task.Delay(20, deadline.Token);
                Check(File.Exists(pid), "Child never started: " + session.ReadSnapshot().Failure?.Message);
                // Capture the handle while this exact fixture is still waiting for us to proceed.
                child = Process.GetProcessById(int.Parse(File.ReadAllText(pid)));
                Check(!child.HasExited, "Child terminated before startup.");
                if (mode == "cancel") deadline.Cancel();
                else File.WriteAllText(Path.Combine(runtime, "ready"), mode);
                var result = await enable;
                Check(result == (mode == "cancel" ? TerracottaResult.Canceled :
                    mode == "wrong-version" ? TerracottaResult.Failed : TerracottaResult.Succeeded),
                    "Unexpected child startup for " + mode + ": " + session.ReadSnapshot().Failure?.Message);
                if (result == TerracottaResult.Succeeded) Check(!child.HasExited, "Missing live helper.");
                await session.ShutdownAsync(mode == "keep");
                Check(!Directory.EnumerateFiles(runtime, "*.json").Any(), "A handshake survived startup.");
                Check(child.HasExited == (mode != "keep"), "Incorrect helper lifetime for " + mode);
                Check(File.Exists(Path.Combine(runtime, "stop")) == (mode is "stop" or "stubborn"),
                    "Incorrect graceful shutdown for " + mode);
            } finally {
                await session.ShutdownAsync(false);
                if (child is { HasExited: false }) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); }
                child?.Dispose();
                root.Delete(true);
            }
        }
    }

    internal static async Task<int> Child(string mode, string handshake) {
        string runtime = Path.GetDirectoryName(handshake)!;
        if (Environment.GetEnvironmentVariable("TEMP") != runtime || Environment.GetEnvironmentVariable("TMP") != runtime) return 3;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await File.WriteAllTextAsync(Path.Combine(runtime, "pid.tmp"), Environment.ProcessId.ToString());
        File.Move(Path.Combine(runtime, "pid.tmp"), Path.Combine(runtime, "fixture.pid"));
        while (!File.Exists(Path.Combine(runtime, "ready"))) await Task.Delay(10, lifetime.Token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await File.WriteAllTextAsync(handshake + ".tmp", JsonSerializer.Serialize(new { port = ((IPEndPoint)listener.LocalEndpoint).Port }));
        File.Move(handshake + ".tmp", handshake);
        while (!lifetime.IsCancellationRequested) {
            using var peer = await listener.AcceptTcpClientAsync(lifetime.Token);
            var stream = peer.GetStream();
            using var reader = new StreamReader(stream);
            string route = (await reader.ReadLineAsync(lifetime.Token))!.Split(' ')[1];
            while (await reader.ReadLineAsync(lifetime.Token) is { Length: > 0 }) { }
            bool stop = route == "/panic?peaceful=true";
            if (stop) await File.WriteAllTextAsync(Path.Combine(runtime, "stop"), route);
            string json = route switch {
                "/meta" => JsonSerializer.Serialize(new { version = mode == "wrong-version" ? "0.0.0" : "v0.4.2" }),
                "/state" => JsonSerializer.Serialize(Room("host-ok", 1)),
                _ => "{}"
            };
            var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: " +
                Encoding.ASCII.GetByteCount(json) + "\r\n\r\n" + json);
            await stream.WriteAsync(response, lifetime.Token);
            if (stop && mode != "stubborn") return 0;
        }
        return 2;
    }
}
