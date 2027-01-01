// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using PCLLF.Modern;

namespace PCLLF.Host.MacOS;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsMacOS()) return 1;
        return AppBuilder.Configure(() => new App(MacServices.Create())).UseSkia().UseHarfBuzz().UseAvaloniaNative().StartWithClassicDesktopLifetime(args);
    }
}
