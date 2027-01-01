// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal static class LinuxServices
{
    internal static DesktopServices Create() => new()
    {
        Files = new(new LinuxFileActions())
    };
}
