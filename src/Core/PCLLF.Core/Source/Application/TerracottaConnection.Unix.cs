// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;

namespace PCLCS.Applications;

public sealed partial class TerracottaConnection
{
    private void CheckOwner()
    {
        if (privateRoot != null && bootstrap!.HasExited)
            throw new IOException("陶瓦联机进程已退出，请重新启用。");
    }

    private static DirectoryBinding NewRuntime(string parent)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (Directory.CreateDirectory(parent).LinkTarget != null) throw new IOException("联机运行目录包含链接。");
        var directory = Directory.CreateDirectory(Path.Combine(parent, ".session-" + Guid.NewGuid().ToString("N")),
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (directory.LinkTarget != null) throw new IOException("联机会话目录包含链接。");
        return DirectoryBinding.Capture(directory.FullName);
    }

    private static void PrepareUnix(ProcessStartInfo start, string runtime)
    {
        start.WorkingDirectory = runtime;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.Environment.Clear();
        start.Environment["HOME"] = runtime;
        start.Environment["CFFIXED_USER_HOME"] = runtime;
        start.Environment["TMPDIR"] = runtime + "/";
        start.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin";
        start.Environment["LANG"] = "en_US.UTF-8";
    }

    private static async Task Drain(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private static void DeleteRuntime(DirectoryBinding directory)
    {
        try
        {
            directory.Validate();
            Directory.Delete(directory.PhysicalPath, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("陶瓦临时目录已变化或仍在使用，已保留。");
        }
    }

    private static async Task<int> WaitForPortAsync(string path, Process process, DirectoryBinding? root,
        bool mac, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (process.HasExited && (root != null || process.ExitCode != 0))
                throw new IOException($"陶瓦联机组件启动失败（退出码 {process.ExitCode}）。");
            root?.Validate();
            var file = new FileInfo(path);
            if (file.LinkTarget != null || file.Directory?.LinkTarget != null ||
                file.Exists && file.Length > (mac ? 2 : 8192))
                throw new InvalidDataException("陶瓦联机的本机接口文件无效。");
            if (file.Exists && file.Length >= (mac ? 2 : 1)) break;
            await Task.Delay(75, token).ConfigureAwait(false);
        }
        byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        if (mac)
        {
            if (bytes.Length == 2 && BinaryPrimitives.ReadUInt16BigEndian(bytes) is > 0 and var port)
                return port;
        }
        else
        {
            using var portInfo = JsonDocument.Parse(bytes);
            if (portInfo.RootElement.ValueKind == JsonValueKind.Object &&
                portInfo.RootElement.TryGetProperty("port", out JsonElement value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out int port) && port is >= 1 and <= 65535)
                return port;
        }
        throw new InvalidDataException("陶瓦联机没有报告有效的本机接口端口。");
    }
}
