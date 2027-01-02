// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Host.MacOS;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsMacOS()) return 1;
        CurseForgeApplication.Capture();
        if (!DesktopInstallation.TryHold(out var installed)) return 1;
        using var installation = installed;
        if (args is [DesktopSkin.Command]) return DesktopSkin.Serve();
        if (!DesktopBundle.TryInitializeHost(out var reason))
        {
            Console.Error.WriteLine(reason);
            if (args.Length == 0) MacNotifications.PackError(reason!);
            return 1;
        }
        if (args is [LaunchScriptExport.Command, ..])
            return LaunchScriptExport.RunWorker(args, MacServices.Create());
        using var session = DesktopSession.Open(DesktopPaths.Config, args);
        if (session == null) return 1;
        if (session.Secondary)
        {
            if (!session.Forwarded) Console.Error.WriteLine("此配置已被占用，未能唤起原窗口。");
            return 2;
        }
        return AppBuilder.Configure(() => new App(MacServices.Create(), session,
            (window, _) => MacApplicationMenu.Attach(window, session)))
            .UseSkia().UseHarfBuzz().UseAvaloniaNative().StartWithClassicDesktopLifetime(args);
    }
}
