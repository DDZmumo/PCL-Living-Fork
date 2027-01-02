// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using PCLLF.Modern;

namespace PCLLF.Host.Windows;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        PCLLF.Desktop.Backend.CurseForgeApplication.Capture();
        if (!PCLLF.Desktop.Backend.DesktopInstallation.TryHold(out var installed))
        {
            if (args is [WindowsMemory.Command]) return PCLCS.LegacyMemoryOptimizationOperation.FailedExitCode;
            if (args.Length == 0)
                MessageBoxW(0, PCLLF.Desktop.Backend.DesktopInstallation.Busy, "PCL Living Fork", 0x10);
            return 1;
        }
        using var installation = installed;
        // The memory helper returns KiB through its exit code. It must not
        // initialize a profile or activate the existing single-instance window.
        if (args is [WindowsMemory.Command])
        {
            try { return WindowsMemory.Serve(); }
            catch (Exception error)
            {
                MessageBoxW(0, error.Message, "内存优化失败", 0x10);
                return PCLCS.LegacyMemoryOptimizationOperation.FailedExitCode;
            }
        }
        if (args is [PCLLF.Desktop.Backend.DesktopSkin.Command]) return PCLLF.Desktop.Backend.DesktopSkin.Serve();
        if (args is not [MediaVideoWorker.Command] && !PCLLF.Desktop.Backend.DesktopBundle.TryInitializeHost(out string? reason))
        {
            if (args is not [PCLLF.Desktop.Backend.LaunchScriptExport.Command, ..])
                MessageBoxW(0, reason!, "PCL Living Fork", 0x10);
            return 1;
        }
        if (args.Length > 0 && args[0] == PCLLF.Desktop.Backend.LaunchScriptExport.Command)
            return PCLLF.Desktop.Backend.LaunchScriptExport.RunWorker(args, WindowsServices.Create());
        using var session = WindowsSession.Enter(args);
        if (session?.Secondary == true) return 2;
        if (args is [MediaVideoWorker.Command])
            return MediaVideoWorker.Serve();
        return Build(session).StartWithClassicDesktopLifetime(args);
    }

    internal static AppBuilder Build(WindowsSession? session = null)
    {
        var platform = OperatingSystem.IsWindows() ? new PCLCS.Platform.WindowsLauncherPlatform() : null;
        var builder = AppBuilder.Configure(() => new App(WindowsServices.Create(platform), session?.Session, session == null ? null : session.Attach)).UseSkia().UseHarfBuzz().UseWin32();
        // The same opt-in fallback as the Linux host. Preserve the normal GPU
        // path and its automatic fallback for every ordinary invocation.
        if (Environment.GetCommandLineArgs().Contains("--software", StringComparer.OrdinalIgnoreCase))
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        return builder.AfterSetup(_ =>
        {
            MainWindow.CreateDesktopGlass = WindowsGlass.Attach;
            MainWindow.RestoreNativeWindow = WindowsGlass.RestoreOwner;

            MainWindow.JavaInstaller = new PCLCS.WindowsJavaInstallerPlatform();
            MainWindow.CreateVoxelRenderer = WindowsVoxelRenderer.Create;
            if (platform != null)
            {
                GameLogWindow.SampleResources = (source, receive) =>
                    new PCL.GameResourceMonitor(platform, source, sample =>
                        receive(sample.Cpu, sample.Gpu, sample.Memory, sample.MemoryShare));
            }
        });
    }
}
