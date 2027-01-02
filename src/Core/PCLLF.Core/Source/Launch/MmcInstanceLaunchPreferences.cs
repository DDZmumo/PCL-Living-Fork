using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using PCLLF.MMCC.Core;

namespace PCLCS;

// Extracted from src/WPF/Modern/Main/Modules/Minecraft/MmcLaunchPreferences.cs.
// Original LF host implementation; governed by the repository LICENCE.
public enum MmcPreferenceSource { InheritGlobal, UsePackage, Custom }

/// <summary>Resolve exact instance and package overrides. The host alone supplies local defaults and permissions.</summary>
public sealed class MmcInstanceLaunchPreferences(MmcConfiguration package, IReadOnlyDictionary<string, string> ini, JObject config) {
    // Admission needs only the one digest-bound configuration object. Resolving the full
    // source bundle (including opaque files and the author baseline) stays on the worker.
    public static MmcConfiguration ReadPackage(MmcInstancePaths paths, MmcInstanceDefinition definition) {
        var record = definition.SourceBundle.MetadataRecords.SingleOrDefault(item => item.Kind == MmcSourceRecordKind.Configuration);
        if (record == null) return new(MmcConfigurationFormat.Absent, ImmutableDictionary<string, string>.Empty);
        byte[] bytes = MmcSavedSourceStore.ReadBounded(paths, record.ObjectRelativePath, new MmcReadLimits().MaxMetadataBytes);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != record.ContentSha256)
            throw new InvalidDataException("MMC 实例配置与已发布定义不一致。");
        return MmcConfigurationReader.ReadForPreferences(bytes);
    }

    public static Applications.JavaPreference RequestJava(MmcJavaRuntimePreference value) {
        if (value.Force) return new(3, Path.Combine(MmcJavaRuntimeSelector.BinFolder(value.Path!), MmcJavaRuntimeSelector.JavaFile));
        return new(value.InstanceFolderOnly ? 2 : value.VersionRange != null ? 1 : 0, null);
    }

    /// <summary>Only a locally selected executable may override the catalogue. A pack's JavaPath is never permission to probe.</summary>
    public static MmcJavaRuntimePreference BindSelectedJava(MmcJavaRuntimePreference configured, string? selected) {
        if (selected != null && (!Path.IsPathFullyQualified(selected) ||
            !Path.GetFileName(selected).Equals(MmcJavaRuntimeSelector.JavaFile, MmcJavaRuntimeSelector.PathComparison) || !File.Exists(selected)))
            throw new FileNotFoundException("指定的 Java 不可用。");
        if (configured.InstanceFolderOnly && selected == null ||
            configured.Force && (selected == null || !PathUtils.IsSame(
                MmcJavaRuntimeSelector.BinFolder(configured.Path!), MmcJavaRuntimeSelector.BinFolder(selected))))
            throw new Applications.ManagedGameDecisionRequiredException(Applications.ManagedGameDecision.Java);
        return configured with { Path = selected, Force = selected != null };
    }

    public MmcPreferenceSource JavaMode => Mode(ini, "MmcJavaLocationMode");
    public MmcPreferenceSource JvmMode => Mode(ini, "MmcJvmArgsMode");
    public MmcPreferenceSource MemoryMode => Mode(ini, "MmcMemoryMode");
    public MmcPreferenceSource WindowMode => Mode(ini, "MmcWindowMode");

    public ImmutableArray<string> JvmArguments(string inherited) => Tokens(JvmMode switch {
        MmcPreferenceSource.InheritGlobal => inherited,
        MmcPreferenceSource.UsePackage => package.Values.GetValueOrDefault("JvmArgs", ""),
        _ => ini.GetValueOrDefault("VersionAdvanceJvm", "")
    }, "JVM 参数");

    public ImmutableArray<string> GameArguments(string inherited) =>
        Tokens(ini.GetValueOrDefault("VersionAdvanceGame", inherited), "游戏参数");

    public MmcRuntimeWrapperMode WrapperMode(bool disabled) => disabled ||
        Boolean(ini.GetValueOrDefault("VersionAdvanceDisableJLW", "False"), "实例 JavaWrapper 设置")
        ? MmcRuntimeWrapperMode.DirectMain : MmcRuntimeWrapperMode.JavaWrapper;

    public bool DisableKeybindPatch(bool disabled) => disabled ||
        Boolean(ini.GetValueOrDefault("VersionAdvanceDisableKeybindPatch", "False"), "实例模组键位保护补丁设置");

    public MmcJavaRuntimePreference JavaPreference() {
        var mode = JavaMode;
        if (mode == MmcPreferenceSource.UsePackage) {
            bool automatic = Boolean(package.Values.GetValueOrDefault("AutomaticJava", "false"), "整合包自动选择 Java");
            return new(automatic ? null : package.Values.GetValueOrDefault("JavaPath"), false);
        }
        // The host orders the global catalogue. Only an instance's
        // explicit Custom/forced mode may restrict selection to one executable.
        if (mode == MmcPreferenceSource.InheritGlobal) return new(null, false);
        int kind = Integer(ini.GetValueOrDefault("VersionArgumentJavaV2", "0"), "实例 Java 选择模式", 0, 3);
        if (kind == 1) {
            string range = Required(ini, "VersionArgumentJavaRange"); string error = InstanceJavaRangeValidation.Validate(range, "[", "]");
            if (error.Length != 0) throw new InvalidDataException("实例 Java 范围无效：" + error);
            return new(null, false) { VersionRange = range };
        }
        if (kind == 2) return new(null, false) { InstanceFolderOnly = true };
        if (kind == 3) {
            string? path = (config["InstanceForcedJava"] as JObject)?.Value<string>("Folder");
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("实例要求强制 Java，但没有有效的 InstanceForcedJava.Folder。");
            return new(path, true);
        }
        return !ini.ContainsKey("VersionArgumentJavaV2") && ini.TryGetValue("VersionArgumentJavaSelect", out string? legacy) && legacy.StartsWith("{", StringComparison.Ordinal) ? LegacyJavaPreference(legacy) : new(null, false);
    }
    private static MmcJavaRuntimePreference LegacyJavaPreference(string text) {
        if (string.IsNullOrEmpty(text) || text == "使用全局设置") return new(null, false);
        if (!text.StartsWith("{", StringComparison.Ordinal)) throw new InvalidDataException("指定 Java 配置无效，请重新选择。");
        try {
            string? path = JObject.Parse(text).Value<string>("Path");
            return !string.IsNullOrWhiteSpace(path) ? new(path, true) : throw new InvalidDataException("指定 Java 缺少路径。");
        } catch (JsonException error) { throw new InvalidDataException("指定 Java JSON 无效。", error); }
    }
    // Null asks the host for automatic RAM or, without a desktop, its explicit fallback.
    public (int Minimum, int Maximum)? FixedMemory(IReadOnlyDictionary<string, string>? global = null) {
        var mode = MemoryMode;
        if (mode == MmcPreferenceSource.UsePackage) {
            int minimum = Integer(Required(package.Values, "MinMemAlloc"), "包内最小内存", 0, 1048576);
            int maximum = Integer(Required(package.Values, "MaxMemAlloc"), "包内最大内存", 16, 1048576);
            if (minimum > maximum) throw new InvalidDataException("包内最小内存不能超过最大内存。");
            return (minimum, maximum);
        }
        int kind = mode == MmcPreferenceSource.Custom ? Integer(Required(ini, "VersionRamType"), "实例内存模式", 0, 2) : 2;
        if (kind == 2) {
            if (global == null) return null;
            kind = Integer(global["LaunchRamType"], "全局内存模式", 0, 1);
        }
        if (kind == 0) return null;
        string? slider = mode == MmcPreferenceSource.Custom && ini.GetValueOrDefault("VersionRamType") != "2" ? ini.GetValueOrDefault("VersionRamCustom") : global!["LaunchRamCustom"];
        double gib = InstanceRamPolicy.Manual(Integer(slider ?? "", "自定义内存滑块", 0, 4096));
        return (0, ValidateMemory(gib));
    }

    public static int ValidateMemory(double gib) {
        int maximumMiB = checked((int)Math.Round(gib * 1024));
        if (maximumMiB is < 16 or > 1048576) throw new InvalidDataException("内存设置必须在 16–1048576 MiB 范围内。");
        return maximumMiB;
    }

    public (int Width, int Height, bool Fullscreen, bool Maximized)? WindowOverride() {
        var mode = WindowMode;
        if (mode == MmcPreferenceSource.UsePackage) {
            int width = Integer(Required(package.Values, "MinecraftWinWidth"), "包内窗口宽度", 1, 32768), height = Integer(Required(package.Values, "MinecraftWinHeight"), "包内窗口高度", 1, 32768);
            return (width, height, false, Boolean(package.Values.GetValueOrDefault("LaunchMaximized", "false"), "包内最大化设置"));
        }
        if (mode == MmcPreferenceSource.Custom) return (Integer(Required(ini, "MmcWindowWidth"), "实例窗口宽度", 1, 32768), Integer(Required(ini, "MmcWindowHeight"), "实例窗口高度", 1, 32768),
            Boolean(ini.GetValueOrDefault("MmcWindowFullscreen", "false"), "实例全屏设置"), Boolean(ini.GetValueOrDefault("MmcWindowMaximized", "false"), "实例最大化设置"));
        return null;
    }

    private static MmcPreferenceSource Mode(IReadOnlyDictionary<string, string> values, string key) => !values.TryGetValue(key, out string? value) ? MmcPreferenceSource.InheritGlobal :
        Enum.TryParse(value, false, out MmcPreferenceSource mode) && Enum.IsDefined(mode) && mode.ToString() == value ? mode : throw new InvalidDataException("未知的 MMC 偏好模式：" + key);
    private static string Required(IReadOnlyDictionary<string, string> values, string key) => values.TryGetValue(key, out string? value) ? value : throw new InvalidDataException("偏好覆盖缺少必要值：" + key);
    private static int Integer(string value, string label, int minimum, int maximum) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) && result >= minimum && result <= maximum ? result : throw new InvalidDataException(label + "超出范围或不是有效整数。");
    private static bool Boolean(string value, string label) => value.ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => throw new InvalidDataException(label + "不是有效布尔值。") };
    private static ImmutableArray<string> Tokens(string value, string label) {
        if (value.Length > 65536) throw new InvalidDataException(label + "超过长度上限。");
        try { return MmcArgumentTokenizer.Tokenize(value); } catch (FormatException error) { throw new InvalidDataException(label + "引号或转义无效。", error); }
    }
}
