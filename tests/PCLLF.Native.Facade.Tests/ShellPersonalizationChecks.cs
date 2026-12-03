// SPDX-License-Identifier: MPL-2.0
extern alias classicPresentation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLCS;
using Application = System.Windows.Application;
using ClassicFrost = classicPresentation::PCLLF.Presentation.Controls.ClassicFrost;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellPersonalizationChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        SettingsStaySeparate();
        ChooserThemeSwitch();
        ClassicFrostSamplesWallpaper();
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS shell personalization: separate saved values and defaults, shared chooser theme, and aligned classic wallpaper frost.");
    }

    private static void SettingsStaySeparate()
    {
        object backend = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        object host = Native.Get(backend, "host")!;
        var has = (Func<string, string, bool>)Native.Get(host, "HasRegistry")!;
        var read = (Func<string, string, string?, string?>)Native.Get(host, "ReadRegistry")!;
        var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
        string recentKey = ShellScopedSettings.WorkbenchKey("LaunchRecentWorlds");
        var saved = new Dictionary<string, string?>();
        Native.Set(host, "HasRegistry", new Func<string, string, bool>((path, key) =>
            key == recentKey ? saved.ContainsKey(key) : has(path, key)));
        Native.Set(host, "ReadRegistry", new Func<string, string, string?, string?>((path, key, fallback) =>
            key == recentKey ? saved.GetValueOrDefault(key, fallback) : read(path, key, fallback)));
        Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) => {
            if (key == recentKey && path.EndsWith(@"\PCL Living Fork", StringComparison.Ordinal)) saved[key] = value;
            else write(path, key, value);
        }));
        try {
            const string volume = "UiMusicVolume";
            string own = ShellScopedSettings.WorkbenchKey(volume);
            ModBase.WriteIni("Setup", volume, "275");
            Settings.Entries[volume].ValueCache.Clear();
            Settings.InitializeWorkbenchPersonalization();
            Native.Check(Settings.Get<int>(volume) == 275 && ModBase.ReadIni("Setup", own) == "275" && saved.ContainsKey(recentKey),
                "The new interface did not initialize its own copy of the classic preferences.");
            ModBase.WriteIni("Setup", volume, "650");
            Settings.Entries[volume].ValueCache.Clear();
            Native.Check(Settings.Get<int>(volume) == 275, "A classic edit changed the modern value.");
            Settings.Set(volume, 350);
            Native.Check(ModBase.ReadIni("Setup", volume) == "650" && ModBase.ReadIni("Setup", own) == "350",
                "A modern edit changed the classic value.");
            Settings.Reset(volume);
            Settings.Entries[own].ValueCache.Clear();
            Settings.InitializeWorkbenchPersonalization();
            Native.Check(Settings.Get<int>(volume) == 500 && ModBase.ReadIni("Setup", own) == "500",
                "A reset modern setting followed the classic value at the next startup.");
        } finally {
            Native.Set(host, "HasRegistry", has);
            Native.Set(host, "ReadRegistry", read);
            Native.Set(host, "WriteRegistry", write);
        }
    }

    private static void ChooserThemeSwitch()
    {
        const string colorMode = "UiLauncherColorMode";
        ModBase.WriteIni("Setup", colorMode, "0");
        Settings.Entries[colorMode].ValueCache.Clear();
        var chooser = (Window)Activator.CreateInstance(Native.Type("PCL.ShellStyleChooser"), Native.Flags, null,
            new object[] { 1, false }, null)!;
        Host(chooser);
        try {
            var button = GlassFeedbackChecks.Visuals(chooser).OfType<Button>()
                .Single(control => AutomationProperties.GetName(control) == "切换到深色模式");
            Color light = ((SolidColorBrush)chooser.Resources["ChooserWindow"]).Color;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(AutomationProperties.GetName(button) == "切换到浅色模式" &&
                ((SolidColorBrush)chooser.Resources["ChooserWindow"]).Color != light &&
                ModBase.ReadIni("Setup", colorMode) == "1" && !ShellScopedSettings.IsScoped(colorMode),
                "The first-run theme button failed to repaint or persist the shared color mode.");
        } finally { chooser.Close(); VisualAssetChecks.Drain(); }
    }

    private static void ClassicFrostSamplesWallpaper()
    {
        var wallpaper = new Canvas {
            Width = 240, Height = 160, Margin = new Thickness(37, 31, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush(new GradientStopCollection {
                new(Colors.Red, .5), new(Colors.Blue, .5)
            }, new Point(0, 0), new Point(1, 0))
        };
        var frost = new ClassicFrost {
            Width = 80, Height = 84, Margin = new Thickness(117, 67, 0, 0), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        var root = new Grid { Background = Brushes.Black, Children = { wallpaper, frost } };
        var window = new Window { Width = 320, Height = 230, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = root };
        Host(window);
        try {
            Color bare = Sample(156, 106);
            ClassicFrost.SetBackdrop(root, wallpaper);
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Color blurred = Sample(156, 106);
            Color outside = Sample(156, 50);
            Native.Check(bare.R > 200 && bare.B < 30 && blurred.R > 50 && blurred.B > 50 && outside.R > 200 && outside.B < 30,
                $"Classic frost did not blur the wallpaper at the correct offset or stayed visible outside the card. Bare {bare}, blur {blurred}, outside {outside}.");
            wallpaper.Background = null;
            Native.Check(frost.Children[0].Visibility == Visibility.Collapsed, "Classic frost continued sampling after the wallpaper was cleared.");
        } finally { window.Close(); VisualAssetChecks.Drain(); }

        Color Sample(int x, int y)
        {
            var bitmap = new RenderTargetBitmap(320, 230, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var rgba = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), rgba, 4, 0);
            return Color.FromArgb(rgba[3], rgba[2], rgba[1], rgba[0]);
        }
    }

    private static void Host(Window window)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -30000;
        window.Show();
        window.UpdateLayout();
        VisualAssetChecks.Drain();
    }
}
