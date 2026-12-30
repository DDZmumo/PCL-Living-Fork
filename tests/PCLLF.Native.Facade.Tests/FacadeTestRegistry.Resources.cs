namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    private static void RegisterResources(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("file-tasks", FileTaskScenarios.Run);
        cases.Add("mod-dependencies", NativeDependencyChecks.Local);
        cases.Add("mod-dependency-online", NativeDependencyChecks.Online);
        cases.Add("mod-download-dependencies", _ => ModpackDownloadProcess.RunDependencyParent());
        cases.Add("updater", NativeUpdateChecks.Run);
        cases.Add("backup-resources", BackupResourceChecks.Run);
        cases.Add("instance-resource-sort", ResourceSortChecks.Run);
        cases.Add("resource-toolbar", LocalModSortChecks.RunToolbar);
        cases.Add("schematic-preview", SchematicPreviewChecks.Run);
        cases.Add("world-preview", WorldPreviewChecks.Run);
        cases.Add("preview-navigation", WorldPreviewChecks.Navigation);
        cases.Add("local-mod-update-marker", LocalModUpdateMarkerChecks.Run);
        cases.Add("world-backup-global", BackupResourceWorldChecks.RunGlobal);
        cases.Add("backup-preferences", BackupPreferenceChecks.Run);
        cases.Add("instance-list-scan", InstanceListScanChecks.Run);
        cases.Add("shell-instance-selection", ShellInstanceSelectionChecks.Run);
        cases.Add("shell-music-handoff", ShellMusicHandoffChecks.Run);
        cases.Add("shell-switch-memory", ShellSwitchMemoryChecks.Run);
        cases.Add("instance-clone", CloneNativeChecks.Run);
        cases.Add("modpack-update", ModpackUpdateChecks.Run);
        cases.Add("modpack-update-origins", ModpackUpdateChecks.RunOrigins);
        cases.Add("modpack-update-origins-more", ModpackUpdateChecks.RunOriginsMore);
        cases.Add("environment-history", EnvironmentHistoryChecks.Run);
        cases.Add("local-features", LocalFeatureChecks.Run);
        cases.Add("launch-dependencies", LaunchDependencyChecks.Run);
        cases.Add("dependency-graph", DependencyGraphChecks.Run);
        cases.Add("mod-star-relations", ModStarRelationChecks.Run);
        cases.Add("mod-connector", ConnectorChecks.Run);
        cases.Add("toolbox", ToolboxChecks.Run);
        cases.Add("visual-assets", VisualAssetChecks.Run);
        cases.Add("launcher-lifecycle", LauncherLifecycleChecks.Run);
        cases.Add("modpack-policy", ModpackPolicyChecks.Run);
        cases.Add("modpack-mode", environment =>
        {
            ModpackExportChecks.Run(environment);
            ModpackModeChecks.Run(environment);
        });
        cases.Add("review-fixes", ReviewFixesChecks.Run);
        cases.Add("map-install-recycle", MapInstallChecks.Run);
        cases.Add("resource-updates", ResourceUpdateChecks.Run);
    }
}
