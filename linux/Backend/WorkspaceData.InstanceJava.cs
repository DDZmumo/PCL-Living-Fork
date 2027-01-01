// SPDX-License-Identifier: MPL-2.0
using MeloongCore;
using PCLCS;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed partial class GameSettings
{
    // Same mode numbers as WPF VersionArgumentJavaV2. Older preview profiles only had an executable.
    public int? JavaMode { get; set; }
    public string JavaRange { get; set; } = "";
    public string FolderJava { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveJavaMode => JavaMode ?? (string.IsNullOrWhiteSpace(Java) ? 0 : 3);

    public string ResolveJava(Instance game, string fallback, IReadOnlyList<JavaRuntime> candidates)
    {
        switch (EffectiveJavaMode)
        {
            case 0: return fallback;
            case 1:
                if (!TryParseRange(JavaRange, out var range)) return "";
                return candidates.FirstOrDefault(java => java.Supports(game.Java) && range.Contains(VersionOf(java)))?.Path ?? "";
            case 2:
                // Only a previously confirmed executable or an already discovered runtime.
                // A downloaded modpack is never permission to run an arbitrary bundled binary.
                if (InInstanceFolder(game, FolderJava)) return FolderJava;
                return candidates.FirstOrDefault(java => java.Supports(game.Java) && InInstanceFolder(game, java.Path))?.Path ?? "";
            case 3: return Java ?? "";
            default: return "";
        }
    }

    private static bool TryParseRange(string? text, out ValueRange<Version> range)
    {
        range = default!;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 128 ||
            InstanceJavaRangeValidation.Validate(text, "“", "”").Length != 0) return false;
        range = ValueRange<Version>.FromString(text, StringUtils.ParseVersionWithDefaults);
        return true;
    }

    private static Version VersionOf(JavaRuntime runtime)
    {
        var version = runtime.ProbedVersion ?? JavaUpdates.ComparisonVersion(runtime.Version) ?? new Version(runtime.Major, 0);
        return new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    }

    public static bool JavaInRange(string range, JavaRuntime java) =>
        TryParseRange(range, out var parsed) && parsed.Contains(VersionOf(java));

    public static bool InInstanceFolder(Instance game, string? path)
    {
        if (!game.HasDataDirectory || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.Folder)) + Path.DirectorySeparatorChar;
            return string.Equals(Path.GetFullPath(path), path, comparison) && path.StartsWith(prefix, comparison) &&
                string.Equals(Path.GetFileName(path), DesktopTarget.Current.JavaFile, comparison);
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    public static void CheckInstanceJava(Instance game, string path)
    {
        if (!InInstanceFolder(game, path)) throw new IOException("请选择当前实例文件夹中的 Java。");
        var paths = MmcInstancePaths.Resolve(game.Folder);
        var checkedPath = paths.ResolveRelative(MmcPathRole.Instance, Path.GetRelativePath(paths.InstanceRoot, path));
        if (!string.Equals(checkedPath, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("实例中的 Java 路径不明确，请重新选择。");
        if (!File.Exists(checkedPath)) throw new IOException("实例中的 Java 已移动或不可用，请重新选择。");
    }
}
