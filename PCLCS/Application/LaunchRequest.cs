// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed record AccountReference(AccountProvider Provider, string? Id);
public sealed record JavaPreference(int Mode, string? Executable) {
    // The automatic Java ranking and argument builder must agree on the effective GC policy.
    internal int? GarbageCollector { get; init; }
    internal string? VersionRange { get; init; }
    internal bool? NideLogin { get; init; }
}

/// <summary>Launcher dimensions are already in physical pixels. Old LWJGL 2 has its own DPI correction.</summary>
public sealed record LaunchWindow(double Width, double Height, double Dpi = 96) {
    public int? Mode { get; internal init; }
    public static LaunchWindow FromLauncher(double width, double height, double dpi) =>
        new(width, height - 29.5 * dpi / 96, dpi);
    public (int Width, int Height) Pixels(bool legacyScale = false) {
        if (!double.IsFinite(Dpi) || Dpi <= 0 || !double.IsFinite(Width) || !double.IsFinite(Height) ||
            Width < 1 || Height < 1) throw new ArgumentOutOfRangeException(nameof(Width), "游戏窗口尺寸无效。");
        double scale = legacyScale ? 96 / Dpi : 1;
        return (checked((int)Math.Round(Width * scale)), checked((int)Math.Round(Height * scale)));
    }
}

// Only effective ordinary-launch values are retained. No settings callbacks, Main
// objects, or user commands in serialized snapshots or generated record strings.
internal sealed class OrdinaryLaunchPreferences {
    internal required string JvmArguments { get; init; }
    internal required string GameArguments { get; init; }
    internal required string VersionInfo { get; init; }
    internal required string Title { get; init; }
    internal required (string Text, bool Wait) GlobalCommand { get; init; }
    internal required (string Text, bool Wait) InstanceCommand { get; init; }
    internal required bool DisableJavaWrapper { get; init; }
    internal required bool DisableLwjglAgent { get; init; }
    internal required bool DisableKeybindPatch { get; init; }
    internal required bool CheckDependencies { get; init; }
    internal required bool AutoFill { get; init; }
    internal required bool OptimizeMemory { get; init; }
    internal required bool PreferGpu { get; init; }
    internal required bool DefaultChinese { get; init; }
    internal required int Priority { get; init; }
}

/// <summary>One explicit request, with no page references, raw account credentials or mutable argument lists.</summary>
public sealed class LaunchRequest {
    public DirectoryBinding Root { get; }
    public DirectoryBinding Version { get; }
    public DirectoryBinding Game { get; }
    public AccountReference Account { get; }
    public JavaPreference Java { get; }
    public int MemoryMiB { get; }
    public LaunchWindow Window { get; }
    public IReadOnlyList<string> Arguments { get; }
    public string? Server { get; }
    public string? QuickPlayWorld { get; }
    public string? SaveBatch { get; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    internal OrdinaryLaunchPreferences? Ordinary { get; init; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyDictionary<string, string?> ArgumentSettings { get; init; } =
        System.Collections.Immutable.ImmutableDictionary<string, string?>.Empty;

    public LaunchRequest(LaunchLocation target, string root, AccountReference account, JavaPreference java,
        int memoryMiB, LaunchWindow window, IEnumerable<string> arguments, string? server = null,
        string? quickPlayWorld = null, string? saveBatch = null) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memoryMiB);
        _ = window.Pixels();
        Root = DirectoryBinding.Capture(root);
        Version = DirectoryBinding.Capture(target.Version);
        Game = DirectoryBinding.Capture(target.Game);
        Account = account;
        Java = java;
        MemoryMiB = memoryMiB;
        Window = window;
        Arguments = Array.AsReadOnly(arguments.ToArray());
        Server = server;
        QuickPlayWorld = quickPlayWorld;
        SaveBatch = saveBatch;
    }

    public void Validate() { Root.Validate(); Version.Validate(); Game.Validate(); }
    public void Validate(LaunchLocation current) {
        Validate();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!LauncherSelection.ContainsVersion(Root.LogicalPath, Version.LogicalPath) ||
            !string.Equals(DirectoryBinding.Resolve(current.Version), Version.PhysicalPath, comparison) ||
            !string.Equals(DirectoryBinding.Resolve(current.Game), Game.PhysicalPath, comparison))
            throw new IOException("启动目标已变化，请重新启动。");
    }
}
