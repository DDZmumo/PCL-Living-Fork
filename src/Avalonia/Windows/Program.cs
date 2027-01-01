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
        using var session = WindowsSession.Enter(args);
        if (session?.Secondary == true) return 2;
        if (args is [PCLLF.Desktop.Platform.MediaVideoWorker.Command])
            return PCLLF.Desktop.Platform.MediaVideoWorker.Serve();
        return Build().StartWithClassicDesktopLifetime(args);
    }

    internal static AppBuilder Build()
    {
        var builder = AppBuilder.Configure(() => new App(WindowsServices.Create())).UseSkia().UseHarfBuzz().UseWin32();
        // The same opt-in fallback as the Linux host. Preserve the normal GPU
        // path and its automatic fallback for every ordinary invocation.
        if (Environment.GetCommandLineArgs().Contains("--software", StringComparer.OrdinalIgnoreCase))
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        return builder.AfterSetup(_ =>
        {
            MainWindow.CreateDesktopGlass = WindowsGlass.Attach;
            MainWindow.RestoreNativeWindow = WindowsGlass.RestoreOwner;

            MainWindow.TrimLauncherWorkingSet = WindowsGlass.TrimLauncher;
            MainWindow.JavaInstaller = new PCLCS.WindowsJavaInstallerPlatform();
            MainWindow.CreateVoxelRenderer = WindowsVoxelRenderer.Create;
            if (OperatingSystem.IsWindows())
            {
                var platform = new PCLCS.Platform.WindowsLauncherPlatform();
                PCLLF.Desktop.Backend.DesktopTerracotta.Platform = platform;
                GameLogWindow.SampleResources = (source, receive) =>
                    new PCL.GameResourceMonitor(platform, source, sample =>
                        receive(sample.Cpu, sample.Gpu, sample.Memory, sample.MemoryShare));
            }
        });
    }
}
