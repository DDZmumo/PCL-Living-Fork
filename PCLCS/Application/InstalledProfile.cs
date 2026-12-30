// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

internal sealed record InstalledProfile(string Name, string GamePath, McVersion Version, JObject Metadata,
    IReadOnlyList<LegacyMinecraftLibrary> Libraries, JObject? JarVersion = null);

public static partial class InstanceCatalogService {
    private enum FolderKind { }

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
        ResolveIsolation(Path.TrimEndingDirectorySeparator(Path.GetFullPath(version)), desktopSetting,
            MmcInstancePaths.EnsureNoLinks) ?? false;

    private static bool? ResolveIsolation(string version, bool? desktopSetting, Action<string> validate) {
        var (current, legacy) = BackupTarget.ReadIsolation(version);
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
