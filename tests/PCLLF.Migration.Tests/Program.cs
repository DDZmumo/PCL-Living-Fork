using System.Diagnostics;
using MigrationGroup = (string Key, System.Func<System.Collections.Generic.IEnumerable<(string Name, System.Action Run)>> Cases);

internal static class Program {
    // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX.
    private const uint QuietErrorMode = 0x0001 | 0x0002;
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);

    private static int Main(string[] args) {
        // A crashing runner or child probe (they inherit the mode) must fail the run, not hang it behind a modal
        // "应用程序错误" box that nobody is there to dismiss (unattended and sandboxed runs).
        if (OperatingSystem.IsWindows()) SetErrorMode(SetErrorMode(QuietErrorMode) | QuietErrorMode);
        if (args is ["--sample-windows-msi"]) return WindowsMsiSample.Run().GetAwaiter().GetResult();
        if (args is ["--terracotta-child", var mode, "--hmcl", var handshake])
            return MultiplayerSessionTests.Child(mode, handshake).GetAwaiter().GetResult();
        if (args is ["--launch-boundary-child", var code, var value] && int.TryParse(code, out int exitCode))
            return LaunchBoundaryTests.Child(exitCode, value);
        if (LegacyJavaTests.TryRunChild(args, out int javaExitCode)) return javaExitCode;
        if (MmcTransactionTests.TryRunChild(args, out int mmcTransactionExitCode)) return mmcTransactionExitCode;
        if (MmcSessionTests.TryRunChild(args, out int mmcSessionExitCode)) return mmcSessionExitCode;
        if (MmcCommandExecutionTests.TryRunChild(args, out int mmcCommandExitCode)) return mmcCommandExitCode;
        if (MmcConfigurationTests.TryRunChild(args, out int mmcConfigurationExitCode)) return mmcConfigurationExitCode;
        if (MmcInstanceLifecycleTests.TryRunChild(args, out int mmcLifecycleExitCode)) return mmcLifecycleExitCode;
        if (MmcInstancePurgeTests.TryRunChild(args, out int mmcPurgeExitCode)) return mmcPurgeExitCode;
        if (MmcInstanceBackendTests.TryRunHeadlessFixture(args, out int mmcFixtureCode)) return mmcFixtureCode;
        if (MmcInstanceBackendTests.TryRunPrivatePayloadImportProbe(args, out int payloadProbeExitCode)) return payloadProbeExitCode;

        var groups = MigrationGroups.Create();
        if (args.Length == 1 && args[0] == "--list-groups") {
            foreach (var group in groups) Console.WriteLine(group.Key);
            Console.WriteLine("resources (alias for all resource-* groups)");
            return 0;
        }

        bool onlyLinks = args is ["--windows-links-only"];
        bool deferLinks = args is ["--defer-windows-links", ..];
        if (onlyLinks && !OperatingSystem.IsWindows()) return SelectionError("Windows link checks require Windows.");
        if (onlyLinks) args = ["--group", "resource-paths", "--group", "resource-files", "--group", "mmc-backend",
            "--group", "local-data", "--group", "keybindings", "--group", "personal-options"];
        if (deferLinks) args = args[1..];
        HashSet<string> selected = new(StringComparer.Ordinal);
        if (args.Length == 0) {
            selected.UnionWith(groups.Select(group => group.Key));
        } else {
            for (int index = 0; index < args.Length; index++) {
                if (args[index] != "--group" || ++index >= args.Length)
                    return SelectionError("Expected --group <exact-key> or --list-groups.");
                string key = args[index];
                if (key == "resources") {
                    selected.UnionWith(groups.Where(group => group.Key.StartsWith("resource-", StringComparison.Ordinal))
                        .Select(group => group.Key));
                } else if (groups.Any(group => group.Key == key)) {
                    selected.Add(key);
                } else {
                    return SelectionError($"Unknown or empty migration group: [{key}].");
                }
            }
        }

        var selectedGroups = groups.Where(group => selected.Contains(group.Key)).ToArray();
        (string Name, Action Run)[] tests = selectedGroups.SelectMany(group => group.Cases()).ToArray();
        if (onlyLinks || deferLinks) {
            var links = InstanceResourcePathTests.WindowsLinkCases()
                .Concat(InstanceResourcePipelineTests.WindowsLinkCases())
                .Concat(MmcInstanceBackendTests.WindowsLinkCases())
                .Concat(LocalGameDataTests.WindowsLinkCases())
                .Concat(InstanceKeybindingFileTests.WindowsLinkCases())
                .Concat(PersonalOptionsFileTests.WindowsLinkCases())
                .Select(test => test.Name).ToHashSet(StringComparer.Ordinal);
            if (onlyLinks && !links.IsSubsetOf(tests.Select(test => test.Name))) return SelectionError("Windows link fixtures unavailable.");
            if (deferLinks)
                foreach (var test in tests.Where(test => links.Contains(test.Name))) Console.WriteLine($"DEFER to Windows release: {test.Name}");
            tests = tests.Where(test => links.Contains(test.Name) == onlyLinks).ToArray();
        }
        if (tests.Length == 0) return SelectionError("The migration test selection contains no cases.");
        Console.WriteLine($"Selected migration groups ({selectedGroups.Length}/{groups.Length}): {string.Join(", ", selectedGroups.Select(group => group.Key))}.");
        Console.WriteLine("Only selected groups are executed; unselected groups are not counted as passed.");
        int failures = 0;
        foreach ((string name, Action run) in tests) {
            try {
                run();
                Console.WriteLine($"PASS {name}");
            } catch (Exception exception) {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {exception}");
            }
        }
        Console.WriteLine($"{tests.Length - failures}/{tests.Length} migration test groups passed.");
        return failures == 0 ? 0 : 1;
    }

    internal static ProcessStartInfo CreateChildStartInfo(string[] arguments, bool redirectOutput = false) {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the actual migration test executable.");
        var start = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = redirectOutput, RedirectStandardError = redirectOutput
        };
        // With "dotnet PCLLF.Migration.Tests.dll", the process path names the host alone.
        // A native apphost already knows which assembly to run.
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static int SelectionError(string message) {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine("Use --list-groups, [--defer-windows-links] [--group KEY ...], or --windows-links-only. No arguments runs all groups.");
        return 2;
    }
}

// Test-MigrationSelection.py reads the ordered keys here to check the complete CI scope.
// Keep combined case factories in the corresponding MigrationGroups.* domain file.
internal static partial class MigrationGroups {
    internal static MigrationGroup[] Create() {
        // Unselected groups must never construct or enumerate their cases.
        MigrationGroup[] groups = [
            ("world-metadata", WorldMetadata),
            ("local-data", LocalData),
            ("personal-options", PersonalOptions),
            ("keybindings", Keybindings),
            ("quick-play", QuickPlay),
            ("resource-entry", InstanceResourceEntryTests.Cases),
            ("resource-paths", ResourcePaths),
            ("resource-files", ResourceFiles),
            ("resource-metadata", ResourceMetadata),
            ("world-backups", WorldBackupPipelineTests.Cases),
            ("toolbox-surprise", ToolboxSurprise),
            ("environment-history", EnvironmentHistory),
            ("instance-clone", InstanceClonePipelineTests.Cases),
            ("pack-update", PackUpdate),
            ("mod-dependencies", ModDependencies),
            ("mod-dependency-online", ModDependencyOnline),
            ("settings", Settings),
            ("mod-favorites", ResourceFavoriteTests.Cases),
            ("validation-loaders", LegacyValidationLoaderTests.Cases),
            ("legacy-java", LegacyJava),
            ("foundation", Foundation),
            ("mmc-profile", MmcProfile),
            ("mmc-metadata", MmcMetadataTests.Cases),
            ("mmc-transactions", MmcTransactions),
            ("mmc-artifacts", MmcArtifactTests.Cases),
            ("mmc-configuration", MmcConfiguration),
            ("mmc-archive", MmcArchive),
            ("mmc-definition", MmcDefinition),
            ("mmc-java", MmcJavaPinTests.Cases),
            ("mmc-runtime-environment", MmcRuntimeEnvironmentTests.Cases),
            ("mmc-backend", MmcInstanceBackendTests.Cases),
            ("mmc-variants", MmcInstanceBackendTests.VariantCases),
            ("mmc-clone", MmcInstanceCloneTests.Cases),
            ("mmc-lifecycle", MmcInstanceLifecycleTests.Cases),
            ("mmc-catalog-paging", MmcLifecycleCatalogPagingTests.Cases),
            ("mmc-purge", MmcInstancePurgeTests.PlatformCases),
            ("mmc-history", MmcInstanceHistoryTests.Cases),
            ("mmc-definition-change", MmcInstanceDefinitionChangeTests.Cases),
            ("mmc-platform-origin", MmcPlatformOriginTests.Cases),
            ("mmc-import-publication", MmcInstanceBackendTests.PublicationCases),
            ("mmc-package-revision", MmcPackageRevisionTests.Cases),
            ("mmc-package-scope", MmcPackageLocalScopeTests.Cases),
            ("mmc-package-update", MmcInstancePackageUpdateTests.Cases),
            ("mmc-standard-managed", MmcStandardManagedTests.Cases),
            ("mmc-legacy-adoption", MmcLegacyAdoptionTests.Cases),
            ("mmc-import-recovery", MmcImportRecoveryTests.Cases),
        ];
        return groups;
    }
}
