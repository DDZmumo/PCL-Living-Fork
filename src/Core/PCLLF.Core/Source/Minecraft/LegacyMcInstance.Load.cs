using System;
using System.Collections.Generic;
using System.IO;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public partial class LegacyMcInstance<TSelf, TState, TCard>
    where TSelf : LegacyMcInstance<TSelf, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum {
    private string? Ini(string key, string? defaultValue = "") => host.ReadIni(Path.Combine(PathVersion, "PCL", "Setup.ini"), key, defaultValue);

    public bool Check() {
        MmcInstanceInspection managed = MmcInstanceInspector.Read(PathVersion);
        UsesMmcBackend = !managed.IsLegacy;
        if (!managed.IsLegacy || !managed.Management.ObservationComplete) return ApplyManagedView(managed);
        return CheckLegacy();
    }

    private bool CheckLegacy() {
        if (!DirectoryUtils.Exists(PathVersion)) {
            StateCode = 0;
            Info = "未找到版本 " + Name;
            return false;
        }
        try {
            if (JsonObject["mainClass"] == null) throw new Exception("版本 JSON 中没有 mainClass 项！");
        } catch (Exception ex) {
            Logger.Warn(ex, $"版本 JSON 可用性检查失败（{PathVersion}）");
            JsonText = "";
            JsonObject = null!;
            Info = ex.Message;
            StateCode = 0;
            return false;
        }
        try {
            if (string.IsNullOrEmpty(Version.VanillaName)) throw new Exception("无法获取版本号，结果为空");
        } catch (Exception ex) {
            Logger.Warn(ex, $"版本号获取失败（{Name}）");
            StateCode = 0;
            Info = "版本号获取失败：" + ex.GetDisplay(false);
            return false;
        }
        try {
            if (!string.IsNullOrEmpty(InheritName)) {
                if (!ValidParent(InheritName) || !FileUtils.Exists(Path.Combine(PathUtils.RemoveLastPart(PathVersion), InheritName, InheritName + ".json"))) {
                    StateCode = 0;
                    Info = "需要安装 " + InheritName + " 作为前置版本";
                    return false;
                }
            }
        } catch (Exception ex) {
            Logger.Warn(ex, $"依赖版本检查出错（{Name}）");
            StateCode = 0;
            Info = "未知错误：" + ex.GetDisplay(false);
            return false;
        }
        StateCode = 1;
        return true;
    }

    public TSelf Load() => LoadCore(false);

    // Called only on a freshly constructed, read-only catalog entry. A complete
    // legacy observation is already present in its context stamp. Never reuse a
    // stamp across scans or for a launch, repair, write or managed instance.
    internal TSelf LoadForCatalog() => LoadCore(host.CatalogOnly &&
        Config.ContextStamp.Kind == MmcConfigurationContextKind.Unmanaged);

    private TSelf LoadCore(bool observedOrdinary) {
        try {
            if (!observedOrdinary) {
                MmcInstanceInspection managed = MmcInstanceInspector.Read(PathVersion);
                UsesMmcBackend = !managed.IsLegacy;
                if (!managed.IsLegacy || !managed.Management.ObservationComplete) {
                    ApplyManagedView(managed);
                    return Self;
                }
            } else UsesMmcBackend = false;
            if (CheckLegacy()) {
                switch (Version.VanillaName) {
                    case "Unknown": StateCode = 0; break;
                    case "Old": StateCode = 5; break;
                    default:
                        if (Version.IsFool) StateCode = 3;
                        else if (Version.IsSnapshot) StateCode = 2;
                        if (Version.HasOptiFine) StateCode = 4;
                        if (Version.ModLoaders.HasFlagF(ModLoaders.LiteLoader)) StateCode = 8;
                        if (Version.ModLoaders.HasFlagF(ModLoaders.Fabric)) StateCode = 9;
                        else if (Version.ModLoaders.HasFlagF(ModLoaders.Forge)) StateCode = 6;
                        else if (Version.ModLoaders.HasFlagF(ModLoaders.NeoForge)) StateCode = 7;
                        break;
                }
            }
            // Logo normalizes storage URIs. Include a necessary migration in the same save.
            Logo = Ini("Logo");
            if (string.IsNullOrEmpty(Logo) || !Conversions.ToBoolean(Ini("LogoCustom", Conversions.ToString(false)))) {
                Logo = host.ImagePath() + (StateCode switch {
                    1 => "Blocks/Grass.png",
                    2 => "Blocks/CommandBlock.png",
                    5 => "Blocks/CobbleStone.png",
                    6 => "Blocks/Anvil.png",
                    7 => "Blocks/NeoForge.png",
                    9 => "Blocks/Fabric.png",
                    4 => "Blocks/GrassPath.png",
                    8 => "Blocks/Egg.png",
                    3 => "Blocks/GoldBlock.png",
                    _ => "Blocks/RedstoneBlock.png"
                });
            }
            RefreshInfo();
            IsStar = Conversions.ToBoolean(Ini("IsStar", Conversions.ToString(false)));
            CardCode = Conversions.ToInteger(Ini("DisplayType", "0"));
            if (!host.CatalogOnly && DirectoryUtils.Exists(PathVersion)) SaveInstanceCache();
        } catch (Exception ex) {
            Info = ex.GetDisplay(false);
            Logo = host.ImagePath() + "Blocks/RedstoneBlock.png";
            StateCode = 0;
            Logger.Warn(ex, $"加载版本失败（{Name}）");
        } finally {
            IsLoaded = true;
        }
        return Self;
    }
    public bool IsLoaded;

    private void SaveInstanceCache() {
        var fields = new Dictionary<string, string?>(11) {
            ["State"] = Conversions.ToString(StateCode), ["Info"] = Info, ["Logo"] = LogoForStorage
        };
        if (StateCode != 0 && Version.Reliable) {
            fields["ReleaseTime"] = ReleaseTime.ToString("yyyy'-'MM'-'dd HH':'mm");
            fields["VersionFabric"] = Version.ModLoaderVersions.GetValueOrDefault(ModLoaders.Fabric);
            fields["VersionOptiFine"] = Version.OptiFineAsMod ? null : Version.OptiFine;
            fields["VersionLiteLoader"] = Conversions.ToString(Version.ModLoaders.HasFlagF(ModLoaders.LiteLoader));
            fields["VersionForge"] = Version.ModLoaderVersions.GetValueOrDefault(ModLoaders.Forge);
            fields["VersionNeoForge"] = Version.ModLoaderVersions.GetValueOrDefault(ModLoaders.NeoForge);
            fields["VersionVanillaName"] = Version.VanillaName;
            fields["VersionVanilla"] = Version.Vanilla.ToString();
        }
        string setup = PathVersion + "PCL\\Setup.ini";
        if (host.WriteInstanceCache is { } write) write(setup, fields);
        else foreach (var (key, value) in fields) host.WriteIni(setup, key, value);
    }

    public void RefreshInfo() {
        string? customInfo = Ini("CustomInfo");
        if (!string.IsNullOrEmpty(customInfo)) {
            Info = customInfo!;
        } else {
            Info = VersionDisplayName();
            if (StateCode == 3) Info = LegacyMinecraftText.GetMcFoolName(Version.VanillaName);
            else if (StateCode != 0) {
                int login = host.ReadInteger("VersionServerLogin", Self);
                if (login == 3) Info += ", 统一通行证验证";
                if (login == 4) Info += ", Authlib 验证";
            }
        }
    }

    // Keep the cached version description and exports independent of launcher language.
    public string VersionDisplayName() => VersionDisplayName(LauncherText.Chinese);

    public string DisplayInfo() {
        if (LauncherText.Active == LauncherText.Chinese || StateCode == 0 || Info != VersionDisplayName()
            || !string.IsNullOrEmpty(Ini("CustomInfo"))) return Info;
        return VersionDisplayName(LauncherText.Active);
    }

    private string VersionDisplayName(string language) {
        string Label(string value) => LauncherText.Get(value, language);
        string modLoaderInfo = "";
        if (Version.ModLoaders.HasFlagF(ModLoaders.Forge)) modLoaderInfo += ", Forge" + (Version.ModLoaderVersions[ModLoaders.Forge] == "未知版本" ? "" : " " + Version.ModLoaderVersions[ModLoaders.Forge]);
        if (Version.ModLoaders.HasFlagF(ModLoaders.NeoForge)) modLoaderInfo += ", NeoForge" + (Version.ModLoaderVersions[ModLoaders.NeoForge] == "未知版本" ? "" : " " + Version.ModLoaderVersions[ModLoaders.NeoForge]);
        if (Version.ModLoaders.HasFlagF(ModLoaders.Fabric)) modLoaderInfo += ", Fabric" + (Version.ModLoaderVersions[ModLoaders.Fabric] == "未知版本" ? "" : " " + Version.ModLoaderVersions[ModLoaders.Fabric]);
        if (Version.HasOptiFine) modLoaderInfo += ", OptiFine" + (Version.OptiFine == "未知版本" ? "" : " " + Version.OptiFine!.Replace("-", " ").Replace("_", " "));
        if (Version.ModLoaders.HasFlagF(ModLoaders.LiteLoader)) modLoaderInfo += ", LiteLoader";
        string info;
        switch (StateCode) {
            case 2: case 1: case 6: case 7: case 9: case 4: case 8:
                if (Version.VanillaName.ContainsIgnoreCase("pre")) info = Label("预发布版") + " " + Version.VanillaName;
                else if (Version.VanillaName.ContainsIgnoreCase("rc")) info = Label("发布候选") + " " + Version.VanillaName;
                else if (Version.VanillaName.ContainsIgnoreCase("experimental")) info = Label("实验性快照") + (language == LauncherText.English ? " " : "") + Version.VanillaName;
                else if (Version.VanillaName == "pending") info = Label("实验性快照");
                else if (Version.IsSnapshot) info = Version.Reliable ? Label("快照版") + " " + Version.VanillaName.Replace("-snapshot", "") : Label("快照版");
                else info = Version.Reliable ? Label("正式版") + " " + Version.VanillaName : Label("正式版");
                break;
            case 5: info = Label("远古版本"); break;
            case 3: info = Label("愚人节版本") + " " + Version.VanillaName; break;
            case 0: return Info;
            default: return "发生了未知错误，请向作者反馈此问题";
        }
        return (info + modLoaderInfo).Replace("_", "-");
    }

    public TSelf Rename(string newName) {
        MmcInstanceInspector.AssertLegacyOperationAllowed(PathVersion, "重命名");
        string target = Applications.OrdinaryInstanceRename.Destination(PathVersion, newName);
        using var lease = host.ReserveRename?.Invoke(PathVersion, target);
        return RenameWithinLease(newName);
    }

    internal TSelf RenameWithinLease(string newName) {
        MmcInstanceInspector.AssertLegacyOperationAllowed(PathVersion, "重命名");
        string oldName = Name;
        string originalJson = GetJsonPath();
        Config.Save();
        ResetSettingsCache();
        string renamed = Applications.OrdinaryInstanceRename.Move(PathVersion, originalJson, newName);
        string? versions = Path.GetDirectoryName(renamed);
        if (string.Equals(Path.GetFileName(versions), "versions", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(versions) is { } root) {
            string ini = Path.Combine(root, "PCL.ini");
            try {
                if (Operators.CompareString(host.ReadIni(ini, "Version", ""), oldName, false) == 0)
                    host.WriteIni(ini, "Version", newName);
                host.WriteIni(ini, "InstanceCache", "");
            } catch (Exception error) { Logger.Warn(error, "重命名已完成，更新实例列表缓存失败"); }
        }
        return host.CreateInstance(PathUtils.AddSlashSuffix(renamed)).Load();
    }
}
