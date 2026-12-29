// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PackRules = PCLCS.PackUpdateEngine<PCLLF.Mac.PackMember, PCLLF.Mac.PackDocument,
    PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>,
    PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>, object>;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string ComponentConfig = "PCL/config.json";

    private sealed record Edition(string Minecraft, ModLoaders Loader, string? Pin, string? OptiFine) {
        public bool Installer => Loader is ModLoaders.Forge or ModLoaders.NeoForge || OptiFine != null;
        public string Key => Loader == ModLoaders.None ? "vanilla" : Loader.ToString().ToLowerInvariant();
        public string Label => Loader == ModLoaders.None ? "原版" : Loader + " " + Pin;
    }

    private sealed class ComponentState {
        internal required DirectoryBinding Instance;
        internal required string Root, Id, Game;
        internal required JObject Config;
        internal required Edition Current;
        internal string Folder => Instance.Path;
        internal bool Shared => Folder != Game;
        internal string? Api, Bridge;
        internal readonly List<McInstallManifest.ManagedFile> Managed = [];
        internal readonly List<string> Warnings = [];
        internal readonly SortedDictionary<string,string?> Snapshot = new(StringComparer.Ordinal);
        internal string Signature => PackageSignature(new {Instance, Game, Snapshot});
        internal string? Observe(string relative, CancellationToken token) {
            string path = Under(Folder, relative);
            PackageBoundary(Folder, path);
            if (Directory.Exists(path)) throw new IOException("组件文件位置已被文件夹占用：" + relative);
            return Snapshot[relative] = PackRules.Digest(path, token: token);
        }
        internal void Verify(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            Instance.Verify();
            if (Under(Root, "versions", Id) != Folder) throw new IOException("实例目录已移动。");
            foreach (var pair in Snapshot) {
                string path = Under(Folder, pair.Key);
                PackageBoundary(Folder, path);
                if (Directory.Exists(path) || PackRules.Digest(path, token:token) != pair.Value)
                    throw new IOException("实例文件已变化，请刷新后重新预览：" + pair.Key);
            }
        }
    }

    private static ComponentState ReadComponents(JObject input, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string folder = VersionDirectory(input), root = Root(input), id = Path.GetFileName(folder);
        var binding = DirectoryBinding.Capture(folder);
        foreach (string file in new[] {id + ".json", ComponentConfig, PackRules.ManifestName, "PCL/ResourceUpdateLocks.json"})
            PackageBoundary(folder, Under(folder, file));
        MmcInstanceCapabilities.RequireLegacy(folder, "修改组件");
        var profile = ReadProfile(root, id);
        if (profile.Json["inheritsFrom"] != null || profile.Json["jar"] != null ||
            profile.Game.ModLoaders is not (ModLoaders.None or ModLoaders.Fabric or ModLoaders.Forge or ModLoaders.NeoForge or ModLoaders.LiteLoader))
            throw new IOException("请先导入为独立实例。不能直接改写继承其他客户端或使用自定义加载器的实例。");
        var owned = OwnedComponents(folder);
        if (owned == null && (profile.Json.Value<string>("mainClass") is not (VanillaMain or FabricMain) ||
            (profile.Fabric != null) != (profile.Json.Value<string>("mainClass") == FabricMain)))
            throw new IOException("无法确认此实例原有的安装方式，请导入为独立实例后再修改。");

        var loader = profile.Game.ModLoaders;
        string? pin = profile.Game.ModLoaderVersions.GetValueOrDefault(loader);
        string minecraft = Name(owned?.MinecraftVersion ?? profile.Game.VanillaName);
        if (loader != ModLoaders.None && !(loader == ModLoaders.LiteLoader ? pin == LitePin(minecraft) : VersionTag(pin)) || owned != null &&
            (owned.ModLoaderVersions.Keys.SingleOrDefault() != loader || owned.ModLoaderVersions.Values.SingleOrDefault() != pin ||
                profile.Json.Value<string>("clientVersion") is { } game && game != minecraft))
            throw new IOException("实例清单与实际加载器不一致，请先修复实例。");
        string? optiFine = owned?.OptiFineEntry?.Value<string>("FileName");
        string configFile = Under(folder, ComponentConfig);
        var config = File.Exists(configFile) ? InstallJson(File.ReadAllText(configFile)) as JObject ??
            throw new IOException("实例配置无效。") : new JObject();
        var state = new ComponentState {
            Root = root, Id = id, Game = InstanceDirectory(input), Instance = binding, Config = config,
            Current = new(minecraft, loader, pin, optiFine)
        };
        foreach (string name in new[] {id + ".json", id + ".jar", ComponentConfig, PackRules.ManifestName, "PCL/ResourceUpdateLocks.json"})
            state.Observe(name, token);
        if (owned != null) {
            var manifest = config[MmcManagementReader.ConfigManifestPropertyName]!.ToObject<McInstallManifest>()!;
            if (manifest.ManagedFiles == null || manifest.ManagedFiles.Count > 3)
                throw new IOException("无法核实已安装组件的文件记录。");
            foreach (var file in manifest.ManagedFiles) {
                if (file == null || file.RelativePath?.Split('/') is not ["mods", var name] ||
                    !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                    !(file.Component == "FabricApi" && name.StartsWith("fabric-api-", StringComparison.OrdinalIgnoreCase) ||
                      file.Component == "OptiFabric" && name.StartsWith("optifabric-",StringComparison.OrdinalIgnoreCase) ||
                      file.Component == "OptiFine" && name == optiFine) ||
                    state.Managed.Any(other => other.Component == file.Component))
                    throw new IOException("组件清单含有无法识别的文件路径，未修改实例。");
                Name(name);
                string? current = state.Observe(file.RelativePath, token);
                if (current != PackRules.ValidHash("sha1", file.Sha1)) {
                    state.Warnings.Add("保留已更改、停用或移除的组件状态：" + name);
                    if (file.Component == "OptiFine") state.Current = state.Current with { OptiFine = null };
                    continue;
                }
                state.Managed.Add(file);
                if (file.Component == "FabricApi") state.Api = owned.FabricApiVersion;
                if (file.Component == "OptiFabric") state.Bridge = owned.OptiFabricVersion;
            }
        }
        if (state.Shared) state.Warnings.Add("当前实例共享游戏目录。修改独立模组组件前，请先在设置中开启版本隔离。");
        binding.Verify();
        return state;
    }

    private static Edition EditionRequest(JObject input) {
        var loader = input.Value<string>("loader") switch {
            "vanilla" => ModLoaders.None, "fabric" => ModLoaders.Fabric,
            "forge" => ModLoaders.Forge, "neoforge" => ModLoaders.NeoForge, "liteloader" => ModLoaders.LiteLoader,
            _ => throw new IOException("不支持所选加载器。")
        };
        string? pin = input.Value<string>("loaderVersion");
        if (pin == "") pin = null;
        if (loader == ModLoaders.None ? pin != null : loader == ModLoaders.LiteLoader
            ? pin == null || pin != LitePin(input.Value<string>("minecraft") ?? "") : !VersionTag(pin)) throw new IOException("请选择有效的加载器版本。");
        string? opti = input.Value<string>("optiFine");
        if (opti != null && !OptiFinePins.Value.ContainsKey(opti))
            throw new IOException("请重新选择兼容的 OptiFine 版本。");
        return new(Name(input.Value<string>("minecraft") ?? ""), loader, pin, opti);
    }

    private static async Task<McInstallManifest> StageComponents(ComponentState state, PackageStage stage,
        Edition target, string? api, bool keepApi, JObject input, CancellationToken token,
        ForgeProcessor process, ForgeProcessor? patch = null,string? bundledBridge = null) {
        var options = (JObject)input.DeepClone();
        options["id"] = state.Id;
        options["optiFine"] = target.OptiFine;
        if (target.Installer) ConfirmInstaller(options);
        bool keepBridge = input.Value<bool>("keepBridge");
        if (keepBridge) {
            var retained = state.Managed.Single(file=>file.Component=="OptiFabric");
            var current = await InspectBridge(Under(state.Folder,retained.RelativePath),target.Minecraft,target.Pin!,token);
            if (current.Sha1 != retained.Sha1) throw new IOException("原 OptiFabric 已修改，请重新选择。");
            bundledBridge = current.Version;
        }
        stage.Verify();
        await BuildInstall(options, state.Root, stage.Relative, DirectoryBinding.Capture(stage.Folder),
            state.Id, target.Minecraft, target.Loader, target.Pin, api, token, process, patch,bundledBridge);
        stage.Verify();
        string configFile = Under(stage.Folder, ComponentConfig);
        string property = MmcManagementReader.ConfigManifestPropertyName;
        var manifest = InstallJson(File.ReadAllText(configFile))[property]!.ToObject<McInstallManifest>()!;
        if (keepBridge) manifest = manifest with { ManagedFiles = [..manifest.ManagedFiles,state.Managed.Single(file=>file.Component=="OptiFabric")] };
        if (keepApi) {
            var retained = state.Managed.Single(file => file.Component == "FabricApi");
            manifest = manifest with {
                Components = manifest.Components with { FabricApiVersion = state.Api }, ManagedFiles = [..manifest.ManagedFiles,retained]
            };
        }
        // Preserve all unrelated launcher preferences and pack provenance.
        var config = (JObject)state.Config.DeepClone();
        config["pcllfMacInstall"] = 1;
        config[property] = JObject.FromObject(manifest);
        await File.WriteAllTextAsync(configFile, config.ToString(), token);
        if (new FileInfo(configFile).Length > MmcManagementReader.MaximumDocumentBytes)
            throw new IOException("更新后的实例配置过大，无法安全保存。");
        stage.Verify();
        return manifest;
    }

    private static Task<object> Components(JObject input, CancellationToken token) =>
        Components(input, token, RunInstaller);
    private static async Task<object> Components(JObject input, CancellationToken token, ForgeProcessor process, ForgeProcessor? patch = null) {
        var state = ReadComponents(input, token);
        var before = state.Current;
        string action = input.Value<string>("action") ?? "";
        if (action == "status") {
            var pack = PackEngine().Detect(state.Folder);
            return new {
                signature = state.Signature, minecraft = before.Minecraft, loader = before.Key,
                loaderVersion = before.Pin ?? "", optiFine = before.OptiFine, api = state.Api, bridge = state.Bridge,
                managed = state.Managed.Select(file => file.RelativePath), warnings = state.Warnings,
                pack = pack?.Value<string>("name"), format = (pack?["source"] as JObject)?.Value<string>("format")
            };
        }
        if (input.Value<string>("signature") != state.Signature)
            throw new IOException("实例或组件文件已变化，请重新读取后确认。");
        var target = EditionRequest(input);
        string? api = input.Value<string>("fabricApi");
        bool keep = input.Value<bool>("keepApi");
        if (api != null && (!ProjectID(api) || target.Loader != ModLoaders.Fabric) ||
            keep && (api != null || state.Api == null || target.Loader != ModLoaders.Fabric || before.Minecraft != target.Minecraft))
            throw new IOException("Fabric API 与目标游戏或加载器不匹配。");
        bool keepBridge = input.Value<bool>("keepBridge"), newBridge = input["optiFabric"] is JObject;
        if (keepBridge && (newBridge || state.Bridge == null || target.Minecraft != before.Minecraft) ||
            (keepBridge || newBridge) != (target.Loader == ModLoaders.Fabric && target.OptiFine != null))
            throw new IOException("OptiFabric 需要与 Fabric 和 OptiFine 一起选择。");
        if (before == target && api == null && (keep || state.Api == null) && !newBridge)
            throw new IOException("尚未选择组件修改。");
        if (state.Shared && (api != null || state.Managed.Count > 0 || target.OptiFine != null && target.Loader != ModLoaders.None))
            throw new IOException("当前实例使用共享目录，请开启版本隔离后修改模组组件。");
        var removed = state.Managed.Where(file => !(keep && file.Component == "FabricApi" || keepBridge && file.Component == "OptiFabric")).ToArray();
        bool changeGame = before.Minecraft != target.Minecraft;
        if (changeGame || target.Loader != before.Loader) {
            string mods = Under(state.Game, "mods");
            int count = Directory.Exists(mods) ? Directory.EnumerateFiles(mods)
                .Count(path => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                    !removed.Any(item => item.RelativePath == "mods/" + Path.GetFileName(path))) : 0;
            if (count > 0) state.Warnings.Add($"将保留 {count} 个现有模组，请在启动前核对兼容性。");
            if (changeGame) state.Warnings.Add("切换游戏版本会影响存档兼容性，修改前将按备份设置保存存档。");
        }
        if (state.Snapshot[PackRules.ManifestName] != null)
            state.Warnings.Add("将保留整合包的作者清单。下次整包更新可能会使用作者指定的加载器。");
        string preview = PackageSignature(new {state.Signature, target, api, keep, keepBridge, bridge=input["optiFabric"], state.Warnings});
        if (action == "preview") return new {
            preview, warnings = state.Warnings, requiresInstaller = target.Installer, requiresLegacy = UsesLwjgl2(target.Minecraft),
            removed = removed.Select(file => file.RelativePath), changeGame
        };
        if (action != "apply" || input.Value<string>("preview") != preview)
            throw new IOException("修改选项已变化，请重新预览。");

        using var stage = new PackageStage(state.Root);
        var manifest = await StageComponents(state, stage, target, api, keep, input, token, process, patch);
        var engine = PackEngine();
        var operations = new List<Tuple<string,string?,string?>>();
        void Add(string relative, bool remove = false) {
            string? source = remove ? null : Under(stage.Folder, relative);
            string destination = engine.Target(state.Folder, relative);
            string? current = state.Snapshot.GetValueOrDefault(relative);
            if (source != null && !File.Exists(source)) throw new IOException("暂存组件缺失：" + relative);
            if (source != null && PackRules.Digest(source, token:token) == current) return;
            operations.Add(new(destination, source, current));
        }
        foreach (var file in manifest.ManagedFiles) {
            if (keep && file.Component == "FabricApi" || keepBridge && file.Component == "OptiFabric") continue;
            string relative = file.RelativePath;
            if (Path.Exists(Under(state.Folder, relative + ".disabled")) ||
                !removed.Any(old => old.RelativePath == relative) && Path.Exists(Under(state.Folder, relative)))
                throw new IOException("已有同名或已停用的模组，未覆盖：" + relative);
            Add(relative);
        }
        foreach (var old in removed)
            if (!manifest.ManagedFiles.Any(file => file.RelativePath == old.RelativePath)) Add(old.RelativePath, remove:true);
        Add(state.Id + ".jar");
        Add(state.Id + ".json");
        Add(ComponentConfig);
        state.Verify(token);
        using var lease = ResourceUpdateLocks.BeginReplace(operations.Select(op => op.Item1));
        string point = ProtectInstance(input, "修改游戏组件前", token, includeWorlds:changeGame);
        state.Verify(token);
        stage.Verify();
        engine.ApplyTransactionWithProgress(state.Folder, state.Folder, operations, token,
            fraction => Report("应用组件修改", fraction), validatePolicy:() => {
                state.Instance.Verify();
                stage.Verify();
            });
        Report("组件修改完成", 1);
        return new {id = state.Id, point};
    }
}
