// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PCLLF.NeuroAssets;

/// <summary>Read-only views of the embedded theme. No ZIP expansion or copies
/// of the complete wallpaper packages are needed at program startup.</summary>
public static class SceneAssets
{
    private static readonly Dictionary<string, string> Files = typeof(SceneAssets).Assembly
        .GetManifestResourceNames().ToDictionary(name => name.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);

    public static bool Contains(string name) => Files.ContainsKey(name.Replace('\\', '/'));

    public static Stream? Open(string name) => Files.TryGetValue(name.Replace('\\', '/'), out var entry)
        ? typeof(SceneAssets).Assembly.GetManifestResourceStream(entry) : null;
}
