// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed record JavaInstallation(string Executable, Version Version, string? Architecture, string? VirtualMachine);

/// <summary>Probe only the explicit executable or standard local candidates. No installation or preference writes.</summary>
public static class JavaCatalog {
    public static async Task<IReadOnlyList<JavaInstallation>> ReadAsync(IEnumerable<string>? paths = null,
        CancellationToken cancellationToken = default) {
        var result = new List<JavaInstallation>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string path in paths ?? LocalCandidates()) {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) continue;
            string full = Path.GetFullPath(path);
            if (!IsExecutableName(full)) continue;
            var file = new FileInfo(full);
            string resolved = file.ResolveLinkTarget(true)?.FullName ?? full;
            if (!seen.Add(resolved)) continue;
            var java = Java.ForExecutable(full);
            if (await java.CheckForDiscoveryAsync(cancellationToken).ConfigureAwait(false) && java.Version is { } version)
                result.Add(new(full, version, java.Architecture, java.VirtualMachine));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result.AsReadOnly();
    }

    private static bool IsExecutableName(string file) => OperatingSystem.IsWindows()
        ? string.Equals(Path.GetFileName(file), "java.exe", StringComparison.OrdinalIgnoreCase)
        : Path.GetFileName(file) == "java";

    internal static IEnumerable<string> LocalCandidates() {
        string exe = OperatingSystem.IsWindows() ? "java.exe" : "java";
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } javaHome)
            yield return Path.Combine(javaHome, "bin", exe);
        if (OperatingSystem.IsMacOS()) {
            foreach (var folder in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library/Java/JavaVirtualMachines"), "/Library/Java/JavaVirtualMachines" }) {
                if (!Directory.Exists(folder)) continue;
                foreach (var jdk in Directory.EnumerateDirectories(folder, "*.jdk").Order(StringComparer.Ordinal))
                    yield return Path.Combine(jdk, "Contents/Home/bin/java");
            }
        }
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
            string path = directory.Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            // /usr/bin/java on macOS can launch a GUI installation prompt.
            if (OperatingSystem.IsMacOS() && Path.GetFullPath(path) == "/usr/bin") continue;
            yield return Path.Combine(path, exe);
        }
    }

    public static JavaInstallation? Select(IEnumerable<JavaInstallation> runtimes, JavaPreference preference, int minimumMajor) {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumMajor);
        return Choose(runtimes.Where(j => j.Version.Major >= minimumMajor), preference, preferHotSpot: false);
    }

    // Both hosts need the inferred minimum even if the manifest lacks javaVersion.
    public static MeloongCore.ValueRange<Version> Requirements(McVersion version, JObject metadata, JObject? jarVersion = null) {
        var service = new LegacyJavaService<McVersion>(new() {
            ReadInteger = (_, _) => 0, IsNideLogin = () => false,
            Version = current => current, ReleaseTime = current => current.ReleaseTime,
            VersionDisplayName = current => current.VanillaName,
            JsonObject = _ => metadata, JsonVersion = _ => jarVersion
        });
        var range = service.GetJavaRequirement(version).Range;
        // LF infers older Minecraft requirements from the game version. Keep an explicit
        // manifest floor as well, including values below the desktop component threshold.
        int minimum = (int?)metadata["javaVersion"]?["majorVersion"] ?? (int?)jarVersion?["java_version"] ?? 0;
        return minimum <= 0 ? range : range.Intersect(MeloongCore.ValueRange<Version>.AtLeast(new Version(minimum, 0)));
    }

    // An explicit path restricts the candidate set. It does not waive a loader's upper bound.
    public static JavaInstallation? SelectForInstance(IEnumerable<JavaInstallation> runtimes, JavaPreference preference,
        McVersion version, JObject metadata, JObject? jarVersion = null) {
        var range = Requirements(version, metadata, jarVersion);
        bool? supportsX86 = null;
        var supported = runtimes.Where(j => range.Contains(j.Version) &&
            (j.Architecture != "x86" || !OperatingSystem.IsWindows() ||
                (supportsX86 ??= LegacyWindowsNatives.SupportsX86(metadata))));
        return Choose(supported, preference, preferHotSpot: preference.GarbageCollector != 3);
    }

    private static JavaInstallation? Choose(IEnumerable<JavaInstallation> supported, JavaPreference preference, bool preferHotSpot) {
        if (preference.Mode == 3) return supported.FirstOrDefault(j =>
            !string.IsNullOrWhiteSpace(preference.Executable) &&
            string.Equals(Path.GetFullPath(j.Executable), Path.GetFullPath(preference.Executable),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        return supported.OrderBy(j => j.Architecture == "x86")
            .ThenBy(j => preferHotSpot && j.VirtualMachine == "OpenJ9").FirstOrDefault();
    }
}
