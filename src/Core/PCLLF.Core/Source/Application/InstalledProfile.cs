// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

internal sealed record InstalledProfile(string Name, string GamePath, McVersion Version, JObject Metadata,
    IReadOnlyList<LegacyMinecraftLibrary> Libraries, JObject? JarVersion = null);

public static partial class InstanceCatalogService {
    private enum FolderKind { }

    /// <summary>Read the same merged metadata used by the launcher, without creating a writable workspace.</summary>
    public static JObject ReadDesktopMetadata(string root, string name, CancellationToken token) {
        string versions = Path.GetFullPath(Path.Combine(root, "versions"));
        var host = ReadHost(root, token);
        var create = host.CreateInstance;
        host.CreateInstance = value => {
            token.ThrowIfCancellationRequested();
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
                Path.IsPathFullyQualified(value) ? value : Path.Combine(versions, value)));
            if (!PathUtils.IsSame(Path.GetDirectoryName(path), versions))
                throw new InvalidDataException("版本依赖目录越界。");
            string json = Path.Combine(path, Path.GetFileName(path) + ".json");
            MmcInstancePaths.EnsureNoLinks(json);
            using var stream = LauncherWorkspace.OpenRegularFile(json);
            if (stream.Length is <= 0 or > 16 << 20) throw new InvalidDataException("版本 JSON 大小无效。");
            return create(path);
        };
        return host.CreateInstance(name).JsonObject;
    }

    /// <summary>Resolve old Maven declarations, native classifiers and duplicates with LF's library rules.</summary>
    public static IReadOnlyList<LegacyMinecraftLibrary> ResolveDesktopLibraries(string root, JObject profile,
        string minecraft, string platform, Func<JToken?, bool> rules, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        int order = 0;
        var service = new LegacyMinecraftService<CatalogInstance, LegacyMinecraftFolder<FolderKind>, LegacyMinecraftLibrary,
            object, State, Card, FolderKind>(new() {
                Instance = ReadHost(root, token), NativePlatform = platform, PlatformRules = rules, NextUuid = () => ++order
            });
        var files = service.McLibListGetWithJson(profile, customMcFolder: PathUtils.AddSlashSuffix(root));
        if (LegacyFreeTypeSecurityPatch.AppliesToGame(minecraft) && LegacyFreeTypeSecurityPatch.Find(files) is { } patch) {
            if (platform != "windows") throw new PlatformNotSupportedException("此平台缺少已验证的 FreeType 修复库。");
            patch.Apply(files, root, minecraft, false);
        }
        return files.AsReadOnly();
    }

    // The identity probe and legacy metadata fallback can read these before the
    // library walk begins. Check the version itself and each inherited version.
    internal static void CheckLaunchMetadata(LauncherWorkspace workspace, string version) {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(version));
        Check(name + ".json");
        Check(name + ".jar");
        Check(Path.Combine("PCL", "InstanceDefinition.json"));
        Check(Path.Combine("PCL", "config.json"));
        Check(Path.Combine("PCL", "Setup.ini"));
        void Check(string relative) {
            string path = Path.Combine(version, relative);
            workspace.Check(path);
            if (OperatingSystem.IsWindows() || !File.Exists(path)) return;
            using var input = LauncherWorkspace.OpenRegularFile(path);
        }
    }

    // A developer workspace has no desktop preferences. Use shared saves by
    // default and never persist a decision made while inspecting an instance.
    internal static string ResolveWorkspaceGameDirectory(LauncherWorkspace workspace, string version) =>
        ResolveWorkspaceGameDirectory(workspace, version, out _);

    internal static string ResolveWorkspaceGameDirectory(LauncherWorkspace workspace, string version, out bool sharedByDefault) {
        version = Path.TrimEndingDirectorySeparator(Path.GetFullPath(version));
        workspace.Check(version);
        string setup = Path.Combine(version, "PCL", "Setup.ini");
        if (!OperatingSystem.IsWindows() && File.Exists(setup)) {
            workspace.Check(setup);
            using var input = LauncherWorkspace.OpenRegularFile(setup);
        }
        var decision = ResolveIsolation(version, null, workspace.Check);
        sharedByDefault = decision == null;
        return decision == true ? version : workspace.Root;
    }

    // Never create a developer workspace just to inspect an existing desktop instance.
    public static bool ResolveInstanceIsolation(string version, bool? desktopSetting = null) =>
        DesktopPreferences(version, desktopSetting).Isolated;

    public static (bool Isolated, bool DisableWrapper, bool DisableKeybind, bool DisableLwjgl)
        DesktopPreferences(string version, bool? desktopSetting) {
        version = Path.TrimEndingDirectorySeparator(Path.GetFullPath(version));
        // Most newly discovered profiles have none of these directories.
        // Check the common ancestor once; a present or uncertain entry still
        // takes the full settings and isolation path below, including link checks.
        if (MmcInstancePaths.Attributes(Path.Combine(version, "PCL")) == null &&
            (desktopSetting.HasValue || MmcInstancePaths.Attributes(Path.Combine(version, "mods")) == null &&
             MmcInstancePaths.Attributes(Path.Combine(version, "saves")) == null)) {
            MmcInstancePaths.EnsureNoLinks(version);
            return (desktopSetting ?? false, false, false, false);
        }
        var setup = BackupTarget.ReadSetup(version);
        bool Disabled(string key) => setup?.GetValueOrDefault(key)?.Trim() is { } value &&
            (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
        return (ResolveIsolation(version, desktopSetting, MmcInstancePaths.EnsureNoLinks, setup) ?? false,
            Disabled("VersionAdvanceDisableJLW"), Disabled("VersionAdvanceDisableKeybindPatch"), Disabled("VersionAdvanceDisableLUA"));
    }

    private static bool? ResolveIsolation(string version, bool? desktopSetting, Action<string> validate) =>
        ResolveIsolation(version, desktopSetting, validate, BackupTarget.ReadSetup(version));

    private static bool? ResolveIsolation(string version, bool? desktopSetting, Action<string> validate,
        IReadOnlyDictionary<string, string>? setup) {
        var current = setup?.GetValueOrDefault("VersionArgumentIndieV2");
        var legacy = setup?.GetValueOrDefault("VersionArgumentIndie");
        if (current != null) {
            if (!bool.TryParse(current, out bool isolated)) throw new IOException("版本隔离设置无效。");
            return isolated;
        }
        int mode = 0;
        if (legacy != null && !int.TryParse(legacy, out mode)) throw new IOException("版本隔离设置无效。");
        if (mode <= 0 && desktopSetting.HasValue) return desktopSetting;
        return OrdinaryGameDirectory.InferIsolation(version, mode, validate);
    }

    internal static InstalledProfile Open(LauncherWorkspace workspace, string name, Func<JToken?, bool> rules,
        string platform, bool x86, CancellationToken token) {
        string root = workspace.Root;
        string version = workspace.Resolve("versions", name);
        if (File.Exists(Path.Combine(version, ".pclignore"))) throw new IOException("版本尚未安装完成。");
        var host = ReadHost(root, token);
        var create = host.CreateInstance;
        host.CreateInstance = value => {
            string path = Path.IsPathFullyQualified(value) ? value : workspace.Resolve("versions", value);
            workspace.Check(path);
            if (!PathUtils.IsSame(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)), Path.Combine(root, "versions")))
                throw new InvalidDataException("版本目录越界。");
            CheckLaunchMetadata(workspace, path);
            return create(path);
        };
        var current = host.CreateInstance(version);
        current.Load();
        if (current.UsesMmcBackend || !MmcInstanceInspector.Read(version).Management.CanUseLegacyBackend)
            throw new IOException("实例的管理身份在读取期间发生变化。");
        if (current.StateCode == 0) throw new InvalidDataException("版本信息损坏。");
        string game = ResolveWorkspaceGameDirectory(workspace, version);
        token.ThrowIfCancellationRequested();
        int order = 0;
        var service = new LegacyMinecraftService<CatalogInstance, LegacyMinecraftFolder<FolderKind>, LegacyMinecraftLibrary,
            object, State, Card, FolderKind>(new() {
                Instance = host, NativePlatform = platform, PlatformRules = rules, NextUuid = () => ++order
            });
        var libraries = service.McLibListGet(current, true, x86, root);
        foreach (var item in libraries) workspace.Check(item.LocalPath);
        current.Config.AssertAttached();
        return new(name, game, current.Version, current.JsonObject, libraries.AsReadOnly(), current.JsonVersion);
    }
}
