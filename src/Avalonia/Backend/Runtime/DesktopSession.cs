// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using PCLCS.Applications;
using PCLCS.Startup;

namespace PCLLF.Desktop.Backend;

// Never forward arguments, paths, launch tickets or account data to another process.
public enum DesktopRequest : byte { Restore, Home, Instances, Java, Tasks, Settings, Help }

public sealed class DesktopSession : IDisposable
{
    private readonly IDisposable? lease;
    private readonly NamedPipeServerStream? server;
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly bool software, wayland;
    private Action<DesktopRequest>? handler;
    private DesktopRequest? pending;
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
        var request = Parse(args.LastOrDefault());
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        else
        {
            Directory.CreateDirectory(path);
            path = DirectoryBinding.Capture(path).PhysicalPath;
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        // Keep the old Windows mutex name across upgrades. Unix uses the actual file
        // so aliases on a case-insensitive volume cannot acquire a second lease.
        lease = OperatingSystem.IsWindows()
            ? LauncherSessionLease.TryAcquire(["PCLLF.Modern." + hash + ".owner"], timeout)
            : TryLock(Path.Combine(path, ".preview-session"), timeout);
        string pipe = "lf-" + hash[..24]; // sockaddr_un also includes the user's temporary directory
        if (Secondary)
        {
            Forwarded = ForwardAsync(pipe, request).GetAwaiter().GetResult();
            return;
        }
        if (request != DesktopRequest.Restore) pending = request;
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

    private static async Task<bool> ForwardAsync(string pipe, DesktopRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
            await client.WriteAsync(new byte[] { (byte)request }, deadline.Token).ConfigureAwait(false);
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
                    Request((DesktopRequest)message[0]);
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
    public void Request(DesktopRequest request)
    {
        lock (gate)
        {
            if (disposed) return;
            if (handler != null) handler(request);
            else if (!pending.HasValue || request != DesktopRequest.Restore) pending = request;
        }
    }

    public void Attach(Action<DesktopRequest> receive)
    {
        lock (gate)
        {
            if (disposed) return;
            handler = receive;
            if (pending is { } request) receive(request);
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
