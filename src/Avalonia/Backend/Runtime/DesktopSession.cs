// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using PCLCS.Applications;
using PCLCS.Startup;

namespace PCLLF.Desktop.Backend;

// Forward only named pages and a bounded local pack selection. Never relay command lines.
public enum DesktopRequest : byte { Restore, Home, Instances, Java, Tasks, Settings, Help, ReviewPack }

public sealed class DesktopSession : IDisposable
{
    private readonly IDisposable? lease;
    private readonly NamedPipeServerStream? server;
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly bool software, wayland;
    private const int MaxPathBytes = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private Action<DesktopRequest, string?>? handler;
    private (DesktopRequest Kind, string? Pack)? pending;
    private bool disposed;
    public bool Secondary => lease == null;
    public bool Forwarded { get; }
    public bool CanReceive => server != null;

    public static DesktopRequest Parse(string? url) => url switch
    {
        "pcllf-preview://open/home" => DesktopRequest.Home,
        "pcllf-preview://open/instances" => DesktopRequest.Instances,
        "pcllf-preview://open/java" => DesktopRequest.Java,
        "pcllf-preview://open/tasks" => DesktopRequest.Tasks,
        "pcllf-preview://open/settings" => DesktopRequest.Settings,
        "pcllf-preview://open/help" => DesktopRequest.Help,
        _ => DesktopRequest.Restore
    };

    internal static string? LocalPack(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxPathBytes || value.Any(char.IsControl)) return null;
        try
        {
            if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(value, UriKind.Absolute, out var file) || !file.IsFile ||
                    file.Host.Length != 0 || file.Query.Length != 0 || file.Fragment.Length != 0) return null;
                value = file.LocalPath;
            }
            if (!Path.IsPathFullyQualified(value) || value.StartsWith("//", StringComparison.Ordinal) ||
                value.StartsWith(@"\\", StringComparison.Ordinal) || value.Any(char.IsControl) ||
                !Path.GetExtension(value).Equals(".mrpack", StringComparison.OrdinalIgnoreCase) ||
                OperatingSystem.IsWindows() && (!char.IsAsciiLetter(value[0]) || value[1] != ':' || value.AsSpan(2).Contains(':')))
                return null;
            var path = Path.GetFullPath(value);
            return Utf8.GetByteCount(path) <= MaxPathBytes ? path : null;
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or IOException)
        { return null; }
    }

    public void ReviewPack(string? path)
    {
        if (LocalPack(path) is { } pack) Request(DesktopRequest.ReviewPack, pack);
    }

    public static DesktopSession? Open(string profile, string[] args)
    {
        try { return new DesktopSession(profile, args); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine("无法锁定预览配置目录，请检查存储设备和目录权限。");
            return null;
        }
    }

    public DesktopSession(string profile, string[] args)
    {
        software = args.Contains("--software", StringComparer.OrdinalIgnoreCase);
        wayland = args.Contains("--wayland");
        var timeout = args is ["--wait", ..] ? 10000 : 0;
        var argument = args.LastOrDefault();
        var pack = LocalPack(argument);
        var request = pack == null ? Parse(argument) : DesktopRequest.ReviewPack;
        lease = Acquire(profile, timeout, out var hash);
        string pipe = "lf-" + hash[..24]; // sockaddr_un also includes the user's temporary directory
        if (Secondary)
        {
            Forwarded = ForwardAsync(pipe, request, pack).GetAwaiter().GetResult();
            return;
        }
        if (request != DesktopRequest.Restore) pending = (request, pack);
        try
        {
            server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
            _ = ListenAsync(server, stop.Token);
        }
        catch (Exception e) when (PipeUnavailable(e))
        {
            // Keep the lease even if IPC is not available in this sandbox.
            Console.Error.WriteLine("无法接收其他进程的唤起请求。");
        }
    }

    internal static IDisposable? TryAcquireWorker(string profile) =>
        Directory.Exists(profile) ? Acquire(profile, 0, out _) : null;

    private static IDisposable? Acquire(string profile, int timeout, out string hash)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        else
        {
            Directory.CreateDirectory(path);
            path = DirectoryBinding.Capture(path).PhysicalPath;
        }
        hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        // Keep the old Windows mutex name across upgrades. Unix uses the actual file
        // so aliases on a case-insensitive volume cannot acquire a second lease.
        return OperatingSystem.IsWindows()
            ? LauncherSessionLease.TryAcquire(["PCLLF.Modern." + hash + ".owner"], timeout)
            : TryLock(Path.Combine(path, ".preview-session"), timeout);
    }

    private static FileStream? TryLock(string file, int timeout)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (File.Exists(file))
            {
                if (watch.ElapsedMilliseconds >= timeout) return null;
                Thread.Sleep(100);
            }
        }
    }

    private static bool PipeUnavailable(Exception e) => e is IOException or UnauthorizedAccessException
        or OperationCanceledException or TimeoutException or PlatformNotSupportedException or ObjectDisposedException;

    private static async Task<bool> ForwardAsync(string pipe, DesktopRequest request, string? pack)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
            await client.WriteAsync(new byte[] { (byte)request }, deadline.Token).ConfigureAwait(false);
            if (pack != null)
            {
                var bytes = Utf8.GetBytes(pack);
                var length = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(length, checked((ushort)bytes.Length));
                await client.WriteAsync(length, deadline.Token).ConfigureAwait(false);
                await client.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
            }
            var reply = new byte[1];
            return await client.ReadAsync(reply, deadline.Token).ConfigureAwait(false) == 1 && reply[0] == 1;
        }
        catch (Exception e) when (PipeUnavailable(e)) { return false; }
    }

    private async Task ListenAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        var message = new byte[1];
        while (!token.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (PipeUnavailable(e))
            {
                if (!token.IsCancellationRequested) Console.Error.WriteLine("无法继续接收唤起请求。");
                return;
            }
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                if (await pipe.ReadAsync(message, deadline.Token).ConfigureAwait(false) == 1 &&
                    Enum.IsDefined((DesktopRequest)message[0]))
                {
                    var kind = (DesktopRequest)message[0];
                    string? pack = null;
                    if (kind == DesktopRequest.ReviewPack)
                    {
                        var length = new byte[2];
                        await pipe.ReadExactlyAsync(length, deadline.Token).ConfigureAwait(false);
                        int count = BinaryPrimitives.ReadUInt16LittleEndian(length);
                        if (count is 0 or > MaxPathBytes) continue;
                        var bytes = new byte[count];
                        await pipe.ReadExactlyAsync(bytes, deadline.Token).ConfigureAwait(false);
                        try { pack = LocalPack(Utf8.GetString(bytes)); }
                        catch (DecoderFallbackException) { continue; }
                        if (pack == null) continue;
                    }
                    Request(kind, pack);
                    await pipe.WriteAsync(new byte[] { 1 }, deadline.Token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (PipeUnavailable(e))
            {
                if (token.IsCancellationRequested) return;
            }
            finally
            {
                try { if (pipe.IsConnected) pipe.Disconnect(); }
                catch (Exception e) when (PipeUnavailable(e)) { }
            }
        }
    }

    // The first process may still be creating its window. Coalesce requests until
    // the workspace is ready without dropping a route on a subsequent plain reopen.
    public void Request(DesktopRequest request) => Request(request, null);

    private void Request(DesktopRequest request, string? pack)
    {
        lock (gate)
        {
            if (disposed) return;
            if (handler != null) handler(request, pack);
            else if (!pending.HasValue || request != DesktopRequest.Restore) pending = (request, pack);
        }
    }

    public void Attach(Action<DesktopRequest, string?> receive)
    {
        lock (gate)
        {
            if (disposed) return;
            handler = receive;
            if (pending is { } request) receive(request.Kind, request.Pack);
            pending = null;
        }
    }

    internal ProcessStartInfo RestartCommand(string? executable, string? assembly)
    {
        var command = LauncherRestartCommand.Create(executable, assembly);
        if (software) command.ArgumentList.Add("--software");
        if (wayland) command.ArgumentList.Add("--wayland");
        return command;
    }

    public void Restart()
    {
        var command = RestartCommand(Environment.ProcessPath, Assembly.GetEntryAssembly()?.Location);
        // The only child that needs the catalog key is this very same launcher.
        if (CurseForgeApplication.Key is { } key) command.Environment[CurseForgeApplication.Variable] = key;
        using var replacement = Process.Start(command);
        if (replacement == null) throw new InvalidOperationException("No replacement process.");
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            handler = null;
        }
        stop.Cancel();
        server?.Dispose();
        stop.Dispose();
        lease?.Dispose();
    }
}
