// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Only the test executable has this command. Hold the same cooperative
    // reservation used by the two WPF hosts without touching their profiles.
    private static int HoldInstance(string folder, string data)
    {
        using var lease = new LauncherSession().Instances.TryReserve(InstanceOperation.Launch, folder, data);
        if (lease == null) return 2;
        Console.WriteLine("held");
        Console.ReadLine();
        return 0;
    }

    private static async Task CheckInstanceAdmission(Instance game)
    {
        var session = new LauncherSession();
        string app = Path.Combine(AppContext.BaseDirectory, "PCLLF.Desktop.Tests.exe");
        foreach (var crash in new[] { false, true })
        {
            var start = new ProcessStartInfo(app)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                ArgumentList = { "--hold-fixture-instance", game.Folder, game.Data }
            };
            start.Environment.Remove("PCLLF_PREVIEW_HOME");
            using var other = Process.Start(start)!;
            try
            {
                Check(await other.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)) == "held",
                    "independent instance lease");
                using var conflict = session.Instances.TryReserve(InstanceOperation.Update, game.Folder.ToUpperInvariant());
                using var shared = session.Instances.TryReserve(InstanceOperation.Restore, Path.Combine(game.Data, "."));
                Check(conflict == null && shared == null && session.Instances.IsLocked(game.Folder) &&
                    !session.TryBeginCleanup(), "cross-process instance and shared save exclusion");
                if (crash) other.Kill();
                else other.StandardInput.Close();
                await other.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Check(crash || other.ExitCode == 0, "test lease owner closed");
            }
            finally
            {
                if (!other.HasExited) { other.Kill(); await other.WaitForExitAsync(); }
            }
            using var resumed = session.Instances.TryReserve(InstanceOperation.Update, game.Folder, game.Data);
            Check(resumed != null, "lease survived process exit");
        }
        Console.WriteLine("PASS cross-process shared instance, cleanup, graceful and forced lease release");
    }
}
