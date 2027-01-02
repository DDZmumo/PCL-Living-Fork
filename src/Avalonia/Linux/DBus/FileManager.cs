// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace PCLLF.Host.Linux;

internal static class FileManager
{
    internal static async Task<bool> ShowItems(string file)
    {
        using var process = Process.Start(new ProcessStartInfo("dbus-send")
        {
            ArgumentList = { "--session", "--print-reply", "--reply-timeout=3000",
                "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                "org.freedesktop.FileManager1.ShowItems", "array:string:" + new Uri(file).AbsoluteUri.Replace(",", "%2C"), "string:" }
        });
        if (process == null) return false;
        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }
}
