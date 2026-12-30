using System;
using LaunchHost = global::PCLCS.LegacyLaunchHost<global::PCL.ModMinecraft.McInstance, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>;

namespace PCL
{
    public static partial class ModLaunch
    {
        private static void BindLaunchShell(LaunchHost host)
        {
            host.RefreshButtons = new Action(() => global::PCL.ModMain.FrmLaunchLeft.RefreshButtonsUI());
            host.RefreshPageAfterSwitch = new Action(() => global::PCL.ModMain.FrmLaunchLeft.RefreshPage(false, false));
            host.LoginPage = new Action(() => global::PCL.ModMain.FrmLaunchLeft.PageChangeToLogin());
            host.ClearLaunchLog = new Action(() => global::PCL.ModMain.FrmLaunchRight.LabLog.Text = "");
            host.LaunchingPage = new Action(() => global::PCL.ModMain.FrmLaunchLeft.PageChangeToLaunching());
            host.RefreshLaunching = () => ModMain.FrmLaunchLeft?.RequestLaunchingRefresh();
            host.RefreshRecentVisibility = new Action(() => global::PCL.ModMain.FrmLaunchRight?.UpdateRecentWorldVisibility());
            host.RefreshLoginPage = new Action(() => global::PCL.ModMain.FrmLaunchLeft.RefreshPage(true, false));
            host.RefreshRecentWorlds = new Action(() => global::PCL.ModMain.FrmLaunchRight?.RefreshRecentWorlds());
            host.AppendLog = new Action<global::System.String>(Text => global::PCL.ModMain.FrmLaunchRight.LabLog.AppendText(Text));
            host.RamGb = new Func<global::PCL.ModMinecraft.McInstance, global::System.Double>(Instance => global::PCL.PageInstanceSetup.GetRam(Instance));
        }

        private static void RefreshVisibleKeybindings()
        {
            if (global::PCL.ModMain.FrmMain?.PageRight is global::PCL.PageInstanceKeybindings)
                ((global::PCL.PageInstanceKeybindings)global::PCL.ModMain.FrmMain.PageRight).RefreshBindings();
        }

        private static global::System.String CurrentLoginValidation(global::System.Int32 Kind)
        {
            switch (((global::PCL.ModLaunch.McLoginType)(Kind)))
            {
                case global::PCL.ModLaunch.McLoginType.Ms:
                    {
                        return global::PCL.ModMain.FrmLoginMs.IsVaild();
                    }
                case global::PCL.ModLaunch.McLoginType.Legacy:
                    {
                        return global::PCL.ModMain.FrmLoginLegacy.IsVaild();
                    }
                case global::PCL.ModLaunch.McLoginType.Nide:
                    return "请在账号页重新选择登录方式。";
                case global::PCL.ModLaunch.McLoginType.Auth:
                    {
                        return GlassSkinSites.CurrentForLaunch() is not null ? "" : "请先在账号页选择外置登录角色。";
                    }

                default:
                    {
                        return "未知的登录方式";
                    }
            }
        }

        private static global::System.String ValidateLoginData(global::System.Int32 Kind, global::PCL.ModLaunch.McLoginData Data)
        {
            switch (((global::PCL.ModLaunch.McLoginType)(Kind)))
            {
                case global::PCL.ModLaunch.McLoginType.Ms:
                    {
                        return global::PCL.PageLoginMs.IsVaild((global::PCL.ModLaunch.McLoginMs)Data);
                    }
                case global::PCL.ModLaunch.McLoginType.Legacy:
                    {
                        return global::PCL.PageLoginLegacy.IsVaild((global::PCL.ModLaunch.McLoginLegacy)Data);
                    }
                case global::PCL.ModLaunch.McLoginType.Nide:
                    return "请在账号页重新选择登录方式。";
                case global::PCL.ModLaunch.McLoginType.Auth:
                    {
                        var login = (McLoginServer)Data;
                        return login.SkinSite is not null ? "" : "请先在账号页选择外置登录角色。";
                    }

                default:
                    {
                        return "未知的登录方式";
                    }
            }
        }

        private static global::PCL.ModLaunch.McLoginData ReadLoginInput(global::System.Int32 Kind, global::System.Boolean Skin)
        {
            switch (((global::PCL.ModLaunch.McLoginType)(Kind)))
            {
                case global::PCL.ModLaunch.McLoginType.Legacy:
                    {
                        return global::PCL.PageLoginLegacy.GetLoginData();
                    }
                case global::PCL.ModLaunch.McLoginType.Ms:
                    {
                        return (Skin) ? (global::PCL.PageLoginMsSkin.GetLoginData()) : (global::PCL.PageLoginMs.GetLoginData());
                    }
                case global::PCL.ModLaunch.McLoginType.Auth:
                    {
                        if (GlassSkinSites.CurrentForLaunch() is { } character) {
                            return new McLoginServer(McLoginType.Auth) {
                                SkinSite = character, Token = "Auth", UserName = character.Account.Username,
                                BaseUrl = global::PCLCS.AuthlibEndpoint.ForServer(character.Site.Server), Description = "外置登录"
                            };
                        }
                        return new McLoginServer(McLoginType.Auth) { Token = "Auth", Description = "外置登录" };
                    }

                default:
                    {
                        return (global::PCL.ModLaunch.McLoginData)null;
                    }
            }
        }

        private static global::PCLCS.LegacyLaunchSize LauncherPixelSize()
        {
            return new global::PCLCS.LegacyLaunchSize(global::PCL.ModBase.GetPixelSize(global::PCL.ModMain.FrmMain.PanForm.ActualWidth), global::PCL.ModBase.GetPixelSize(global::PCL.ModMain.FrmMain.PanForm.ActualHeight));
        }

        private static global::System.Int32 ConfirmDependencies(global::PCLCS.LegacyLaunchDependencyReport Report, global::PCLCS.LegacyLaunchDependencyPlan Plan, global::System.Boolean AfterRepair)
        {
            global::PCL.ModDependencyInspector.InspectionReport Original = (global::PCL.ModDependencyInspector.InspectionReport)Report.Source;
            var originalPlan = AfterRepair ? null : (ModDependencyAutoFill.Plan)Plan.Source;
            string caption = AfterRepair ? "前置已处理，仍有模组问题需要核对。" : "请检查以下模组问题。";
            return LaunchDependencyCheck.Confirm(Report, review => ModMain.MyMsgBoxConfirmContent(caption, "启动前模组检查",
                AfterRepair ? "返回 Mod 管理" : originalPlan.ActionText, () => new ModDependencyCheckView(Original, originalPlan, review),
                "取消启动", "仍然启动", WarningButton: 3));
        }

        private static void OpenDependencyMods(global::PCL.ModMinecraft.McInstance Instance)
        {
            global::PCL.PageInstanceLeft.Instance = Instance;
            global::PCL.ModMain.FrmMain.PageChange((global::PCL.FormMain.PageStackData)global::PCL.FormMain.PageType.InstanceSetup, global::PCL.FormMain.PageSubType.InstanceMod);
        }
    }
}
