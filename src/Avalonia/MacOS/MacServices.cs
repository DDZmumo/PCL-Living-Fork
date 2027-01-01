// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal static class MacServices
{
    internal static DesktopServices Create() => new()
    {
        Files = new(new MacFileActions())
    };
}
