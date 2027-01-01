// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;
using Diagnostics = PCL.TerracottaDiagnostics;

namespace PCLLF.Modern.Tests;

public sealed class DesktopMultiplayerTests
{
    [Fact]
    public async Task UnsupportedRoomCannotEnqueueOrStart()
    {
        var room = new DesktopTerracotta(null);
        Assert.False(room.Supported);
        Assert.False(room.Cached);
        Assert.Equal(ComponentHealth.Unsupported, await room.VerifyAsync(default));
        Assert.Throws<PlatformNotSupportedException>(() => room.ComponentJob(new LauncherSession().Multiplayer));
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => room.StartAsync(default));
    }

    [Theory]
    [InlineData("Stable", "Independent", "NAT1")]
    [InlineData("Stable", "Address", "NAT2")]
    [InlineData("Stable", "PortLikely", "NAT3")]
    [InlineData("Variable", "Unknown", "NAT4")]
    [InlineData("Stable", "Unsupported", "类型待定")]
    [InlineData("OneReply", "Unknown", "证据不足")]
    [InlineData("Unknown", "Unknown", "证据不足")]
    [InlineData("Direct", "Independent", "开放网络")]
    public void NatHintsDependOnMappingAndFiltering(string mapping, string filter, string expected)
    {
        var report = Diagnostics.Evaluate(true, false, null, Enum.Parse<Diagnostics.Mapping>(mapping),
            [true, false, true], Enum.Parse<Diagnostics.Filtering>(filter));
        var nat = Assert.Single(report.Checks, row => row.Label == "NAT 类型");
        Assert.Contains(expected, nat.Value);
        if (mapping is "OneReply" or "Unknown") Assert.Null(nat.Passed);
        Assert.Equal(7, report.Checks.Length);
    }

    [Theory]
    [InlineData("127.0.0.1", 25565)]
    [InlineData("127.0.0.1:25567", 25567)]
    [InlineData("127.0.0.1:65536", null)]
    [InlineData("127.0.0.1:0", null)]
    [InlineData("127.0.0.1:22/x", null)]
    [InlineData("http://127.0.0.1:25565", null)]
    [InlineData("192.0.2.1:1234", null)]
    [InlineData(null, null)]
    public void OnlyGameLoopbackEndpointsCanBeUsed(string? address, int? expected) =>
        Assert.Equal(expected, Diagnostics.GamePort(address));

    [Theory]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData(" U/YNZE-U61D-2206-HXRG ", true)]
    [InlineData("U/code\r\nextra", false)]
    [InlineData("U/test&player=two", true)]
    public void InviteValidationMatchesCore(string? code, bool accepted)
    {
        Assert.Equal(accepted, DesktopTerracotta.ValidCode(code));
        Assert.True(DesktopTerracotta.ValidCode(new string('x', 512)));
        Assert.False(DesktopTerracotta.ValidCode(new string('x', 513)));
    }

    [Fact]
    public async Task LocalVerificationDoesNotTrustTheNameLengthOrPermissionsAlone()
    {
        var folder = Directory.CreateTempSubdirectory("terracotta-fixture-");
        try
        {
            var file = Path.Combine(folder.FullName, "helper");
            Assert.Equal(ComponentHealth.Missing, await RoomArchive.VerifyAsync(file, 11861032, "", default));
            await File.WriteAllTextAsync(file, "invalid executable");
            Assert.Equal(ComponentHealth.Invalid, await RoomArchive.VerifyAsync(file, 11861032, "", default));
            using (var stream = File.OpenWrite(file)) stream.SetLength(11861032);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.Equal(ComponentHealth.Invalid, await RoomArchive.VerifyAsync(file, 11861032, "", default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                RoomArchive.VerifyAsync(file, 11861032, "", new CancellationToken(true)));
            Assert.True(File.Exists(file));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task RebindingKeepsNegotiatedRoomAndProtectsItFromAComponentChange()
    {
        var shared = new LauncherSession();
        DesktopRuntime Runtime() => new(new(Path.GetTempPath(), "", true), new(), shared);
        var owner = Runtime().Multiplayer;
        using var helper = new LocalHelper();
        try
        {
            Assert.Same(shared.Multiplayer, owner);
            Assert.Equal(TerracottaResult.Succeeded, await owner.EnableAsync(helper.Start));
            Assert.Equal(TerracottaResult.Rejected, await Runtime().Multiplayer.EnableAsync(helper.Start));
            Assert.Equal(TerracottaResult.Succeeded, await owner.JoinAsync(" U/one&player=two ", "A B"));
            Assert.Contains("/state/guesting?room=U%2Fone%26player%3Dtwo&player=A%20B", helper.Calls);
            Assert.Equal("较困难", DesktopTerracotta.Difficulty(owner.ReadSnapshot().Difficulty));
            var rebound = Runtime().Multiplayer;
            helper.Room = new("guest-ok", 3, null, "127.0.0.1:25566", null, null);
            await rebound.RefreshAsync();
            Assert.Equal("127.0.0.1:25566", rebound.ReadSnapshot().ShareValue);
            Assert.Equal("TOUGH", rebound.ReadSnapshot().Difficulty);
            Assert.Equal(TerracottaResult.Rejected, await rebound.ChangeComponentAsync(TerracottaOperation.Repair,
                _ => throw new IOException("must not stop an active room")));
            helper.Room = new("waiting", 1, null, null, null, null);
            await rebound.RefreshAsync();
            Assert.Equal("guest-ok", rebound.ReadSnapshot().Room?.State);
            Assert.Equal(TerracottaResult.Succeeded, await rebound.LeaveAsync());
            Assert.Null(owner.ReadSnapshot().Difficulty);
            Assert.True(owner.ReadSnapshot().CanChangeComponent);
            Assert.Equal(TerracottaResult.Succeeded, await rebound.CreateAsync("Host"));
            Assert.Equal("U/example", owner.ReadSnapshot().ShareValue);
        }
        finally { await owner.ShutdownAsync(false); }
        Assert.Single(helper.Calls, path => path == "/panic?peaceful=true");
    }

    [Theory]
    [InlineData(0, "房间码")]
    [InlineData(1, "网络")]
    [InlineData(2, "组件")]
    [InlineData(3, "组件")]
    [InlineData(4, "端口")]
    [InlineData(5, "协议")]
    [InlineData(9, "异常")]
    public void RoomFailureGivesActionableGuidance(int code, string hint) =>
        Assert.Contains(hint, DesktopTerracotta.Failure(code));

    private sealed class LocalHelper : HttpMessageHandler
    {
        public readonly ConcurrentQueue<string> Calls = new();
        public volatile TerracottaRoom Room = new("waiting", 1, null, null, null, null);
        public Task<TerracottaConnection> Start(CancellationToken token) => Task.FromResult(
            new TerracottaConnection(new HttpClient(this, false) { BaseAddress = new Uri("http://127.0.0.1:12345/") }));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            Calls.Enqueue(path);
            if (path.StartsWith("/state/guesting?")) Room = new("guest-starting", 2, null, null, null, null) { Difficulty = "TOUGH" };
            if (path == "/state/ide") Room = new("waiting", 4, null, null, null, null);
            if (path.StartsWith("/state/scanning?")) Room = new("host-ok", 5, "U/example", null, null, null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Room) });
        }
    }
}
