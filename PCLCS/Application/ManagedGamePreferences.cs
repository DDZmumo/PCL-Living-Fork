// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.IO.Compression;
using PCLLF.MMCC.Core;

namespace PCLCS.Applications;

public sealed partial class InstalledGameService {
    // Only the initialized instance supplies preferences. A saved package path, custom
    // command or desktop confirmation cannot authorize a new process on this machine.
    private sealed class ManagedPreferences {
        private readonly MmcInstancePaths paths;
        private readonly MmcConfiguration package;
        private readonly IReadOnlyDictionary<string, string> ini;
        private readonly MmcInstanceLaunchPreferences preferences;
        private readonly string? iniHash, configHash;
        public ImmutableArray<string> Jvm { get; }
        public ImmutableArray<string> Game { get; }
        public bool RequiresCommandConfirmation { get; }

        public static ManagedPreferences Read(MmcInstanceInspection inspection, MmcConfiguration package, CancellationToken token) {
            var paths = inspection.Paths!;
            using var quiet = MmcConfigurationCoordinator.Quiesce(paths.InstanceRoot, token);
            using var lease = MmcAdmissionGate.Acquire(paths.InstanceRoot, inspection.Definition!.InstanceId, TimeSpan.Zero, token);
            MmcFileTransactions.AssertNoPending(lease);
            MmcSessions.AssertNoActive(lease);
            if (MmcSavedSourceStore.ReadPrimary(paths, token).Sha256 != inspection.PrimarySha256)
                throw new IOException("受管实例的定义发生变化。");
            return new(paths, package);
        }

        private ManagedPreferences(MmcInstancePaths paths, MmcConfiguration package) {
            this.paths = paths;
            this.package = package;
            (iniHash, configHash) = Digests();
            ini = LegacyBaseOperations.ParseIni(MmcIniConfiguration.ReadIni(paths.InstanceRoot));
            preferences = new(package, ini, MmcConfigurationCoordinator.ReadConfig(paths.InstanceRoot));
            Jvm = preferences.JvmArguments("");
            Game = preferences.GameArguments("");
            RequiresCommandConfirmation = !string.IsNullOrWhiteSpace(ini.GetValueOrDefault("VersionAdvanceRun")) ||
                MmcRuntimeWrapperCommand.Read(package) != null ||
                Enum.GetValues<MmcRuntimeCommandStage>().Any(stage => MmcRuntimeCommandExecution.Read(package, stage) != null);
            Revalidate();
        }

        private (string?, string?) Digests() {
            string? Hash(string file) {
                string path = paths.ResolveRelative(MmcPathRole.Instance, file);
                if (File.Exists(path) && new FileInfo(path).Length > MmcManagementReader.MaximumDocumentBytes)
                    throw new InvalidDataException("实例设置超过读取上限。");
                return MmcDurableFiles.Observe(path);
            }
            return (Hash("PCL/Setup.ini"), Hash("PCL/config.json"));
        }

        public void Revalidate() {
            if (Digests() != (iniHash, configHash)) throw new IOException("受管实例的设置已变化。");
        }

        public MmcJavaRuntimePreference JavaPreference(string? selected) {
            if (selected != null && (!Path.IsPathFullyQualified(selected) ||
                !Path.GetFileName(selected).Equals("java.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(selected)))
                throw new FileNotFoundException("指定的 Java 不可用。");
            var configured = preferences.JavaPreference();
            if (configured.InstanceFolderOnly && selected == null ||
                configured.Force && (selected == null || !PathUtils.IsSame(
                    MmcJavaRuntimeSelector.BinFolder(configured.Path!), MmcJavaRuntimeSelector.BinFolder(selected))))
                throw new ManagedGameDecisionRequiredException(ManagedGameDecision.Java);
            // Ignore an unauthorised package recommendation even if its path happens to exist locally.
            return configured with { Path = selected, Force = selected != null };
        }

        public MmcRuntimeSettingsSnapshot Settings(InstalledGameOptions options, ImmutableArray<string> game, int bitness,
            DesktopManagedLogin? login = null) {
            var memory = options.UseInstanceMemory ? preferences.FixedMemory() : null;
            var window = options.UseInstanceWindow ? preferences.WindowOverride() : null;
            int maximum = memory?.Maximum ?? options.MemoryMiB;
            if (bitness == 32) maximum = Math.Min(maximum, Java.X86MaxHeapMiB);
            return new(options.Instance, "PCL Living Fork", typeof(InstalledGameService).Assembly.GetName().Version!.ToString(),
                Math.Min(memory?.Minimum ?? 0, maximum), maximum,
                window?.Width ?? options.Width, window?.Height ?? options.Height, Guid.NewGuid()) {
                UserJvmTokens = Jvm, ExtraGameTokens = game, Fullscreen = window?.Fullscreen ?? false,
                EnvironmentOverride = package.EnvironmentOverride,
                WrapperMode = preferences.WrapperMode(login?.DisableJavaWrapper == true),
                DisableKeybindPatch = preferences.DisableKeybindPatch(login?.DisableKeybindPatch == true)
            };
        }

        public void CheckRetainedJava(McVersion version, MmcInstanceInspection inspection, MmcLaunchAuthorityResult authority,
            Version java, MmcPreparedInstanceLaunch prepared) {
            var legacy = new LegacyJavaService<McVersion>(new() {
                ReadInteger = (key, _) => int.TryParse(ini.GetValueOrDefault(key), out var value) ? value : 0,
                ReadString = (key, _) => ini.GetValueOrDefault(key, ""),
                Version = current => current, VersionDisplayName = current => current.VanillaName,
                ReleaseTime = current => current.ReleaseTime,
                JsonObject = _ => JObject.Parse(inspection.ProjectionJson!),
                JsonVersion = _ => VersionMetadata(prepared)
            });
            var retained = legacy.GetManagedJavaRequirement(version,
                authority.Retires("net.minecraft", MmcRetiredHeuristicKind.BuiltinMinecraftJavaInference),
                authority.Retires("net.minecraftforge", MmcRetiredHeuristicKind.BuiltinForgeJavaInference), nideLogin: false);
            if (!retained.Range.Contains(java)) throw new InvalidDataException("所选 Java 不符合仍然有效的版本约束。");
        }

        // In a managed instance the selected main JAR is bound by its adopted digest.
        // Do not inspect a similarly named loose JAR beside the compatibility JSON.
        private static JObject? VersionMetadata(MmcPreparedInstanceLaunch prepared) {
            string key = prepared.BoundPlan.CompiledProfile.MainJar.Key;
            string jar = prepared.Targets.Single(target => target.ArtifactKey == key).ActualPath;
            MmcInstancePaths.EnsureNoLinks(jar);
            using var archive = ZipFile.OpenRead(jar);
            var entry = archive.Entries.SingleOrDefault(item => item.FullName == "version.json");
            if (entry == null) return null;
            if (entry.Length > MmcManagementReader.MaximumDocumentBytes) throw new InvalidDataException("版本信息超过读取上限。");
            using var stream = entry.Open();
            byte[] bytes = new byte[checked((int)entry.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("版本信息的实际大小无效。");
            return JObject.Parse(new UTF8Encoding(false, true).GetString(bytes));
        }
    }
}
