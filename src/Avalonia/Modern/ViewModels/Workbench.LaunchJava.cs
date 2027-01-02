// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    // Pinned and instance-folder modes must never silently switch executables.
    // Only trusted local discoveries and the official Mojang catalog can fill a gap.
    private async Task PrepareJavaAsync(Instance game, int mode, CancellationTokenSource stop, Action checkSelection)
    {
        Status = LauncherText.Get("正在重新检查本机 Java…");
        await ScanJavaAsync(stop.Token);
        checkSelection();
        if (!string.IsNullOrWhiteSpace(runtime.JavaPath(JavaPath, Runtimes))) return;
        if (!AutomaticJavaRuntime.Supported)
            throw new IOException(LauncherText.Get("请在此平台的 Java 设置中选择本机运行时。"));

        bool installing = true;
        var updates = new Progress<Transfer>(p =>
        {
            if (!installing || launch != stop || LaunchStep > 1 || stop.IsCancellationRequested) return;
            LaunchLevel = Math.Max(LaunchLevel, LaunchProgress.Java(p));
            Status = p.Total > 0 ? $"{LauncherText.Get(p.Stage ?? p.Label)} · {p.Done} / {p.Total}" : LauncherText.Get(p.Label);
        });
        Append($"正在为 {game.Id} 准备 Java {game.Java}…");
        var installed = await AutomaticJavaRuntime.PrepareAsync(game, Data.For(game), Data.Parallelism,
            updates, stop.Token);
        installing = false;
        checkSelection();
        // A repair may have replaced an incompatible entry at the same path.
        Runtimes = Runtimes.Where(j => !JavaPaths.Equals(j.Path, installed.Path)).Append(installed).ToArray();
        if (mode == 0) SelectedJava = installed;
        if (!Data.JavaPriority.Contains(installed.Path, JavaPaths)) Data.JavaPriority.Add(installed.Path);
        Save();
    }
}
