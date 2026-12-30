// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LoginType = PCL.ModLaunch.McLoginType;

namespace PCL
{
    public partial class FormMain
    {
        private ClassicAgentSession? _agentSession;
        private MyPageRight? _agentSettings;

        internal ClassicAgentSession AgentSession
        {
            get
            {
                if (_agentSession is null)
                {
                    _agentSession = new ClassicAgentSession(LauncherAgentRuntimeHost.Current.Conversation);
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
            var session = AgentSession;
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
