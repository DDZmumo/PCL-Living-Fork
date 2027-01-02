// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;
using System.Diagnostics;
using Microsoft.VisualBasic.FileIO;

namespace PCLLF.Host.Windows;

internal sealed class WindowsFileActions : IDesktopFileActions
{
    public void Open(string location) =>
        Process.Start(new ProcessStartInfo(location) { UseShellExecute = true })?.Dispose();

    public Task<bool> RevealAsync(string file)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var process = Process.Start(new ProcessStartInfo(explorer, $"/select,\"{file}\"") { UseShellExecute = false });
        return Task.FromResult(process != null);
    }

    public Task TrashAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const RecycleOption recycle = RecycleOption.SendToRecycleBin;
        const UIOption ui = UIOption.AllDialogs;
        if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, ui, recycle);
        else FileSystem.DeleteFile(path, ui, recycle);
        return Task.CompletedTask;
    }
}
