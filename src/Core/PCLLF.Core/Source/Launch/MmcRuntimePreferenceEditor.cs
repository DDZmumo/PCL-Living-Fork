// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using PCLCS.Applications;
using PCLLF.MMCC.Core;

namespace PCLCS;

/// <summary>Only editable launch preferences. Never carries an executable, command or authorization.</summary>
public sealed record MmcRuntimeChoices(MmcPreferenceSource Java, string JavaRange, MmcPreferenceSource Jvm,
    string JvmArguments, MmcPreferenceSource Memory, int MemoryStep, MmcPreferenceSource Window,
    string Width, string Height, bool Fullscreen, bool Maximized = false) {
    public override string ToString() => "MMC runtime choices [redacted]";
}

/// <summary>
/// One immutable selection and one atomic Setup.ini edit. No timer or pending
/// provider write survives cancellation or an unsuccessful save.
/// </summary>
public sealed class MmcRuntimePreferenceEditor {
    private readonly MmcInstanceRepairSelection selection;
    private readonly DirectoryBinding directory, game;
    private readonly string? iniDigest, configDigest;
    public MmcRuntimeChoices Original { get; }
    public bool HasUserCommand { get; }
    public int PackageCommandCount { get; }
    public MmcJavaRuntimePreference Java { get; }

    private MmcRuntimePreferenceEditor(MmcInstanceRepairSelection selection, MmcInstancePaths paths, MmcConfiguration package) {
        this.selection = selection;
        directory = DirectoryBinding.Capture(paths.InstanceRoot);
        game = DirectoryBinding.Capture(paths.GameRoot);
        (iniDigest, configDigest) = Digests(paths);
        var ini = LegacyBaseOperations.ParseIni(MmcIniConfiguration.ReadIni(paths.InstanceRoot));
        var prefs = new MmcInstanceLaunchPreferences(package, ini, MmcConfigurationCoordinator.ReadConfig(paths.InstanceRoot));
        var window = prefs.WindowMode == MmcPreferenceSource.Custom ? prefs.WindowOverride() : null;
        Java = prefs.JavaPreference();
        Original = new(prefs.JavaMode, Java.VersionRange ?? "", prefs.JvmMode, ini.GetValueOrDefault("VersionAdvanceJvm", ""),
            prefs.MemoryMode, int.TryParse(ini.GetValueOrDefault("VersionRamCustom"), CultureInfo.InvariantCulture, out var step) ? step : 13,
            prefs.WindowMode, window?.Width.ToString(CultureInfo.InvariantCulture) ?? "854",
            window?.Height.ToString(CultureInfo.InvariantCulture) ?? "480", window?.Fullscreen ?? false,
            window?.Maximized ?? false);
        HasUserCommand = !string.IsNullOrWhiteSpace(ini.GetValueOrDefault("VersionAdvanceRun"));
        PackageCommandCount = MmcPackageCommands.Capture(package)?.Entries.Length ?? 0;
        ValidateFiles(paths);
    }

    internal static (string?, string?) Digests(MmcInstancePaths paths) {
        string? Hash(string file) {
            string path = paths.ResolveRelative(MmcPathRole.Instance, file);
            if (File.Exists(path) && new FileInfo(path).Length > MmcManagementReader.MaximumDocumentBytes)
                throw new InvalidDataException("实例设置超过读取上限。");
            return MmcDurableFiles.Observe(path);
        }
        return (Hash("PCL/Setup.ini"), Hash("PCL/config.json"));
    }

    private static (MmcInstancePaths Paths, MmcConfiguration Package) ReadCurrent(MmcAdmissionLease lease,
        MmcInstanceRepairSelection selection, CancellationToken token) {
        if (selection.MissingProjection || selection.DivergedProjectionSha256 != null)
            throw new IOException("请先检查并修复 MMC 实例。");
        MmcFileTransactions.AssertNoPending(lease);
        MmcSessions.AssertNoActive(lease);
        MmcInstanceRepairSelections.Revalidate(lease, selection);
        var paths = MmcInstancePaths.Resolve(selection.VersionRoot);
        var primary = MmcSavedSourceStore.ReadPrimary(paths, token);
        if (primary.Sha256 != selection.PrimarySha256) throw new IOException("实例定义已变化。");
        paths = MmcInstancePaths.Resolve(selection.VersionRoot, primary.Definition.Layout.GameRootLeaf);
        return (paths, MmcInstanceLaunchPreferences.ReadPackage(paths, primary.Definition));
    }

    public static MmcRuntimePreferenceEditor Open(MmcInstanceRepairSelection selection, CancellationToken token) {
        using var admission = MmcQuiescedAdmission.Acquire(selection.VersionRoot, selection.InstanceId, token);
        var (paths, package) = ReadCurrent(admission.Lease, selection, token);
        return new(selection, paths, package);
    }

    public void ValidateFiles(MmcInstancePaths paths) {
        directory.Validate(paths.InstanceRoot);
        game.Validate(paths.GameRoot);
        if (Digests(paths) != (iniDigest, configDigest)) throw new IOException("受管实例的设置已变化，请重新加载。");
    }

    public void Save(MmcRuntimeChoices draft, CancellationToken token) {
        using var admission = MmcQuiescedAdmission.Acquire(selection.VersionRoot, selection.InstanceId, token);
        var (paths, package) = ReadCurrent(admission.Lease, selection, token);
        ValidateFiles(paths);
        var root = paths.InstanceRoot;
        var text = MmcIniConfiguration.ReadIni(root);
        var changed = new HashSet<PackFeature>();
        void Set(PackFeature feature, string key, string value, bool trim = false) {
            // ParseIni normalizes all Unicode line endings. Check the original
            // scalar before trimming so it cannot become a second setting.
            if (value.AsSpan().IndexOfAny("\0\v\r\n\f\u0085\u2028\u2029") >= 0)
                throw new InvalidDataException("启动偏好不能包含换行或空字符。");
            changed.Add(feature);
            text = LegacyBaseOperations.ReplaceIniValue(text, key, trim ? value.Trim() : value);
        }
        if (draft.Java != Original.Java || draft.Java == MmcPreferenceSource.Custom && draft.JavaRange != Original.JavaRange) {
            Set(PackFeature.Java, "MmcJavaLocationMode", draft.Java.ToString());
            if (draft.Java == MmcPreferenceSource.Custom) {
                Set(PackFeature.Java, "VersionArgumentJavaV2", "1");
                Set(PackFeature.Java, "VersionArgumentJavaRange", draft.JavaRange, trim: true);
            }
        }
        if (draft.Jvm != Original.Jvm || draft.Jvm == MmcPreferenceSource.Custom && draft.JvmArguments != Original.JvmArguments) {
            Set(PackFeature.Jvm, "MmcJvmArgsMode", draft.Jvm.ToString());
            if (draft.Jvm == MmcPreferenceSource.Custom) Set(PackFeature.Jvm, "VersionAdvanceJvm", draft.JvmArguments);
        }
        if (draft.Memory != Original.Memory || draft.Memory == MmcPreferenceSource.Custom && draft.MemoryStep != Original.MemoryStep) {
            Set(PackFeature.Memory, "MmcMemoryMode", draft.Memory.ToString());
            if (draft.Memory == MmcPreferenceSource.Custom) {
                Set(PackFeature.Memory, "VersionRamType", "1");
                Set(PackFeature.Memory, "VersionRamCustom", draft.MemoryStep.ToString(CultureInfo.InvariantCulture));
            }
        }
        if (draft.Window != Original.Window || draft.Window == MmcPreferenceSource.Custom &&
            (draft.Width, draft.Height, draft.Fullscreen, draft.Maximized) !=
            (Original.Width, Original.Height, Original.Fullscreen, Original.Maximized)) {
            Set(PackFeature.Arguments, "MmcWindowMode", draft.Window.ToString());
            if (draft.Window == MmcPreferenceSource.Custom) {
                Set(PackFeature.Arguments, "MmcWindowWidth", draft.Width, trim: true);
                Set(PackFeature.Arguments, "MmcWindowHeight", draft.Height, trim: true);
                Set(PackFeature.Arguments, "MmcWindowFullscreen", draft.Fullscreen.ToString());
                if (Original.Window != MmcPreferenceSource.Custom || draft.Maximized != Original.Maximized)
                    Set(PackFeature.Arguments, "MmcWindowMaximized", draft.Maximized.ToString());
            }
        }
        if (changed.Count == 0) return;
        // Resolve with the same strict policy as launch before publishing any key.
        var prefs = new MmcInstanceLaunchPreferences(package, LegacyBaseOperations.ParseIni(text), MmcConfigurationCoordinator.ReadConfig(root));
        _ = prefs.JavaPreference();
        _ = prefs.JvmArguments("");
        _ = prefs.FixedMemory();
        _ = prefs.WindowOverride();
        var state = MmcConfigurationCoordinator.StateFor(root);
        ValidateFiles(paths);
        foreach (var feature in changed) PackGuard.ThrowIfLocked(feature);
        lock (state.Sync) {
            if (state.IniPatches.Count != 0 || state.Patches.Count != 0)
                throw new IOException("实例有待保存的设置，请稍后重新加载。");
            token.ThrowIfCancellationRequested();
            MmcIniConfiguration.WriteIni(root, text);
            state.PublishIni(text, notify: false);
        }
        state.NotifyPendingInvalidations();
    }
}
