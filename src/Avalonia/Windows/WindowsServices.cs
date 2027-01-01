// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal static class WindowsServices
{
    internal static DesktopServices Create() => new()
    {
        Capabilities = new("Windows  ·  " + DesktopTarget.Current.Cpu, "只修改本次启动的游戏窗口。支持 {date}、{time}。")
        {
            SupportsGameTitle = true, CanMaximize = true, CanExitForGame = true
        },
        Video = new WindowsMedia(),
        WpfSettings = new WindowsWpfSettingsSource(),
        GameWindow = new WindowsGameWindow(),
        Java = new WindowsJavaDiscovery(),
        Files = new(new WindowsFileActions())
    };
}
