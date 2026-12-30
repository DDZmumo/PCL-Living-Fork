// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using PCL;
using PCLCS.Applications;

namespace PCLLF.Native.Facade.Tests;

internal static class TerracottaLobbyChecks
{
    private const string RoomCode = "U/YNZE-U61D-2206-HXRG";

    internal static void Run(FixtureEnvironment environment)
    {
        var session = LauncherApplicationServices.Session.Multiplayer;
        Native.Check(ReferenceEquals(session, classic::PCL.LauncherApplicationServices.Session.Multiplayer),
            "The two shells were not bound to one Terracotta session.");
        using var fake = new ApiFixture();
        const string player = "测试 A&B";
        Succeeded(session.EnableAsync(fake.ConnectAsync));
        try
        {
            fake.Next = new TerracottaRoom("host-ok", 2, RoomCode, null, null, []);
            Succeeded(session.CreateAsync(player));
            Native.Check(session.ReadSnapshot() is { IsHost: true, ShareValue: RoomCode },
                "The upstream room identifier was not preserved in lobby state.");
            fake.Next = new TerracottaRoom("waiting", 3, null, null, null, null);
            Succeeded(session.LeaveAsync());
            fake.RejectJoin = true;
            Native.Check(session.JoinAsync("invalid", null).GetAwaiter().GetResult() == TerracottaResult.Failed &&
                session.ReadSnapshot().Failure is { Operation: TerracottaOperation.Join },
                "The upstream rejection did not reach the launcher.");
            fake.RejectJoin = false;
            fake.Next = new TerracottaRoom("guest-ok", 4, RoomCode, "127.0.0.1", null, null);
            Succeeded(session.JoinAsync(RoomCode, player));
            Native.Check(fake.Routes.Where(route => route != "/state").SequenceEqual(new[] {
                "/state/scanning?player=" + Uri.EscapeDataString(player), "/state/ide", "/state/guesting?room=invalid",
                "/state/guesting?room=" + Uri.EscapeDataString(RoomCode) + "&player=" + Uri.EscapeDataString(player)
            }), "The launcher altered the upstream join code or protocol routes.");
            CheckClassicSession(session, fake);
            Native.Check(session.ReadSnapshot().ShareValue == "127.0.0.1" && fake.Starts == 1 &&
                !fake.Routes.Any(route => route.StartsWith("/panic", StringComparison.Ordinal)),
                "Closing the old shell stopped or restarted an active room.");
        }
        finally { Succeeded(session.DisableAsync()); }
        Native.Check(fake.Routes.Count(route => route == "/panic?peaceful=true") == 1,
            "Explicit disable did not stop the one helper exactly once.");

        CheckDiagnostics();
        CheckUpdateCatalogue();
        CheckReleaseReceipt(Path.Combine(environment.Data, "terracotta-receipt"));
        string? components = Environment.GetEnvironmentVariable("PCLLF_TERRACOTTA_TEST_COMPONENTS");
        if (!string.IsNullOrWhiteSpace(components)) CheckUpstream(environment.Data, components);
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS Terracotta lobby IPC contract: standard U/ room codes, escaped names, state mapping, host and exit commands; " +
            "update catalogue accepts only digested project assets and a tampered release receipt falls back to the bundled release.");
    }

    private static void Succeeded(Task<TerracottaResult> task) =>
        Native.Check(task.GetAwaiter().GetResult() == TerracottaResult.Succeeded, "Terracotta operation failed.");

    private static void CheckClassicSession(MultiplayerSession session, ApiFixture fake)
    {
        ShellSwitchMemoryChecks.CheckClassicRelease(false, window => {
            using var controller = new classic::PCL.TerracottaLobbyController(window);
            using var view = new classic::PCL.ClassicTerracottaLobbyView(controller);
            controller.BeginObserving();
            controller.BeginObserving();
            var diagnostics = (classic::PCL.TerracottaDiagnosticPanel)Native.Get(view, "_diagnostics")!;
            var button = (classic::PCL.MyButton)Native.Get(diagnostics, "_action")!;
            Native.Call(view.GetType(), "Refresh", view);
            Native.Check(button.Text == "检测游戏端口" && !controller.IsDiagnosing && controller.ShareValue == "127.0.0.1",
                "The classic lobby did not recover the active guest session.");
            controller.EndObserving();
            fake.Next = new TerracottaRoom("waiting", 5, null, null, null, null);
            Succeeded(session.LeaveAsync());
            VisualAssetChecks.Drain();
            Native.Check(controller.ShareValue == "127.0.0.1", "A retired view processed a room callback.");
            controller.BeginObserving();
            Native.Call(view.GetType(), "Refresh", view);
            Native.Check(button.Text == "开始检测" && !controller.IsDiagnosing && controller.Diagnosis is null,
                "Classic lobby did not make preflight explicitly opt-in.");
            Native.Set(controller, "<Diagnosis>k__BackingField", classic::PCL.TerracottaDiagnostics.Evaluate(true, true, true,
                classic::PCL.TerracottaDiagnostics.Mapping.Stable, [true, true, true], classic::PCL.TerracottaDiagnostics.Filtering.PortLikely));
            diagnostics.Refresh(controller);
            CheckLayout((System.Windows.Controls.Panel)diagnostics.Parent, diagnostics, "classic");
            fake.Next = new TerracottaRoom("guest-ok", 6, RoomCode, "127.0.0.1", null, null);
            Succeeded(session.JoinAsync(RoomCode, "fixture"));
            VisualAssetChecks.Drain();
            Native.Call(view.GetType(), "Refresh", view);
            Native.Check(button.Text == "检测游戏端口" && !controller.IsDiagnosing && controller.Diagnosis is null,
                "Classic lobby did not switch to game verification.");
        });
    }

    internal static void CheckLayout(System.Windows.Controls.Panel split, System.Windows.FrameworkElement diagnostics, string name)
    {
        var room = (System.Windows.FrameworkElement)split.Children[0];
        foreach (int width in new[] { 850, 410, 650 }) {
            split.Measure(new System.Windows.Size(width, double.PositiveInfinity));
            split.Arrange(new System.Windows.Rect(0, 0, width, split.DesiredSize.Height));
            var bounds = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(diagnostics);
            var left = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(room);
            Native.Check(bounds.Right <= width + .1 && (width == 410 ? bounds.Top > left.Bottom : bounds.Left > left.Right),
                $"Unexpected {name} lobby layout at {width} DIP.");
            if (Environment.GetEnvironmentVariable("PCLLF_DIAGNOSTIC_PREVIEW") is { Length: > 0 } dir) {
                var boundsToDraw = new System.Windows.Rect(0, 0, width, split.ActualHeight);
                var surface = new System.Windows.Media.DrawingVisual();
                using (var drawing = surface.RenderOpen()) {
                    drawing.DrawRectangle(name == "classic" ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.SlateGray, null, boundsToDraw);
                    drawing.DrawRectangle(new System.Windows.Media.VisualBrush(split) { AutoLayoutContent = false,
                        Viewbox = boundsToDraw, ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute }, null, boundsToDraw);
                }
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, (int)Math.Ceiling(split.ActualHeight), 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(surface);
                VisualAssetChecks.Save(bitmap, Path.Combine(dir, $"{name}-{width}.png"));
            }
        }
        split.InvalidateMeasure();
        split.UpdateLayout();
    }

    private static void CheckDiagnostics()
    {
        var starting = JsonSerializer.Deserialize<TerracottaRoom>("""{"state":"guest-starting","index":3,"difficulty":"TOUGH"}""")!;
        Native.Check(starting.Difficulty == "TOUGH" && TerracottaLobbyController.DifficultyText(starting.Difficulty) == "较困难" &&
            TerracottaLobbyController.DifficultyText(null) == TerracottaLobbyController.DifficultyText("FUTURE"), "Guest difficulty was not read safely.");
        Native.Check(TerracottaDiagnostics.GamePort("127.0.0.1") == 25565 &&
            TerracottaDiagnostics.GamePort("127.0.0.1:34567") == 34567 &&
            new[] { "localhost:1234", "127.0.0.1:0", "127.0.0.1:65536", "127.0.0.1:80/path", "192.0.2.1:1234" }
                .All(value => TerracottaDiagnostics.GamePort(value) is null), "Game check accepted an untrusted destination.");
        var server = new STUN.Server.StunServer();
        var mapped = IPEndPoint.Parse("192.0.2.1:4352");
        var endpoint = IPEndPoint.Parse("192.0.2.2:3478");
        var other = IPEndPoint.Parse("192.0.2.3:3479");
        var local = IPEndPoint.Parse("10.0.0.1:12345");
        foreach (var (expected, number) in new[] { (STUN.Enums.NatType.FullCone, 1), (STUN.Enums.NatType.RestrictedCone, 2),
            (STUN.Enums.NatType.PortRestrictedCone, 3), (STUN.Enums.NatType.Symmetric, 4) }) {
            var session = new STUN.Client.Stun3489NatTypeDiscovery(endpoint);
            for (int step = 0; session.Request is { } request && step < 6; step++) {
                var translated = expected == STUN.Enums.NatType.Symmetric && request.SendTo.Equals(other)
                    ? new IPEndPoint(mapped.Address, mapped.Port + 1) : mapped;
                var reply = server.Handle(request.Message, translated, request.SendTo,
                    request.SendTo.Equals(other) ? endpoint : other)!;
                if (step == 1 && expected != STUN.Enums.NatType.FullCone ||
                    step == 3 && expected == STUN.Enums.NatType.PortRestrictedCone) session.HandleTimeout();
                else session.Receive(reply.Message, reply.SendFrom, local);
            }
            Native.Check(session.Result.NatType == expected && TerracottaDiagnostics.Classify(expected).Item1 != TerracottaDiagnostics.Mapping.Unknown,
                "NatTypeTester classification failed for " + expected + ": " + session.Result.NatType);
            var (mode, filtering) = TerracottaDiagnostics.Classify(session.Result.NatType);
            var result = TerracottaDiagnostics.Evaluate(true, true, true, mode, [true, true, true], filtering);
            Native.Check(result.Checks.Single(x => x.Label == "NAT 类型").Value.StartsWith($"NAT{number} · ", StringComparison.Ordinal),
                $"Missing NAT{number} for {expected}.");
        }
        Native.Check(!TerracottaDiagnostics.AllowDestination(endpoint, IPEndPoint.Parse("127.0.0.1:3478")) &&
            !TerracottaDiagnostics.AllowDestination(endpoint, IPEndPoint.Parse("10.0.0.1:3479")) &&
            !TerracottaDiagnostics.AllowDestination(endpoint, IPEndPoint.Parse("192.0.2.3:80")), "Untrusted alternate destination.");
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
        using (var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        using (var primary = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        using (var alternate = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0))) {
            var origin = (IPEndPoint)primary.Client.LocalEndPoint!;
            var secondary = (IPEndPoint)alternate.Client.LocalEndPoint!;
            foreach (bool honorsChange in new[] { true, false }) {
                var session = new STUN.Client.Stun5389NatBehaviorDiscovery(origin, STUN.Client.StunTest.Filtering);
                var probe = TerracottaDiagnostics.RunDiscoveryAsync(client, origin, session, limit.Token);
                for (int step = 0; step < 2; step++) {
                    var datagram = primary.ReceiveAsync(limit.Token).AsTask().GetAwaiter().GetResult();
                    if (!STUN.Messages.StunMessage.TryParse(datagram.Buffer, out var packet))
                        throw new InvalidOperationException("Invalid STUN request.");
                    var reply = server.Handle(packet, mapped, origin, secondary)!;
                    var target = step == 1 && honorsChange ? alternate : primary;
                    if (step == 0) target.Send(new byte[5], 5, datagram.RemoteEndPoint);
                    target.Send(reply.Message.Bytes.Span, datagram.RemoteEndPoint);
                }
                var result = probe.GetAwaiter().GetResult();
                Native.Check(mapped.Equals(result.PublicEndPoint) && result.FilteringBehavior == (honorsChange
                    ? STUN.Enums.FilteringBehavior.EndpointIndependent : STUN.Enums.FilteringBehavior.UnsupportedServer),
                    "Filtering test did not verify the reply endpoint.");
            }
        }
        NetworkDiagnosis Assess(TerracottaDiagnostics.Mapping mapping) =>
            TerracottaDiagnostics.Evaluate(true, false, false, mapping, [true, false, true]);
        Native.Check(!Assess(TerracottaDiagnostics.Mapping.Stable).Checks.Single(x => x.Label == "NAT 类型").Value.StartsWith("NAT", StringComparison.Ordinal),
            "Stable mapping alone cannot determine a NAT number.");
        Native.Check(Assess(TerracottaDiagnostics.Mapping.Variable).Title == "直连可能困难" &&
            Assess(TerracottaDiagnostics.Mapping.Stable).Title == "直连条件良好" &&
            Assess(TerracottaDiagnostics.Mapping.OneReply).Title == "暂无法判断" &&
            Assess(TerracottaDiagnostics.Mapping.Unknown).Title == "暂无法判断", "Reachability assessment overclaimed the available evidence.");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try {
            TerracottaDiagnostics.AssessAsync(canceled.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("Canceled diagnosis ran.");
        } catch (OperationCanceledException) { }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string address = listener.LocalEndpoint.ToString()!;
        foreach (bool valid in new[] { true, false }) {
            var check = TerracottaDiagnostics.CheckGameAsync(address, timeout.Token);
            using var peer = listener.AcceptTcpClientAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
            var stream = peer.GetStream();
            byte[] query = new byte[22];
            stream.ReadExactly(query);
            Native.Check(query[0] == 19 && query[19] == 1 && query[20] == 1 && query[21] == 0, "Expected only a status query.");
            byte[] json = Encoding.UTF8.GetBytes(valid ? """{"version":{"name":"fixture","protocol":765}}""" : "{}");
            stream.Write([(byte)(json.Length + 2), 0, (byte)json.Length, ..json]);
            Native.Check((check.GetAwaiter().GetResult().Title == "游戏端口可达") == valid, "A listening socket was mistaken for a Minecraft response.");
        }
        using (var stop = new CancellationTokenSource()) {
            var check = TerracottaDiagnostics.CheckGameAsync(address, stop.Token);
            using var peer = listener.AcceptTcpClientAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
            stop.Cancel();
            try { check.GetAwaiter().GetResult(); throw new InvalidOperationException("Canceled game check completed."); }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS Terracotta network assessment, STUN binding, guest difficulty, local game status and cancellation.");
    }

    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static string ReleaseJson(string tag = "v0.5.0", string? digest = Digest, string? url = null, long size = 9000000, string? name = null)
    {
        name ??= $"terracotta-{tag.TrimStart('v')}-windows-x86_64-pkg.tar.gz";
        url ??= $"https://github.com/burningtnt/Terracotta/releases/download/{tag}/{name}";
        var asset = new Dictionary<string, object?> { ["name"] = name, ["size"] = size, ["browser_download_url"] = url };
        if (digest is not null) asset["digest"] = digest;
        return JsonSerializer.Serialize(new Dictionary<string, object?> {
            ["tag_name"] = tag, ["published_at"] = "2026-10-01T08:00:00Z", ["body"] = "## 更新\n- 修复连接",
            ["html_url"] = "https://github.com/burningtnt/Terracotta/releases/tag/" + tag, ["assets"] = new[] { asset }
        });
    }

    private static object Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return Native.Call(Native.Type("PCL.TerracottaUpdates"), "Parse", null, document.RootElement, "x86_64")!;
    }

    private static object? Get(object value, string name) => Native.Property(value.GetType(), name).GetValue(value);

    private static void CheckUpdateCatalogue()
    {
        object accepted = Parse(ReleaseJson());
        object? package = Get(accepted, "Package");
        Native.Check(package is not null && Get(package, "Version") as string == "0.5.0" &&
            Get(package, "ArchiveHash") as string == Digest[7..].ToUpperInvariant() && (long)Get(package, "Size")! == 9000000 &&
            Get(package, "ExecutableHash") is null && (bool)Native.Call(accepted.GetType(), "IsNewerThan", accepted, "0.4.2")!,
            "A digested upstream release for this machine was not offered for installation.");
        foreach ((string json, string reason) in new[] {
            (ReleaseJson(digest: null), "missing digest"),
            (ReleaseJson(digest: "sha1:0123"), "non-SHA-256 digest"),
            (ReleaseJson(url: "https://example.com/terracotta-0.5.0-windows-x86_64-pkg.tar.gz"), "foreign download host"),
            (ReleaseJson(name: "terracotta-0.5.0-windows-x86_64.exe"), "unexpected asset name"),
            (ReleaseJson(size: 512L * 1024 * 1024), "oversized archive")
        })
            Native.Check(Get(Parse(json), "Package") is null && Get(Parse(json), "Unavailable") is string { Length: > 0 },
                "An upstream release with a " + reason + " was offered for installation.");
        try {
            Parse(ReleaseJson(tag: "latest"));
            throw new InvalidOperationException("An unversioned upstream tag was accepted.");
        } catch (InvalidDataException) { }
        Native.Check(!(bool)Native.Call(accepted.GetType(), "IsNewerThan", accepted, "0.10.0")!,
            "Upstream versions were compared as text instead of numerically.");
    }

    private static void CheckReleaseReceipt(string root)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64) return;
        Type component = Native.Type("PCL.TerracottaComponent");
        string Selected() => (string)Get(Native.Call(component, "Selected", null, root)!, "Version")!;
        Directory.CreateDirectory(root);
        string receipt = Path.Combine(root, "selected.json");
        string hash = new('A', 64);
        object Receipt(string source) => new Dictionary<string, object> {
            ["version"] = "0.5.0", ["architecture"] = "x86_64", ["size"] = 9000000, ["source"] = source,
            ["archiveHash"] = hash, ["executableHash"] = hash, ["runtimeHash"] = hash
        };
        try {
            Native.Check(Selected() == "0.4.2", "Without a receipt the bundled release was not selected.");
            File.WriteAllText(receipt, JsonSerializer.Serialize(Receipt(
                "https://github.com/burningtnt/Terracotta/releases/download/v0.5.0/terracotta-0.5.0-windows-x86_64-pkg.tar.gz")));
            Native.Check(Selected() == "0.5.0", "A valid release receipt did not select the installed release.");
            File.WriteAllText(receipt, JsonSerializer.Serialize(Receipt("https://example.com/terracotta-0.5.0-windows-x86_64-pkg.tar.gz")));
            Native.Check(Selected() == "0.4.2", "A receipt pointing at a foreign host was trusted.");
            File.WriteAllText(receipt, "{ not json");
            Native.Check(Selected() == "0.4.2", "A malformed receipt did not fall back to the bundled release.");
        } finally {
            File.Delete(receipt);
        }
    }

    private static void CheckUpstream(string fixtureRoot, string components)
    {
        string root = Path.Combine(fixtureRoot, "terracotta");
        string architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";
        string installed = Path.Combine(root, "0.4.2-" + architecture);
        if (components != "download")
        {
            Directory.CreateDirectory(installed);
            foreach (string file in new[] { $"terracotta-0.4.2-windows-{architecture}.exe", "VCRUNTIME140.DLL" })
                File.Copy(Path.Combine(components, file), Path.Combine(installed, file));
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(48));
        var session = LauncherApplicationServices.Session.Multiplayer;
        Succeeded(session.EnableAsync(token => TerracottaComponent.ConnectAsync(root, token), timeout.Token));
        try {
            Native.Check(session.ReadSnapshot().Room?.State == "waiting", "The real helper did not enter the lobby.");
            Succeeded(session.CreateAsync("PCLLF fixture", timeout.Token));
            Native.Check(session.ReadSnapshot().Room?.State == "host-scanning", "The real helper did not start the LAN scan.");
            Succeeded(session.LeaveAsync(timeout.Token));
            Native.Check(session.ReadSnapshot().Room?.State == "waiting", "The real helper did not return to the lobby.");
            Native.Check(File.Exists(Path.Combine(root, "data", "terracotta", "terracotta.lock")),
                "The real helper shared the system Terracotta runtime directory.");
        } finally {
            Succeeded(session.DisableAsync());
        }
        string unrelated = Path.Combine(installed, "keep.txt");
        File.WriteAllText(unrelated, "not a component file");
        Type component = Native.Type("PCL.TerracottaComponent");
        Complete(Native.Call(component, "UninstallAsync", null, root, timeout.Token));
        Native.Check(!(bool)Native.Call(component, "HasCachedComponent", null, root)! && File.Exists(unrelated) &&
            !File.Exists(Path.Combine(installed, "VCRUNTIME140.DLL")),
            "Uninstall did not remove exactly the installed component files.");
        CheckDownloadCancellation(component, Path.Combine(fixtureRoot, "terracotta-cancel"));
        Console.WriteLine("PASS real unmodified Terracotta v0.4.2: verified component, isolated process, host scan, task cancellation and uninstall.");
    }

    private static void CheckDownloadCancellation(Type component, string root)
    {
        ModLoader.LoaderCombo<int>? queued = null;
        Func<ModLoader.LoaderCombo<int>, CancellationToken, Task> register = (task, _) => {
            queued = task;
            task.Start(1);
            ModLoader.LoaderTaskbarAdd(task);
            task.Cancel();
            return Task.CompletedTask;
        };
        try
        {
            Complete(Native.Call(component, "EnsureAsync", null, root, CancellationToken.None, register));
            throw new InvalidOperationException("Canceling the component download completed the install.");
        }
        catch (OperationCanceledException)
        {
            Native.Check(queued is { State: ModBase.LoadState.Canceled } && ModLoader.LoaderTaskbar.Contains(queued) &&
                !Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any(),
                "The canceled Terracotta task lost its task-manager entry or left component files behind.");
        }
    }

    private static void Complete(object? value) => ((Task)value!).GetAwaiter().GetResult();

    internal sealed class ApiFixture : HttpMessageHandler
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Routes = new();
        internal volatile TerracottaRoom Room = new("waiting", 1, null, null, null, null);
        internal TerracottaRoom? Next;
        internal int Starts;
        internal bool RejectJoin { get; set; }

        internal Task<TerracottaConnection> ConnectAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Starts);
            return Task.FromResult(new TerracottaConnection(new HttpClient(this, disposeHandler: false) {
                BaseAddress = new Uri("http://127.0.0.1:23456/")
            }));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            Native.Check(request.Method == HttpMethod.Get && uri.Host == "127.0.0.1", "Terracotta commands escaped the loopback IPC endpoint.");
            Routes.Enqueue(uri.PathAndQuery);
            if (uri.AbsolutePath != "/state" && Interlocked.Exchange(ref Next, null) is { } next) Room = next;
            var response = new HttpResponseMessage(RejectJoin && uri.AbsolutePath == "/state/guesting"
                ? HttpStatusCode.BadRequest : HttpStatusCode.OK);
            if (uri.AbsolutePath == "/state") response.Content = new StringContent(JsonSerializer.Serialize(Room));
            return Task.FromResult(response);
        }
    }
}
