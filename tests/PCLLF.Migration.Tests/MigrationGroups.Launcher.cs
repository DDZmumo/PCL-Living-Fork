internal static partial class MigrationGroups {
    private static IEnumerable<(string Name, Action Run)> ToolboxSurprise() =>
        SymbioLauncherSwitchTests.Cases()
            .Concat(DailyLuckTests.Cases());

    private static IEnumerable<(string Name, Action Run)> Settings() =>
        LegacySettingsTests.Cases()
            .Concat(SettingsMicrosoftIsolationTests.Cases())
            .Concat(UpdateLogPromptTests.Cases());

    private static IEnumerable<(string Name, Action Run)> LegacyJava() =>
        LegacyJavaTests.Cases()
            .Concat(LegacyGameSessionTests.Cases())
            .Concat(JavaInstallerChecks.Cases());

    private static IEnumerable<(string Name, Action Run)> Foundation() =>
        LegacyFoundationTests.Cases()
            .Concat(CoreBoundaryTests.Cases())
            .Concat(ShellSnapshotTests.Cases())
            .Concat(LauncherInformationTests.Cases())
            .Concat(LauncherContentTests.Cases())
            .Concat(ApplicationServiceTests.Cases());
}
