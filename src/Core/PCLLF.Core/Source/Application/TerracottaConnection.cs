// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCLCS.Platform;

namespace PCLCS.Applications;

public sealed record TerracottaPlayer(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("vendor")] string? Vendor,
    [property: JsonPropertyName("kind")] string? Kind);

public sealed record TerracottaRoom(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("index"), System.Text.Json.Serialization.JsonRequired] long Index,
    [property: JsonPropertyName("room")] string? Code,
    [property: JsonPropertyName("url")] string? Address,
    [property: JsonPropertyName("type")] int? Error,
    [property: JsonPropertyName("profiles")] IReadOnlyList<TerracottaPlayer>? Players)
{
    [JsonPropertyName("difficulty")] public string? Difficulty { get; init; }
}

// The component provider verifies the executable and supplies the matching release version.
// This object owns the loopback transport and the helper until the session stops or detaches.
public sealed partial class TerracottaConnection : IAsyncDisposable
{
    private readonly HttpClient client;
    private readonly Process? bootstrap;
    private readonly IReleasableChildProcessGroup? group;
    private int released;
    private DirectoryBinding? privateRoot;

    public TerracottaConnection(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (client.BaseAddress is not { Scheme: "http", Host: "127.0.0.1", AbsolutePath: "/", UserInfo: "" })
            throw new ArgumentException("陶瓦联机需要本机接口。", nameof(client));
        this.client = client;
    }

    private TerracottaConnection(HttpClient client, Process bootstrap, IReleasableChildProcessGroup? group) : this(client)
    {
        this.bootstrap = bootstrap;
        this.group = group;
    }

    public static Task<TerracottaConnection> StartAsync(string directory, string executable, string expectedVersion,
        CancellationToken token, ILauncherPlatform? platform = null) =>
        StartAsync(directory, new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!
        }, expectedVersion, token, platform, ownUnix: OperatingSystem.IsMacOS() || OperatingSystem.IsLinux());

    internal static async Task<TerracottaConnection> StartAsync(string directory, ProcessStartInfo start,
        string expectedVersion, CancellationToken token, ILauncherPlatform? platform = null, bool ownUnix = false)
    {
        token.ThrowIfCancellationRequested();
        bool mac = ownUnix && OperatingSystem.IsMacOS();
        string runtime = Path.Combine(Path.GetFullPath(directory), "data");
        DirectoryBinding? root = null;
        string? handshake = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(14));
        Process? bootstrap = null;
        IReleasableChildProcessGroup? group = null;
        HttpClient? http = null;
        try
        {
            if (ownUnix)
            {
                root = NewRuntime(runtime);
                runtime = root.PhysicalPath;
                PrepareUnix(start, runtime);
            }
            else Directory.CreateDirectory(runtime);
            start.Environment["TEMP"] = runtime;
            start.Environment["TMP"] = runtime;
            if (OperatingSystem.IsLinux()) start.Environment["TMPDIR"] = runtime;
            if (mac)
            {
                // --hmcl on macOS tries to start a system LaunchAgent. Own a private
                // foreground daemon instead and read its two-byte port announcement.
                handshake = Path.Combine(runtime, "terracotta", "terracotta.lock");
                start.ArgumentList.Add("--daemon");
            }
            else
            {
                handshake = Path.Combine(runtime, Guid.NewGuid().ToString("N") + ".json");
                start.ArgumentList.Add("--hmcl");
                start.ArgumentList.Add(handshake);
            }
            // --hmcl can spawn a daemon and exit. Keep that child in our own job even after the
            // bootstrap exits. Jobs which cannot be detached would interrupt an active game on exit.
            if (platform is not null)
            {
                try
                {
                    var children = platform.CreateChildProcessGroup();
                    if (children is IReleasableChildProcessGroup detachable && detachable.IsActive) group = detachable;
                    else children.Dispose();
                }
                catch (PlatformNotSupportedException) { }
            }
            token.ThrowIfCancellationRequested();
            bootstrap = Process.Start(start) ?? throw new IOException("无法启动陶瓦联机组件。");
            if (ownUnix)
            {
                bootstrap.StandardInput.Close();
                _ = Drain(bootstrap.StandardOutput.BaseStream);
                _ = Drain(bootstrap.StandardError.BaseStream);
            }
            if (group is not null && !group.TryAttach(bootstrap))
            {
                group.Dispose();
                group = null;
            }
            int port = await WaitForPortAsync(handshake, bootstrap, root, mac, timeout.Token).ConfigureAwait(false);
            http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
                Timeout = TimeSpan.FromSeconds(3),
                MaxResponseContentBufferSize = 1024 * 1024
            };
            using JsonDocument meta = await http.GetFromJsonAsync<JsonDocument>("meta", timeout.Token).ConfigureAwait(false)
                ?? throw new InvalidDataException("陶瓦联机组件没有报告版本。");
            if (meta.RootElement.ValueKind != JsonValueKind.Object ||
                !meta.RootElement.TryGetProperty("version", out JsonElement version) ||
                version.ValueKind != JsonValueKind.String || version.GetString()?.TrimStart('v') != expectedVersion)
                throw new InvalidDataException("本机陶瓦联机组件版本与接入接口不匹配。");
            token.ThrowIfCancellationRequested();
            if (ownUnix && (bootstrap.HasExited || !meta.RootElement.TryGetProperty("target_os", out var target) ||
                target.ValueKind != JsonValueKind.String || (mac ? target.GetString() is not ("macos" or "darwin") :
                target.GetString() != "linux")))
                throw new InvalidDataException("本机陶瓦联机组件已退出或目标平台不匹配。");
            var connection = new TerracottaConnection(http, bootstrap, group) { privateRoot = root };
            root = null;
            http = null;
            bootstrap = null;
            group = null;
            return connection;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("等待陶瓦联机启动超时，请重试。");
        }
        finally
        {
            http?.Dispose();
            group?.Dispose();
            if (bootstrap is not null) await TerminateAsync(bootstrap).ConfigureAwait(false);
            if (root != null) DeleteRuntime(root);
            try { if (!ownUnix && handshake != null) File.Delete(handshake); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal async Task<TerracottaRoom> ReadAsync(CancellationToken token)
    {
        CheckOwner();
        var room = await client.GetFromJsonAsync<TerracottaRoom>("state", token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(room?.State))
            throw new InvalidDataException("陶瓦联机返回了空状态。");
        // A JSON list is mutable even through IReadOnlyList. Never publish it directly to the shells.
        return room.Players is null ? room :
            room with { Players = Array.AsReadOnly(room.Players.Where(player => player is not null).ToArray()) };
    }

    internal Task CreateAsync(string? player, CancellationToken token) =>
        CommandAsync("state/scanning" + (string.IsNullOrWhiteSpace(player) ? "" : "?player=" + Uri.EscapeDataString(player)), token);

    internal Task JoinAsync(string code, string? player, CancellationToken token)
    {
        code = code?.Trim() ?? "";
        if (code.Length is 0 or > 512 || code.Any(char.IsControl))
            throw new ArgumentException("请输入有效的联机房间码。", nameof(code));
        string query = "state/guesting?room=" + Uri.EscapeDataString(code);
        if (!string.IsNullOrWhiteSpace(player)) query += "&player=" + Uri.EscapeDataString(player);
        return CommandAsync(query, token);
    }

    internal Task LeaveAsync(CancellationToken token) => CommandAsync("state/ide", token);

    private async Task CommandAsync(string route, CancellationToken token)
    {
        CheckOwner();
        using HttpResponseMessage response = await client.GetAsync(route, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new InvalidDataException("陶瓦无法接受该房间码，请核对邀请码和当前大厅状态。");
        if (!response.IsSuccessStatusCode)
            throw new IOException($"陶瓦联机操作失败（HTTP {(int)response.StatusCode}）。");
    }

    public ValueTask DisposeAsync() => ReleaseAsync(keepRoom: false);

    internal async ValueTask ReleaseAsync(bool keepRoom)
    {
        if (Interlocked.Exchange(ref released, 1) != 0) return;
        try
        {
            if (keepRoom)
            {
                if (group is not null && !group.TryKeepAlive())
                    Trace.TraceWarning("陶瓦联机组件无法脱离进程组。");
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
            try { await CommandAsync("panic?peaceful=true", timeout.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or
                OperationCanceledException or ObjectDisposedException) { }
            if (bootstrap is not null && !bootstrap.HasExited)
            {
                using var grace = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
                try { await bootstrap.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            client.Dispose();
            group?.Dispose();
            if (keepRoom) bootstrap?.Dispose();
            else if (bootstrap is not null)
            {
                await TerminateAsync(bootstrap).ConfigureAwait(false);
                if (privateRoot != null) DeleteRuntime(privateRoot);
            }
        }
    }

    private static async Task TerminateAsync(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception error) { Trace.TraceWarning("陶瓦联机组件结束失败（{0}）。", error.NativeErrorCode); }
        finally { process.Dispose(); }
    }
}
