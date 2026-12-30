// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Shared;
using Classic = PCLLF.Classic.ClassicFrontend;
using PresentationControls = PCLLF.Presentation.Controls;

namespace PCL;

public sealed class ClassicShellFactory : IWpfShellFactory {
    public const string WallpaperCommand = WallpaperReaderWorker.Command;
    public const string ProductVersion = ModBase.VersionBaseName;
    public const string BuildType = ModBase.BuildTypeDisplay;
    public static int RunWallpaperWorker() => WallpaperReaderWorker.Run();
    public ShellKind Kind => ShellKind.Classic;
    internal static WpfShellHost? Host { get; private set; }
    public void Bind(WpfShellHost host) {
        LauncherApplicationServices.BindSession(host.Session);
        Host = host;
        ModLauncherUpdate.Bind(host);
        LauncherAgentRuntimeHost.Bind(host.Session);
        if (host.CanSwitch) Classic.PrepareWorkbench = () => {
            if (!host.Session.IsSwitching && Environment.ProcessorCount >= 4 && !ModWatcher.HasRunningMinecraft)
                _ = host.PrepareAsync(ShellKind.Modern);
        };
    }

    public System.Windows.Application CreateApplication() {
        var app = new Application();
        app.InitializeComponent();
        return app;
    }

    public ShellKind? ChooseInitialShell() => ShellKind.Classic;
    public void SavePreference(ShellKind kind) => Settings.SaveShellStyle((int)kind);
    public bool RecordOpening(ShellKind kind, ShellKind? previous) => false;
    public ResourceDictionary LoadResources() => new ClassicApplicationResources();

    public Task PrepareAsync(CancellationToken token) => ShellPreparation.CompileAsync([
        typeof(FormMain), typeof(PageLaunchLeft), typeof(PageLaunchRight),
        typeof(PageSetupLeft), typeof(PageSetupUI), typeof(PresentationControls.MyListItemView),
        typeof(PresentationControls.MyDropShadowView), typeof(PresentationControls.MyRadioButtonView), typeof(PresentationControls.MyCardView),
        typeof(PresentationControls.MyCheckBoxView), typeof(PresentationControls.MyIconButtonView), typeof(PresentationControls.ClassicFrost)
    ], token);

    public IWpfShell Create(ShellSnapshot? previous) {
        Action<int>? request = Host is { CanSwitch: true } host ? style => host.RequestSwitch((ShellKind)style) : null;
        try {
            var window = (FormMain)Classic.CreateWindow(request, previous != null);
            if (previous is { RouteId: "settings", SubPage: "appearance" }) window.PrepareSwitchPage();
            return new ClassicWindow(window);
        } catch {
            if (ModMain.FrmMain is { } partial) {
                try { try { partial.CloseForShellSwitch(); } finally { ShellNavigation.Release(partial); } }
                catch (Exception error) { Logger.Warn(error, "释放未完成的经典窗口失败"); }
            }
            throw;
        }
    }

    public void PresentLog(MeloongCore.LogBehavior behavior, string brief, string detail, bool firstCrash) =>
        PclLogger.Present(behavior, brief, detail, firstCrash);

    public void Notify(string message, bool error) => Classic.ShowSwitchMessage(message);

    private sealed class ClassicWindow(FormMain window) : IWpfShell {
        public Window Window => window;
        public ShellKind Kind => ShellKind.Classic;
        public ShellSnapshot Capture() => ShellNavigation.Capture(window);
        public void Restore(ShellSnapshot state) => ShellNavigation.Restore(window, state);
        public bool IsReady => window.IsShellWindowReady;
        public bool IsPageMounted => ShellNavigation.IsPageMounted(window);
        public string? SwitchBlockReason() => window.DescribeShellSwitchBlock();
        public void SetActive(bool active) {
            if (active) ModMain.FrmMain = window;
            Classic.SetActive(active);
        }
        public void PrepareEnter() => Classic.PrepareSwitchEnter(window);
        public Task AnimateAsync(bool entering) => Classic.PlaySwitch(window, entering);
        public void ResetAnimation() => Classic.ResetSwitch(window);
        public void RefreshStyle() => Classic.RefreshSwitcher(window);
        public void Commit(bool introduction) {
            if (window.IsShellReplacement) window.IsSizeSaveable = true;
            SetActive(true);
        }
        public bool HandleException(DispatcherUnhandledExceptionEventArgs args) => Classic.HandleDispatcherException(window, args);
        public void EndSession(bool confirm) => window.EndProgram(confirm);
        public ShellMusicSnapshot? CaptureAudio() => Classic.CaptureShellAudio();
        public void RestoreAudio(ShellMusicSnapshot audio) => Classic.RestoreShellAudio(audio);
        public ValueTask DisposeAsync() {
            try { window.CloseForShellSwitch(); }
            finally { ShellNavigation.Release(window); }
            return ValueTask.CompletedTask;
        }
    }
}
