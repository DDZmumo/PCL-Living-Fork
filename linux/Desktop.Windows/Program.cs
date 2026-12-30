// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using PCLLF.Modern;

namespace PCLLF.Host.Windows;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        return Build().StartWithClassicDesktopLifetime(args);
    }

    internal static AppBuilder Build() => AppBuilder.Configure<App>().UseSkia().UseHarfBuzz().UseWin32();
}
