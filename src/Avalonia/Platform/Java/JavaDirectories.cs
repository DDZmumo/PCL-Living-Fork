// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public static class JavaDirectories
{
    public static string[] ChildDirectories(string root)
    {
        if (!Directory.Exists(root)) return [];
        try { return Directory.GetDirectories(root); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return []; }
    }
}
