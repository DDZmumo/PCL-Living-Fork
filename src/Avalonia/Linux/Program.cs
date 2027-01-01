// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using PCLLF.Modern;

namespace PCLLF.Host.Linux;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            != System.Runtime.InteropServices.Architecture.X64)
        {
            Console.Error.WriteLine("请在 Linux x64 环境中运行。");
            return 1;
        }
        var builder = AppBuilder.Configure(() => new App(LinuxServices.Create(args.Contains("--wayland"))));
        if (args.Contains("--wayland"))
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            {
                Console.Error.WriteLine("没有可用的 Wayland 会话，请移除 --wayland。");
                return 1;
            }
            builder.UseSkia().UseHarfBuzz().UseWayland();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                Console.Error.WriteLine("未找到 X11 或 XWayland 显示器。原生 Wayland 可尝试 --wayland。");
                return 1;
            }
            builder.UseSkia().UseHarfBuzz().UseX11().With(new X11PlatformOptions {
                UseDBusFilePicker = true, EnableIme = true,
                RenderingMode = args.Contains("--software") ? [X11RenderingMode.Software] :
                    [X11RenderingMode.Glx, X11RenderingMode.Software]
            });
        }
        return builder.StartWithClassicDesktopLifetime(args);
    }
}
