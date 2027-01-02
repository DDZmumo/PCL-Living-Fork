// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public sealed record DesktopLayout(string Config, string Data, string Cache, string Logs, string Runtime, string DefaultGame)
{
    internal DesktopLayout ForBundle(string key)
    {
        if (key.Length != 32 || !key.All(char.IsAsciiHexDigit)) throw new ArgumentException("随包配置标识无效。");
        string Scope(string path) => Path.Combine(path, "Bundles", key);
        return new(Scope(Config), Scope(Data), Scope(Cache), Scope(Logs), Scope(Runtime), Path.Combine(Scope(Data), "game"));
    }

    public static DesktopLayout Resolve(DesktopFamily family, string home, string appData, string cacheRoot,
        Func<string, string?> get)
    {
        static string Preview(string root) => Path.Combine(root, "PCLLF", "ModernPreview");
        if (get("PCLLF_PREVIEW_HOME") is { Length: > 0 } test && Path.IsPathFullyQualified(test))
            return new(Path.Combine(test, "config"), Path.Combine(test, "data"), Path.Combine(test, "cache"),
                Path.Combine(test, "logs"), Path.Combine(test, "runtime"), Path.Combine(test, "game"));
        if (family != DesktopFamily.Linux)
        {
            // Never silently adopt an existing WPF or SwiftUI profile on preview hosts.
            bool mac = family == DesktopFamily.MacOS;
            var root = Preview(mac ? Path.Combine(home, "Library", "Application Support") : appData);
            var local = Preview(mac ? Path.Combine(home, "Library", "Caches") : cacheRoot);
            return new(Path.Combine(root, "Config"), Path.Combine(root, "Data"), Path.Combine(local, "Cache"),
                mac ? Preview(Path.Combine(home, "Library", "Logs")) : Path.Combine(local, "Logs"),
                Path.Combine(local, "Runtime"), Path.Combine(root, "game"));
        }
        string Under(string key, string fallback) => Path.Combine(get(key) is { Length: > 0 } value &&
            Path.IsPathFullyQualified(value) ? value : Path.Combine(home, fallback), "pcllf");
        return new(Under("XDG_CONFIG_HOME", ".config"), Under("XDG_DATA_HOME", ".local/share"),
            Under("XDG_CACHE_HOME", ".cache"), Path.Combine(Under("XDG_STATE_HOME", ".local/state"), "logs"),
            Path.Combine(Under("XDG_RUNTIME_DIR", ".cache"), "runtime"), Path.Combine(home, ".minecraft"));
    }
}
