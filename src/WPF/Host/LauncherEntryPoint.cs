// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#if HAS_MODERN
extern alias modern;
#endif
#if HAS_CLASSIC
extern alias classic;
#endif
#if HAS_MODERN
using Primary = modern::PCL.ModernShellFactory;
#else
using Primary = classic::PCL.ClassicShellFactory;
#endif
using PCLCS;
using PCLCS.Applications;
using PCLCS.Platform;
using PCLCS.Startup;
using PCLLF.Wpf.Shared;

namespace PCL;

internal static class LauncherEntryPoint {
    [STAThread]
    public static int Main(string[] args) {
        // Worker protocols do not initialize a WPF Application, migrate settings,
        // rotate logs or acquire the desktop mutex.
        if (args is [Primary.WallpaperCommand]) return Primary.RunWallpaperWorker();
        if (args is [LocalSkinServiceProcess.Command]) {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            return LocalSkinServiceProcess.RunWorkerAsync(input, output).GetAwaiter().GetResult();
        }

        var session = new LauncherSession(new WindowsLauncherPlatform());
        IWpfShellFactory[] factories = [
#if HAS_MODERN
            new modern::PCL.ModernShellFactory(),
#endif
#if HAS_CLASSIC
            new classic::PCL.ClassicShellFactory(),
#endif
        ];
        LogExportServices.Backend = new LogExportBackend(() => WindowsLauncherDiagnostics.Read(Primary.BuildType));
        var host = new WpfShellHost(session, factories);
#if WORKBENCH_PREVIEW
        var requested = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_SHELL");
        Environment.SetEnvironmentVariable("PCLLF_PREVIEW_SHELL", null);
        if (requested is "classic" or "modern" && Console.IsInputRedirected && Console.IsOutputRedirected)
            host.ConnectPreview(requested == "classic" ? ShellKind.Classic : ShellKind.Modern, Console.In, Console.Out);
#endif
        int released = 0;
        void OnProcessExit(object? sender, EventArgs eventArgs) => Release();
        void Release() {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            // Normal LF shutdown calls Kill after flushing the log. ProcessExit
            // alone would leave the shared session and its helper process alive.
            try { session.Accounts.Invalidate(); }
            finally {
                try { session.Agent?.Dispose(); }
                // Exited games stay in Games until their backup and log callbacks finish.
                finally { session.Multiplayer.ShutdownAsync(session.HasActiveGame).GetAwaiter().GetResult(); }
            }
        }
        LegacyMainTermination.BeforeLogFlush += Release;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        try {
            int result = host.Run();
            return result == 0 ? Environment.ExitCode : result;
        } finally {
            LegacyMainTermination.BeforeLogFlush -= Release;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            Release();
        }
    }
}
