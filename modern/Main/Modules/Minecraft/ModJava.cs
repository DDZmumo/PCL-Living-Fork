// LF window-specific Java controls. Repository LICENCE applies.
namespace PCL
{
    public static partial class ModJava
    {
        private static void ReloadCurrentJava() => LauncherInstanceContext.ReloadCurrentJava();

        public static void UpdateJavaLists()
        {
            global::PCL.ModBase.RunInUi(() =>
        {
            global::PCL.ModMain.FrmMain?.RefreshJavaPages();
        });
        }

        private static void SwitchToInstanceSetup(global::PCL.ModMinecraft.McInstance Instance)
        {
            global::PCL.ModBase.RunInUi(() =>
        {
            global::PCL.LauncherInstanceContext.Instance = Instance;
            global::PCL.ModMain.FrmMain?.PageChange((global::PCL.FormMain.PageStackData)global::PCL.FormMain.PageType.InstanceSetup, global::PCL.FormMain.PageSubType.InstanceJava);
        });
        }
        private static void DisableJavaSettings() => UpdateJavaLists();
        private static void RestoreJavaSettings() => UpdateJavaLists();
    }
}
