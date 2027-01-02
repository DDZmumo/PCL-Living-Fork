// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using PCLLF.Desktop.TestFixtures;
using WindowsHost = PCLLF.Host.Windows.Program;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static readonly Stopwatch Elapsed = new();
    private static int result = 1;

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Requires an interactive Windows desktop.");
        if (args is ["--hold-fixture-instance", var folder, var data]) return HoldInstance(folder, data);
        if (args is ["--wait", ..]) return RunReplacement(args);
        var jdk = Environment.GetEnvironmentVariable("JAVA_HOME") ?? throw new IOException("Set JAVA_HOME to JDK 21.");
        var temp = Directory.CreateTempSubdirectory("lf-ava-");
        try
        {
            var profile = Directory.CreateDirectory(Path.Combine(temp.FullName, "工作区 한")).FullName;
            Environment.SetEnvironmentVariable("PCLLF_PREVIEW_HOME", profile);
            Prepare(profile, jdk);
            if (args is ["--sample-warp", var expected]) return SampleWarp(profile, expected);
            using var profileLease = PCLLF.Host.Windows.WindowsSession.Enter(args);
            Check(profileLease is { Secondary: false }, "exclusive isolated launcher profile");
            if (WindowSampling.Enabled)
            {
                new Platform.Preferences(Path.Combine(profile, "game"), "", false).Save();
                new Backend.WorkspaceData { VisualMode = 1, Motion = true, LauncherWidth = 1005, LauncherHeight = 634 }.Save();
            }
            var sampling = WindowSampling.Enabled ? new WindowSampling() : null;
            Elapsed.Start();
            var builder = WindowsHost.Build(profileLease);
            bool preview = args is ["--workbench-switch", _];
#if WORKBENCH_PREVIEW
            if (preview) builder.AfterSetup(b => PCLLF.Host.Windows.WindowsWorkbenchLink.Attach(b, Path.GetFullPath(args[1])));
#else
            Check(!preview, "Build the comparison fixture with src/Avalonia/windows_preview.py --test");
            Check(typeof(WindowsHost).Assembly.GetType("PCLLF.Host.Windows.WindowsWorkbenchLink") == null,
                "ModernOnly must exclude the comparison launcher");
#endif
            builder.AfterSetup(_ => Dispatcher.UIThread.Post(() => Run(profile, jdk, sampling, profileLease!, preview), DispatcherPriority.Background))
                .StartWithClassicDesktopLifetime(preview ? ["--workbenches"] : []);
            if (replacementReady != null && result == 0)
            {
                Check(profileLease!.Tray == null, "window released the tray before the lease");
                profileLease.Dispose();
                Check(replacementReady.WaitOne(TimeSpan.FromSeconds(45)), "replacement loaded and released the same profile");
                using var next = PCLLF.Host.Windows.WindowsSession.Enter([]);
                Check(next is { Secondary: false }, "replacement released the session");
                Console.WriteLine("PASS language restart in a second process, selected instance, preferences and lease");
            }
            return result;
        }
        finally { replacementReady?.Dispose(); temp.Delete(true); }
    }

    private static void Prepare(string profile, string jdk)
    {
        var game = Path.Combine(profile, "game");
        var version = Directory.CreateDirectory(Path.Combine(game, "versions", "1.21.1")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "assets", "indexes"));
        File.WriteAllText(Path.Combine(game, "assets", "indexes", "test.json"), "{}");
        File.WriteAllText(Path.Combine(version, "1.21.1.json"), """
            {"id":"1.21.1","type":"release","javaVersion":{"majorVersion":21},
             "libraries":[],"assetIndex":{"id":"test"},"mainClass":"net.minecraft.client.main.Main",
             "arguments":{"jvm":["-Djava.library.path=${natives_directory}","-cp","${classpath}"],
                          "game":["--gameDir","${game_directory}","--test","世界 한 🌍"]}}
            """);
        var classes = Path.GetDirectoryName(profile)!;
        using var compiler = Process.Start(new ProcessStartInfo(Path.Combine(jdk, "bin", "javac.exe"))
        {
            WorkingDirectory = classes,
            ArgumentList = { "-encoding", "UTF-8", "-d", ".", Path.Combine(AppContext.BaseDirectory, "Main.java") },
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true
        })!;
        var errors = compiler.StandardError.ReadToEndAsync();
        var output = compiler.StandardOutput.ReadToEndAsync();
        Check(compiler.WaitForExit(30000), "JDK fixture compile timeout");
        Check(compiler.ExitCode == 0, "JDK fixture compilation " + errors.Result + output.Result);
        using var zip = ZipFile.Open(Path.Combine(version, "1.21.1.jar"), ZipArchiveMode.Create);
        const string name = "net/minecraft/client/main/Main.class";
        zip.CreateEntryFromFile(Path.Combine(classes, name), name);
    }

    private static void Check(bool value, string description)
    {
        if (!value) throw new InvalidOperationException(description);
    }

    private static void Snapshot(TopLevel window, string name)
    {
        if (Environment.GetEnvironmentVariable("PCLLF_AVA_EVIDENCE") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        using var image = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size, 1));
        image.Render(window);
        image.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static async Task Until(Func<bool> condition, string action)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            if (limit.Elapsed.TotalSeconds > 20) throw new TimeoutException(action);
            await Task.Delay(30);
        }
    }

    private static async void Run(string profile, string jdk, WindowSampling? sampling, PCLLF.Host.Windows.WindowsSession session, bool preview)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            throw new InvalidOperationException("Desktop lifetime missing");
        try
        {
            await Until(() => lifetime.MainWindow is { IsVisible: true, DataContext: Workbench }, "open Win32 window");
            var window = lifetime.MainWindow!;
            var vm = (Workbench)window.DataContext!;
            if (((MainWindow)window).Starting)
            {
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Loaded);
                if (sampling == null && ((MainWindow)window).Starting) Snapshot(window, "windows-startup");
            }
            await Until(() => !vm.Scanning && vm.Selected != null && window.Bounds.Width > 0 && !((MainWindow)window).Starting,
                "scan instance and release startup feedback");
            Console.WriteLine($"Win32 main window and selection {Elapsed.ElapsedMilliseconds} ms, scaling {window.RenderScaling:P0}");
            Check(vm.Selected is { Id: "1.21.1", Problem: null } && vm.Root == Path.Combine(profile, "game"), "empty profile selection");
#if WORKBENCH_PREVIEW
            if (preview)
            {
                await CheckWorkbenchSwitch((MainWindow)window, vm, profile);
                result = 0;
                return;
            }
#endif
            Check(vm.OpenWindowsShell == null, "normal ModernOnly build must not advertise WPF");
            if (sampling != null)
            {
                Route[] pages = [Route.System, Route.Appearance, Route.DownloadSettings, Route.Experiments];
                Task Frame()
                {
                    var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.RequestAnimationFrame(_ => completed.TrySetResult());
                    return completed.Task;
                }
                await sampling.Run("Avalonia", window.RenderScaling, window.Bounds.Width, window.Bounds.Height,
                    Frame, i => { vm.Go(pages[i]); window.UpdateLayout(); Check(vm.Page == pages[i], "navigation"); },
                    away =>
                    {
                        window.WindowState = away ? WindowState.Minimized : WindowState.Normal;
                        if (!away) window.Activate();
                    }, () => window.IsVisible && window.IsHitTestVisible && window.WindowState == WindowState.Normal);
                result = 0;
                return;
            }
            await Task.Delay(800);
            CheckEmbeddedFonts(window);
            Snapshot(window, "windows-home");
            if (Environment.GetEnvironmentVariable("PCLLF_AVA_HANDOFF") == "1")
            {
                await CheckHandoff((MainWindow)window, vm);
                await CheckTray((MainWindow)window, vm, session);
                await BeginLanguageRestart((MainWindow)window, vm);
                return;
            }
            await CheckShell(window, vm);
            await CheckCustomHome(window, vm);
            await CheckModernGuide((MainWindow)window, vm);
            await CheckAgentHelp(window, vm);
            await CheckAppearance(window, vm);
            await CheckGlassParity(window, vm);
            await CheckSettings(window, vm, jdk);
            await CheckJavaParity(window, vm);
            await CheckGlassChoices(window, vm);
            await CheckInputParity(window, vm);
            await CheckTooltipParity(window, vm);
            await CheckMenuParity(window, vm);
            await CheckMessageDialog(window, vm);
            await CheckLaunchDecisions(window, vm);
            await CheckManagedInstances((MainWindow)window, vm);
            await CheckPanelParity(window, vm);
            await CheckToastParity(window, vm);
            await CheckWindowsMultiplayer(window, vm);
            await CheckTaskParity(window, vm);
            await CheckProfileSessionAsync((MainWindow)window, vm);
            var java = Path.Combine(jdk, "bin", "java.exe");
            vm.JavaPath = java;
            await vm.CheckJavaAsync();
            vm.Data.Visibility = 2;
            vm.Data.ConfirmStop = false;
            vm.Data.Memory = 512;
            var culture = CultureInfo.CurrentCulture;
            var language = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Check(vm.NeedsDemoChoice, "first offline launch requires a decision");
            async Task ChooseTrial(bool accepted)
            {
                await Until(() => window.Title == PCLCS.LauncherText.Get("正版验证") &&
                    window.GetVisualDescendants().OfType<Border>().Any(x => x.Classes.Contains("messageCard")), "show trial decision");
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Check(lifetime.Windows.All(w => w == window || !w.IsVisible), "trial decision must stay in the launcher");
                var dialog = window.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("messageCard"));
                var button = dialog.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Content as string == PCLCS.LauncherText.Get(accepted ? "试玩" : "返回"));
                if (!accepted) Snapshot(window, "windows-access");
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            var declined = vm.StartAsync();
            await ChooseTrial(false);
            await declined;
            Check(!vm.Running && !File.Exists(Path.Combine(profile, "logs", "LastGameRun.json")), "cancel before starting JVM");
            foreach (var (mode, outcome) in new[] { ("normal", "Normal"), ("logging", "Normal"), ("background", "Normal"), ("early", "Abnormal"), ("crash", "Crashed"), ("cancel", "Abnormal"), ("offline", "Normal") })
            {
                if (mode == "offline")
                    CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
                Check(!vm.Scanning && !vm.Working && vm.IsHome, "launcher busy before " + mode);
                File.WriteAllText(Path.Combine(vm.Root, "mode"), mode);
                // A stale automatic choice can still exist on disk. Simulate a
                // replaced installation without executing an untrusted program.
                vm.JavaPath = mode == "normal" ? Path.Combine(vm.Root, "mode") : java;
                vm.ShowLog = mode == "logging";
                bool ready = false;
                void Visibility(bool started, int _) => ready |= started;
                vm.VisibilityRequested += Visibility;
                var task = vm.StartAsync();
                if (mode != "offline") await ChooseTrial(true);
                if (mode == "logging")
                {
                    try { await CheckGameLogWindow((MainWindow)window, vm, task); }
                    finally
                    {
                        File.WriteAllText(Path.Combine(vm.Root, "release-log-test"), "ok");
                        await task.WaitAsync(TimeSpan.FromSeconds(30));
                    }
                }
                if (mode == "background")
                {
                    var shell = (MainWindow)window;
                    var count = shell.GameReclaims;
                    await Until(() => task.IsCompleted || ready && !window.IsVisible, "hide on actual JVM readiness");
                    Check(!task.IsCompleted, "background fixture cannot finish before the checks");
                    await Until(() => shell.GameReclaims > count || task.IsCompleted, "one-shot game cache release");
                    Check(shell.GameReclaims == count + 1 && !task.IsCompleted &&
                        Wallpaper.Scene(vm)?.ResidentWallpapers == 0 && shell.DesktopGlass == null,
                        "hidden game releases wallpaper and native glass");
                    Check(vm.Log.Contains("jvm-log-test-4999") && !vm.Log.Contains("jvm-log-test-1" + Environment.NewLine),
                        "a bounded log tail survives the background trim");
                    File.WriteAllText(Path.Combine(vm.Root, "release-test"), "ok");
                }
                if (mode == "cancel")
                {
                    await Until(() => task.IsCompleted || vm.Log.Contains("fixture-args-ok cancel"), "start cancellable JVM");
                    Check(vm.Launching && window.IsVisible, "no speculative ready");
                    await CheckStopConfirmation(vm);
                    await vm.StopAsync();
                }
                await task.WaitAsync(TimeSpan.FromSeconds(35));
                vm.VisibilityRequested -= Visibility;
                if (mode == "normal")
                {
                    Check(vm.SelectedJava != null && vm.Selected!.Accepts(vm.SelectedJava) &&
                        vm.JavaPath == vm.SelectedJava.Path && vm.Log.Contains(PCLCS.LauncherText.Get("原先选择的 Java 已失效或不再兼容。")),
                        "stale automatic Java selection recovers without changing the launch target");
                    Console.WriteLine("PASS stale automatic Java selection, rediscovery and single launch");
                }
                Check(vm.Log.Contains("fixture-args-ok " + mode), mode + ": " + vm.Status + " " + vm.Log);
                using var state = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile, "logs", "LastGameRun.json")));
                var record = state.RootElement;
                Check(record.GetProperty("Outcome").GetString() == outcome, mode + ": " + vm.Status + " " + vm.Log + " " + record);
                Check(ready == (mode is "normal" or "offline" or "crash" or "background" or "logging") && window.IsVisible && !vm.Running && !vm.Launching, "ready/restore " + mode);
                if (mode == "background") await Until(() => Wallpaper.Scene(vm)?.ResidentWallpapers > 0 &&
                    ((MainWindow)window).DesktopGlass != null, "restore scene after real game exit");
                if (mode == "crash") Check(vm.LogVisible && record.GetProperty("ExitCode").GetInt32() == 42, "crash details");
                if (mode is "early" or "crash" or "logging")
                {
                    await Until(() => ((MainWindow)window).OutputWindow is { IsVisible: true, RetainedCount: > 0 },
                        "detached log after " + mode);
                    Check(vm.IsHome && window.IsEnabled && !window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "LogLayer"),
                        "launch failure cannot cover the home page");
                }
                else Check(((MainWindow)window).OutputWindow == null, "unexpected automatic log for " + mode);
                ((MainWindow)window).OutputWindow?.Close();
                await Until(() => !vm.LogVisible && ((MainWindow)window).OutputWindow == null, "log close releases its reader");
                Console.WriteLine($"PASS {mode} -> {outcome}, JVM Unicode arguments, preview restored");
            }
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = language;
            await Measure(window);
            vm.Go(Route.Logs);
            await Task.Delay(900);
            Snapshot(window, "windows-logs");
            vm.Go(Route.About);
            await Task.Delay(900);
            Snapshot(window, "windows-about");
            await CheckWorkbenchState(vm);
            await CheckProjectNotes(window, vm);
            await CheckInstanceFolders(window, vm);
            await CheckModernPages(window, vm);
            await CheckWorldPreviewParity(window, vm);
            if (Environment.GetEnvironmentVariable("PCLLF_AVA_CAPTURE_MATRIX") == "1")
                await CaptureModernWindows(window, vm);
            await CheckLists(window, vm);
            await CheckGallery(window);
            await CheckWpfSettings(window, vm, profile);
            result = 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); }
        finally { if (result != 0 || replacementReady == null) lifetime.Shutdown(result); }
    }

    private static async Task Measure(Window window)
    {
        await Task.Delay(3000);
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var idle = Stopwatch.StartNew();
        await Task.Delay(2000);
        process.Refresh();
        var busy = (process.TotalProcessorTime - cpu).TotalSeconds / idle.Elapsed.TotalSeconds;
        Console.WriteLine($"Idle {busy:P2} of one core, private {process.PrivateMemorySize64 / 1048576d:F1} MiB");
        var intervals = new List<double>();
        var compositor = ElementComposition.GetElementVisual(window)!.Compositor;
        for (int i = 0; i < 61; i++)
        {
            var previous = Stopwatch.GetTimestamp();
            window.InvalidateVisual();
            await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TimeSpan.FromSeconds(3));
            if (i > 0) intervals.Add(Stopwatch.GetElapsedTime(previous).TotalMilliseconds);
        }
        intervals.Sort();
        Console.WriteLine($"60 composition batches p50 {intervals[29]:F1} ms p95 {intervals[56]:F1} ms");
    }

}
