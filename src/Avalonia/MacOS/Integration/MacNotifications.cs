// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal sealed class MacNotifications : DesktopNotifications
{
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
