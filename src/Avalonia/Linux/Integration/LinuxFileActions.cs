// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;
using System.Diagnostics;

namespace PCLLF.Host.Linux;

internal sealed class LinuxFileActions : IDesktopFileActions
{
    public void Open(string location) =>
        Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { location } })?.Dispose();

    public Task<bool> RevealAsync(string file) => FileManager.ShowItems(file);

    public async Task TrashAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(new ProcessStartInfo("gio")
        {
            UseShellExecute = false, ArgumentList = { "trash", "--", path }
        }) ?? throw new IOException("无法打开桌面回收站。");
        await child.WaitForExitAsync();
        if (child.ExitCode != 0) throw new IOException("无法移入桌面回收站。");
    }
}
