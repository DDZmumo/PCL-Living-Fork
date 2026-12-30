// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Applications;

internal sealed record InstalledProfile(string Name, string GamePath, McVersion Version, JObject Metadata,
    IReadOnlyList<LegacyMinecraftLibrary> Libraries);

public static partial class InstanceCatalogService {
    private enum FolderKind { }
    internal static InstalledProfile Open(LauncherWorkspace workspace, string name, Func<JToken?, bool> rules,
        string platform, bool x86, CancellationToken token) {
        string root = workspace.Root;
        string version = workspace.Resolve("versions", name);
        workspace.Check(Path.Combine(version, name + ".json"));
        if (File.Exists(Path.Combine(version, ".pclignore"))) throw new IOException("版本尚未安装完成。");
        var host = ReadHost(root, token);
        var create = host.CreateInstance;
        host.CreateInstance = value => {
            string path = Path.IsPathFullyQualified(value) ? value : workspace.Resolve("versions", value);
            workspace.Check(path);
            if (!PathUtils.IsSame(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)), Path.Combine(root, "versions")))
                throw new InvalidDataException("版本目录越界。");
            workspace.Check(Path.Combine(path, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) + ".json"));
            return create(path);
        };
        var current = host.CreateInstance(version);
        current.Load();
        if (current.UsesMmcBackend || !MmcInstanceInspector.Read(version).Management.CanUseLegacyBackend)
            throw new IOException("实例的管理身份在读取期间发生变化。");
        if (current.StateCode == 0) throw new InvalidDataException("版本信息损坏。");
        string ini = Path.Combine(version, "PCL", "Setup.ini");
        workspace.Check(ini);
        bool? isolated = null;
        host.HasSaved = (key, _) => host.ReadIni(ini, key, null) != null;
        host.ReadBoolean = (key, _) => isolated ?? (bool.TryParse(host.ReadIni(ini, key, null), out bool enabled) && enabled);
        host.WriteBoolean = (key, value, _) => {
            if (key != "VersionArgumentIndieV2") throw new InvalidOperationException();
            isolated = value;
        };
        var readInteger = host.ReadInteger;
        host.ReadInteger = (key, instance) => instance == null ? 0 : readInteger(key, instance);
        string game = Path.TrimEndingDirectorySeparator(current.ResolveGameDirectory(root));
        workspace.Check(game);
        token.ThrowIfCancellationRequested();
        int order = 0;
        var service = new LegacyMinecraftService<CatalogInstance, LegacyMinecraftFolder<FolderKind>, LegacyMinecraftLibrary,
            object, State, Card, FolderKind>(new() {
                Instance = host, NativePlatform = platform, PlatformRules = rules, NextUuid = () => ++order
            });
        var libraries = service.McLibListGet(current, true, x86, root);
        foreach (var item in libraries) workspace.Check(item.LocalPath);
        current.Config.AssertAttached();
        return new(name, game, current.Version, current.JsonObject, libraries.AsReadOnly());
    }
}
