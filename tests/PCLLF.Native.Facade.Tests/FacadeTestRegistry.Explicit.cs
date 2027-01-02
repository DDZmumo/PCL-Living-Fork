namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    private static void RegisterExplicit(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("shell-preview", ShellRoundtripChecks.CheckPreview);
        cases.Add("glass-resource-switch", ModFavoriteChecks.ResourceSwitch);
        cases.Add("resource-disk", ResourceDiskChecks.Run);
        cases.Add("world-worker", WorldGenerationChecks.Run);
        cases.Add("world-gpu", WorldGpuChecks.Run);
        cases.Add("ordinary-launch-assets", OrdinaryLaunchAssetChecks.Run);
        cases.Add("glass-onboarding-tour", environment => GlassWindowIntegrationChecks.Run(environment, onboardingOnly: true));
        cases.Add("launch-settings-reset", LaunchOptionsResetChecks.Run);
        cases.Add("launch-relaunch", LaunchRelaunchChecks.Run);
        cases.Add("mmc-authentication", MmcLaunchChecks.RunAuthentication);
        cases.Add("mmc-import-java-current-catalogue", MmcImportJavaSelectionChecks.Run);
        cases.Add("mmc-java-settings-discovery", MmcJavaDiscoveryChecks.Run);
        cases.Add("mmc-import-java-original-gtnh", MmcImportJavaSelectionChecks.RunGtnh);
        cases.Add("mmc-platform-online-success", MmcPlatformOriginUiTaskChecks.RunOnline);
        cases.Add("mmc-platform-online-preview-cancel", MmcPlatformOriginUiTaskChecks.RunOnlinePreviewCancel);
        cases.Add("mmc-platform-online-metadata-change", MmcPlatformOriginUiTaskChecks.RunOnlineMetadataChange);
        cases.Add("mmc-platform-online-download-cancel", MmcPlatformOriginUiTaskChecks.RunOnlineDownloadCancel);
        cases.Add("mmc-component-java", MmcComponentEditorUiChecks.RunJava);
        cases.Add("mmc-package-update-ui", MmcPackageUpdateUiChecks.Run);
        cases.Add("mmc-package-update-cancel-unstarted", MmcPackageUpdateUiChecks.RunCancellationUnstarted);
        cases.Add("mmc-package-update-cancel-preview", MmcPackageUpdateUiChecks.RunCancellationPreview);
        cases.Add("mmc-package-update-policy-change", MmcPackageUpdateUiChecks.RunPolicyChange);
        cases.Add("mmc-package-update-cancel-before-decision", MmcPackageUpdateUiChecks.RunCancellationBeforeDecision);
        cases.Add("mmc-package-update-cancel-after-decision", MmcPackageUpdateUiChecks.RunCancellationAfterDecision);
        cases.Add("mmc-package-update-refuse-unknown", MmcPackageUpdateUiChecks.RunRefusalUnknownDependencies);
        cases.Add("mmc-package-update-refuse-error", MmcPackageUpdateUiChecks.RunRefusalDefiniteError);
        cases.Add("mmc-package-update-refuse-stale", MmcPackageUpdateUiChecks.RunRefusalStalePreview);
        cases.Add("mmc-package-update-refuse-layout", MmcPackageUpdateUiChecks.RunRefusalGameTreeRole);
        cases.Add("mmc-package-update-world-success", MmcPackageUpdateUiChecks.RunWorldBackupSuccess);
        cases.Add("mmc-package-update-world-locked", MmcPackageUpdateUiChecks.RunWorldBackupLocked);
        cases.Add("mmc-launch-replay", MmcLaunchChecks.Run);
        cases.Add("mmc-variant-launch", MmcLaunchChecks.RunVariants);
        cases.Add("mmc-phase2-launch", MmcPhase2LaunchChecks.Run);
        cases.Add("mmc-phase2-dotmc-active-root", MmcPhase2LaunchChecks.RunDotMcActiveRoot);
        cases.Add("mmc-phase2-postexit-lease", MmcPhase2LaunchChecks.RunPostExitLease);
        cases.Add("mmc-launch-java", environment =>
        {
            foreach (var check in MmcLaunchJavaChecks.Cases())
            {
                check.Run();
                Console.WriteLine("PASS " + check.Name);
            }
            environment.AssertNoForbiddenIo();
        });
    }
}
