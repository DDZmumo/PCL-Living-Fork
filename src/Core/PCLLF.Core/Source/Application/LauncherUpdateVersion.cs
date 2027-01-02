// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// LF 50b028da5fcad2226d74d901a41d8c43a249bfb2 release ordering and native development-build baseline.
namespace PCLCS.Applications;

public enum LauncherUpdateSource { Cnb = 0, GitHub = 1 }
public enum LauncherUpdateChannel { Stable = 0, StableAndPrerelease = 1 }

public readonly record struct LauncherUpdateVersion(string Current, string ReleaseBaseline) {
    private static readonly Regex VersionPattern = new(
        @"\A[vV]?([0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)(?:-([0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*))?\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex PreviewTokens = new("[0-9]+|[a-z]+", RegexOptions.NonBacktracking);

    internal static bool TryParse(string? value, [NotNullWhen(true)] out Version? core, out string preview) {
        var match = VersionPattern.Match(value ?? "");
        preview = match.Groups[2].Value;
        if (!Version.TryParse(match.Groups[1].Value, out core)) return false;
        core = new Version(core.Major, core.Minor, Math.Max(0, core.Build), Math.Max(0, core.Revision));
        return true;
    }

    public int CompareReleaseVersions(string first, string second) {
        bool firstDev = first == "dev_edition", secondDev = second == "dev_edition";
        int order = ComparePublicVersions(firstDev ? ReleaseBaseline : first, secondDev ? ReleaseBaseline : second);
        // Display the local build just above its baseline. Only public tags can be updates.
        return order != 0 ? order : firstDev.CompareTo(secondDev);
    }

    public bool NewerReleaseForChannel(string? tag, LauncherUpdateChannel channel) {
        string current = Current == "dev_edition" ? ReleaseBaseline : Current;
        if (!TryParse(tag, out _, out var preview) || !TryParse(current, out _, out _) ||
            (preview.Length != 0 && channel != LauncherUpdateChannel.StableAndPrerelease)) return false;
        return ComparePublicVersions(tag!, current) > 0;
    }

    public bool ShouldPromptForUpdate(string? tag, string? ignoredTag, LauncherUpdateChannel channel) =>
        NewerReleaseForChannel(tag, channel) && !string.Equals(tag, ignoredTag, StringComparison.Ordinal);

    public static bool UsesPublishedReleaseNotes(string version, bool prerelease, bool releaseBuild) =>
        releaseBuild && !prerelease && TryParse(version, out _, out var preview) && preview.Length == 0;

    internal static int ComparePublicVersions(string first, string second) {
        if (!TryParse(first, out var a, out var ap) || !TryParse(second, out var b, out var bp))
            throw new ArgumentException("发布版本号无效。");
        int result = a.CompareTo(b);
        if (result != 0) return result;
        if (ap == "" || bp == "") return ap == bp ? 0 : ap == "" ? 1 : -1;
        var at = PreviewTokens.Matches(ap.ToLowerInvariant());
        var bt = PreviewTokens.Matches(bp.ToLowerInvariant());
        for (int i = 0; i < Math.Min(at.Count, bt.Count); i++) {
            string av = at[i].Value, bv = bt[i].Value;
            bool numericA = char.IsDigit(av[0]), numericB = char.IsDigit(bv[0]);
            if (numericA && numericB) {
                av = av.TrimStart('0');
                bv = bv.TrimStart('0');
                result = av.Length.CompareTo(bv.Length);
                if (result == 0) result = string.CompareOrdinal(av, bv);
            } else if (numericA != numericB) result = numericA ? -1 : 1;
            else result = string.CompareOrdinal(av, bv);
            if (result != 0) return result;
        }
        return at.Count.CompareTo(bt.Count);
    }
}
