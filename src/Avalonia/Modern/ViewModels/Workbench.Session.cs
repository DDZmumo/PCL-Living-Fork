// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Modern;

public partial class Workbench
{
    internal Action? RestartLauncher { get; set; }
    // A standalone modpack must never escape its profile through a companion.
    internal bool SupportsWorkbenchPreview => Services.Bundle == null && !PCLCS.PackGuard.ProtectsSetting("UiShellStyle");
    internal Action<PCLCS.Applications.ShellKind>? OpenWindowsShell { get; set; }
    internal bool ReadyForPackReview => !Running && !Scanning && !Working && !awaitingAccess &&
        !runtime.HasActiveWork && JobQueue.Current == null && CancelDeviceLogin == null && !Lifetime.IsCancellationRequested;
    internal bool ReadyForRestart => ReadyForPackReview && !JavaScanning && Multiplayer.ReadSnapshot().CanChangeComponent;
}
