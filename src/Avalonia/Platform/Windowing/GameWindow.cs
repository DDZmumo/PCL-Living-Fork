// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public static class GameWindow
{
    public static Task SetTitle(DesktopServices services, int pid, string title, IProgress<string> log,
        CancellationToken token, string? javaPath = null, Func<bool>? current = null, bool maximize = false)
    {
        maximize &= services.Capabilities.CanMaximize;
        if (token.IsCancellationRequested || pid <= 0 || title.Contains('\0') ||
            string.IsNullOrWhiteSpace(title) && !maximize) return Task.CompletedTask;
        if (!services.Capabilities.SupportsGameTitle || services.GameWindow == null)
        {
            log.Report(services.Capabilities.TitleHelp);
            return Task.CompletedTask;
        }
        return services.GameWindow.SetTitle(pid, title, log, token, javaPath, current, maximize);
    }
}
