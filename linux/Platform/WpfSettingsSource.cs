// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

[assembly: InternalsVisibleTo("PCLLF.Linux.Tests")]

namespace PCLLF.Desktop.Platform;

public sealed record WpfGameFolder(string Path, string? Name, string? Version);

/// <summary>Only whitelisted preferences. Java paths are suggestions, never permission to run a process.</summary>
public sealed record WpfSettingsSnapshot(string? SetupPath, string? GameRoot, IReadOnlyList<WpfGameFolder> Folders,
    IReadOnlyList<string> JavaSuggestions, IReadOnlyDictionary<string, string> Values);

// Do not instantiate the launcher's WPF settings, Java or folder services here.
// Their normal initialization can migrate registry values, probe Java or create game files.
public static class WpfSettingsSource
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private const string Shared = "PCL", Legacy = "PCLDebug", Fork = "PCL Living Fork";
    private static readonly string[] SharedPreferences = [
        "LaunchArgumentVisible", "LaunchArgumentPriority", "LaunchArgumentRam",
        "ToolDownloadThread", "ToolDownloadSpeed", "ToolDownloadSource", "ToolDownloadVersion",
        "ToolDownloadTranslate", "ToolDownloadTranslateV2", "ToolDownloadMod", "ToolModLocalNameStyle",
        "SystemDebugMode", "SystemDebugAnim", "ToolHelpChinese"
    ];
    private static readonly string[] ForkPreferences = [
        "UiLanguage", "UiGlassSidebarCustomColors", "UiLaunchMoreSettings",
        "LaunchPersonalOptionsSync", "LaunchPersonalOptionsKeys", "LaunchPersonalOptionsMouse",
        "LaunchPersonalOptionsView", "LaunchPersonalOptionsAccessibility", "LaunchPersonalOptionsAudio",
        "LaunchPersonalOptionsCapture"
    ];
    // ShellScopedSettings: use the modern workbench's independent value if present.
    private static readonly string[] Scoped = [
        "UiPanelOpacity", "UiLauncherTheme", "UiLauncherTransparent", "UiBackgroundMode", "UiBackgroundColorful",
        "UiBackgroundOpacity", "UiBackgroundBlur", "UiBackgroundSuit", "UiMusicVolume", "UiMusicStop",
        "UiMusicStart", "UiMusicRandom", "UiMusicRepeatOne", "UiMusicAuto", "UiMusicVisualizerEnabled",
        "UiMusicVisualizerStyle"
    ];
    private static readonly string[] General = [
        "WindowWidth", "WindowHeight", "SystemSystemActivity",
        "LaunchArgumentTitle", "LaunchArgumentInfo", "LaunchArgumentIndieV2", "LaunchArgumentWindowWidth",
        "LaunchArgumentWindowHeight", "LaunchArgumentWindowType", "LaunchRamType", "LaunchRamCustom",
        "LaunchWorldBackupAutoEnabled", "LaunchWorldBackupRetention", "LaunchWorldBackupKeepAll",
        "LaunchModDependencyCheck", "LaunchModDependencyAutoFill", "LaunchShowLog", "LaunchLogWrap", "LaunchLogAutoScroll", "LaunchFastPrepare",
        "LaunchAdvanceDisableJLW", "LaunchAdvanceDisableKeybindPatch", "LaunchAdvanceDisableLUA",
        "LaunchTiming", "LaunchLogWrap", "LaunchLogAutoScroll", "LaunchAdvanceGC", "ToolDownloadModCompatibility",
        "ToolDownloadModDependencies", "ToolDownloadResourcePageSize", "ToolLocalModPageSize",
        "ToolLauncherUpdateAutoCheck", "ToolLauncherUpdateSource", "ToolLauncherUpdateChannel",
        "UiLauncherColorMode", "UiSkipWindowAnimations", "UiGlassSidebarColor", "UiGlassSidebarColorStrength",
        "UiVisualProfile", "UiPerformanceMode", "UiMusicVisualizerColor", "UiShowModUpdateBanner",
        "UiHiddenPageDownload", "UiHiddenPageFavorites", "UiHiddenPageLink", "UiHiddenPageSetup", "UiHiddenPageOther",
        "UiHiddenSetupLaunch", "UiHiddenSetupJava", "UiHiddenSetupPersonal", "UiHiddenSetupDownload",
        "UiHiddenSetupBackup", "UiHiddenSetupUi", "UiHiddenSetupSystem", "UiHiddenSetupLanguage",
        "UiHiddenSetupExperiments", "UiHiddenSetupUpdate", "UiHiddenOtherAgent", "UiHiddenOtherSchematics",
        "UiHiddenOtherWorldExplorer", "UiHiddenOtherTest", "UiHiddenOtherHelp", "UiHiddenOtherLogs",
        "UiHiddenOtherLinks", "UiHiddenOtherAbout", "UiLauncherEmail", "UiHiddenFunctionSelect",
        "UiHiddenFunctionInstanceModify", "UiHiddenFunctionModUpdate", "UiHiddenFunctionHidden"
    ];
    private static readonly HashSet<string> SetupKeys = [
        .. General, .. Scoped, .. Scoped.Select(key => "Glass" + key), "LaunchFolderSelect", "UiGlassWallpaperPath"
    ];

    public static WpfSettingsSnapshot? Read(string? location = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME")))
            return ReadIsolated(location);
        return ReadWindows(location);
    }

    [SupportedOSPlatform("windows")]
    private static WpfSettingsSnapshot? ReadWindows(string? location)
    {
        using var shared = Open(Shared);
        using var fork = Open(Fork);
        using var legacy = Open(Legacy);
        return ReadSnapshot(location, AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            (folder, key) => ReadValue(folder switch { Shared => shared, Fork => fork, Legacy => legacy, _ => null }, key));
    }

    // An explicit file selection in a test profile must not pull in the actual
    // user's roaming Java configuration or registry-backed preferences.
    internal static WpfSettingsSnapshot? ReadIsolated(string? location) =>
        location == null ? null : ReadSnapshot(location, AppContext.BaseDirectory, null, (_, _) => null);

    [SupportedOSPlatform("windows")]
    private static RegistryKey? Open(string folder)
    {
        try { return Registry.CurrentUser.OpenSubKey(@"Software\" + folder, writable: false); }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadValue(RegistryKey? key, string name)
    {
        try
        {
            var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value is string { Length: <= MaxBytes } text ? text : null;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    private static bool Unavailable(Exception error) => error is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or NotSupportedException;

    public static string? LocalPath(string? value, string? launcherDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32767 || value.Any(char.IsControl)) return null;
        try
        {
            var path = value.Trim().Trim('"').Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            // WPF saves the base directory including its final separator as "$", e.g. "$.minecraft\".
            if (path.StartsWith('$') && launcherDirectory != null)
                path = Path.Combine(launcherDirectory, path[1..].TrimStart('/', '\\'));
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
                path.AsSpan(Path.GetPathRoot(path)!.Length).Contains(':')) return null;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    internal static WpfSettingsSnapshot? ReadSnapshot(string? location, string launcherDirectory,
        string? appData, Func<string, string, string?> read)
    {
        var input = LocalPath(location ?? launcherDirectory);
        if (input == null) return null;
        string setup;
        if (Path.GetFileName(input).Equals("Setup.ini", StringComparison.OrdinalIgnoreCase))
            setup = input;
        else
        {
            if (input.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) input = Path.GetDirectoryName(input)!;
            setup = Path.Combine(input, "PCL", "Setup.ini");
            if (location != null && !File.Exists(setup) && Path.GetFileName(input).Equals("PCL", StringComparison.OrdinalIgnoreCase))
                setup = Path.Combine(input, "Setup.ini");
        }
        var text = ReadText(setup);
        if (location != null && text == null) return null;
        var parent = Path.GetDirectoryName(setup)!;
        var home = Path.GetFileName(parent).Equals("PCL", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent)! : parent;
        var ini = ParseIni(text, SetupKeys);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        // Same precedence as LfRegistryStorage.EnsureMigrated and MigrateSharedPreferences.
        // Empty strings in the destination are deliberate and must not resurrect old values.
        string? Owned(string key) => read(Fork, key) ?? read(Shared, key) ?? read(Legacy, key);
        var migrated = bool.TryParse(Owned("LivingPclSharedPreferencesMigrated"), out var done) && done;
        string? Common(string key) => read(Shared, key) ?? (migrated ? null : read(Legacy, key));
        foreach (var key in SharedPreferences)
            if (Common(key) is { } value) values[key] = value;
        foreach (var key in ForkPreferences)
            if (Owned(key) is { } value) values[key] = value;
        if ((Owned("GlassLaunchRecentWorlds") ?? Owned("LaunchRecentWorlds")) is { } recent) values["LaunchRecentWorlds"] = recent;
        foreach (var key in General)
            if (ini.TryGetValue(key, out var value)) values[key] = value;
        foreach (var key in Scoped)
            if (ini.TryGetValue("Glass" + key, out var value) || ini.TryGetValue(key, out value)) values[key] = value;
        if (ini.TryGetValue("UiGlassWallpaperPath", out var selectedWallpaper) &&
            values.GetValueOrDefault("UiBackgroundMode", "0") == "0")
        {
            if (selectedWallpaper.Length == 0) values["UiGlassWallpaperPath"] = "";
            else if (LocalPath(selectedWallpaper, home) is { } wallpaper && File.Exists(wallpaper))
                values["UiGlassWallpaperPath"] = wallpaper;
        }

        var roaming = LocalPath(appData);
        var java = JavaPaths(roaming, Common);
        var registered = Common("LaunchFolders");
        var selected = LocalPath(ini.GetValueOrDefault("LaunchFolderSelect"), home);
        var folders = GameFolders(text == null ? null : home, roaming, selected, registered);
        if (values.Count == 0 && folders.Count == 0 && java.Count == 0) return null;
        var root = folders.FirstOrDefault(f => string.Equals(selected, f.Path, StringComparison.OrdinalIgnoreCase))
            ?? folders.FirstOrDefault();
        return new(text == null ? null : setup, root?.Path, folders, java, values);
    }

    private static List<WpfGameFolder> GameFolders(string? home, string? appData, string? selected, string? registered)
    {
        var folders = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path, string? name = null)
        {
            if (path == null || folders.Count >= 128 || !Directory.Exists(path)) return;
            if (name != null || !folders.ContainsKey(path)) folders[path] = name;
        }
        // Mirror LegacyMinecraftFolderLoader's immediate children. Never create folders or launcher_profiles.json.
        if (home != null)
        {
            if (Directory.Exists(Path.Combine(home, "versions"))) Add(home);
            try
            {
                foreach (var child in Directory.EnumerateDirectories(home).Take(512))
                    if (Path.GetFileName(child) == ".minecraft" || Directory.Exists(Path.Combine(child, "versions")))
                        Add(child);
            }
            catch (Exception e) when (Unavailable(e)) { }
            if (appData != null && Directory.Exists(Path.Combine(appData, ".minecraft", "versions")))
                Add(Path.Combine(appData, ".minecraft"));
        }
        foreach (var item in (registered ?? "").Split('|', 129).Take(128))
        {
            int split = item.IndexOf('>');
            if (split is > 0 and <= 256) Add(LocalPath(item[(split + 1)..]), item[..split]);
        }
        Add(selected);
        return folders.Select(pair =>
        {
            var version = ParseIni(ReadText(Path.Combine(pair.Key, "PCL.ini")), ["Version"]).GetValueOrDefault("Version");
            if (version is "." or ".." || string.IsNullOrWhiteSpace(version) || version.Length > 255 ||
                version.IndexOfAny(['/', '\\', ':']) >= 0 || version.Any(char.IsControl)) version = null;
            return new WpfGameFolder(pair.Key, pair.Value, version);
        }).ToList();
    }

    private static List<string> JavaPaths(string? appData, Func<string, string?> common)
    {
        var paths = new List<string>();
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string? Executable(string? raw)
        {
            if (LocalPath(raw) is not { } path) return null;
            var leaf = Path.GetFileName(path);
            if (leaf.Equals("java.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase)) return Path.Combine(Path.GetDirectoryName(path)!, "java.exe");
            if (leaf.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.Combine(leaf.Equals("bin", StringComparison.OrdinalIgnoreCase) ? path : Path.Combine(path, "bin"), "java.exe");
        }
        void Consider(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !(item.TryGetProperty("Folder", out var value) || item.TryGetProperty("Path", out value)) ||
                value.ValueKind != JsonValueKind.String || Executable(value.GetString()) is not { } path ||
                removed.Contains(path) || paths.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            paths.Add(path);
        }
        static JsonDocument? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return JsonDocument.Parse(text); }
            catch (JsonException) { return null; }
        }
        // Configs.JavaList is the ordered catalogue after LegacyJavaService.JavaInit migrated the old registry format.
        using var config = Parse(appData == null ? null : ReadText(Path.Combine(appData, "PCL", "config.json")));
        if (config?.RootElement is { ValueKind: JsonValueKind.Object } root)
        {
            if (root.TryGetProperty("JavaRemovedList", out var exclusions) && exclusions.ValueKind == JsonValueKind.Array)
                foreach (var item in exclusions.EnumerateArray().Take(512))
                    if (item.ValueKind == JsonValueKind.String && Executable(item.GetString()) is { } path) removed.Add(path);
            int? format = root.TryGetProperty("JavaConfigVersion", out var version) &&
                version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var n) ? n : null;
            if (format != 0 && root.TryGetProperty("JavaList", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray().Take(256)) Consider(item);
                return paths;
            }
            if (format > 0) return paths;
        }
        using var selected = Parse(common("LaunchArgumentJavaSelect"));
        if (selected != null) Consider(selected.RootElement);
        using var all = Parse(common("LaunchArgumentJavaAll"));
        if (all?.RootElement is { ValueKind: JsonValueKind.Array } entries)
            foreach (var item in entries.EnumerateArray().Take(256)) Consider(item);
        return paths;
    }

    private static Dictionary<string, string> ParseIni(string? text, HashSet<string> keys)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text == null) return values;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            int separator = line.IndexOf(':');
            if (separator is > 0 and <= 80 && line.Length <= 32768 && keys.Contains(line[..separator]))
                values[line[..separator]] = line[(separator + 1)..];
        }
        return values;
    }

    private static string? ReadText(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            if (length > MaxBytes) return null;
            var data = new byte[(int)length];
            file.ReadExactly(data);
            // LegacyBaseOperations uses BOM-aware decoding, strict UTF-8, then GB18030.
            using var reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, true), true);
            try { return reader.ReadToEnd(); }
            catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(54936)?.GetString(data); }
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }
}
