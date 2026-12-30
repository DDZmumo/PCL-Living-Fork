using System;
using LaunchHost = global::PCLCS.LegacyLaunchHost<global::PCL.ModMinecraft.McInstance, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>;

namespace PCL
{
    public static partial class ModLaunch
    {
        private static void BindLaunchShell(LaunchHost host)
        {
            host.RefreshButtons = FormMain.RefreshRecentWorldVisibility;
            host.RefreshPageAfterSwitch = () => FormMain.RefreshLaunchAccount(false, false);
            host.LoginPage = FormMain.RefreshRecentWorldVisibility;
            host.ClearLaunchLog = FormMain.ClearLaunchLog;
            host.LaunchingPage = FormMain.RefreshRecentWorldVisibility;
            host.RefreshLaunching = FormMain.RefreshLaunchProgress;
            host.RefreshRecentVisibility = FormMain.RefreshRecentWorldVisibility;
            host.RefreshLoginPage = () => FormMain.RefreshLaunchAccount(true, false);
            host.RefreshRecentWorlds = FormMain.RefreshRecentWorlds;
            host.AppendLog = FormMain.AppendLaunchLog;
            host.RamGb = new Func<global::PCL.ModMinecraft.McInstance, global::System.Double>(Instance => global::PCL.LauncherMemory.ForInstance(Instance));
        }

        private static void RefreshVisibleKeybindings()
        {
            global::PCL.ModMain.FrmMain?.RefreshInstanceKeybindings();
        }

        private static string CurrentLoginValidation(int kind) =>
            (McLoginType)kind == McLoginType.Nide ? "请在账号页重新选择登录方式。" : ValidateLoginData(kind, ReadLoginInput(kind, false));

        private static string ValidateLoginData(int kind, McLoginData data) => (McLoginType)kind switch {
            McLoginType.Ms => LauncherAccountSession.ValidateMicrosoft((McLoginMs)data),
            McLoginType.Legacy => LauncherAccountSession.ValidateOffline((McLoginLegacy)data),
            McLoginType.Auth => ((McLoginServer)data).SkinSite is not null ? "" : "请先在账号页选择外置登录角色。",
            McLoginType.Nide => "请在账号页重新选择登录方式。",
            _ => "未知的登录方式"
        };

        private static McLoginData ReadLoginInput(int kind, bool skin) => (McLoginType)kind switch {
            McLoginType.Legacy => LauncherAccountSession.OfflineLaunchInput(),
            McLoginType.Ms => LauncherAccountSession.MicrosoftLaunchInput(),
            McLoginType.Auth when GlassSkinSites.CurrentForLaunch() is { } character => new McLoginServer(McLoginType.Auth) {
                SkinSite = character, Token = "Auth", UserName = character.Account.Username,
                BaseUrl = global::PCLCS.AuthlibEndpoint.ForServer(character.Site.Server), Description = "外置登录"
            },
            McLoginType.Auth => new McLoginServer(McLoginType.Auth) { Token = "Auth", Description = "外置登录" },
            _ => null
        };

        private static global::PCLCS.LegacyLaunchSize LauncherPixelSize()
        {
            return new global::PCLCS.LegacyLaunchSize(global::PCL.ModBase.GetPixelSize(global::PCL.ModMain.FrmMain.GlassView.BodyFrame.ActualWidth), global::PCL.ModBase.GetPixelSize(global::PCL.ModMain.FrmMain.GlassView.BodyFrame.ActualHeight));
        }

        private static global::System.Int32 ConfirmDependencies(global::PCLCS.LegacyLaunchDependencyReport Report, global::PCLCS.LegacyLaunchDependencyPlan Plan, global::System.Boolean AfterRepair)
        {
            var report = (ModDependencyInspector.InspectionReport)Report.Source;
            var plan = AfterRepair ? null : (ModDependencyAutoFill.Plan)Plan.Source;
            string caption = AfterRepair ? "前置已处理，仍有模组问题需要核对。" : "请检查以下模组问题。";
            string action = AfterRepair ? "返回 Mod 管理" : plan.ActionText;
            const string title = "启动前模组检查";
            return LaunchDependencyCheck.Confirm(Report, review => ModMain.MyMsgBoxConfirmContent(caption, title, action,
                () => new GlassModDependencyCheckView(caption, report, plan, review), "取消启动", "仍然启动", WarningButton: 3));
        }

        private static void OpenDependencyMods(global::PCL.ModMinecraft.McInstance Instance)
        {
            global::PCL.LauncherInstanceContext.Instance = Instance;
            global::PCL.ModMain.FrmMain.PageChange((global::PCL.FormMain.PageStackData)global::PCL.FormMain.PageType.InstanceSetup, global::PCL.FormMain.PageSubType.InstanceMod);
        }
    }
}
