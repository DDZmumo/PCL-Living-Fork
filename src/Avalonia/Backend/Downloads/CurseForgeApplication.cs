// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

internal static class CurseForgeApplication
{
    internal const string Variable = "PCL_CURSEFORGE_API_KEY";
    internal static string? Key { get; private set; }

    // Called once by each host before any Java, installer, media or MCP process starts.
    // Remove even malformed values. This changes the launcher process only.
    internal static void Capture()
    {
        string? value = Environment.GetEnvironmentVariable(Variable);
        if (value == null) return;
        Environment.SetEnvironmentVariable(Variable, null);
        Key = Valid(value) ? value : null;
    }

    internal static bool Valid(string value) => value.Length is > 0 and <= 1024 &&
        value.All(c => c is >= '!' and <= '~');
}
