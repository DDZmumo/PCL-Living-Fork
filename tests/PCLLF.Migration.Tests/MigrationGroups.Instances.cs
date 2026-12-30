internal static partial class MigrationGroups {
    private static IEnumerable<(string Name, Action Run)> WorldMetadata() =>
        WorldMetadataTests.Cases()
            .Concat(WorldMetadataFileTests.Cases());

    private static IEnumerable<(string Name, Action Run)> LocalData() =>
        LocalGameDataTests.Cases()
            .Concat(BackupStorageLocationTests.Cases())
            .Concat(LfRegistryStorageTests.Cases());

    private static IEnumerable<(string Name, Action Run)> PersonalOptions() =>
        PersonalOptionsRulesTests.Cases()
            .Concat(PersonalOptionsFileTests.Cases())
            .Concat(PersonalOptionsFlowTests.Cases())
            .Concat(PersonalOptionsManagementTests.Cases());

    private static IEnumerable<(string Name, Action Run)> Keybindings() =>
        InstanceKeybindingFileTests.Cases()
            .Concat(InstanceKeybindingReaderTests.Cases())
            .Concat(InstanceKeybindingViewTests.Cases());

    private static IEnumerable<(string Name, Action Run)> QuickPlay() =>
        QuickPlayWorldRulesTests.Cases()
            .Concat(QuickPlayHistoryTests.Cases())
            .Concat(QuickPlayFlowTests.Cases());

    private static IEnumerable<(string Name, Action Run)> EnvironmentHistory() =>
        EnvironmentHistoryPipelineTests.Cases()
            .Concat(DependencyRepairJournalTests.Cases());
}
