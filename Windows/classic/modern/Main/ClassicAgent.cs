// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Classic;
using LoginType = PCL.ModLaunch.McLoginType;

namespace PCLLF.Classic
{
    public interface IClassicAgentSession : IDisposable
    {
        FrameworkElement CreateHome(ScrollViewer original);
        FrameworkElement SettingsView { get; }
        void OpenSettings();
        void OpenCrashDiagnosis(string text, ILauncherRepairSession? repair = null);
        bool IsBusy { get; }
    }

    public static partial class ClassicFrontend
    {
        internal static Func<IClassicAgentSession>? AgentFactory { get; private set; }
        internal static Func<bool>? AgentEnabled { get; private set; }
        internal static event Action? AgentConfigChanged;
        public static void NotifyAgentConfigChanged() => AgentConfigChanged?.Invoke();

        public static void ConfigureAgent(Func<IClassicAgentSession> create, Func<bool> enabled)
        {
            AgentFactory = create;
            AgentEnabled = enabled;
        }

        public static void OpenAgentSettings() => PCL.ModMain.FrmMain?.OpenAgentSettings();

        public static string? AgentInstanceName => PCL.ModMinecraft.McInstanceSelected?.Name;
        public static void AdoptSharedPage(FrameworkElement view) => PCL.ClassicGlassBridge.AdoptPage(view);

        public static ILauncherWorkspaceBridge CreateAgentWorkspace() => new PCL.LauncherAgentWorkspaceBridge();

        public static LauncherAgentHostBridges CreateAgentBridges(ISystemPlatformBridge platform, IWorldPreviewBridge worlds) => new()
        {
            Workspace = CreateAgentWorkspace(),
            Settings = new PCL.LauncherAgentSettingsBridge(),
            Accounts = new PCL.LauncherAgentAccountBridge(),
            Diagnostics = new PCL.LauncherAgentDiagnosticsBridge(),
            WorldPreview = worlds,
            Platform = platform
        };
    }
}

namespace PCL
{
    public partial class FormMain
    {
        private IClassicAgentSession? _agentSession;
        private MyPageRight? _agentSettings;

        internal IClassicAgentSession? AgentSession
        {
            get
            {
                if (_agentSession is null && ClassicFrontend.AgentFactory is { } create)
                {
                    _agentSession = create();
                    Closed += (_, _) =>
                    {
                        _agentSession?.Dispose();
                        _agentSession = null;
                        _agentSettings = null;
                    };
                }
                return _agentSession;
            }
        }

        internal void OpenAgentSettings() => PageChange(PageType.Other, PageSubType.OtherAgent);

        internal MyPageRight AgentSettingsPage()
        {
            if (_agentSettings != null) return _agentSettings;
            var session = AgentSession ?? throw new InvalidOperationException("LivingAgent 服务尚未初始化。");
            var view = session.SettingsView;
            _agentSettings = new MyPageRight { Child = view, AnimationSections = (view as ContentControl)?.Content as Panel };
            if (_agentSettings.AnimationSections?.Children.OfType<MyScrollViewer>().SingleOrDefault() is { } scroll)
            {
                _agentSettings.PanScroll = "PanAgentScroll";
                NameScope.SetNameScope(_agentSettings, new NameScope());
                _agentSettings.RegisterName(_agentSettings.PanScroll, scroll);
            }
            _agentSettings.PageEntering += session.OpenSettings;
            return _agentSettings;
        }
    }

    // The shared account tools must operate on the login pages owned by this window.
    internal static class LauncherAccountSession
    {
        internal static bool MicrosoftSignedIn => ClassicAccountOps.MicrosoftSignedIn(ModMain.FrmLaunchLeft);
        internal static LoginType Current => ClassicAccountOps.CurrentMethod(ModMain.FrmLaunchLeft) switch
        {
            AccountMethod.Microsoft => LoginType.Ms,
            AccountMethod.External => LoginType.Auth,
            _ => LoginType.Legacy
        };
        internal static string OfflineName => LaunchPageRuntime.Skins.OfflineAccountName();
        internal static IReadOnlyList<string> SavedMicrosoftNames() => ClassicAccountOps.SavedMicrosoftAccounts();
        internal static bool SelectPrimary(LoginType type)
        {
            if (ModMain.FrmLaunchLeft is not { } source || !InstanceLogin.AllowSwitch(type)) return false;
            ClassicAccountOps.UseMethod(source, type == LoginType.Ms ? AccountMethod.Microsoft : AccountMethod.Offline);
            if (type == LoginType.Ms) {
                source.RefreshPage(false, false);
                ModMain.FrmLoginMsSkin?.Reload(false);
            }
            return true;
        }
        internal static void SelectOffline(string name) => ClassicAccountOps.UseOffline(ModMain.FrmLaunchLeft, name);
        internal static bool RemoveSavedAccount(string name, bool microsoft) => ClassicAccountOps.DeleteAccount(name, microsoft);
        internal static Task<bool> SelectExternalCharacterAsync(object owner, SkinSiteCharacter target,
            Dispatcher dispatcher, Func<bool> cancelled, HttpClient? transport = null, CancellationToken cancellationToken = default) =>
            ClassicAccountOps.UseCharacterAsync(ModMain.FrmLaunchLeft, target, transport: transport, cancellationToken: cancellationToken);
        internal static void ApplyExternalSelection() => ModMain.FrmLaunchLeft?.RefreshPage(true, false);
    }
}
