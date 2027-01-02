// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

/// <summary>Backend adapters supplement the UI-free platform services. All are scoped to one runtime.</summary>
public sealed record DesktopHostServices : DesktopServices
{
    public DesktopBundle? Bundle { get; init; }
    public Func<PCLCS.Platform.IChildProcessGroup>? CreateWorkerGroup { get; init; }
    public string? LegacyMacProfile { get; init; }
    public IRoomPlatform? Rooms { get; init; }
    public ILaunchScriptPlatform? LaunchScripts { get; init; }
    public IAudioOutput? Audio { get; init; }
    public ToolboxMemory? MemoryOptimization { get; init; }
}
