namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    private static void RegisterShell(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("map-details", MapResourceChecks.MapDetails);
        cases.Add("application-services", ApplicationServiceChecks.Run);
        cases.Add("glass-context-navigation", GlassContextNavigationChecks.Run);
        cases.Add("glass-shell", GlassShellChecks.Run);
        cases.Add("glass-shell-refresh", GlassShellChecks.RefreshSchedule);
        cases.Add("glass-startup-rail", GlassShellChecks.StartupRail);
        cases.Add("glass-rail-layout", GlassShellChecks.RailLayout);
        cases.Add("glass-system-wallpaper-poll", GlassShellChecks.SystemWallpaperPoll);
        cases.Add("glass-low-opacity-contrast", GlassShellChecks.LowOpacityForegroundContrast);
        cases.Add("glass-download-scroll", GlassMotionChecks.DownloadProgressDuringScroll);
        cases.Add("legacy-animation-scheduler", GlassMotionChecks.LegacyScheduler);
        cases.Add("glass-toast-reading", GlassFeedbackChecks.Toast);
        cases.Add("glass-favorite-note-motion", GlassFeedbackChecks.Note);
        cases.Add("glass-choice-menu", GlassFeedbackChecks.ChoiceMenu);
        cases.Add("glass-onboarding-contrast", GlassFeedbackChecks.OnboardingContrast);
        cases.Add("shell-personalization", ShellPersonalizationChecks.Run);
        cases.Add("shell-navigation", ShellNavigationChecks.Run);
        cases.Add("shell-roundtrip", ShellRoundtripChecks.Run);
        cases.Add("shell-language", LanguageChecks.Run);
        cases.Add("classic-frost", _ => ShellPersonalizationChecks.ClassicFrostSamplesWallpaper());
        cases.Add("shell-style-chooser", ShellPersonalizationChecks.ChooserSavesBothStyles);
        cases.Add("glass-window", environment => GlassWindowIntegrationChecks.Run(environment));
        cases.Add("instance-folder-menu", environment => GlassWindowIntegrationChecks.Run(environment, instanceCheck: InstanceFolderMenuChecks.Run));
        cases.Add("instance-loading", environment => GlassWindowIntegrationChecks.Run(environment, instanceCheck: InstanceLoadingChecks.Run));
        cases.Add("glass-sidebar-refresh", environment => GlassWindowIntegrationChecks.Run(environment, sidebarRefreshOnly: true));
        cases.Add("classic-report-dialog", GlassModalLifecycleChecks.ClassicReportDialog);
        cases.Add("classic-shell", OriginalClassicFrontendChecks.Run);
        cases.Add("about-links", AboutPageChecks.Run);
        cases.Add("glass-tooltip-hover", _ => GlassWindowIntegrationChecks.CheckScrollingToolTip());
        cases.Add("terracotta-lobby", TerracottaLobbyChecks.Run);
        cases.Add("glass-portals", GlassPortalChecks.Run);
        cases.Add("glass-presentation", GlassPresentationChecks.Run);
        cases.Add("latest-download-tiles", GlassPresentationChecks.LatestDownloadTiles);
        cases.Add("freetype-security", FreeTypeSecurityChecks.Run);
        cases.Add("glass-projection-regressions", GlassProjectionRegressionChecks.Run);
        cases.Add("glass-reported-regressions", GlassProjectionRegressionChecks.ReportedRegressions);
        cases.Add("resource-filter-defaults", GlassProjectionRegressionChecks.ResourceFilterDefaults);
        cases.Add("resource-detail-loader-filters", ResourceDetailLoaderFilterChecks.Run);
        cases.Add("resource-shell-sync", ResourceShellSyncChecks.Run);
        cases.Add("glass-modal-lifecycle", GlassModalLifecycleChecks.Run);
        cases.Add("glass-wallpaper-fit", GlassModalLifecycleChecks.WallpaperFit);
        cases.Add("custom-content-security", CustomContentSecurityChecks.Run);
    }
}
