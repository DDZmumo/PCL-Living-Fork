// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal sealed class LinuxNotifications : DesktopNotifications
{
    protected override Task<bool> ShowAsync(string message, bool attention, CancellationToken token)
    {
        if (File.Exists("/usr/bin/notify-send"))
            return RunHelperAsync(new ProcessStartInfo("/usr/bin/notify-send")
            {
                ArgumentList = { "--app-name=PCL Living Fork", "--expire-time=6000", "PCL Living Fork", message }
            }, token);
        return RunHelperAsync(new ProcessStartInfo("/usr/bin/gdbus")
        {
            ArgumentList = { "call", "--session", "--timeout", "4", "--dest", "org.freedesktop.Notifications",
                "--object-path", "/org/freedesktop/Notifications", "--method", "org.freedesktop.Notifications.Notify",
                "PCL Living Fork", "0", "", "PCL Living Fork", message, "[]", "{}", "6000" }
        }, token);
    }
}
