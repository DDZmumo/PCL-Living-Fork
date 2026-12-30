// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed record TerracottaPlayer(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("vendor")] string? Vendor,
    [property: JsonPropertyName("kind")] string? Kind);

public sealed record TerracottaRoom(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("index")] long Index,
    [property: JsonPropertyName("room")] string? Code,
    [property: JsonPropertyName("url")] string? Address,
    [property: JsonPropertyName("type")] int? Error,
    [property: JsonPropertyName("profiles")] TerracottaPlayer[]? Players)
{
    [JsonPropertyName("difficulty")] public string? Difficulty { get; init; }
}

// Owns a local upstream Terracotta session. The upstream helper owns the room protocol and port forwarding.
public sealed class TerracottaConnection(HttpClient client) : IDisposable
{
    // Same room protocol as modern/Main/Application/TerracottaConnection.cs.
    // Only the executable, installation and POSIX temp directory differ.
    const string Name = "terracotta-0.4.2-linux-x86_64";
    const string ArchiveSha = "675C4FD6C74D49ED8165151BA2BE5B6582E0AF20FB6D912074543C2484B1E10A";
    const string FileSha = "DC8EED0338A1888743AB38468D88B9DD8A60D60C29DF072ADBA7C8D2EDAF7937";
    static string DirectoryPath => Path.Combine(DesktopPaths.Data, "Terracotta");
    static string Binary => Path.Combine(DirectoryPath, Name);

    public static bool Supported => DesktopTarget.Current.SupportsTerracotta;
    public static bool Installed => Supported && new FileInfo(Binary) is { Exists: true, Length: 11861032, LinkTarget: null };

    public static async Task InstallAsync(CancellationToken token)
    {
        if (!Supported) throw new PlatformNotSupportedException("此平台暂未提供对应架构的联机组件。");
        Directory.CreateDirectory(DirectoryPath);
        using var http = new HttpClient { MaxResponseContentBufferSize = 10165199, Timeout = TimeSpan.FromMinutes(4) };
        var bytes = await http.GetByteArrayAsync($"https://github.com/burningtnt/Terracotta/releases/download/v0.4.2/{Name}-pkg.tar.gz", token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != ArchiveSha) throw new IOException("陶瓦安装包校验失败。");
        using var archive = new TarReader(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress));
        var entry = archive.GetNextEntry();
        if (entry?.Name != Name || entry.Length != 11861032 || entry.DataStream == null)
            throw new IOException("陶瓦安装包不完整。");
        using var content = new MemoryStream();
        await entry.DataStream.CopyToAsync(content, token);
        var data = content.ToArray();
        if (Convert.ToHexString(SHA256.HashData(data)) != FileSha) throw new IOException("陶瓦程序校验失败。");
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string temp = Binary + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(temp, data, token);
            File.SetUnixFileMode(temp, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, Binary, true);
        }
        finally { File.Delete(temp); }
    }

    public static async Task<TerracottaConnection> StartAsync(CancellationToken token)
    {
        const string expectedVersion = "0.4.2";
        string executable = Binary;
        if (!Installed || Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Binary, token))) != FileSha)
            throw new IOException("请先安装或重新安装陶瓦联机组件。");
        string runtime = Path.Combine(DesktopPaths.Runtime, "Terracotta");
        Directory.CreateDirectory(runtime);
        string handshake = Path.Combine(runtime, Guid.NewGuid().ToString("N") + ".json");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        // Keep this launcher's helper separate from standalone Terracotta or another launcher's active room.
        start.Environment["TMPDIR"] = runtime;
        start.Environment["TEMP"] = runtime;
        start.Environment["TMP"] = runtime;
        start.ArgumentList.Add("--hmcl");
        start.ArgumentList.Add(handshake);

        token.ThrowIfCancellationRequested();
        using Process bootstrap = Process.Start(start) ?? throw new IOException("无法启动陶瓦联机组件。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(14));
        TerracottaConnection? connection = null;
        try
        {
            while (!File.Exists(handshake))
            {
                if (bootstrap.HasExited && bootstrap.ExitCode != 0)
                    throw new IOException($"陶瓦联机组件启动失败（退出码 {bootstrap.ExitCode}）。");
                await Task.Delay(75, timeout.Token).ConfigureAwait(false);
            }
            using var portInfo = JsonDocument.Parse(await File.ReadAllTextAsync(handshake, timeout.Token).ConfigureAwait(false));
            if (!portInfo.RootElement.TryGetProperty("port", out JsonElement value) ||
                !value.TryGetInt32(out int port) || port is < 1 or > 65535)
                throw new InvalidDataException("陶瓦联机没有报告有效的本机接口端口。");
            var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
                Timeout = TimeSpan.FromSeconds(3),
                MaxResponseContentBufferSize = 1024 * 1024
            };
            connection = new TerracottaConnection(http);
            using JsonDocument meta = await http.GetFromJsonAsync<JsonDocument>("meta", timeout.Token).ConfigureAwait(false)
                ?? throw new InvalidDataException("陶瓦联机组件没有报告版本。");
            if (!meta.RootElement.TryGetProperty("version", out JsonElement version) ||
                version.GetString()?.TrimStart('v') != expectedVersion)
                throw new InvalidDataException("本机陶瓦联机组件版本与接入接口不匹配。");
            return connection;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            AbortStartup();
            throw new TimeoutException("等待陶瓦联机启动超时，请重试。");
        }
        catch
        {
            AbortStartup();
            throw;
        }
        finally
        {
            try { File.Delete(handshake); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void AbortStartup()
        {
            connection?.Dispose();
            try { if (!bootstrap.HasExited) bootstrap.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
    }

    public async Task<TerracottaRoom> ReadAsync(CancellationToken token) =>
        await client.GetFromJsonAsync<TerracottaRoom>("state", token).ConfigureAwait(false)
        ?? throw new InvalidDataException("陶瓦联机返回了空状态。");

    public Task CreateAsync(string? player, CancellationToken token) =>
        CommandAsync("state/scanning" + (string.IsNullOrWhiteSpace(player) ? "" : "?player=" + Uri.EscapeDataString(player)), token);

    public Task JoinAsync(string code, string? player, CancellationToken token)
    {
        code = code.Trim();
        if (code.Length is 0 or > 512) throw new ArgumentException("请输入有效的联机房间码。", nameof(code));
        string query = "state/guesting?room=" + Uri.EscapeDataString(code);
        if (!string.IsNullOrWhiteSpace(player)) query += "&player=" + Uri.EscapeDataString(player);
        return CommandAsync(query, token);
    }

    public Task LeaveAsync(CancellationToken token) => CommandAsync("state/ide", token);

    private async Task CommandAsync(string route, CancellationToken token)
    {
        using HttpResponseMessage response = await client.GetAsync(route, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new InvalidDataException("陶瓦无法接受该房间码，请核对邀请码和当前大厅状态。");
        if (!response.IsSuccessStatusCode)
            throw new IOException($"陶瓦联机操作失败（HTTP {(int)response.StatusCode}）。");
    }

    public async Task StopAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        try { await CommandAsync("panic?peaceful=true", timeout.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException) { }
        finally { Dispose(); }
    }

    public void Dispose() => client.Dispose();
}
