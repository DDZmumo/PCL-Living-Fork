// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PCL;

// This is build identity. A missing workshop folder must never switch an
// installed special edition to the ordinary LF catalogue.
internal static class NeuroRelease
{
#if NEURO_SCENE
    internal static bool Special => true;
#else
    internal static bool Special => false;
#endif
    internal const string ReleasesPage = ModBase.LauncherReleasesUrl + "?q=neuro-v";
    internal const string FilePrefix = "PCL-Living-Fork-neurosamasp-";
    internal static bool TryVersion(string? tag, [NotNullWhen(true)] out Version? version)
    {
        version = null;
        if (string.IsNullOrEmpty(tag) || tag.Length > 30 ||
            !Regex.IsMatch(tag, @"\Aneuro-v(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z",
                RegexOptions.CultureInvariant)) return false;
        return Version.TryParse(tag.AsSpan("neuro-v".Length), out version);
    }

    internal static string Display(string tag) =>
        Special && TryVersion(tag, out var version) ? "Neuro-sama Special Version V" + version : tag;

    internal static bool Matches(JObject? release) =>
        release?["tag_name"]?.Type == JTokenType.String &&
        TryVersion((string?)release["tag_name"], out var version) &&
        release["name"]?.Type == JTokenType.String &&
        (string?)release["name"] == "Neuro-sama Special Version V" + version &&
        release["draft"]?.Type == JTokenType.Boolean && !(bool)release["draft"]! &&
        release["prerelease"]?.Type == JTokenType.Boolean && !(bool)release["prerelease"]!;
}
