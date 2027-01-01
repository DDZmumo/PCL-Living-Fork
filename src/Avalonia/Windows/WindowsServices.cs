// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal static class WindowsServices
{
    internal static DesktopServices Create() => new()
    {
        Files = new(new WindowsFileActions())
    };
}
