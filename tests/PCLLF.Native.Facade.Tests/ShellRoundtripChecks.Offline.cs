// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
using System.Windows;
using System.Windows.Controls;
using PCL;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Agent.Core.Conversation;
using PCLLF.Wpf.Glass;
using Classic = classic::PCL;
using ClassicFrontend = classic::PCLLF.Classic.ClassicFrontend;
using ClassicLaunchHost = classicPresentation::PCLLF.Presentation.Launch.LegacyLaunchLeftHost<classic::PCL.ModMinecraft.McInstance>;
using ClassicHost = classicPresentation::PCLLF.Presentation.Windowing.LegacyMainWindowHost<
    classic::PCL.FormMain.PageStackData, classic::PCL.ModMinecraft.McInstance, classic::PCL.ModAnimation.AniData>;
using ModernHost = PCLLF.Presentation.Windowing.LegacyMainWindowHost<PCL.FormMain.PageStackData, PCL.ModMinecraft.McInstance, PCL.ModAnimation.AniData>;

namespace PCLLF.Native.Facade.Tests;

internal static partial class ShellRoundtripChecks {
    // Only the registry primitive for this one name is in memory. The product performs the
    // write, verifies its kind and restores the previous physical value after a failed write.
    private sealed class StyleStore : ILegacySettingsStore {
        internal string Value = "1";
        internal int Writes;
        internal bool FailOnce;
        public object GetValue(string name, object? defaultValue = null, bool doNotExpandEnvironmentNames = false) {
            Native.Check(name == "UiShellStyle" && doNotExpandEnvironmentNames, "Unexpected preference read.");
            return Value;
        }
        public SettingValueKind GetValueKind(string name) {
            Native.Check(name == "UiShellStyle", "Unexpected preference type check.");
            return SettingValueKind.String;
        }
        public void SetValue(string name, object value, SettingValueKind kind) {
            Native.Check(name == "UiShellStyle" && value is "0" or "1" && kind == SettingValueKind.String,
                "Unexpected preference write.");
            Value = (string)value;
            Writes++;
            if (FailOnce) {
                FailOnce = false;
                throw new IOException("Simulated failure after preference write.");
            }
        }
        public void DeleteValue(string name, bool throwOnMissingValue) => throw new InvalidOperationException("Unexpected delete.");
        public void Dispose() { }
    }

    private sealed class OfflinePorts : IDisposable {
        private readonly Stack<Action> undo = new();
        private int unexpected;
        internal readonly StyleStore Preference = new();
        internal readonly string InstancePath;

        internal OfflinePorts(string root) {
            try {
                var cache = LauncherAgentConfigStore.Storage;
                Native.Check(ReferenceEquals(cache, Classic.LauncherAgentConfigStore.Storage), "Separate Agent configurations.");
                Replace(cache, "_cached", new LauncherAgentConfig { Enabled = false });
                foreach (var item in Classic.Settings.Entries.Values) {
                    var values = item.ValueCache;
                    if (values.TryAdd("", item.DefaultValue!)) undo.Push(() => values.TryRemove("", out _));
                }
                GuardSettings(typeof(Settings));
                GuardSettings(typeof(Classic.Settings));
                PreserveBindings();
                Native.Cache("UiShellStyle", 1);
                Native.Cache(VisualProfiles.Key, (int)VisualProfile.Performance);
                Native.Cache("UiGlassWallpaperPath", "");
                Native.Cache("UiHiddenPageSetup", false);
                Native.Cache("UiHiddenSetupUi", false);
                Native.Cache("UiHiddenPageOther", false);
                Native.Cache("UiHiddenOtherAbout", false);
                Classic.ModBase.RunInUi();

                // Run real activation, animation ownership and hint code, but pump its timer ticks
                // explicitly. The normal foreground clock threads live until process termination.
                GuardClocks(typeof(ModMain), typeof(ModAnimation));
                GuardClocks(typeof(Classic.ModMain), typeof(Classic.ModAnimation));
                Native.Check(ModMusic.MusicNAudio == null && Classic.ModMusic.MusicNAudio == null,
                    "The offline fixture must not own an audio device.");
                var request = Native.Property(typeof(ClassicFrontend), "RequestSwitch");
                var oldRequest = request.GetValue(null);
                undo.Push(() => request.SetValue(null, oldRequest));
                request.SetValue(null, new Action<int>(_ => Forbidden("unsolicited style change")));

                string game = Path.Combine(root, "game") + Path.DirectorySeparatorChar;
                string version = Path.Combine(game, "versions", "offline");
                Directory.CreateDirectory(Path.Combine(version, "PCL"));
                File.WriteAllText(Path.Combine(version, "offline.json"),
                    """{"id":"offline","clientVersion":"1.21.4","type":"release","mainClass":"fixture.Main","libraries":[]}""");
                File.WriteAllText(Path.Combine(version, "PCL", "Setup.ini"), "VersionLoginMethod:offline\r\n");
                var selection = LauncherApplicationServices.SelectionOwner.Runtime;
                var folder = selection.FolderCache;
                var original = selection.Instance;
                undo.Push(() => { selection.FolderCache = folder; selection.Instance = original; });
                selection.FolderCache = game;
                var instance = new ModMinecraft.McInstance(version);
                selection.Instance = instance;
                InstancePath = instance.PathVersion;
            } catch {
                Dispose();
                throw;
            }
        }

        private void Replace(object owner, string field, object value) {
            var previous = Native.Get(owner, field);
            undo.Push(() => Native.Set(owner, field, previous));
            Native.Set(owner, field, value);
        }

        private void PreserveBindings() {
            // Bind the two real factories to the test coordinator once. Restoring the prior
            // host by calling Bind again would register duplicate update providers there.
            var modern = LauncherShellSession.Host;
            var classicHost = Native.Property(typeof(Classic.ClassicShellFactory), "Host");
            var legacy = classicHost.GetValue(null);
            var prepare = ClassicFrontend.PrepareWorkbench;
            var active = Program.ShellHost.Session.ActiveShell;
            undo.Push(() => {
                LauncherShellSession.Host = modern;
                classicHost.SetValue(null, legacy);
                ClassicFrontend.PrepareWorkbench = prepare;
                Program.ShellHost.Session.InitializeShell(active);
            });
            foreach (var type in new[] { typeof(LauncherApplicationServices), typeof(Classic.LauncherApplicationServices) }) {
                var flag = Native.Field(type, "selectionBound");
                var previous = flag.GetValue(null);
                undo.Push(() => flag.SetValue(null, previous));
            }
        }

        private void GuardSettings(Type settings) {
            const string path = @"HKEY_CURRENT_USER\Software\PCL Living Fork";
            var host = Native.Get(Native.Field(settings, "Backend").GetValue(null)!, "host")!;
            var read = (Func<string, string, string?, string?>)Native.Get(host, "ReadRegistry")!;
            var open = (Func<string, bool, bool, ILegacySettingsStore?>)Native.Get(host, "OpenRegistry")!;
            Replace(host, "ReadRegistry", new Func<string, string, string?, string?>((folder, key, fallback) =>
                folder == path && key == "UiShellStyle" ? Preference.Value : read(folder, key, fallback)));
            Replace(host, "OpenRegistry", new Func<string, bool, bool, ILegacySettingsStore?>((folder, write, create) =>
                folder == LfRegistryStorage.Folder && write && create ? Preference : open(folder, write, create)));
        }

        private void GuardClocks(Type main, Type animation) {
            var timer = Native.Get(Native.Field(main, "NativeTimers").GetValue(null)!, "host")!;
            Replace(timer, "StartThread", new Action<Action, string>((_, name) => {
                if (name is not ("Timer Main" or "Timer Main Fool")) Forbidden("unexpected timer");
            }));
            var engine = Native.Get(Native.Field(animation, "LegacySharedService").GetValue(null)!, "host")!;
            Replace(engine, "StartThread", new Action<Action, string, ThreadPriority>((_, name, _) => {
                if (name != "Animation") Forbidden("unexpected animation worker");
            }));
        }

        internal Window Create(ShellKind kind, ShellSnapshot? previous) {
            Window window;
            if (kind == ShellKind.Modern) {
                LauncherApplicationServices.PrepareSelection(previous != null);
                var modern = new FormMain(Modern, true);
                // The fixture supplies a local selection instead of account and skin startup.
                // Keep the genuine replacement controller, Loaded observers and page projection.
                modern.Loaded -= (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), modern,
                    Native.Method(typeof(FormMain), "FormMain_Loaded"));
                modern.GlassPreviewState = () => new GlassLauncherViewState {
                    IsHome = false, SelectedNavigationId = modern.GlassPageCode, PageTitle = "Offline fixture",
                    InstanceName = "offline", HasInstance = true, CanLaunch = false, ReduceMotion = true,
                    AccountName = "fixture", UseDarkText = true
                };
                modern.Loaded += (_, _) => {
                    Native.Call(typeof(FormMain), "CompleteGlassLaunchSelection", modern);
                    var controller = Native.Get(modern, "Controller")!;
                    Native.Call(controller.GetType(), "LoadReplacement", controller);
                };
                window = modern;
            } else {
                Native.Check(previous is { RouteId: "settings", SubPage: "appearance" },
                    "Refusing to mount a login or custom homepage in the offline classic fixture.");
                Classic.LauncherApplicationServices.PrepareSelection(true);
                var classicWindow = (Classic.FormMain)Activator.CreateInstance(typeof(Classic.FormMain), Native.Flags,
                    null, [new Action<ClassicHost>(Legacy), true], null)!;
                GuardLogin();
                classicWindow.PrepareSwitchPage();
                Native.Check(classicWindow.PageRight is Classic.PageSetupUI &&
                    classicWindow.PanMainLeft.Child is Classic.PageSetupLeft, "Classic did not preload the isolated page.");
                window = classicWindow;
            }
            window.ShowActivated = window.ShowInTaskbar = window.AllowDrop = window.Topmost = false;
            window.IsEnabled = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -30000;
            window.Width = 1100;
            window.Height = 680;
            return window;
        }

        private void GuardLogin() {
            var native = Native.Get(Classic.ModMain.FrmLaunchLeft, "Native")!;
            var host = (ClassicLaunchHost)Native.Get(native, "host")!;
            Native.Set(native, "hasSkinSite", new Func<bool>(() => false));
            host.LoginType = () => 0;
            host.SetLoginType = _ => Forbidden("login write");
            host.ReadString = _ => "";
            host.StartAutoLogin = () => Forbidden("automatic login");
            host.StartGame = () => Forbidden("game launch");
            host.SetSelected = _ => Forbidden("reselection");
            host.RunInNewThread = (_, _, _) => Forbidden("version scan");
            var account = new Border();
            host.ReadPage = _ => account;
            host.ReloadPage = (_, _) => { };
        }

        private void Modern(ModernHost host) {
            host.IsAdmin = host.IsDebug = host.PackEnabled = () => false;
            host.ApplyPackVisibility = _ => { };
            host.ThemeRefresh = _ => { };
            host.StartFolderLoader = host.RefreshHidden = host.ThemeRefreshMain = () => { };
            host.RefreshBackground = (_, _) => { };
            host.RefreshMusic = (_, _) => Forbidden("audio discovery");
            host.StartClientList = host.JavaInitialize = () => Forbidden("startup lookup");
            host.ForceExit = () => Forbidden("exit");
            host.NewThread = (_, _, _) => Forbidden("startup thread");
            host.LaunchButton = () => Forbidden("game launch");
            host.WriteSetting = ObserveWindowSetting;
            host.CheckUpdates = _ => Forbidden("update check");
        }

        private void Legacy(ClassicHost host) {
            host.IsAdmin = host.IsDebug = host.PackEnabled = () => false;
            host.ApplyPackVisibility = _ => { };
            host.ThemeRefresh = _ => { };
            host.StartFolderLoader = host.RefreshHidden = host.ThemeRefreshMain = () => { };
            host.RefreshBackground = (_, _) => { };
            host.RefreshMusic = (_, _) => Forbidden("audio discovery");
            host.JavaInitialize = host.StartClientList = () => { };
            host.NewThread = (work, name, _) => {
                if (name != "初始化经典版本列表") Forbidden("startup thread");
                work();
            };
            host.ForceExit = () => Forbidden("exit");
            host.LaunchButton = () => Forbidden("game launch");
            host.WriteSetting = ObserveWindowSetting;
            host.CheckUpdates = _ => Forbidden("update check");
        }

        private void ObserveWindowSetting(string key, object? value) {
            // The first workbench also uses the replacement constructor. Its first size
            // notification can follow Commit. Never persist fixture dimensions to Setup.ini.
            if (key is not ("WindowHeight" or "WindowWidth") || value is not double size || !(size > 0))
                Forbidden("setting " + key);
        }

        private void Forbidden(string port) {
            Interlocked.Increment(ref unexpected);
            throw new InvalidOperationException("Forbidden offline shell operation: " + port);
        }

        public void Dispose() {
            while (undo.TryPop(out var restore)) restore();
            Native.Check(unexpected == 0, "A forbidden shell action was attempted.");
        }
    }
}
