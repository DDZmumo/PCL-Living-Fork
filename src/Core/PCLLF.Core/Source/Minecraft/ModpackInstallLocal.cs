using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;

namespace PCLCS;

public sealed partial class ModpackInstallEngine<TLoader, TNetFile, TVersion, TProject, TIsolation, TOptiFine> {
    public TLoader InstallPackHMCL(string fileAddress, ZipArchive archive, string archiveBaseFolder) =>
        InstallPackHMCL(fileAddress, archive, archiveBaseFolder, host.MinecraftFolder());

    private TLoader InstallPackHMCL(string fileAddress, ZipArchive archive, string archiveBaseFolder, string minecraftFolder) {
        var sourceFile = new PackInstallSource(fileAddress);
        JObject json;
        try { json = (JObject)archive.GetEntry(archiveBaseFolder + "modpack.json")!.Open().ReadString(Encoding.UTF8).DeserializeJson()!; }
        catch (Exception error) { throw new Exception("HMCL 整合包安装信息存在问题", error); }
        string instanceName = SelectName((string?)(json["name"] ?? new JValue("")), minecraftFolder)!;
        string versionFolder = PathUtils.AddSlashSuffix(Path.Combine(minecraftFolder, "versions", instanceName));
        var game = host.InstallGame(instanceName, versionFolder, new McComponents(json["gameVersion"]?.ToString()
            ?? throw new Exception("该 HMCL 整合包未提供游戏版本信息，无法安装！"), new Dictionary<ModLoaders, string>()), minecraftFolder);
        var extraction = PrepareExtraction(out string installTemp);
        List<TLoader> installLoaders = new() { host.TextIntTask("解压整合包文件", task => {
            ExtractTemporary(extraction, sourceFile, task.Cancellation(), task.ProgressProvider(0.6));
            task.Cancellation().ThrowIfCancellationRequested();
            OrdinaryInstallCleanupProof.AssertOwned(game[0]);
            CopyOverrideDirectory(installTemp + archiveBaseFolder + "minecraft", versionFolder, null!);
        }, new MinecraftDownloadLoaderSettings { ProgressWeight = ExtractWeight(fileAddress), Block = false }) };
        return StartLocalGame("HMCL 整合包安装：" + instanceName + " ", installLoaders, game, versionFolder);
    }

    private TLoader StartLocalGame(string title, List<TLoader> overrides, List<TLoader> game, string folder) {
        // Retain the two native combos. Claim the destination before writing
        // overrides. Only the final game step may publish the assembled pack.
        if (game.Count < 2 || !OrdinaryInstallCleanupProof.HasExclusiveClaim([game[0]]))
            throw new IOException("整合包安装缺少独占目录准备或发布任务。");
        return Start(title, [PackCombo([game[0], ..overrides], block: true), GameCombo(game[1..])], folder);
    }
    private static string? ReadPackArguments(JToken? value) {
        // JValue implements IEnumerable, but enumerating a scalar loses the entire string.
        string? text = value switch {
            { Type: JTokenType.String } => (string?)value,
            JArray array => string.Join(" ", array.Where(item => item.Type == JTokenType.String)
                .Select(item => (string?)item).Where(part => !string.IsNullOrWhiteSpace(part))),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length > 32767 || text.IndexOfAny(['\r', '\n', '\0', '\u0085', '\u2028', '\u2029', '\f']) >= 0)
            throw new InvalidDataException(LauncherText.Get("整合包启动参数过长或含有无效字符。"));
        return text;
    }

    internal (string? Jvm, string? Game) ConfirmPackArguments(JObject? launchInfo, string? setup = null, CancellationToken token = default) {
        // Include arguments supplied in the extracted override as well. Only approved values
        // may reach the new instance, even when the pack duplicates keys in Setup.ini.
        string? ini = setup is not null && FileUtils.Exists(setup) ? LegacyBaseOperations.ReadLegacyText(setup) : null;
        var settings = ini is null ? null : LegacyBaseOperations.ParseIni(ini);
        string? jvm = ReadPackArguments(launchInfo?["javaArgument"]) ??
            ReadPackArguments(settings?.GetValueOrDefault("VersionAdvanceJvm"));
        string? game = ReadPackArguments(launchInfo?["launchArgument"]) ??
            ReadPackArguments(settings?.GetValueOrDefault("VersionAdvanceGame"));
        if (ini is not null && (settings!.ContainsKey("VersionAdvanceJvm") || settings.ContainsKey("VersionAdvanceGame"))) {
            string clean = LegacyBaseOperations.ReplaceIniValue(ini.ReplaceLineEndings("\n"), "VersionAdvanceJvm", null);
            clean = LegacyBaseOperations.ReplaceIniValue(clean, "VersionAdvanceGame", null);
            FileUtils.WriteAtomic(setup!, new UTF8Encoding(false).GetBytes(clean));
            host.ClearIniCache(setup!);
        }
        if (jvm is null && game is null) return default;
        string prompt = LauncherText.Get("该整合包提供了自定义启动参数，可能改变游戏启动行为。请仅在信任来源时导入。跳过参数仍可继续安装。");
        if (jvm is not null) prompt += "\r\n\r\n" + LauncherText.Format("Java 虚拟机参数：{0}", jvm);
        if (game is not null) prompt += "\r\n\r\n" + LauncherText.Format("游戏参数：{0}", game);
        return Message(prompt, LauncherText.Get("整合包启动参数"), LauncherText.Get("导入参数"), LauncherText.Get("跳过"),
            warn: true, wait: true, token: token) == 1 ? (jvm, game) : default;
    }

    public TLoader InstallPackMCBBS(string fileAddress, ZipArchive archive, string archiveBaseFolder, string? instanceName = null) =>
        InstallPackMCBBS(fileAddress, archive, archiveBaseFolder, instanceName, host.MinecraftFolder());

    private TLoader InstallPackMCBBS(string fileAddress, ZipArchive archive, string archiveBaseFolder, string? instanceName, string minecraftFolder) {
        var sourceFile = new PackInstallSource(fileAddress);
        JObject json;
        try {
            ZipArchiveEntry entry = (archive.GetEntry(archiveBaseFolder + "mcbbs.packmeta") ?? archive.GetEntry(archiveBaseFolder + "manifest.json"))!;
            json = (JObject)entry.Open().ReadString(Encoding.UTF8).DeserializeJson()!;
        } catch (Exception error) { throw new Exception("MCBBS 整合包安装信息存在问题", error); }
        if (instanceName is null) instanceName = SelectName((string?)(json["name"] ?? new JValue("")), minecraftFolder);
        string versionFolder = PathUtils.AddSlashSuffix(Path.Combine(minecraftFolder, "versions", instanceName!));
        var extraction = PrepareExtraction(out string installTemp);
        string setupFile = Path.Combine(versionFolder, "PCL", "Setup.ini");
        if (json["addons"] is null) throw new Exception("该 MCBBS 整合包未提供游戏版本附加信息，无法安装！");
        Dictionary<string, string> addons = new();
        foreach (JToken entry in json["addons"]!) addons.Add((string)entry["id"]!, (string)entry["version"]!);
        if (!addons.ContainsKey("game")) throw new Exception("该 MCBBS 整合包未提供游戏版本信息，无法安装！");
        if (addons.ContainsKey("quilt")) { host.Hint("PCL 不支持安装 Quilt 整合包！", true); throw new OperationCanceledException(); }
        Dictionary<ModLoaders, string> versions = new();
        if (addons.ContainsKey("forge")) versions[ModLoaders.Forge] = addons["forge"];
        if (addons.ContainsKey("neoforge")) versions[ModLoaders.NeoForge] = addons["neoforge"];
        if (addons.ContainsKey("fabric")) versions[ModLoaders.Fabric] = addons["fabric"];
        JObject? optiFineEntry = null;
        if (addons.ContainsKey("optifine")) {
            string minecraftVersion = addons["game"];
            if (minecraftVersion.EndsWithF(".0")) minecraftVersion = minecraftVersion.Substring(0, minecraftVersion.Length - 2);
            string suffix = "_HD_" + addons["optifine"].AfterLast("HD_") + ".jar";
            if (!host.OptiFineFinished()) host.WaitOptiFine();
            TOptiFine? entry = host.OptiFineEntries().FirstOrDefault(value => Same(value.Inherit, minecraftVersion) && value.FileName.EndsWithF(suffix));
            if (entry is null) throw new Exception("OptiFine 列表中没有整合包所需的 OptiFine " + addons["optifine"] + "（Minecraft " + addons["game"] + "）");
            optiFineEntry = JObject.FromObject(entry);
        }
        List<TLoader> mergeLoaders = host.InstallGame(instanceName!, versionFolder, new McComponents(addons["game"], versions, optiFineEntry), minecraftFolder);
        List<TLoader> installLoaders = new() { host.TextIntTask("解压整合包文件", task => {
            ExtractTemporary(extraction, sourceFile, task.Cancellation(), task.ProgressProvider(0.6));
            string overrides = installTemp + archiveBaseFolder + "overrides";
            var (jvm, game) = ConfirmPackArguments(json["launchInfo"] as JObject, Path.Combine(overrides, "PCL", "Setup.ini"), task.Cancellation());
            task.Cancellation().ThrowIfCancellationRequested();
            OrdinaryInstallCleanupProof.AssertOwned(mergeLoaders[0]);
            CopyOverrideDirectory(overrides, versionFolder, null!);
            if (jvm is not null) host.WriteIni(setupFile, "VersionAdvanceJvm", jvm);
            if (game is not null) host.WriteIni(setupFile, "VersionAdvanceGame", game);
        }, new MinecraftDownloadLoaderSettings { ProgressWeight = ExtractWeight(fileAddress), Block = false }) };
        return StartLocalGame("MCBBS 整合包安装：" + instanceName + " ", installLoaders, mergeLoaders, versionFolder);
    }
    public TLoader InstallPackLauncherPack(string fileAddress, ZipArchive archive, string archiveBaseFolder) {
        var sourceFile = new PackInstallSource(fileAddress);
        var destination = host.ConfirmDestination() ?? throw new OperationCanceledException();
        string targetFolder = destination.LogicalPath;
        if (!DirectoryUtils.IsEmpty(targetFolder)) { host.Hint("请选择一个空文件夹作为安装目标！", true); throw new OperationCanceledException(); }
        List<TLoader> loaders = new() { host.TextIntTask("解压压缩包", task => {
            destination.Validate();
            sourceFile.Validate();
            ExtractModpackFiles(targetFolder, sourceFile.Path, task.Cancellation(), task.ProgressProvider(0.9));
            destination.Validate();
            sourceFile.Validate();
            task.Cancellation().ThrowIfCancellationRequested();
            string? launcher = null;
            foreach (string exeFile in DirectoryUtils.EnumerateFiles(targetFolder, searchPattern: "*.exe")) {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exeFile);
                Logger.Info("文件 " + exeFile + " 的产品名标识为 " + info.ProductName);
                if (Same(info.ProductName, "Plain Craft Launcher")) { launcher = exeFile; Logger.Info("发现整合包附带的 PCL 启动器：" + exeFile); }
                else if ((info.ProductName?.ContainsIgnoreCase("Launcher") == true || info.ProductName?.Contains("启动") == true) && !Same(info.ProductName, "Plain Craft Launcher Admin Manager") && launcher is null) {
                    launcher = exeFile; Logger.Info("发现整合包附带的疑似第三方启动器：" + exeFile);
                }
            }
            task.SetProgress(0.95);
            if (host.OfferLauncher(targetFolder, launcher, task.Cancellation())) return;
            task.Cancellation().ThrowIfCancellationRequested();
            destination.Validate();
            string instanceName = PathUtils.GetLastPart(targetFolder);
            string minecraft = PathUtils.AddSlashSuffix(Path.Combine(targetFolder, ".minecraft"));
            DirectoryUtils.Create(minecraft);
            string root = minecraft + archiveBaseFolder.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string modpackFile = DirectoryUtils.EnumerateFiles(targetFolder, true, "modpack.*").First();
            Logger.Info("调用 modpack 文件继续安装：" + modpackFile); ModpackInstall(modpackFile, minecraftFolder: root, deleteExtractedModpack: true);
            host.Session().CompleteInstallation(new(InstallationOperation.AddFolder, instanceName, root, InstallationState.Succeeded));
        }, new MinecraftDownloadLoaderSettings()) };
        return Start("解压压缩包", loaders, targetFolder, installState: false, checkDuplicate: false, standaloneArchive: true);
    }
    public TLoader InstallPackCompress(string fileAddress, ZipArchive archive) {
        var sourceFile = new PackInstallSource(fileAddress);
        Match? match = null;
        Regex regex = new(@"^.*\/(?=versions\/(?<ver>[^\/]+)\/(\k<ver>)\.json$)", RegexOptions.IgnoreCase);
        foreach (ZipArchiveEntry entry in archive.Entries) { Match candidate = regex.Match("/" + entry.FullName); if (candidate.Success) { match = candidate; break; } }
        if (match is null) throw new Exception("文件结构不匹配，这可能不是 Minecraft 客户端压缩包？");
        string archiveBaseFolder = match.Value.Trim('/');
        if (archiveBaseFolder.Length != 0) MmcInstancePaths.ValidateSegments(archiveBaseFolder);
        Logger.Info("检测到压缩包的 .minecraft 根目录：" + archiveBaseFolder + "，命中的版本名：" + match.Groups[1].Value);
        var destination = host.ConfirmDestination() ?? throw new OperationCanceledException();
        string targetFolder = destination.LogicalPath;
        if (targetFolder.Contains("!") || targetFolder.Contains(";")) { host.Hint("Minecraft 文件夹路径中不能含有感叹号或分号！", true); throw new OperationCanceledException(); }
        if (!DirectoryUtils.IsEmpty(targetFolder)) { host.Hint("请选择一个空文件夹作为安装目标！", true); throw new OperationCanceledException(); }
        List<TLoader> loaders = new() { host.TextIntTask("解压压缩包", task => {
            destination.Validate();
            sourceFile.Validate();
            ExtractModpackFiles(targetFolder, sourceFile.Path, task.Cancellation(), task.ProgressProvider(0.95));
            destination.Validate();
            sourceFile.Validate();
            task.Cancellation().ThrowIfCancellationRequested();
            string root = PathUtils.AddSlashSuffix(Path.Combine(targetFolder, archiveBaseFolder.Replace('/', Path.DirectorySeparatorChar)));
            MmcInstancePaths.EnsureNoLinks(root);
            host.Session().CompleteInstallation(new(InstallationOperation.ImportFolder, Path.GetFileName(targetFolder), root, InstallationState.Succeeded));
        }, new MinecraftDownloadLoaderSettings()) };
        return Start("解压压缩包", loaders, targetFolder, checkDuplicate: false, standaloneArchive: true);
    }
}
