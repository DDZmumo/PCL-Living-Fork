// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Desktop.Backend;

/// <summary>Per-profile diagnostics. The shared exporter reads these same five slots and the game journal.</summary>
public sealed class DesktopLogs
{
    private readonly string folder;
    private readonly object gate = new();
    internal LogExportBackend Backend { get; }
    public ILogExportBackend Export => Backend;

    public DesktopLogs(string directory)
    {
        folder = Path.GetFullPath(directory);
        Backend = new(folder, () => new("DevEdition", "Avalonia", null, null));
        try
        {
            Directory.CreateDirectory(folder);
            for (int slot = 4; slot > 0; slot--)
                if (File.Exists(PathFor(slot))) File.Move(PathFor(slot), PathFor(slot + 1), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Write("PCL Living Fork · Avalonia · " + System.Runtime.InteropServices.RuntimeInformation.OSDescription);
    }

    private string PathFor(int slot) => Path.Combine(folder, $"{LauncherRuntimePaths.LogFilePrefix}{slot}.txt");

    public void Write(string message)
    {
        try
        {
            lock (gate)
                File.AppendAllText(PathFor(1), $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal TextWriter? GameOutput()
    {
        try
        {
            return TextWriter.Synchronized(new StreamWriter(Path.Combine(folder, "latest.log"), false) { AutoFlush = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Write("无法写入游戏输出。" + e.Message);
            return null;
        }
    }
}
