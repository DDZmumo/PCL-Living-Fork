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
        if (args.Length > 0 && args[0] == PCLLF.Desktop.Backend.LaunchScriptExport.Command)
            return args.Length == 2 ? PCLLF.Desktop.Backend.LaunchScriptExport.RunAsync(args[1]).GetAwaiter().GetResult() : 1;
        if (args is [PCLLF.Desktop.Platform.MediaVideoWorker.Command])
            return PCLLF.Desktop.Platform.MediaVideoWorker.Serve();
        var builder = Build();
#if WORKBENCH_PREVIEW
        builder.AfterSetup(WindowsWorkbenchLink.Attach);
#endif
        return builder.StartWithClassicDesktopLifetime(args);
    }

    internal static AppBuilder Build() => AppBuilder.Configure<App>().UseSkia().UseHarfBuzz().UseWin32();
}
