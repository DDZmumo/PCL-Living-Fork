// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCL;

/// <summary>Classic-shell bridge to the same advanced feature pages used by the workbench; no second data store.</summary>
internal static class ClassicAdvancedHub
{
    private static Window? _window;

    internal static void Show(string page = "presets")
    {
        if (_window is { IsLoaded: true }) { _window.Activate(); return; }
        var host = new ContentControl { Margin = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 8, 4) };
        void Add(string text, string key) { var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 5, 12, 5), Background = new SolidColorBrush(Color.FromRgb(48, 48, 52)), Foreground = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(78, 78, 84)) }; button.Click += (_, _) => Load(host, key); bar.Children.Add(button); }
        Add("预设设置 · Beta", "presets"); Add("实例模板 · Beta", "templates"); Add("多 IP 与本地复用 · Beta", "download"); Add("IPv6 联机 · Beta", "ipv6");
        var dock = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(25, 25, 28)) }; DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar); dock.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(25, 25, 28)), Child = host });
        _window = new Window { Title = "PCL 高级功能 · Beta", Width = 980, Height = 690, MinWidth = 760, MinHeight = 520, Owner = Application.Current?.MainWindow, Content = dock, Background = new SolidColorBrush(Color.FromRgb(25, 25, 28)) };
        _window.Closed += (_, _) => _window = null;
        Load(host, page); _window.Show();
    }

    private static void Load(ContentControl host, string key)
    {
        try
        {
            Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(ClassicAdvancedHub).Assembly;
            string name = key switch { "templates" => "PCL.GlassTemplatesPage", "download" => "PCL.PageSetupSystem", "ipv6" => "PCL.GlassIpv6NetworkPage", _ => "PCL.GlassLaunchPresetsPage" };
            Type type = assembly.GetType(name, throwOnError: true)!;
            object? instance = key == "presets" ? Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object?[] { null }, null) : Activator.CreateInstance(type, nonPublic: true);
            if (instance is not FrameworkElement page) throw new InvalidOperationException("高级功能页面类型无效。");
            if (key == "download" && page.GetType().GetMethod("ShowSection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) is { } show) {
                Type route = (Assembly.GetEntryAssembly() ?? assembly).GetType("PCL.FormMain+PageSubType", throwOnError: true)!;
                show.Invoke(page, new[] { Enum.ToObject(route, 7) }); // SetupDownload
            }
            if (page.GetType().GetMethod("Open", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) is { } open) open.Invoke(page, null);
            host.Content = page;
        }
        catch (Exception error) { host.Content = new TextBlock { Text = "无法打开高级功能：" + (error.InnerException ?? error).Message, Foreground = Brushes.White, Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap }; }
    }
}
