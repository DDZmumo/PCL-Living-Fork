// LF window-specific Java controls. Repository LICENCE applies.
namespace PCL
{
    public static partial class ModJava
    {
        private static void ReloadCurrentJava() => PageInstanceLeft.ReloadCurrentJava();

        public static void UpdateJavaLists()
        {
            global::PCL.ModBase.RunInUi(() =>
        {
            global::PCL.ModMain.FrmSetupLaunch?.UpdateJavaList();
            global::PCL.ModMain.FrmInstanceSetup?.UpdateJavaList();
        });
        }

        private static void SwitchToInstanceSetup(global::PCL.ModMinecraft.McInstance Instance)
        {
            global::PCL.ModBase.RunInUi(() =>
        {
            global::PCL.PageInstanceLeft.Instance = Instance;
            global::PCL.ModMain.FrmMain?.PageChange((global::PCL.FormMain.PageStackData)global::PCL.FormMain.PageType.InstanceSetup, global::PCL.FormMain.PageSubType.InstanceJava);
        });
        }
        private static void DisableJavaSettings()
        {
            if (global::PCL.ModMain.FrmInstanceSetup is not null)
                global::PCL.ModBase.RunInUiWait(() => global::PCL.ModMain.FrmInstanceSetup.ComboArgumentJava.IsEnabled = false);
        }
        private static void RestoreJavaSettings()
        {
            if (global::PCL.ModMain.FrmInstanceSetup is not null)
            {
                global::PCL.ModBase.RunInUiWait(() =>
                        {
                            global::PCL.SettingService.RefreshSettings(global::PCL.ModMain.FrmInstanceSetup.ComboArgumentJava);
                            global::PCL.SettingService.RefreshSettings(global::PCL.ModMain.FrmInstanceSetup.ComboArgumentJavaSelect);
                            global::PCL.ModMain.FrmInstanceSetup.ComboArgumentJava.IsEnabled = true;
                        });
            }
        }
    }
}
