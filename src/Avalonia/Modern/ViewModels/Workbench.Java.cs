using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench
{
    partial void OnSelectedJavaChanged(JavaRuntime? value)
    {
        if (value == null) return;
        JavaPath = value.Path;
    }

    private long javaRevision;
    private CancellationTokenSource? javaScan;
    private static readonly StringComparer JavaPaths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public bool PrioritizeJava(IReadOnlyList<JavaRuntime> ordered)
    {
        if (PCLCS.PackGuard.Locked(PCLCS.PackFeature.Java)) { Notify("整合包 Java 设置为只读。"); return false; }
        javaRevision++;
        javaScan?.Cancel();
        var before = (Runtimes, Data.JavaPriority, SelectedJava, JavaPath);
        Runtimes = ordered.DistinctBy(j => j.Path, JavaPaths).ToArray();
        Data.JavaPriority = Runtimes.Select(j => j.Path).ToList();
        ResolveJava(Selected?.Java ?? 17, preservePath: false);
        if (TrySave()) return true;
        (Runtimes, Data.JavaPriority, SelectedJava, JavaPath) = before;
        return false;
    }

    private void ResolveJava(int major, bool preservePath = true)
    {
        SelectedJava = Selected is { } game
            ? JavaDiscovery.SelectForGame(Runtimes, preservePath ? JavaPath : null, game)
            : JavaDiscovery.SelectCompatible(Runtimes, preservePath ? JavaPath : null, major);
        JavaPath = SelectedJava?.Path ?? "";
    }

    [RelayCommand]
    public Task DetectAsync() => ScanJavaAsync(null);

    private async Task ScanJavaAsync(CancellationToken? start)
    {
        var revision = ++javaRevision;
        javaScan?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token, start ?? default);
        javaScan = scan;
        JavaScanning = true;
        try
        {
            var found = await runtime.DiscoverJavaAsync(scan.Token, JavaPath);
            if (revision != javaRevision || scan.IsCancellationRequested)
            {
                if (start.HasValue) throw new OperationCanceledException(scan.Token);
                return;
            }
            Runtimes = found;
            ResolveJava(Selected?.Java ?? 17);
            if (start.HasValue) return;
            if (JavaPath.Length == 0 && Selected is { Problem: null } game &&
                Data.For(game).EffectiveJavaMode is 0 or 1 && AutomaticJavaRuntime.Supported)
                Report(PCLCS.LauncherText.Format("需要 Java {0}，启动时将自动检查并安装。", game.Java), false);
            else if (JavaPath.Length == 0) Report($"需要 Java {Selected?.Java ?? 17} {DesktopTarget.Current.JavaArch}，请在 Java 设置中指定。");
            else if (Selected is { Problem: null } && SelectedJava != null) Report("就绪 · " + AccountMethod, false);
        }
        catch (Exception) when (!start.HasValue && (revision != javaRevision || scan.IsCancellationRequested)) { }
        catch (Exception e) when (!start.HasValue) { Report(e.Message); }
        finally
        {
            if (javaScan == scan)
            {
                javaScan = null;
                JavaScanning = false;
                OnPropertyChanged(nameof(UnconfirmedJavaPaths));
            }
        }
    }

    [RelayCommand]
    public async Task BrowseJavaAsync()
    {
        if (PCLCS.PackGuard.Locked(PCLCS.PackFeature.Java)) { Notify("整合包 Java 设置为只读。"); return; }
        try
        {
            if (await desktop.PickExecutableAsync() is not { } path) return;
            JavaPath = path;
            await CheckJavaAsync();
        }
        catch (Exception e) { Report("请手动输入 Java 路径 · " + e.Message); }
    }

    [RelayCommand]
    public async Task CheckJavaAsync()
    {
        if (PCLCS.PackGuard.Locked(PCLCS.PackFeature.Java)) { Notify("整合包 Java 设置为只读。"); return; }
        var revision = ++javaRevision;
        javaScan?.Cancel();
        var path = JavaPath;
        try
        {
            var java = await runtime.ProbeJavaAsync(JavaDiscovery.NormalizeExecutable(path), Lifetime.Token);
            if (revision != javaRevision || path != JavaPath || Lifetime.IsCancellationRequested) return;
            JavaPath = SelectedJava?.Path ?? "";
            if (!java.Supports(java.Major)) { Report($"检测到 Java {java.Major} {java.Arch}，需要 {DesktopTarget.Current.JavaArch}。"); return; }
            if (!PrioritizeJava(Runtimes.Prepend(java).ToArray())) return;
            Report(java.Supports(Selected?.Java ?? 17) ? $"Java {java.Major} {DesktopTarget.Current.JavaArch} 验证通过。" :
                $"已添加 Java {java.Major}，当前实例需要 Java {Selected?.Java ?? 17}。", false);
        }
        catch (Exception) when (revision != javaRevision || path != JavaPath || Lifetime.IsCancellationRequested) { }
        catch (Exception e)
        {
            JavaPath = SelectedJava?.Path ?? "";
            Report(e.Message);
        }
    }
}
