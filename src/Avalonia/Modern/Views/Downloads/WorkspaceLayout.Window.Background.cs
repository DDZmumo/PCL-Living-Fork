// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    internal void ReleaseInactivePreviews()
    {
        // Keep account sessions, selections, form state and unsaved notes intact.
        thumbnails.Clear();
        if (vm.IsHome && !vm.Working) cached.Clear();
    }
}
