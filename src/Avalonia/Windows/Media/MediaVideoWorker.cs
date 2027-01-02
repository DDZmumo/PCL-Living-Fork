// SPDX-License-Identifier: MPL-2.0
// Adapted from src/WPF/Shared/ModernCore/Glass/WallpaperReaderWorker.cs.
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PCLLF.Host.Windows;

// Isolate *all* MF calls, including opening and the first ReadSample. The parent owns
// the timeout, so no blocked codec can strand a thread in the launcher process.
[SupportedOSPlatform("windows")]
public static class MediaVideoWorker
{
    public const string Command = "--lf-avalonia-wallpaper-reader";
    private const int Capacity = 1920 * 1920 * 4;
    private static string Name(Guid id) => @"Local\PCLLF-Video-" + id.ToString("N");

    public static int Serve()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;
        int result = 1;
        long deadline = Environment.TickCount64 + 10000;
        var worker = new Thread(() =>
        {
            try
            {
                using var input = new BinaryReader(Console.OpenStandardInput());
                using var reply = new BinaryWriter(Console.OpenStandardOutput());
                var name = Name(new Guid(input.ReadBytes(16)));
                string path = input.ReadString();
                int edge = input.ReadInt32(), fps = input.ReadInt32();
                using var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Write);
                using var view = map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Write);
                using var visible = new ManualResetEventSlim(true);
                using var stop = new CancellationTokenSource();
                MediaFoundationDecoder.Run(path, edge, fps, visible, (pixels, width, height) =>
                {
                    if (pixels.Length > Capacity) throw new IOException("视频帧过大。");
                    Marshal.Copy(pixels, 0, view.SafeMemoryMappedViewHandle.DangerousGetHandle() + (nint)view.PointerOffset, pixels.Length);
                    reply.Write(width);
                    reply.Write(height);
                    reply.Flush();
                    // Do not overwrite the shared pixels until the UI has finished with them.
                    Volatile.Write(ref deadline, 0);
                    if (input.BaseStream.ReadByte() != 1) stop.Cancel();
                    Volatile.Write(ref deadline, Environment.TickCount64 + 10000);
                }, stop.Token);
            }
            catch (OperationCanceledException) { result = 0; }
            catch (Exception) { /* The parent observes EOF and restores the static wallpaper. */ }
        }) { IsBackground = true, Name = "视频壁纸解码" };
        worker.Start();
        // If the launcher itself exits during a stuck native call there is no parent
        // left to kill the decoder. A paused worker waiting for an acknowledgement
        // instead observes EOF when that parent closes the command pipe.
        while (!worker.Join(250))
        {
            long limit = Volatile.Read(ref deadline);
            if (limit != 0 && Environment.TickCount64 >= limit) return 2;
        }
        return result;
    }

    public static void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<nint, int, int> present, CancellationToken token)
    {
        visible.Wait(token);
        if (Environment.ProcessPath is not { } exe || Assembly.GetEntryAssembly() is not { } entry ||
            entry.GetName().Name != "PCLLF.Desktop.Windows")
            throw new NotSupportedException("当前宿主不支持视频解码进程。");
        var id = Guid.NewGuid();
        using var map = MemoryMappedFile.CreateNew(Name(id), Capacity);
        using var view = map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Read);
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(entry.Location);
        start.ArgumentList.Add(Command);
        using var process = Process.Start(start) ?? throw new IOException("无法启动视频解码器。");
        void Terminate()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        try
        {
            using var commands = new BinaryWriter(process.StandardInput.BaseStream);
            using var reply = new BinaryReader(process.StandardOutput.BaseStream);
            commands.Write(id.ToByteArray());
            commands.Write(path);
            commands.Write(edge);
            commands.Write(fps);
            commands.Flush();
            while (true)
            {
                var pending = Task.Run(() => (reply.ReadInt32(), reply.ReadInt32()));
                int width, height;
                try { (width, height) = pending.WaitAsync(TimeSpan.FromSeconds(6), token).GetAwaiter().GetResult(); }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
                {
                    // Close the native writer before disposing the stream with a pending blocking read.
                    Terminate();
                    _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    throw;
                }
                if (width is <= 0 or > 1920 || height is <= 0 or > 1920) throw new IOException("视频尺寸无效。");
                visible.Wait(token);
                present(view.SafeMemoryMappedViewHandle.DangerousGetHandle() + (nint)view.PointerOffset, width, height);
                visible.Wait(token);
                commands.Write((byte)1);
                commands.Flush();
            }
        }
        finally
        {
            // Disposing the command stream signals EOF to a paused reader. A
            // native codec can ignore EOF, so keep termination and joining bounded.
            if (!process.WaitForExit(500))
            {
                Terminate();
                if (!process.WaitForExit(2000)) throw new TimeoutException("视频解码进程未退出。");
            }
        }
    }
}
