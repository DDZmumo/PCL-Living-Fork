// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLCS;

// The installer and the pre-launch inspection must agree about the exact JAR.
// A Forge descriptor alone doesn't identify a valid OptiFabric input.
public enum OptiFabricRole { Unknown, Unrelated, Bridge, Input }

public static class OptiFineCatalog {
    private static readonly Lazy<IReadOnlyDictionary<string, string>> byHash = new(() => {
        using var stream = typeof(OptiFineCatalog).Assembly.GetManifestResourceStream(@"Minecraft\OptiFineHashes.json")
            ?? throw new IOException("缺少 OptiFine 校验清单。");
        using var reader = new StreamReader(stream);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in JObject.Parse(reader.ReadToEnd()).Properties())
            if (p.Name.Length == 40 && p.Name.All(Uri.IsHexDigit) && (string?)p.Value is { Length: > 0 } name)
                result[p.Name] = name;
        return new ReadOnlyDictionary<string, string>(result);
    });

    public static IReadOnlyDictionary<string, string> FilesByHash => byHash.Value;

    internal static bool IsForGame(Stream file, string? game) {
        if (!file.CanSeek || file.Length > 64L << 20 || string.IsNullOrWhiteSpace(game)) return false;
        long position = file.Position;
        try {
            file.Position = 0;
            using var sha = SHA1.Create();
            string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            return FilesByHash.TryGetValue(hash, out var name) &&
                (name.StartsWith("OptiFine_" + game + "_", StringComparison.Ordinal) ||
                 name.StartsWith("preview_OptiFine_" + game + "_", StringComparison.Ordinal));
        }
        finally { file.Position = position; }
    }

    // Evaluate the active inventory each time. Removing the bridge in an
    // impact preview must immediately restore the original loader warning.
    public static string? BridgedInput(IEnumerable<(string Path, OptiFabricRole Role)> enabled) {
        string? input = null;
        bool bridge = false;
        foreach (var (path, role) in enabled) {
            if (role == OptiFabricRole.Bridge) {
                if (bridge) return null;
                bridge = true;
            } else if (role == OptiFabricRole.Input) {
                if (input != null) return null;
                input = path;
            }
        }
        return bridge ? input : null;
    }
}
