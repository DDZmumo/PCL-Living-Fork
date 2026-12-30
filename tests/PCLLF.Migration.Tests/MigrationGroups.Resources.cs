internal static partial class MigrationGroups {
    private static IEnumerable<(string Name, Action Run)> ResourcePaths() =>
        InstanceResourcePathTests.Cases()
            .Concat(InstanceResourcePathTextTests.Cases())
            .Concat(InstanceResourcePathCompatibilityTests.Cases());

    private static IEnumerable<(string Name, Action Run)> ResourceFiles() =>
        InstanceResourceKindRulesTests.Cases()
            .Concat(InstanceResourceNameRulesTests.Cases())
            .Concat(InstanceResourceFileRulesTests.Cases())
            .Concat(InstanceResourcePackageRulesTests.Cases())
            .Concat(InstanceResourcePipelineTests.Cases())
            .Concat(InstanceResourceOnlineTests.Cases())
            .Concat(LocalResourceSortTests.Cases())
            .Concat(WorldLastPlayedSortTests.Cases())
            .Concat(PermanentResourceDeletionTests.Cases());

    private static IEnumerable<(string Name, Action Run)> ResourceMetadata() =>
        InstanceResourceDetailsRulesTests.Cases()
            .Concat(InstanceResourcePackMetadataTests.Cases())
            .Concat(InstanceResourceMetadataRuntimeTests.Cases());

    private static IEnumerable<(string Name, Action Run)> PackUpdate() =>
        PackUpdateThreeWayTests.Cases()
            .Concat(PackUpdateMetadataTests.Cases())
            .Concat(PackDependencyOriginTests.Cases())
            .Concat(PackDependencyGraphTests.Cases())
            .Concat(PackUpdateGraphTests.Cases())
            .Concat(PackUpdateSupplementPolicyTests.Cases())
            .Concat(PackUpdateAssociationTests.Cases());

    private static IEnumerable<(string Name, Action Run)> ModDependencies() =>
        ModDependencyInspectorPipelineTests.Cases()
            .Concat(ModDependencyIndexCompatibilityTests.LocalCases())
            .Concat(PackDependencyPolicyTests.Cases())
            .Concat(ModFileInstallTests.Cases())
            .Concat(ResourceDescriptionTranslationTests.Cases());

    private static IEnumerable<(string Name, Action Run)> ModDependencyOnline() =>
        ModDependencyOnlinePipelineTests.Cases()
            .Concat(ModDependencyIndexCompatibilityTests.OnlineCases());
}
