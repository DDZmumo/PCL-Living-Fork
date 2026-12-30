using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.MMCC.Core;

namespace PCL;

// Original LF host implementation; governed by the repository LICENCE.
public enum MmcLaunchPreferenceMode { InheritGlobal, UsePackage, Custom }
public sealed record MmcLaunchJavaPreference(MmcLaunchPreferenceMode Mode, string Path, bool Force) {
    public string VersionRange { get; init; }
    public bool InstanceFolderOnly { get; init; }
}
public sealed record MmcLaunchCustomCommand(string Command, bool WaitForExit) {
    public override string ToString() => "MMC user launch command [redacted]";
}
public sealed record MmcPackageCommandEntry(string Stage, string RedactedCommand);
public sealed record MmcPackageCommandSummary(string Fingerprint, ImmutableArray<MmcPackageCommandEntry> Entries);
public sealed class MmcLaunchPreferenceSnapshot {
    public MmcRuntimeSettingsSnapshot RuntimeSettings { get; }
    public MmcLaunchJavaPreference JavaPreference { get; }
    public string SettingsFingerprint { get; }
    public bool MaximizeWindow { get; }
    public ImmutableArray<MmcLaunchCustomCommand> CustomCommands { get; }
    internal MmcConfiguration PackageConfiguration { get; }
    internal string SavedServer { get; }
    internal MmcLaunchPreferenceSnapshot(MmcRuntimeSettingsSnapshot runtime, MmcLaunchJavaPreference java, string fingerprint,
        bool maximize, ImmutableArray<MmcLaunchCustomCommand> commands, MmcConfiguration configuration, string savedServer) {
        RuntimeSettings = runtime; JavaPreference = java; SettingsFingerprint = fingerprint; MaximizeWindow = maximize;
        CustomCommands = commands; PackageConfiguration = configuration; SavedServer = savedServer;
    }
    public override string ToString() => "MMC launch preference snapshot " + SettingsFingerprint;
}

// Direct CreateSteps callers have no launcher lifetime. Freeze those options at step
// construction too, including the missing GameRoot case recovered by the managed backend.
internal sealed class MmcLaunchAdmission {
    internal MmcLaunchPreferenceSnapshot Preferences { get; }
    internal LaunchRequest Request { get; }
    internal string PrimarySha256 { get; }
    internal Guid InstanceId { get; }
    internal string Server { get; }
    internal string World { get; }
    internal string SaveBatch { get; }
    internal IReadOnlyList<string> Arguments { get; }
    internal ImmutableArray<Java> JavaCandidates { get; }
    private readonly DirectoryBinding version, game;

    internal MmcLaunchAdmission(MmcLaunchPreferenceSnapshot preferences, MmcStoredPrimaryDefinition primary,
        MmcInstancePaths paths, ModLaunch.McLaunchOptions options, LaunchLifetime lifetime, AccountReference account) {
        Preferences = preferences;
        PrimarySha256 = primary.Sha256;
        InstanceId = primary.Definition.InstanceId;
        string world = options.QuickPlayWorld;
        string server = !string.IsNullOrEmpty(options.ServerIp) ? options.ServerIp :
            world == null && !string.IsNullOrEmpty(preferences.SavedServer) ? preferences.SavedServer : null;
        if (world != null && server != null) throw new ArgumentException("不能同时指定存档和服务器。");
        // Freeze candidate order and version hints only. The worker must still re-probe the
        // actual binary and enforce the compiled package and authentication constraints.
        JavaCandidates = (Configs.JavaList.Get()?.ToArray() ?? []).Select(java =>
            java == null || string.IsNullOrWhiteSpace(java.Folder) ? null : new Java(java.Folder, java.Version)).ToImmutableArray();
        if (lifetime != null) {
            ArgumentNullException.ThrowIfNull(account);
            var settings = preferences.RuntimeSettings;
            var java = preferences.JavaPreference;
            var selected = MmcInstanceLaunchPreferences.RequestJava(new(java.Path, java.Force, java.VersionRange, java.InstanceFolderOnly));
            string root = Path.GetDirectoryName(Path.GetDirectoryName(paths.InstanceRoot));
            var request = new LaunchRequest(new(paths.InstanceRoot, paths.GameRoot), root, account, selected,
                settings.MaximumMemoryMiB, new(settings.ResolutionWidth, settings.ResolutionHeight),
                options.ExtraGameArgs, server, world, options.SaveBatch);
            lifetime.Capture(request);
            Request = request;
        }
        version = Request?.Version ?? DirectoryBinding.Capture(paths.InstanceRoot);
        game = Request?.Game ?? (Directory.Exists(paths.GameRoot) ? DirectoryBinding.Capture(paths.GameRoot) : null);
        Server = Request?.Server ?? server;
        World = Request?.QuickPlayWorld ?? world;
        SaveBatch = Request?.SaveBatch ?? options.SaveBatch;
        Arguments = Request?.Arguments ?? options.ExtraGameArgs.ToImmutableArray();
    }

    internal void Revalidate(ModMinecraft.McInstance instance, MmcInstancePaths paths) {
        if (instance.Config.ContextStamp.InstanceId != InstanceId)
            throw new IOException("MMC 实例身份已变化，请重新启动。");
        if (Request != null) Request.Validate(new(paths.InstanceRoot, paths.GameRoot));
        else {
            version.Validate(paths.InstanceRoot);
            game?.Validate(paths.GameRoot);
        }
        MmcLaunchPreferences.Revalidate(instance, Preferences);
    }

    internal void ValidateLoadedPackage(MmcConfiguration loaded) {
        var captured = Preferences.PackageConfiguration;
        if (captured.Format != loaded.Format || !captured.EnvironmentOverride.SequenceEqual(loaded.EnvironmentOverride) ||
            captured.Values.Count != loaded.Values.Count ||
            captured.Values.Any(pair => !loaded.Values.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw new IOException("已验证的整合包配置与入场时的内容不一致。");
    }

    internal List<string> GameArguments(McVersion versionInfo, MmcCompiledProfile profile, bool demo) {
        var merged = Preferences.RuntimeSettings.ExtraGameTokens.Concat(Arguments).ToList();
        if (demo && !merged.Contains("--demo")) merged.Add("--demo");
        QuickPlayWorldRules.ApplyManagedTarget(merged, profile.GameArguments.Select(token => token.Value),
            versionInfo, World, Server);
        return merged;
    }

    public override string ToString() => "MMC launch admission [redacted]";
}

public static class MmcLaunchPreferences {
    /// <summary>
    /// Instance INI key holding the SHA-256 fingerprint of user-confirmed active package commands
    /// (contract D13). Kept outside <see cref="InstanceKeys"/> so confirmation before/between steps
    /// never invalidates <see cref="MmcLaunchPreferenceSnapshot.SettingsFingerprint"/>.
    /// </summary>
    public const string PackageCommandConfirmedKey = "MmcPackageCommandConfirmed";
    private static readonly string[] GlobalKeys = ["LaunchAdvanceJvm", "LaunchAdvanceGame", "LaunchAdvanceRun", "LaunchAdvanceRunWait",
        "LaunchAdvanceDisableJLW", "LaunchAdvanceDisableKeybindPatch", "LaunchRamType", "LaunchRamCustom",
        "LaunchArgumentWindowType", "LaunchArgumentWindowWidth", "LaunchArgumentWindowHeight"];
    private static readonly string[] InstanceKeys = ["MmcJavaLocationMode", "MmcJvmArgsMode", "MmcMemoryMode", "MmcWindowMode", "VersionArgumentJavaSelect",
        "VersionArgumentJavaV2", "VersionArgumentJavaRange", "VersionAdvanceJvm", "VersionRamType", "VersionRamCustom", "VersionAdvanceGame", "VersionAdvanceRun",
        "VersionAdvanceRunWait", "VersionAdvanceDisableJLW", "VersionAdvanceDisableKeybindPatch",
        "MmcWindowWidth", "MmcWindowHeight", "MmcWindowFullscreen", "MmcWindowMaximized", "VersionServerEnter"];
    internal static Func<ulong> AvailableMemoryBytes { get; set; } = () => global::PCL.LauncherApplicationServices.Memory.AvailablePhysicalMemory;
    internal static Func<(int Width, int Height)> LauncherSize { get; set; } = () => ModBase.RunInUiWait(() => {
        if (ModMain.FrmMain is null) throw new InvalidOperationException("无法读取启动器窗口尺寸。");
        return ModLaunch.CaptureLaunchWindow().Pixels();
    });

    internal static MmcLaunchAdmission CaptureAdmission(ModMinecraft.McInstance instance, ModLaunch.McLaunchOptions options,
        LaunchLifetime lifetime = null, AccountReference account = null) {
        var primary = MmcSavedSourceStore.ReadPrimary(MmcInstancePaths.Resolve(instance.PathVersion));
        if (instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Managed ||
            instance.Config.ContextStamp.InstanceId != primary.Definition.InstanceId)
            throw new IOException("MMC 偏好和已发布定义不属于同一实例。");
        var paths = MmcInstancePaths.Resolve(instance.PathVersion, primary.Definition.Layout.GameRootLeaf);
        var package = MmcInstanceLaunchPreferences.ReadPackage(paths, primary.Definition);
        var preferences = CaptureCore(instance, package, lifetime?.SessionId ?? Guid.NewGuid(), paths);
        return new(preferences, primary, paths, options, lifetime, account);
    }

    /// <summary>Read only the Java preference path; settings previews need no RAM/window/UI or custom-command capture.</summary>
    internal static MmcLaunchJavaPreference CaptureJavaPreference(ModMinecraft.McInstance instance, MmcConfiguration packageConfiguration) {
        ArgumentNullException.ThrowIfNull(instance); ArgumentNullException.ThrowIfNull(packageConfiguration);
        var view = MmcIniConfiguration.CapturePreferences(instance.Config);
        if (instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Managed)
            throw new IOException("MMC Java 偏好需要明确的管理实例。");
        return JavaPreference(new(packageConfiguration, view.Ini, view.Config));
    }

    public static MmcLaunchPreferenceSnapshot Capture(ModMinecraft.McInstance instance, MmcConfiguration packageConfiguration, Guid sessionId) =>
        CaptureCore(instance, packageConfiguration, sessionId, null);

    private static MmcLaunchPreferenceSnapshot CaptureCore(ModMinecraft.McInstance instance, MmcConfiguration packageConfiguration,
        Guid sessionId, MmcInstancePaths paths) {
        ArgumentNullException.ThrowIfNull(instance); ArgumentNullException.ThrowIfNull(packageConfiguration);
        if (sessionId == Guid.Empty) throw new ArgumentException("启动会话身份不能为空。", nameof(sessionId));
        var view = MmcIniConfiguration.CapturePreferences(instance.Config);
        if (instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Managed) throw new IOException("MMC 启动偏好需要明确的管理实例。");
        var global = Globals(cachedOnly: false); var ini = view.Ini;
        var preferences = new MmcInstanceLaunchPreferences(packageConfiguration, ini, view.Config);
        var jvmTokens = preferences.JvmArguments(global["LaunchAdvanceJvm"]);
        var memory = preferences.FixedMemory(global) ?? AutomaticMemory(instance, paths);
        var window = preferences.WindowOverride() ?? GlobalWindow(global);
        var runtime = new MmcRuntimeSettingsSnapshot(instance.Name, "PCL Living Fork", ModBase.VersionDisplay,
            memory.Minimum, memory.Maximum, window.Width, window.Height, sessionId) {
            UserJvmTokens = jvmTokens, ExtraGameTokens = preferences.GameArguments(global["LaunchAdvanceGame"]), Fullscreen = window.Fullscreen,
            // An active OverrideEnv/Env mapping is an ordered package requirement carried verbatim to the
            // managed process boundary. An inactive or absent mapping stays empty, so the child inherits
            // this launcher's base process environment unchanged.
            EnvironmentOverride = packageConfiguration.EnvironmentOverride,
            // The package wrapper is a capability separate from WrapperMode on the next line: it wraps the final
            // command line while the inner Java invocation keeps its JavaWrapper/DirectMain shape. Null means no
            // package wrapper is declared.
            WrapperCommand = MmcRuntimeWrapperCommand.Read(packageConfiguration),
            WrapperMode = preferences.WrapperMode(Boolean(global["LaunchAdvanceDisableJLW"], "全局 JavaWrapper 设置")),
            DisableKeybindPatch = preferences.DisableKeybindPatch(Boolean(global["LaunchAdvanceDisableKeybindPatch"], "全局模组键位保护补丁设置"))
        };
        var commands = ImmutableArray.CreateBuilder<MmcLaunchCustomCommand>();
        AddCommand(global["LaunchAdvanceRun"], Boolean(global["LaunchAdvanceRunWait"], "全局命令等待设置"));
        AddCommand(ini.GetValueOrDefault("VersionAdvanceRun", ""), Boolean(ini.GetValueOrDefault("VersionAdvanceRunWait", "True"), "实例命令等待设置"));
        return new(runtime, JavaPreference(preferences), Fingerprint(instance, packageConfiguration, view, global),
            window.Maximized, commands.ToImmutable(), packageConfiguration, ini.GetValueOrDefault("VersionServerEnter", ""));
        void AddCommand(string command, bool wait) {
            if (command.Length > 16384 || command.Contains('\0')) throw new InvalidDataException("自定义启动命令无效或过长。");
            if (!string.IsNullOrWhiteSpace(command)) commands.Add(new(command, wait));
        }
    }

    /// <summary>Fresh managed JSON/INI plus the captured application's global setting cache. Never dispatches UI or evaluates RAM/window measurements under admission.</summary>
    public static void Revalidate(ModMinecraft.McInstance instance, MmcLaunchPreferenceSnapshot snapshot) {
        ArgumentNullException.ThrowIfNull(instance); ArgumentNullException.ThrowIfNull(snapshot);
        var current = MmcIniConfiguration.CapturePreferences(instance.Config);
        if (Fingerprint(instance, snapshot.PackageConfiguration, current, Globals(cachedOnly: true)) != snapshot.SettingsFingerprint)
            throw new IOException("启动偏好已变化，请重新准备本次启动。");
    }

    internal static bool TrySaveUserPreference(ModMinecraft.McInstance instance, string key, object value, bool reset) {
        if (instance is null || !ModeKey(key, out string modeKey) || instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Managed) return false;
        object coerced = reset ? Settings.Entries[key].DefaultValue : Settings.Entries[key].Type == typeof(int) ? Conversions.ToInteger(value) : Conversions.ToString(value) ?? "";
        string text = Convert.ToString(coerced, CultureInfo.InvariantCulture) ?? "";
        string mode = reset || key == "VersionRamType" && text == "2" || key == "VersionArgumentJavaSelect" && text == "使用全局设置" ? "InheritGlobal" : "Custom";
        MmcIniConfiguration.QueuePreferenceBatch(instance.Config, new Dictionary<string, string> { [key] = reset ? null : text, [modeKey] = mode });
        var entry = Settings.Entries[key]; entry.ValueCache.TryRemove(instance.PathVersion + instance.Config.PreferenceCacheNamespace, out _);
        entry.OnChanged?.Invoke(coerced);
        return true;
    }
    public static void SetForcedJava(ModMinecraft.McInstance instance, Java java) {
        if (ModModpackMode.Locked(PCLCS.PackFeature.Java)) return;
        if (instance.Config.ContextStamp.Kind != MmcConfigurationContextKind.Managed) {
            if (java is null) Configs.JavaForced.Reset(instance.Config); else Configs.JavaForced.Set(java, instance.Config);
            return;
        }
        MmcIniConfiguration.QueuePreferenceBatch(instance.Config, new Dictionary<string, string> {
            ["MmcJavaLocationMode"] = java is null ? "InheritGlobal" : "Custom", ["VersionArgumentJavaV2"] = java is null ? "0" : "3"
        }, new JObject { ["InstanceForcedJava"] = java is null ? JValue.CreateNull() : JObject.FromObject(java) });
        Settings.Entries["VersionArgumentJavaV2"].ValueCache.TryRemove(instance.PathVersion + instance.Config.PreferenceCacheNamespace, out _);
    }
    public static void SetWindowOverride(ModMinecraft.McInstance instance, int width, int height, bool fullscreen = false, bool maximized = false) {
        Size(width, height);
        MmcIniConfiguration.QueuePreferenceBatch(instance.Config, new Dictionary<string, string> {
            ["MmcWindowMode"] = "Custom", ["MmcWindowWidth"] = width.ToString(CultureInfo.InvariantCulture), ["MmcWindowHeight"] = height.ToString(CultureInfo.InvariantCulture),
            ["MmcWindowFullscreen"] = fullscreen.ToString(), ["MmcWindowMaximized"] = maximized.ToString()
        });
    }
    private static bool ModeKey(string key, out string mode) {
        mode = key switch { "VersionAdvanceJvm" => "MmcJvmArgsMode", "VersionRamType" or "VersionRamCustom" => "MmcMemoryMode",
            "VersionArgumentJavaSelect" or "VersionArgumentJavaV2" or "VersionArgumentJavaRange" => "MmcJavaLocationMode", _ => null };
        return mode is not null;
    }
    private static MmcLaunchJavaPreference JavaPreference(MmcInstanceLaunchPreferences preferences) {
        var java = preferences.JavaPreference();
        var mode = preferences.JavaMode switch {
            MmcPreferenceSource.UsePackage => MmcLaunchPreferenceMode.UsePackage,
            MmcPreferenceSource.Custom => MmcLaunchPreferenceMode.Custom,
            _ => MmcLaunchPreferenceMode.InheritGlobal
        };
        return new(mode, java.Path, java.Force) { VersionRange = java.VersionRange, InstanceFolderOnly = java.InstanceFolderOnly };
    }

    private static (int Minimum, int Maximum) AutomaticMemory(ModMinecraft.McInstance instance, MmcInstancePaths paths) {
        if (paths == null) {
            var definition = MmcSavedSourceStore.ReadPrimary(MmcInstancePaths.Resolve(instance.PathVersion)).Definition;
            paths = MmcInstancePaths.Resolve(instance.PathVersion, definition.Layout.GameRootLeaf);
        }
        string mods = paths.ResolveRelative(MmcPathRole.Game, "mods"); int? count = null;
        if (Directory.Exists(mods)) {
            int entries = 0, modCount = 0;
            foreach (string file in Directory.EnumerateFiles(mods)) { if (++entries > 100000) throw new IOException("模组目录超过内存建议统计上限。"); if (Path.GetExtension(file).ToLowerInvariant() is ".jar" or ".zip" or ".litemod") modCount++; }
            count = modCount;
        }
        double gib = InstanceRamPolicy.Automatic(AvailableMemoryBytes() / 1073741824d, count, false);
        return (0, MmcInstanceLaunchPreferences.ValidateMemory(gib));
    }
    private static (int Width, int Height, bool Fullscreen, bool Maximized) GlobalWindow(IReadOnlyDictionary<string, string> global) {
        int kind = Integer(global["LaunchArgumentWindowType"], "全局窗口模式", 0, 4);
        var size = kind == 2 ? LauncherSize() : kind == 3 ? (Integer(global["LaunchArgumentWindowWidth"], "全局窗口宽度", 1, 32768), Integer(global["LaunchArgumentWindowHeight"], "全局窗口高度", 1, 32768)) : (854, 480);
        Size(size.Item1, size.Item2); return (size.Item1, size.Item2, kind == 0, kind == 4);
    }
    private static Dictionary<string, string> Globals(bool cachedOnly) => GlobalKeys.ToDictionary(key => key, key => {
        object value = cachedOnly ? Settings.Entries[key].GetCache(null) : Settings.Get(key);
        return Convert.ToString(value ?? throw new IOException("全局启动设置缓存已失效，请重新准备启动。"), CultureInfo.InvariantCulture) ?? "";
    }, StringComparer.Ordinal);
    private static string Fingerprint(ModMinecraft.McInstance instance, MmcConfiguration package, MmcInstancePreferenceView view, IReadOnlyDictionary<string, string> globals) {
        var values = new List<string> { "PCLLF.MmcLaunchPreferences/v1", instance.Config.ContextStamp.InstanceId.ToString("N"), instance.Config.PreferenceCacheNamespace };
        foreach (string key in InstanceKeys) { values.Add(key); values.Add(view.Ini.TryGetValue(key, out string value) ? "present:" + value : "absent"); }
        values.Add(view.Config["InstanceForcedJava"]?.ToString(Formatting.None) ?? "absent");
        foreach (var pair in globals.OrderBy(pair => pair.Key, StringComparer.Ordinal).Concat(package.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal))) { values.Add(pair.Key); values.Add(pair.Value); }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(values.Select(value => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value)))));
    }
    private static int Integer(string value, string label, int minimum, int maximum) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) && result >= minimum && result <= maximum ? result : throw new InvalidDataException(label + "超出范围或不是有效整数。");
    private static bool Boolean(string value, string label) => value.ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => throw new InvalidDataException(label + "不是有效布尔值。") };
    private static void Size(int width, int height) { if (width is < 1 or > 32768 || height is < 1 or > 32768) throw new InvalidDataException("窗口尺寸必须在 1–32768 范围内。"); }

    /// <summary>
    /// Summarizes all currently active package commands (<c>PreLoadCommand</c>, <c>PreLaunchCommand</c>,
    /// <c>PostExitCommand</c>, <c>WrapperCommand</c>) using only redacted command templates and computes a
    /// deterministic fingerprint for confirmation checks (D13). Returns null when no package command is active.
    /// </summary>
    public static MmcPackageCommandSummary CaptureActivePackageCommands(MmcConfiguration packageConfiguration, IEnumerable<string> secrets = null) {
        if (packageConfiguration is null) return null;
        var secretList = secrets?.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToImmutableArray() ?? [];
        var entries = ImmutableArray.CreateBuilder<MmcPackageCommandEntry>();
        foreach (var stage in new[] { MmcRuntimeCommandStage.PreLoad, MmcRuntimeCommandStage.PreLaunch, MmcRuntimeCommandStage.PostExit }) {
            string text = MmcRuntimeCommandExecution.Read(packageConfiguration, stage);
            if (text is not null) entries.Add(new(MmcRuntimeCommandExecution.StageName(stage), MmcRuntimeCommandExecution.Redact(text, secretList)));
        }
        string wrapper = MmcRuntimeWrapperCommand.Read(packageConfiguration);
        if (wrapper is not null) entries.Add(new("WrapperCommand", MmcRuntimeCommandExecution.Redact(wrapper, secretList)));
        if (entries.Count == 0) return null;

        var parts = new List<string> { "PCLLF.MmcPackageCommands/v1" };
        foreach (var entry in entries) { parts.Add(entry.Stage); parts.Add(entry.RedactedCommand); }
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Concat(parts.Select(p => p.Length.ToString(CultureInfo.InvariantCulture) + ":" + p)))));
        return new(digest, entries.ToImmutable());
    }

    /// <summary>Returns true only when the active package command fingerprint matches persisted instance confirmation.</summary>
    public static bool IsPackageCommandsConfirmed(ModMinecraft.McInstance instance, MmcPackageCommandSummary summary) {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(summary);
        var view = MmcIniConfiguration.CapturePreferences(instance.Config);
        return view.Ini.TryGetValue(PackageCommandConfirmedKey, out string confirmed) &&
               string.Equals(confirmed, summary.Fingerprint, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Persists confirmation for the specified active package command fingerprint under <c>PCL\Setup.ini</c>.</summary>
    public static void ConfirmPackageCommands(ModMinecraft.McInstance instance, MmcPackageCommandSummary summary) {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(summary);
        MmcIniConfiguration.QueuePreferenceBatch(instance.Config, new Dictionary<string, string> {
            [PackageCommandConfirmedKey] = summary.Fingerprint
        });
    }
}
