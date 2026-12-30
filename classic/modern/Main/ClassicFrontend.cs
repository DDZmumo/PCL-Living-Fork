// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Threading;
using PCLCS;
using PCL;

namespace PCLLF.Classic;

/// <summary>Hosts the classic LF window on the launcher's STA thread.</summary>
public static partial class ClassicFrontend
{
    private static Action<int> RequestSwitch { get; set; }
    public static Action PrepareWorkbench { internal get; set; }
    private static bool _wpfInitialized;
    internal static bool IsActive { get; private set; }
    internal static bool HasLiveSwitch => RequestSwitch is not null;

    internal static void EnsureWpfInitialized() {
        if (_wpfInitialized) return;
        MeloongCore.Wpf.ModernTooltipService.IsScopeActive = static () =>
            ClassicShellFactory.Host is not { } host ||
            !host.Session.IsSwitching && host.Session.ActiveShell == PCLCS.Applications.ShellKind.Classic;
        MeloongCore.Wpf.Main.Init();
        _wpfInitialized = true;
    }

    public static Window CreateWindow(Action<int> requestSwitch, bool switching)
    {
        System.Windows.Application.Current.Dispatcher.VerifyAccess();
        EnsureWpfInitialized();
        RequestSwitch = requestSwitch;
        LauncherApplicationServices.PrepareSelection(switching);
        if (!switching) ModAnimation.AniControlEnabled++;
        try {
            var window = new FormMain(switching);
            if (!switching) ClassicStartupSplash.Attach(window); // a shell switch has its own depth motion
            return window;
        }
        catch {
            if (!switching) ModAnimation.AniControlEnabled--;
            throw;
        }
    }

    public static void CloseForSwitch(Window window) => ((FormMain)window).CloseForShellSwitch();

    /// <summary>Prepares the transparent classic frame before showing the replacement window.</summary>
    public static void PrepareSwitchEnter(Window window) => ClassicShellFade.PrepareEnter((FormMain)window);

    /// <summary>Plays the classic frame's entrance or exit.</summary>
    public static Task PlaySwitch(Window window, bool entering) => ClassicShellFade.Play((FormMain)window, entering);

    /// <summary>Shows the classic window again after a cancelled shell switch.</summary>
    public static void ResetSwitch(Window window) => ClassicShellFade.Reset((FormMain)window);

    public static bool IsWindowReady(Window window) => ((FormMain)window).IsShellWindowReady;

    public static string DescribeSwitchBlock(Window window) => ((FormMain)window).DescribeShellSwitchBlock();

    public static void ShowSwitchMessage(string message) => ModMain.Hint(message, ModMain.HintType.Red);

    public static void RefreshSwitcher(Window window)
    {
        Settings.Entries["UiShellStyle"].ValueCache.Clear();
        ModBase.IniClearCache("Setup");
        ModMain.FrmSetupUI?.RefreshShellStyleSelector();
    }

    public static void PrepareSwitchPage(Window window) => ((FormMain)window).PrepareSwitchPage();
    public static void OpenPersonalization(Window window) => ((FormMain)window).OpenShellPersonalization();

    public static ShellMusicSnapshot CaptureShellAudio() => ModMusic.CaptureShellAudio();
    public static void RestoreShellAudio(ShellMusicSnapshot snapshot) => ModMusic.RestoreShellAudio(snapshot);

    public static void SetActive(bool active)
    {
        if (IsActive == active) return;
        IsActive = active;
        ModMain.FrmMain?.SuspendForShellSwitch(!active);
        ModMusic.SetShellAudioActive(active);
        if (active && ModMain.FrmMain is not null) {
            ModMain.TimerMainStart();
            ModAnimation.AniStart();
        } else if (!active) {
            ModMain.StopShellTimer();
            ModAnimation.PauseShellAnimations();
        }
    }

    public static void EndSession(Window window) => ((FormMain)window).EndProgram(false);

    public static bool HandleDispatcherException(Window window, DispatcherUnhandledExceptionEventArgs args)
    {
        if (window is not FormMain main) return false;
        if (main.PageLeft is IDispatcherUnhandledException left) left.DispatcherUnhandledException(main, args);
        if (!args.Handled && main.PageRight is IDispatcherUnhandledException right) right.DispatcherUnhandledException(main, args);
        return args.Handled;
    }

    internal static bool TryRequestStyle(string value)
    {
        if (PCLCS.PackGuard.ProtectsSetting("UiShellStyle")) return true;
        if (RequestSwitch is not { } request) return false;
        if (value == "1") request(1);
        return true;
    }
}
