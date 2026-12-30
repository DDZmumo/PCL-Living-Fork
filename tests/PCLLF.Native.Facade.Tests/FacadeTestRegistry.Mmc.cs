namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    private static void RegisterMmcInstances(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("mmc-import-contract", MmcImportChecks.Run);
        cases.Add("mmc-download", MmcDownloadChecks.Run);
        cases.Add("mmc-java-maintenance", MmcJavaMaintenanceChecks.Run);
        cases.Add("mmc-managed-import", MmcManagedImportChecks.Run);
        cases.Add("mmc-launch-preferences", MmcLaunchPreferenceChecks.Run);
        cases.Add("mmc-lifecycle", MmcLifecycleChecks.Run);
        cases.Add("mmc-quarantine-list", MmcQuarantineListChecks.Run);
        cases.Add("mmc-quarantine-cleanup", MmcQuarantineCleanupChecks.Run);
        cases.Add("mmc-import-private-list", MmcImportVisibilityChecks.Run);
        cases.Add("mmc-selection-groups", MmcSelectionGroupingChecks.Run);
        cases.Add("mmc-import-progress-ui", MmcImportRecoveryUiChecks.RunProgress);
        cases.Add("mmc-import-progress-cancel", MmcImportRecoveryUiChecks.RunProgressCancellation);
        cases.Add("mmc-import-completion-boundary", MmcImportRecoveryUiChecks.RunCompletionBoundary);
        cases.Add("mmc-import-stage-details", MmcImportRecoveryUiChecks.RunStageDetails);
        cases.Add("mmc-rename-admission", MmcRenameAdmissionChecks.Run);
        cases.Add("mmc-permanent-delete", MmcPermanentDeleteChecks.Run);
        cases.Add("mmc-permanent-delete-safety", MmcPermanentDeleteChecks.RunSafety);
        cases.Add("mmc-permanent-delete-rollback", MmcPermanentDeleteChecks.RunRollback);
        cases.Add("mmc-relocation-auto-recovery", MmcRelocationAutoRecoveryChecks.Run);
        cases.Add("mmc-export-ui", MmcExportUiChecks.Run);
        cases.Add("mmc-history-ui", MmcHistoryUiChecks.Run);
        cases.Add("mmc-move-ui", MmcMoveUiChecks.Run);
        cases.Add("mmc-repair-ui", MmcRepairUiChecks.Run);
        cases.Add("mmc-repair-admission", MmcRepairUiChecks.RunAdmission);
        cases.Add("mmc-projection-rebuild", MmcRepairUiChecks.RunProjectionRebuild);
        cases.Add("mmc-projection-admission", MmcRepairUiChecks.RunProjectionAdmission);
        cases.Add("mmc-projection-cancel", MmcRepairUiChecks.RunProjectionCancellation);
        cases.Add("mmc-projection-backup-deleted", MmcRepairUiChecks.RunProjectionBackupDeleted);
        cases.Add("mmc-projection-backup-replaced", MmcRepairUiChecks.RunProjectionBackupReplaced);
    }

    private static void RegisterMmcPlatformAndRecovery(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("mmc-platform-origin-views", MmcPlatformOriginUiChecks.RunViews);
        cases.Add("mmc-platform-origin-cancel-unstarted", MmcPlatformOriginUiChecks.RunCancellationUnstarted);
        cases.Add("mmc-platform-attach", MmcPlatformOriginUiTaskChecks.RunAttach);
        cases.Add("mmc-platform-attach-preview-cancel", MmcPlatformOriginUiTaskChecks.RunAttachPreviewCancel);
        cases.Add("mmc-platform-attach-metadata-change", MmcPlatformOriginUiTaskChecks.RunAttachMetadataChange);
        cases.Add("mmc-legacy-adoption-ui", MmcLegacyAdoptionUiChecks.Run);
        cases.Add("mmc-import-recovery-ui", MmcImportRecoveryUiChecks.RunRecovery);
        cases.Add("mmc-import-retry-ui", MmcImportRecoveryUiChecks.RunRetry);
        cases.Add("mmc-import-cleanup-guards", MmcImportRecoveryUiChecks.RunCleanupGuards);
    }
}
