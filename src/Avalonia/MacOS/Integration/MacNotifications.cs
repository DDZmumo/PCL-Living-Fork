// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal sealed class MacNotifications : DesktopNotifications
{
    // Finder has no console. A broken companion must not silently open the
    // user's ordinary profile. Only the fixed launcher diagnostic is shown.
    internal static void PackError(string message)
    {
        try
        {
            using var dialog = Process.Start(new ProcessStartInfo("/usr/bin/osascript")
            {
                UseShellExecute = false,
                ArgumentList =
                {
                    "-e", "on run argv", "-e",
                    "display alert \"无法准备随包实例\" message (item 1 of argv) as critical buttons {\"退出\"} giving up after 45",
                    "-e", "end run", message
                }
            });
            if (dialog != null && !dialog.WaitForExit(50000)) dialog.Kill();
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    protected override Task<bool> ShowAsync(string message, bool attention, CancellationToken token) =>
        RunHelperAsync(new ProcessStartInfo("/usr/bin/osascript")
        {
            ArgumentList =
            {
                "-e", "on run argv", "-e", "display notification (item 1 of argv) with title \"PCL Living Fork\"",
                "-e", "end run", message
            }
        }, token);
}
