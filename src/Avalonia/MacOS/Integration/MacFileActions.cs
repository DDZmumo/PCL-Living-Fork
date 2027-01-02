// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;
using System.Diagnostics;

namespace PCLLF.Host.MacOS;

internal sealed class MacFileActions : IDesktopFileActions
{
    public void Open(string location) =>
        Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { location } })?.Dispose();

    public async Task<bool> RevealAsync(string file)
    {
        using var process = Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-R", file } });
        if (process == null) return false;
        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }

    public Task TrashAsync(string path, CancellationToken token)
    {
        MacTrash.Move(path, token);
        return Task.CompletedTask;
    }
}
