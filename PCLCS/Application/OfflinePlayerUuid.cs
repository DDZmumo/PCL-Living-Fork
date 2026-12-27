// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>Per-user LF overrides for offline players only. Both shells use the same config provider.</summary>
public static class OfflinePlayerUuid {
    private static int revision;
    public static int Revision => Volatile.Read(ref revision);

    // Match the saved player list's case-insensitive identity. A name is never
    // a path, a config property name or part of the provider's trace output.
    private static string Key(string player) =>
        "PCLLF.OfflineUuid." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(player.Trim().ToUpperInvariant())));

    public static bool TryNormalize(string? value, out string uuid) {
        uuid = "";
        value = value?.Trim();
        if (value is not { Length: 32 or 36 } ||
            !Guid.TryParseExact(value, value.Length == 32 ? "N" : "D", out var parsed) || parsed == Guid.Empty)
            return false;
        foreach (char c in value) if (c != '-' && !Uri.IsHexDigit(c)) return false;
        uuid = parsed.ToString("N");
        return true;
    }

    // Preserve LF's original player-name algorithm and letter case, including
    // for the non-existent Mojang profile fallback, which must not use overrides.
    public static string GetDefault(string name) {
        string full = name.Length.ToString("X").EnsureLength('0', 16) + name.GetStableHashCode().ToString("X").EnsureLength('0', 16);
        return full.Substring(0, 12) + "3" + full.Substring(13, 3) + "9" + full.Substring(17, 15);
    }

    public static string Get(string name) => GetCustom(name) ?? GetDefault(name);
    public static string? GetCustom(string name) {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var provider = ConfigProviders.Default;
        lock (provider) {
            // A damaged property must not prevent rendering or signing in. Reading a
            // raw token also lets a failed edit restore the original property exactly.
            var entry = provider.Read<JToken>(Key(name), null, false);
            return entry?.Type == JTokenType.String && TryNormalize((string?)entry, out var value) ? value : null;
        }
    }

    public static void Set(string name, string value) {
        if (!TryNormalize(value, out var uuid)) throw new ArgumentException("无效的离线 UUID。", nameof(value));
        Write(name, uuid);
    }
    public static void Reset(string name) => Write(name, null);

    private static void Write(string name, string? uuid) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.IndexOfAny(['¨', '"', '\r', '\n', '\0']) >= 0) throw new ArgumentException("无效的离线角色名。", nameof(name));
        var provider = ConfigProviders.Default;
        string key = Key(name);
        lock (provider) {
            var previous = provider.Read<JToken>(key, null, false);
            if (uuid is null ? !provider.HasValue(key) : previous?.Type == JTokenType.String && uuid == (string?)previous) return;
            void Assign(JToken? next) {
                if (next == null) provider.Remove(key);
                else provider.Set(key, next, false);
            }
            try {
                Assign(uuid == null ? null : new JValue(uuid));
                provider.Save();
            } catch {
                Assign(previous);
                throw;
            }
            Interlocked.Increment(ref revision);
        }
    }
}
