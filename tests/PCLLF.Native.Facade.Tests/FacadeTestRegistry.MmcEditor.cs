namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    private static void RegisterMmcComponents(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("mmc-component-edits", MmcComponentEditorUiChecks.RunEdits);
        cases.Add("mmc-component-version", MmcComponentEditorUiChecks.RunExactVersion);
        cases.Add("mmc-component-patch", MmcComponentEditorUiChecks.RunPatch);
        cases.Add("mmc-component-cancel-unstarted", MmcComponentEditorUiChecks.RunCancellationUnstarted);
        cases.Add("mmc-component-cancel-preview", MmcComponentEditorUiChecks.RunCancellationPreview);
        cases.Add("mmc-component-policy-change", MmcComponentEditorUiChecks.RunPolicyChange);
        cases.Add("mmc-component-cancel-before-decision", MmcComponentEditorUiChecks.RunCancellationBeforeDecision);
        cases.Add("mmc-component-cancel-final-validation", MmcComponentEditorUiChecks.RunCancellationFinalValidation);
        cases.Add("mmc-component-cancel-after-decision", MmcComponentEditorUiChecks.RunCancellationAfterDecision);
        cases.Add("mmc-component-input-changed", MmcComponentEditorUiChecks.RunRefuseChangedInput);
        cases.Add("mmc-component-unsupported", MmcComponentEditorUiChecks.RunRefuseUnsupported);
        cases.Add("mmc-component-stale", MmcComponentEditorUiChecks.RunRefuseStaleSelection);
        cases.Add("mmc-component-session", MmcComponentEditorUiChecks.RunRefuseSession);
        cases.Add("mmc-component-unknown-target", MmcComponentEditorUiChecks.RunRefuseUnknownTarget);
        cases.Add("mmc-component-new-root", MmcComponentEditorUiChecks.RunRefuseNewRoot);
        cases.Add("mmc-component-world-success", MmcComponentEditorUiChecks.RunWorldSuccess);
        cases.Add("mmc-component-world-locked", MmcComponentEditorUiChecks.RunWorldLocked);
        cases.Add("mmc-component-world-changed", MmcComponentEditorUiChecks.RunWorldChanged);
        cases.Add("mmc-component-editor-download", MmcComponentEditorDownloadChecks.Run);
    }

    private static void RegisterMmcPages(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("mmc-sidebar", MmcSidebarChecks.Run);
        cases.Add("mmc-java-controls", MmcJavaControlsChecks.Run);
        cases.Add("mmc-java-selector", MmcJavaControlsChecks.RunSelector);
        cases.Add("mmc-reused-pages-light", MmcReusedPageVisualChecks.RunLight);
        cases.Add("mmc-reused-pages-dark", MmcReusedPageVisualChecks.RunDark);
        cases.Add("mmc-export-page", MmcExportPageChecks.Run);
        cases.Add("mmc-export-page-admission", MmcExportPageChecks.RunAdmission);
        cases.Add("mmc-history-page", MmcHistoryPageChecks.Run);
        cases.Add("mmc-history-page-admission", MmcHistoryPageChecks.RunAdmission);
        cases.Add("mmc-pack-update-page-unbound", MmcPackUpdatePageChecks.RunUnbound);
        cases.Add("mmc-pack-update-page-bound", MmcPackUpdatePageChecks.RunBound);
        cases.Add("mmc-pack-update-page-stale", MmcPackUpdatePageChecks.RunStale);
        cases.Add("mmc-pack-update-page-ordinary", MmcPackUpdatePageChecks.RunOrdinary);
        cases.Add("mmc-components-page", MmcComponentsPageChecks.Run);
        cases.Add("mmc-components-page-admission", MmcComponentsPageChecks.RunAdmission);
        cases.Add("mmc-sidebar-states", MmcSidebarChecks.RunStates);
        cases.Add("mmc-sidebar-visuals", MmcSidebarChecks.RunVisuals);
        cases.Add("mmc-sidebar-admission", MmcSidebarChecks.RunAdmission);
    }
}
