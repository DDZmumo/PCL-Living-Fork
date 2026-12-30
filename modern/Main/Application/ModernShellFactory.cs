// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Shared;

namespace PCL;

public sealed class ModernShellFactory : IWpfShellFactory {
    public const string WallpaperCommand = WallpaperReaderWorker.Command;
    public const string ProductVersion = ModBase.VersionBaseName;
    public const string BuildType = ModBase.BuildTypeDisplay;
    public static int RunWallpaperWorker() => WallpaperReaderWorker.Run();
    public ShellKind Kind => ShellKind.Modern;

    public void Bind(WpfShellHost host) {
        LauncherApplicationServices.BindSession(host.Session);
        LauncherShellSession.Host = host;
        ModLauncherUpdate.Bind(host);
        LauncherAgentRuntimeHost.Bind(host.Session);
    }

    private ResourceDictionary? resources;
    public System.Windows.Application CreateApplication() {
        var app = new Application();
        app.InitializeComponent();
        resources = app.Resources;
        return app;
    }
    public ResourceDictionary LoadResources() => resources ?? throw new InvalidOperationException("工作台资源尚未初始化。");

    public ShellKind? ChooseInitialShell() {
        try {
            if (ShellStyleChooser.IsPending) {
                int initial = ModBase.ReadIni("Setup", "UiShellStyle", "1") == "0" ? 0 : 1;
                int? selected = ShellStyleChooser.AskOnce(initial, out bool canceled);
                if (canceled) return null;
                if (selected.HasValue) return (ShellKind)selected.Value;
            }
        } catch (Exception error) { Logger.Warn(error, "选择启动界面失败，按当前设置启动"); }
        return Settings.Get<int>("UiShellStyle") == 0 ? ShellKind.Classic : ShellKind.Modern;
    }

    public void SavePreference(ShellKind kind) => Settings.SaveShellStyle((int)kind);
    public bool RecordOpening(ShellKind kind, ShellKind? previous) =>
        OnboardingBackend.RecordShellOpened(kind == ShellKind.Classic, previous == ShellKind.Classic);

    public Task PrepareAsync(CancellationToken token) => ShellPreparation.CompileAsync([
        typeof(FormMain), typeof(GlassShellIntegration), typeof(GlassLauncherView), typeof(GlassPersonalizationPage),
        typeof(GlassPageResources), typeof(GlassSidebarColorEditor), typeof(GlassVisualColorPicker),
        typeof(GlassPageLayout), typeof(GlassFloatingAction), typeof(GlassCommandChrome), typeof(GlassSurface),
        typeof(GlassControls), typeof(GlassMusicPlayer), typeof(GlassAudioVisualizer)
    ], token);

    public IWpfShell Create(ShellSnapshot? previous) {
        bool switching = previous != null;
        LauncherApplicationServices.PrepareSelection(switching);
        if (!switching) ModAnimation.AniControlEnabled++;
        try {
            return new ModernWindow(new FormMain(null, switching));
        } catch {
            if (!switching) ModAnimation.AniControlEnabled--;
            if (ModMain.FrmMain is { } partial) {
                try { try { partial.CloseForShellSwitch(); } finally { ShellNavigation.Release(partial); } }
                catch (Exception error) { Logger.Warn(error, "释放未完成的工作台窗口失败"); }
            }
            throw;
        }
    }

    public void PresentLog(MeloongCore.LogBehavior behavior, string brief, string detail, bool firstCrash) =>
        PclLogger.Present(behavior, brief, detail, firstCrash);

    public void Notify(string message, bool error) {
        if (error) ModMain.Hint(message, ModMain.HintType.Red);
        else ModMain.Hint(message);
    }

    private sealed class ModernWindow(FormMain window) : IWpfShell {
        public Window Window => window;
        public ShellKind Kind => ShellKind.Modern;
        public ShellSnapshot Capture() => ShellNavigation.Capture(window);
        public void Restore(ShellSnapshot state) => ShellNavigation.Restore(window, state);
        public bool IsReady => window.IsShellWindowReady;
        public bool IsPageMounted => ShellNavigation.IsPageMounted(window);
        public string? SwitchBlockReason() => window.DescribeShellSwitchBlock();
        public void SetActive(bool active) {
            if (active) ModMain.FrmMain = window;
            window.SuspendForShellSwitch(!active);
            if (active) {
                ModMusic.SetShellAudioActive(true);
                ModMain.TimerMainStart();
                ModAnimation.AniStart();
            } else {
                ModMain.TimerMainStop();
                ModAnimation.PauseShellAnimations();
                ModMusic.SetShellAudioActive(false);
            }
        }
        public void PrepareEnter() {
            window.PrepareShellSwitchEnter();
            window.MinWidth = 0;
        }
        public Task AnimateAsync(bool entering) => window.PlayShellSwitch(entering);
        public void ResetAnimation() => window.ResetShellSwitch();
        public void RefreshStyle() {
            Settings.Entries["UiShellStyle"].ValueCache.Clear();
            ModBase.IniClearCache("Setup");
            window.RefreshShellSwitcher();
        }
        public void Commit(bool introduction) {
            if (window.IsShellReplacement) window.IsSizeSaveable = true;
            if (introduction) window.ShowClassicSwitchIntroduction();
        }
        public bool HandleException(DispatcherUnhandledExceptionEventArgs args) => false; // handled by the application
        public void EndSession(bool confirm) => window.EndProgram(confirm);
        public ShellMusicSnapshot? CaptureAudio() => ModMusic.CaptureShellAudio();
        public void RestoreAudio(ShellMusicSnapshot audio) => ModMusic.RestoreShellAudio(audio);
        public ValueTask DisposeAsync() {
            try { window.CloseForShellSwitch(); }
            finally { ShellNavigation.Release(window); }
            return ValueTask.CompletedTask;
        }
    }
}
