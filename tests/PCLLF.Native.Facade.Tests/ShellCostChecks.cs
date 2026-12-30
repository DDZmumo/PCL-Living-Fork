// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
using ClassicLaunch = classicPresentation::PCLLF.Presentation.Launch;
using ClassicInstance = classic::PCL.ModMinecraft.McInstance;
using System.Diagnostics;
using System.Runtime;
using System.Windows;
using System.Windows.Controls;
using PCL;
using PCLLF.Wpf.Glass;
using Classic = classic::PCLLF.Classic.ClassicFrontend;

namespace PCLLF.Native.Facade.Tests;

// Fresh facade process per direction. The real resource dictionaries, BAML and layout
// run offscreen. Profile IO, service startup and account login remain detached.
internal sealed class ShellCostChecks {
    private readonly string target;
    private readonly Stopwatch clock = new();
    private long allocated, previous, jit;
    private double compileMs;
    private readonly bool warm;
    private int round;
    internal ShellCostChecks(string target) {
        this.target = target;
        warm = Environment.GetEnvironmentVariable("PCLLF_HOT_SHELL") == "1";
    }

    internal void Prepare() {
        if (!warm) return;
        Start(-1);
        // The optional warm-up is supplied by the product and never creates a hidden window.
        var preparation = Program.ShellHost.PrepareAsync(target == "classic" ?
            PCLCS.Applications.ShellKind.Classic : PCLCS.Applications.ShellKind.Modern);
        VisualAssetChecks.Pump(() => preparation.IsCompletedSuccessfully, "local switch warm-up", 9000);
        Mark("warmup");
    }
    internal void Start(int pass) {
        round = pass;
        jit = JitInfo.GetCompiledMethodCount(true);
        compileMs = JitInfo.GetCompilationTime(true).TotalMilliseconds;
        previous = 0;
        allocated = GC.GetAllocatedBytesForCurrentThread();
        clock.Restart();
    }
    internal void Mark(string name) {
        long now = clock.ElapsedTicks;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        double rate = 1000d / Stopwatch.Frequency;
        long methods = JitInfo.GetCompiledMethodCount(true);
        double cpu = JitInfo.GetCompilationTime(true).TotalMilliseconds;
        Console.WriteLine(FormattableString.Invariant($"SWCOST,{target},{warm},{round},{name},{(now-previous)*rate:F3},{now*rate:F3},{bytes-allocated},{methods-jit},{cpu-compileMs:F3}"));
        jit = methods;
        compileMs = cpu;
        previous = now;
        allocated = bytes;
    }

    internal static void ShowPreviousShell() {
        // Start from a dispatcher that has already built classic controls and rendered
        // a window. Do not charge the workbench for loading WPF itself in this scenario.
        ShellSwitchMemoryChecks.CheckClassicRelease(false, window => {
            bool ready = false;
            window.ContentRendered += (_, _) => ready = true;
            window.Show();
            VisualAssetChecks.Pump(() => ready, "first frame of prior shell");
        });
        VisualAssetChecks.Drain();
    }

    internal void Modern(FormMain targetWindow, GlassLauncherView view) {
        bool rendered = false;
        targetWindow.ContentRendered += (_, _) => rendered = true;
        targetWindow.PrepareShellSwitchEnter();
        targetWindow.Show();
        Mark("show");
        targetWindow.OpenShellPersonalization();
        Native.Call(typeof(FormMain), "RefreshGlassShell", targetWindow);
        Mark("settings");
        targetWindow.UpdateLayout();
        Mark("layout");
        VisualAssetChecks.Pump(() => rendered && view.PageContentHost.Content is GlassPersonalizationPage { IsLoaded: true },
            "workbench personalization first frame", 8000);
        Mark("content");
        targetWindow.ResetShellSwitch();
    }

    internal void ClassicShell() {
        Prepare();
        bool verify = Environment.GetEnvironmentVariable("PCLLF_SHELL_VERIFY") == "1";
        var retired = new List<WeakReference>();
        for (int pass = 0; pass < 2; pass++) {
            Start(pass);
            var resources = Program.ShellHost.Resources(PCLCS.Applications.ShellKind.Classic);
            Mark("dictionary");
            var previous = ShellSwitchMemoryChecks.CheckClassicRelease(false, window => {
                Mark("window");
                Classic.PrepareSwitchPage(window);
                var left = (classic::PCL.PageSetupLeft)((Border)window.FindName("PanMainLeft")).Child;
                var settings = (classic::PCL.PageSetupUI)((Border)window.FindName("PanMainRight")).Child;
                Native.Check(window.PageCurrent == classic::PCL.FormMain.PageType.Setup &&
                    window.PageCurrentSub == classic::PCL.FormMain.PageSubType.SetupUI &&
                    settings.Child.Visibility == Visibility.Visible && !classic::PCL.ModMain.FrmLaunchLeft.IsLoaded &&
                    !classic::PCL.ModMain.FrmLaunchRight.IsLoaded, "Classic replacement visited the home page.");
                // Keep the real Loaded handlers for both panels even in timing runs.
                // Music ownership is only transferred after the target has its first frame.
                classic::PCL.ModMusic.MusicAllList = pass == 0 ? null : [];
                classic::PCL.ModMusic.MusicWaitingList = pass == 0 ? null : [];
                var music = (classic::PCL.MyCard)settings.FindName("CardMusic");
                music.Title = "pending";
                Mark("settings");
                bool rendered = false;
                window.ContentRendered += (_, _) => rendered = true;
                Classic.PrepareSwitchEnter(window);
                window.Show();
                Mark("show");
                window.UpdateLayout();
                Mark("layout");
                VisualAssetChecks.Pump(() => rendered && settings.IsLoaded, "classic settings first frame", 8000);
                Mark("content");
                Native.Check(((classic::PCL.MyListItem)left.FindName("ItemUI")).Checked &&
                    ((classic::PCL.MyRadioButton)window.FindName("BtnTitleSelect3")).Checked &&
                    settings.IsVisible && settings.Child.IsVisible && !classic::PCL.ModMain.FrmLaunchRight.IsLoaded &&
                    music.Title == "背景音乐", "Classic first frame did not finish loading personalization.");
                Classic.ResetSwitch(window);
                if (verify) {
                    VerifyMusicTransfer(settings, pass == 0);
                    ReturnToLaunch(window, pass == 0);
                }
            }, resources);
            retired.Add(previous);
            VisualAssetChecks.Drain();
        }
        if (verify) {
            // The settings page is cached across switches, the owning windows must not be.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            VisualAssetChecks.Drain();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            Native.Check(retired.All(x => !x.IsAlive), "A cached settings page kept its owner alive.");
            Console.WriteLine("PASS reused settings released both closed classic windows.");
        }
    }

    private static void VerifyMusicTransfer(classic::PCL.PageSetupUI settings, bool fresh) {
        var card = (classic::PCL.MyCard)settings.FindName("CardMusic");
        var detail = (FrameworkElement)settings.FindName("PanMusicDetail");
        var volume = (FrameworkElement)settings.FindName("PanMusicVolume");
        var clear = (FrameworkElement)settings.FindName("BtnMusicClear");
        bool Ready(int count) {
            var visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return card.Title == (count == 0 ? "背景音乐" : $"背景音乐（{count} 首）") &&
                volume.Visibility == visibility && clear.Visibility == visibility && detail.Visibility == visibility;
        }
        Native.Check(Ready(0), "Personalization failed before playlist handoff. Title=" + card.Title);
        // These paths are deliberately absent. Display the count from the playback
        // snapshot; do not enumerate files or start playback on the UI thread.
        foreach (string[] tracks in new string[][] { ["one.wav", "two.wav"], [] }) {
            Classic.RestoreShellAudio(new PCLCS.ShellMusicSnapshot("", TimeSpan.Zero, TimeSpan.Zero,
                PCLCS.ShellMusicState.Stop, tracks, tracks, [], Task.CompletedTask));
            VisualAssetChecks.Pump(() => Ready(tracks.Length), "playlist handoff count " + tracks.Length);
        }
        Console.WriteLine($"PASS actual classic personalization Loaded before playlist handoff, fresh={fresh}.");
    }

    // Test completion both before and after the first actual Loaded of the launch column.
    // No auto-login, user profile or instance enumeration is permitted.
    private static void ReturnToLaunch(classic::PCL.FormMain window, bool finishEarly) {
        var panel = (Border)window.FindName("PanMainLeft");
        var launch = classic::PCL.ModMain.FrmLaunchLeft;
        var native = Native.Get(launch, "Native")!;
        var host = (ClassicLaunch.LegacyLaunchLeftHost<ClassicInstance>)Native.Get(native, "host")!;
        Native.Set(native, "hasSkinSite", (Func<bool>)(() => false));
        var instance = new ClassicInstance(Path.Combine(AppContext.BaseDirectory, "versions", "fixture-return"));
        ClassicInstance? selected = null;
        Action? lookup = null;
        int queued = 0, writes = 0, attempts = 0;
        host.Folder = () => AppContext.BaseDirectory;
        host.ReadIniVersion = _ => "fixture-return";
        host.CreateInstance = _ => instance;
        host.CheckInstance = _ => true;
        host.InstanceName = _ => "fixture-return";
        host.InstancePath = _ => AppContext.BaseDirectory;
        host.IsParentPath = host.AllowsInstance = _ => true;
        host.InstanceListState = host.FolderListState = () => ClassicLaunch.LegacyLaunchPanelState.Finished;
        host.Selected = () => selected;
        host.SetSelected = x => { selected = x; ++writes; };
        host.LoginType = () => 0;
        host.ReadBoolean = _ => false;
        host.ReadString = _ => "";
        host.SetLoginType = _ => {};
        host.BindListStates = _ => {};
        host.RunInNewThread = (check, _, _) => { ++queued; lookup = check; };
        host.Dispatch = work => work();
        host.StartAutoLogin = () => ++attempts;
        host.LoginAble = () => "";
        var account = new Border();
        host.ReadPage = _ => account;
        host.ReloadPage = (_, _) => {};
        host.ModpackMode = () => false;
        host.ApplyModpackLayout = () => {};
        Classic.OpenPersonalization(window);
        Native.Check(lookup != null && queued == 1 && !launch.IsLoaded, "Replacement did not initialize the selection.");
        if (finishEarly) lookup!();
        var button = (classic::PCL.MyButton)launch.FindName("BtnLaunch");
        var label = (TextBlock)launch.FindName("LabVersion");
        var accountPanel = ((Panel)launch.FindName("PanInput")).Children.Cast<UIElement>()
            .Single(c => c.GetType().Name == "ClassicAccountPanel");
        var poll = (System.Windows.Threading.DispatcherTimer)Native.Get(accountPanel, "_poll")!;
        panel.Child = launch;
        VisualAssetChecks.Pump(() => button.IsLoaded && poll.IsEnabled, "load the launch column");
        if (!finishEarly) lookup!();
        VisualAssetChecks.Pump(() => label.Text == "fixture-return" && button.IsEnabled, "restore the selected launch button");
        Native.Check(queued == 1 && writes == 1 && attempts == 0 && selected == instance &&
            button.Text == "启动游戏", "Extra login, repeated lookup or incorrect button after replacement.");
        var activity = PCLCS.LauncherActivity.For(window);
        activity.SetSleeping(true);
        Native.Check(!poll.IsEnabled, "Account poll still active during game sleep.");
        activity.SetSleeping(false);
        Native.Check(poll.IsEnabled, "Account poll never resumed.");
        panel.Child = null;
        VisualAssetChecks.Pump(() => !poll.IsEnabled, "detach the account poll");
        Console.WriteLine($"PASS selected instance and account polling after shell switch, early={finishEarly}.");
    }
}
