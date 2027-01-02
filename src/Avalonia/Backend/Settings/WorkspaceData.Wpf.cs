// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using PCLCS;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// The active folder and theme live in Preferences, outside workspace.json.
public sealed record WpfImportResult(int Settings, int Folders, int JavaSuggestions, string? GameRoot)
{
    public bool? Dark { get; init; }
}

public sealed partial class WorkspaceData
{
    public bool WpfImportOffered { get; set; }

    // Both first run and explicit import use this same allowlist. Only apply
    // values actually present, leaving unrelated preview preferences intact.
    // The caller owns profile selection, refreshing the catalog and saving.
    public WpfImportResult ApplyWpfSettings(WpfSettingsSnapshot snapshot, DesktopCapabilities? capabilities = null)
    {
        var values = snapshot.Values;
        int settings = 0;
        bool? dark = null;

        int? Integer(string key)
        {
            var raw = values.GetValueOrDefault(key)?.Trim();
            return raw is { Length: > 0 and <= 10 } && raw.All(char.IsAsciiDigit) &&
                int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
        }

        void Number(string key, int min, int max, Action<int> apply)
        {
            if (Integer(key) is not { } value || value < min || value > max) return;
            apply(value);
            settings++;
        }

        void Flag(string key, Action<bool> apply)
        {
            // Legacy VB settings may persist True as -1.
            var raw = values.GetValueOrDefault(key)?.Trim();
            if (raw is "1" or "-1" || string.Equals(raw, "True", StringComparison.OrdinalIgnoreCase)) apply(true);
            else if (raw == "0" || string.Equals(raw, "False", StringComparison.OrdinalIgnoreCase)) apply(false);
            else return;
            settings++;
        }

        void Text(string key, Func<string, bool> valid, Action<string> apply)
        {
            if (values.GetValueOrDefault(key) is not { } value || value.Any(char.IsControl) || !valid(value)) return;
            apply(value);
            settings++;
        }

        Text(LauncherText.Setting, s => s is LauncherText.Chinese or LauncherText.English, s => Language = s);
        Number("UiLauncherColorMode", 0, 1, n => dark = n == 1);
        Number("WindowWidth", 760, 16384, n => LauncherWidth = n);
        Number("WindowHeight", 540, 16384, n => LauncherHeight = n);
        Flag("UiSkipWindowAnimations", b => SkipWindowAnimations = b);
        Flag("ToolHelpChinese", b => DefaultChinese = b);
        Flag("UiShowModUpdateBanner", b => ShowModUpdateBanner = b);
        Number("SystemSystemActivity", 0, 2, n => AnnouncementPreference = n);
        Number("UiPanelOpacity", 0, 1000, n => Opacity = n / 1000d);
        if (values.ContainsKey(VisualProfiles.Key))
            Number(VisualProfiles.Key, 0, 2, SetProfile);
        else
            Flag(VisualProfiles.LegacyKey, b => SetProfile(b ? 2 : 1));
        void SetProfile(int mode)
        {
            // Preserve an independently disabled page animation switch.
            if (VisualMode == 2 || mode == 2) Motion = mode != 2;
            VisualMode = mode;
        }
        Number("UiBackgroundSuit", 0, 12, n => BackgroundSuit = n);
        Number("UiBackgroundOpacity", 0, 1000, n => BackgroundOpacity = n);
        Number("UiBackgroundBlur", 0, 40, n => BackgroundBlur = n);
        if (values.GetValueOrDefault("UiGlassWallpaperPath") is { } wallpaper)
        {
            if (wallpaper.Length == 0) { Wallpaper = ""; settings++; }
            else if (WpfSettingsSource.LocalPath(wallpaper) is { } path && File.Exists(path) &&
                (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" ||
                 MediaVideo.IsVideo(path)))
            {
                Wallpaper = path;
                settings++;
            }
        }
        static bool Hex(string color) => color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit);
        static bool Tint(string color) => color is "wallpaper" or "default" || Hex(color);
        Text("UiGlassSidebarColor", Tint, s => SidebarColor = s);
        Number("UiGlassSidebarColorStrength", 0, 100, n => SidebarStrength = n);
        if (values.GetValueOrDefault("UiGlassSidebarCustomColors") is { Length: <= 4096 } palette)
        {
            var colors = palette.Split(',', StringSplitOptions.TrimEntries).Where(Hex)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList();
            if (colors.Count != 0 || palette.Length == 0) { SidebarCustomColors = colors; settings++; }
        }
        foreach (var option in LauncherVisibility.Main.Concat(LauncherVisibility.Setup)
                     .Concat(LauncherVisibility.More).Concat(LauncherVisibility.Features))
        {
            if (!option.Key.StartsWith("UiHidden", StringComparison.Ordinal)) continue;
            Flag(option.Key, hide =>
            {
                HiddenFeatures ??= [];
                if (hide) HiddenFeatures.Add(option.Key);
                else HiddenFeatures.Remove(option.Key);
            });
        }

        Number("UiMusicVolume", 0, 1000, n => MusicVolume = n);
        Flag("UiMusicAuto", b => MusicAuto = b);
        // Repeat-one and stopping during play win when WPF stores both switches.
        Flag("UiMusicRandom", b => MusicMode = b ? MusicOrder.Shuffle :
            MusicMode == MusicOrder.Shuffle ? MusicOrder.Sequential : MusicMode);
        Flag("UiMusicRepeatOne", b => MusicMode = b ? MusicOrder.RepeatOne :
            MusicMode == MusicOrder.RepeatOne ? MusicOrder.Sequential : MusicMode);
        Flag("UiMusicStart", b => MusicPolicy = b ? MusicGamePolicy.PlayInGame :
            MusicPolicy == MusicGamePolicy.PlayInGame ? MusicGamePolicy.Keep : MusicPolicy);
        Flag("UiMusicStop", b => MusicPolicy = b ? MusicGamePolicy.PauseInGame :
            MusicPolicy == MusicGamePolicy.PauseInGame ? MusicGamePolicy.Keep : MusicPolicy);
        Flag("UiMusicVisualizerEnabled", b => MusicVisualizer = b);
        Number("UiMusicVisualizerStyle", 0, 1, n => MusicLineStyle = n == 1);
        Text("UiMusicVisualizerColor", Tint, s => MusicVisualizerColor = s);

        // WPF stores GC ids and RAM slider indices, not dropdown positions
        // or MiB. Never copy process commands, JVM/game flags or consent.
        Number("LaunchRamType", 0, 1, n => AutomaticMemory = n == 0);
        Number("LaunchRamCustom", 0, MaximumRamTick, tick => Memory = RamMiB(tick));
        Number("LaunchAdvanceGC", 0, 4, n => GarbageCollector = n);
        Flag("LaunchArgumentRam", b => CompactBeforeLaunch = b);
        Number("LaunchArgumentIndieV2", 0, 4, n => Isolation = n);
        Number("LaunchArgumentPriority", 0, 2, n => Priority = n);
        // WPF stores 0, 2, 3, 4, 5. The preview's pre-existing four modes use 1..4.
        if (!(capabilities?.CanExitForGame ?? OperatingSystem.IsWindows()) || Integer("LaunchArgumentVisible") != 0)
            Number("LaunchArgumentVisible", 2, 5, n => Visibility = n - 1);
        else { Visibility = 0; settings++; }
        Number("LaunchArgumentWindowType", 0, (capabilities?.CanMaximize ?? OperatingSystem.IsWindows()) ? 4 : 3, n => { WindowMode = n; Fullscreen = n == 0; });
        Number("LaunchArgumentWindowWidth", 1, 99999, n => WindowWidth = n);
        Number("LaunchArgumentWindowHeight", 1, 99999, n => WindowHeight = n);
        Text("LaunchArgumentTitle", s => s.Length <= 100, s => WindowTitle = s);
        Text("LaunchArgumentInfo", s => s.Length <= 100 && !s.TrimStart().StartsWith('-') &&
            !s.TrimStart().StartsWith('@') && s.IndexOfAny(['"', '“', '”']) < 0, s => Information = s);
        Flag("LaunchRecentWorlds", b => RecentWorlds = b);
        Flag("LaunchModDependencyCheck", b => CheckMods = b);
        Flag("LaunchModDependencyAutoFill", b => AutoFill = b);
        Flag("LaunchShowLog", b => ShowLog = b);
        Flag("LaunchLogWrap", b => LaunchLogWrap = b);
        Flag("LaunchLogAutoScroll", b => LaunchLogAutoScroll = b);
        Flag("LaunchTiming", b => Timing = b);
        Flag("LaunchAdvanceDisableJLW", b => DisableJavaWrapper = b);
        Flag("LaunchAdvanceDisableKeybindPatch", b => DisableKeybindPatch = b);
        Flag("LaunchAdvanceDisableLUA", b => DisableLwjglAgent = b);
        Flag("LaunchWorldBackupAutoEnabled", b => BackupWorlds = b);
        Flag("LaunchWorldBackupKeepAll", b => KeepAllWorlds = b);
        Number("LaunchWorldBackupRetention", 1, 50, n => WorldBackupRetention = n);
        Number("ToolDownloadThread", 0, 255, n => Parallelism = Math.Min(n + 1, 12));
        // Only transfer slider positions with an exact match in the desktop
        // speed selector. LegacyNetworkRuntime uses three different step sizes.
        int? limit = Integer("ToolDownloadSpeed") switch
        {
            4 => 512, 9 => 1024, 15 => 2048, 19 => 4096, 27 => 8192, 31 => 10240,
            37 => 16384, 41 => 20480, 42 => 0, _ => null
        };
        if (limit.HasValue) { DownloadLimitKiB = limit.Value; settings++; }
        if (Integer("ToolLocalModPageSize") is { } page && page is 0 or 15 or 30 or 40 or 60 or 80)
        {
            LocalResourcePageSize = page;
            settings++;
        }

        var (folders, root) = ImportWpfFolders(snapshot);
        var java = JavaDiscovery.UnconfirmedPaths(snapshot.JavaSuggestions, []);
        if (java.Count > 0) JavaSuggestions = java.ToList();
        return new(settings, folders, java.Count, root) { Dark = dark };
    }

    private (int Count, string? Selected) ImportWpfFolders(WpfSettingsSnapshot snapshot)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var imported = new HashSet<string>(comparer);
        string? selected = null;
        var active = WpfSettingsSource.LocalPath(snapshot.GameRoot);
        var folders = snapshot.Folders.AsEnumerable();
        if (active != null) folders = folders.Append(new WpfGameFolder(active, null, null));
        foreach (var folder in folders)
        {
            if (WpfSettingsSource.LocalPath(folder.Path) is not { } path) continue;
            try
            {
                // Only adopt live catalogs. Never create a missing folder or
                // follow an instance name outside this root's versions directory.
                if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget != null ||
                    !Directory.Exists(LibraryFiles.Child(path, "versions")) || !imported.Add(path)) continue;
                var key = Folders.FirstOrDefault(p => comparer.Equals(p, path)) ?? path;
                if (!Folders.Contains(key)) Folders.Add(key);
                if (comparer.Equals(active, key)) selected = key;
                if (folder.Name is { Length: > 0 and <= 128 } name &&
                    !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl)) FolderNames[key] = name.Trim();
                if (folder.Version is { Length: > 0 } version &&
                    Directory.Exists(LibraryFiles.Child(key, "versions/" + LibraryFiles.Leaf(version))))
                    Selections[key] = version;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // A stale selection or disconnected drive must not block other entries.
            }
        }
        return (imported.Count, selected);
    }
}
