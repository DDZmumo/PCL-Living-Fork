using System.Windows;

namespace PCLLF.Native.Facade.Tests;

internal static partial class FacadeTestRegistry
{
    private static void RegisterLauncher(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("agent-privacy", AgentPrivacyChecks.Run);
        cases.Add("agent-skin-cancellation", AgentPrivacyChecks.CheckSkinSiteCancellation);
        cases.Add("agent-settings", AgentPrivacyChecks.CheckSettings);
        cases.Add("agent-chat-ui", AgentChatUiChecks.Run);
        cases.Add("agent-repair", LauncherRepairChecks.Run);
        cases.Add("workbench-commands", WorkbenchCommandChecks.Run);
        cases.Add("instance-delete", InstanceDeletionChecks.Run);
        cases.Add("launcher-update-page", LauncherUpdatePageChecks.Run);
        cases.Add("title-theme-toggle", TitleThemeToggleChecks.Run);
        cases.Add("theme-transition", ThemeTransitionChecks.Run);
        cases.Add("java-local-management", JavaLocalManagementChecks.Run);
        cases.Add("java-runtime-download", JavaRuntimeDownloadChecks.Run);
        cases.Add("deferred-update", DeferredUpdateButtonChecks.Run);
        cases.Add("window-chrome", WindowChromeChecks.Run);
        cases.Add("resource-entry", MapResourceChecks.ResourceEntries);
        cases.Add("world-details", WorldChecks.Run);
        cases.Add("registry-names", RegistryChecks.Run);
        cases.Add("registry-data", RegistryDataChecks.Run);
        cases.Add("onboarding-backend", OnboardingBackendChecks.Run);
        cases.Add("credential-persistence", CredentialPersistenceChecks.Run);
        cases.Add("theme", environment =>
        {
            ThemeColdSettingsChecks.Run(environment);
            TooltipThemeChecks.Run(environment);
            ThemeScenarios.Run(Application.Current, Path.Combine(AppContext.BaseDirectory, "assets"));
        });
    }

    private static void RegisterLaunchAndAccountPages(Dictionary<string, Action<FixtureEnvironment>> cases)
    {
        cases.Add("launch-process", LaunchProcessChecks.Run);
        cases.Add("pack-root-install", PackRootInstallChecks.Run);
        cases.Add("account-ui", environment => AccountUiChecks.Run(environment));
        cases.Add("glass-account-ui", environment => AccountUiChecks.Run(environment, true));
        cases.Add("account-snapshots", AccountSnapshotChecks.Run);
        cases.Add("skin-site-authentication", SkinSiteAuthenticationChecks.Run);
        cases.Add("skin-library", SkinLibraryChecks.Run);
        cases.Add("mod-favorites", ModFavoriteChecks.Run);
        cases.Add("favorite-batch", ModFavoriteChecks.Batch);
        cases.Add("cross-shell-favorites", ModFavoriteChecks.CrossShell);
        cases.Add("glass-favorites-browse", ModFavoriteChecks.BrowseManyFavorites);
        cases.Add("glass-resource-entrance", ModFavoriteChecks.ResourceEntrance);
        cases.Add("update-log-prompt", UpdateLogPromptChecks.Run);
        cases.Add("instance-sidebar", InstanceSidebarChecks.Run);
        cases.Add("instance-login", InstanceLoginChecks.Run);
    }
}
