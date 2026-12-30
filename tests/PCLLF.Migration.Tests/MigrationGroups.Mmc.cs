internal static partial class MigrationGroups {
    private static IEnumerable<(string Name, Action Run)> MmcProfile() =>
        MmcProfileTests.Cases()
            .Concat(MmcResolutionTests.Cases())
            .Concat(MmcCompilationTests.Cases())
            .Concat(MmcManagementTests.Cases())
            .Concat(MmcInstancePathsTests.Cases());

    private static IEnumerable<(string Name, Action Run)> MmcTransactions() =>
        MmcTransactionTests.Cases()
            .Concat(MmcSessionTests.Cases())
            .Concat(MmcOperationPendingGuardTests.Cases());

    private static IEnumerable<(string Name, Action Run)> MmcConfiguration() =>
        MmcConfigurationTests.Cases()
            .Concat(MmcCommandExecutionTests.Cases());

    private static IEnumerable<(string Name, Action Run)> MmcArchive() =>
        MmcArchiveInspectionTests.Cases()
            .Concat(MmcPackagePreservationTests.Cases())
            .Concat(MmcArchiveTests.Cases());

    private static IEnumerable<(string Name, Action Run)> MmcDefinition() =>
        MmcDefinitionTests.Cases()
            .Concat(MmcLaunchAuthorityTests.Cases())
            .Concat(MmcProjectionTests.Cases());
}
