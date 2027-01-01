// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Modern;

public partial class Workbench
{
    internal Action? RestartLauncher { get; set; }
    internal bool ReadyForRestart => !Running && !Scanning && !Working && !JavaScanning && !awaitingAccess &&
        !runtime.HasActiveWork && JobQueue.Current == null && CancelDeviceLogin == null &&
        Multiplayer.ReadSnapshot().CanChangeComponent && !Lifetime.IsCancellationRequested;
}
