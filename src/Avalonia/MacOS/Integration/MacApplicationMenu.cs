// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Host.MacOS;

internal static class MacApplicationMenu
{
    internal static void Attach(MainWindow window, DesktopSession session)
    {
        // Keep the native application menu, including Command-Q and the normal
        // shutdown request. Closing the window only hides it until Dock reopen.
        var pages = new NativeMenu();
        void Add(string label, DesktopRequest request, Key key = Key.None)
        {
            var item = new NativeMenuItem(LauncherText.Get(label));
            if (key != Key.None) item.Gesture = new KeyGesture(key, KeyModifiers.Meta);
            item.Click += (_, _) => session.Request(request);
            pages.Items.Add(item);
        }
        Add("显示启动器", DesktopRequest.Restore);
        Add("选择实例", DesktopRequest.Instances);
        Add("任务管理", DesktopRequest.Tasks);
        Add("设置", DesktopRequest.Settings, Key.OemComma);
        Add("帮助", DesktopRequest.Help);
        var root = new NativeMenu();
        root.Items.Add(new NativeMenuItem("PCL Living Fork") { Menu = pages });
        NativeMenu.SetMenu(window, root);

        if (Application.Current?.TryGetFeature<IActivatableLifetime>() is not { } activation) return;
        void Activated(object? sender, ActivatedEventArgs e)
        {
            if (e is ProtocolActivatedEventArgs link) session.Request(DesktopSession.Parse(link.Uri.OriginalString));
            else if (e is FileActivatedEventArgs files)
                session.ReviewPack(files.Files.OfType<IStorageFile>().FirstOrDefault()?.TryGetLocalPath());
            else if (e.Kind == ActivationKind.Reopen) session.Request(DesktopRequest.Restore);
        }
        activation.Activated += Activated;
        window.Closed += (_, _) => activation.Activated -= Activated;
    }
}
