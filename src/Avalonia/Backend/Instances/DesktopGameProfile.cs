// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record LoaderComponent(string Name, string Version);

// A directory's name, its version JSON id and the upstream Minecraft release
// often differ. Make one decision and reuse it for launch and file operations.
internal sealed record DesktopGameProfile(Instance Game, JObject Metadata, McVersion Minecraft)
{
    internal static DesktopGameProfile Read(string root, string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Child(root, "versions/" + Leaf(id));
        var raw = InstanceService.Read(path, id);
        var inherited = raw["inheritsFrom"] != null || raw["patches"] is JArray && raw["time"] == null;
        string? client = (string?)raw["jar"];
        if (raw["inheritsFrom"] != null)
        {
            var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { id };
            var child = raw;
            while (child.Value<string>("inheritsFrom") is { Length: > 0 } parent)
            {
                token.ThrowIfCancellationRequested();
                if (seen.Count >= 64 || !seen.Add(parent) || parent == child.Value<string>("id"))
                    throw new InvalidDataException("版本继承循环或依赖层数过多。");
                if (client == null || client == child.Value<string>("id")) client = parent;
                var parentDir = Child(root, "versions/" + Leaf(parent));
                child = InstanceService.Read(parentDir, parent);
                if (child["jar"] != null && client == parent) client = child.Value<string>("jar");
            }
        }
        var json = inherited ? InstanceCatalogService.ReadDesktopMetadata(root, id, token) : raw;
        var version = new McVersion(id, json);
        if (json["libraries"] is not JArray libraries || libraries.Count > 16384)
            throw new InvalidDataException("版本 JSON 中的支持库清单无效。");
        if (string.IsNullOrEmpty(client) || client == id) client = null;
        if (client != null)
        {
            var leaf = Leaf(client);
            var jar = Child(root, $"versions/{leaf}/{leaf}.jar");
            if (!File.Exists(jar) && File.Exists(Child(path, id + ".jar"))) client = null;
        }
        string? library(string prefix) => libraries.OfType<JObject>().Select(lib => (string?)lib["name"])
            .FirstOrDefault(n => n?.StartsWith(prefix, StringComparison.Ordinal) == true)?[prefix.Length..].Split(':')[0];
        string? quilt = library("org.quiltmc:quilt-loader:");
        string? fabric = library("net.fabricmc:fabric-loader:");
        var explicitFabric = json.Value<string>("pcllfFabric");
        if (explicitFabric != null && fabric != null && explicitFabric != fabric)
            throw new InvalidDataException("Fabric 组件版本与安装记录不一致。");
        fabric ??= explicitFabric;
        var known = version.ModLoaderVersions;
        LoaderComponent? component = quilt != null ? new("Quilt", quilt) :
            known.TryGetValue(ModLoaders.NeoForge, out var neo) ? new("NeoForge", neo) :
            known.TryGetValue(ModLoaders.Forge, out var forge) ? new("Forge", forge) : null;
        if (component != null) fabric = null;
        if (version.OptiFine?.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) == true)
            version.OptiFine = version.OptiFine[..^4];
        var range = JavaCatalog.Requirements(version, json);
        int major = Math.Max(8, range.Lower?.Major ?? 8);
        var profileId = json.Value<string>("id");
        bool hasArguments = json["arguments"]?["jvm"] is JArray || !string.IsNullOrWhiteSpace((string?)json["minecraftArguments"]);
        string? problem = !hasArguments || string.IsNullOrWhiteSpace(profileId) ||
            string.IsNullOrWhiteSpace(version.VanillaName) ? "缺少可用的游戏启动配置。" : null;
        var local = InstanceCatalogService.DesktopPreferences(path, json.Value<bool?>("pcllfIsolated"));
        var game = new Instance(root, id, version.VanillaName, problem)
        {
            Java = major, JavaRequirement = range, JavaComponent = (string?)json["javaVersion"]?["component"],
            Fabric = fabric, Component = component, LiteLoader = known.GetValueOrDefault(ModLoaders.LiteLoader),
            OptiFine = version.OptiFine, OptiFineFile = (string?)json["pcllfOptiFine"], ClientVersion = client, ProfileId = profileId == version.VanillaName ? null : profileId,
            Isolated = local.Isolated, DisableJavaWrapper = local.DisableWrapper, DisableLwjglAgent = local.DisableLwjgl,
            DisableKeybindPatch = local.DisableKeybind
        };
        return new(game, json, version);
    }

    internal static DesktopGameProfile Reopen(Instance expected, CancellationToken token = default, bool checkIsolation = true)
    {
        var result = Read(expected.Root, expected.Id, token);
        var current = result.Game;
        if (checkIsolation && current.Isolated != expected.Isolated)
            throw new IOException("版本隔离设置已更改，请刷新并重新选择实例。");
        if (current.Version != expected.Version || current.ProfileId != expected.ProfileId ||
            current.Fabric != expected.Fabric || current.Component != expected.Component ||
            current.LiteLoader != expected.LiteLoader || current.OptiFine != expected.OptiFine ||
            current.ClientVersion != expected.ClientVersion)
            throw new IOException("实例版本或加载器已更改，请刷新并重新选择实例。");
        return result;
    }

    internal string MainClass()
    {
        string? main = (string?)Metadata["mainClass"];
        var valid = main switch
        {
            "net.minecraft.client.main.Main" => !Game.HasLoader && Game.OptiFine == null,
            "net.fabricmc.loader.impl.launch.knot.KnotClient" or "net.fabricmc.loader.launch.knot.KnotClient" => Game.Fabric != null,
            "org.quiltmc.loader.impl.launch.knot.KnotClient" or "org.quiltmc.loader.launch.knot.KnotClient" => Game.LoaderKey == "quilt",
            "cpw.mods.modlauncher.Launcher" or "cpw.mods.bootstraplauncher.BootstrapLauncher" or
                "net.minecraftforge.bootstrap.ForgeBootstrap" or "net.minecraftforge.bootstrap.shim.Main" or
                "net.neoforged.bootstraplauncher.BootstrapLauncher" => Game.LoaderKey is "forge" or "neoforge",
            "net.neoforged.fml.startup.Client" => Game.LoaderKey == "neoforge",
            "net.minecraft.launchwrapper.Launch" => Game.LoaderKey is "forge" or "liteloader" || Game.OptiFine != null,
            _ => false
        };
        if (!valid) throw new InvalidDataException("版本配置中的游戏入口与加载器不匹配，或暂不受支持。");
        return main!;
    }
}
