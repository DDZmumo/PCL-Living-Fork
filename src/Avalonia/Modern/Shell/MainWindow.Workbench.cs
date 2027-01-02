// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    internal static PCLCS.Platform.IJavaInstallerPlatform? JavaInstaller { get; set; }
    internal static Func<IAcceleratedVoxelRenderer>? CreateVoxelRenderer { get; set; }

    private Action? detachModel;

    private void ObserveProperties(Workbench model, PropertyChangedEventHandler listener)
    {
        model.PropertyChanged += listener;
        detachModel += () => model.PropertyChanged -= listener;
    }

    private void ObservePage(Workbench model, Action listener)
    {
        model.PageUpdated += listener;
        detachModel += () => model.PageUpdated -= listener;
    }
}
