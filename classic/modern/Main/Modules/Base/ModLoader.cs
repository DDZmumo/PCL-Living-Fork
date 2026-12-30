using PCLCS.Loaders;

namespace PCL
{
    // LF 的公开类型、事件委托、字段和原 UI/调度接线保留；完整加载器算法由 C# 承载。
    public static partial class ModLoader
    {
        static ModLoader() { }
        internal static void EnsureApplicationServicesInitialized() { }
        private static void RefreshDownloadButton() => ModMain.FrmMain?.BtnExtraDownload?.ShowRefresh();

        public enum LoaderFolderRunType
        {
            RunOnUpdated,
            ForceRun,
            UpdateOnly
        }

        private readonly static LegacyLoaderFolders<LoaderBase, PCL.ModBase.LoadState, PCL.MyLoading.MyLoadingState> NativeFolders = new LegacyLoaderFolders<LoaderBase, PCL.ModBase.LoadState, PCL.MyLoading.MyLoadingState>();
        public static bool LoaderFolderRun(LoaderBase Loader, string FolderPath, LoaderFolderRunType Type, int MaxDepth = 0, string ExtraPath = "", bool WaitForExit = false)
        {
            return NativeFolders.Run(Loader, FolderPath, (LegacyLoaderFolderRunType)Type, MaxDepth, ExtraPath, WaitForExit);
        }
    }
}
