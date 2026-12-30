namespace PCL
{
    public partial class CrashAnalyzer
    {
        private static void OpenRestorePoint(global::PCL.ModMinecraft.McInstance TargetInstance, global::PCL.RecentEnvironmentChangesReport Report)
        {
            global::PCL.LauncherInstanceContext.Instance = TargetInstance;
            var window = ModMain.FrmMain;
            var historyRoute = FormMain.PageSubType.InstanceRestorePoints;
            var page = window.GlassInstanceNavigation.GetPage(historyRoute);
            ((PageInstanceRestorePoints)page).FocusPoint(Report.BaselineId);
            window.PageChange(FormMain.PageType.InstanceSetup, historyRoute);
        }
    }
}
