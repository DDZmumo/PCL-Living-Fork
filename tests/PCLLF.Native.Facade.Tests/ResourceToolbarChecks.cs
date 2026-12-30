// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class LocalModSortChecks
{
    private static void CheckResourceToolbar(string root)
    {
        var app = System.Windows.Application.Current;
        var previous = app.MainWindow;
        var capture = Environment.GetEnvironmentVariable("PCLLF_RESOURCE_TOOLBAR_PREVIEW");
        var previousMode = Settings.Get<int>("UiLauncherColorMode");
        var previousLanguage = LauncherText.Active;
        try
        {
            Native.Cache("UiLauncherColorMode", 1);
            Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
            RenderResourceCommands(root, capture);
            CheckClassicCommands();
        }
        finally
        {
            LauncherText.Initialize(previousLanguage);
            app.MainWindow = previous;
            Native.Cache("UiLauncherColorMode", previousMode);
            Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
        }
    }

    private static void CheckClassicCommands()
    {
        LauncherEntryPoint.ConfigureClassic();
        var page = new classic::PCL.PageInstanceMod();
        var first = (FrameworkElement)page.FindName("BtnManageOpen");
        var panel = (WrapPanel)first.Parent;
        panel.Measure(new Size(800, 600));
        panel.Arrange(new Rect(0, 0, 800, panel.DesiredSize.Height));
        var commands = panel.Children.OfType<FrameworkElement>().ToArray();
        Native.Check(commands.Length == 5 && commands[3].ActualWidth < first.ActualWidth,
            "The classic toolbar stretched a short label to the width of the folder command.");
        for (int i = 1; i < commands.Length; i++) {
            double end = commands[i - 1].TranslatePoint(new Point(commands[i - 1].ActualWidth, 0), panel).X;
            Native.Check(Math.Abs(commands[i].TranslatePoint(new Point(), panel).X - end - 8) <= 1,
                "A classic mod toolbar button lost its 8 DIP separation.");
        }
    }

    private static void RenderResourceCommands(string root, string? capture)
    {
        var page = new PageInstanceMod();
        var palette = GlassTheme.For(true);
        page.Resources[GlassTheme.ResourceKey] = palette;
        page.RefreshPalette();
        object controller = Native.Get(page, "Native")!;
        object host = Native.Get(controller, "host")!;
        var mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
        var entries = new List<LocalResourceFile>();
        void Add(string file, string title, string version, string detail, bool update = true)
        {
            string path = Path.Combine(mods, file);
            File.WriteAllText(path, "fixture");
            var entry = new LocalResourceFile(path) {
                Display = title, Description = detail, Version = version,
                ProjectVersion = new ResourceVersion { Version = version, ReleaseDate = new DateTime(2026, 1, 1) },
                UpdateFile = update ? new ResourceVersion { Version = "2.0", ReleaseDate = new DateTime(2026, 3, 1) } : null
            };
            entries.Add(entry);
        }
        Add("fabric-language-kotlin.jar.disabled", "Fabric Language Kotlin", "1.13.1", "为 Fabric 模组提供 Kotlin 语言支持", false);
        Add("fabric-api.jar", "Fabric API", "0.119.0", "Fabric 模组的公共接口集合");
        Add("sodium-fabric.jar", "Sodium", "0.6.9", "优化区块渲染与帧率");
        Add("iris-shaders.jar", "Iris Shaders", "1.8.8", "为游戏加入光影包支持");
        Native.Set(host, "Output", (Func<List<LocalResourceFile>>)(() => entries));
        Native.Set(host, "Instance", (Func<ModMinecraft.McInstance?>)(() => null));
        Native.Set(host, "LoaderRun", (Func<int, bool>)(_ => false));
        var list = (ItemsControl)page.FindName("PanList");
        GlassPageLayout.Attach(page);
        var layout = (Grid)page.Child;
        page.Child = null;
        layout.Resources.MergedDictionaries.Add(page.Resources);
        var window = new Window {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Width = 870, Height = 580, Content = layout, Background = Brushes.Transparent,
            Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            GlassMaterial.SetFallbackColor(layout, Color.FromRgb(22, 36, 69));
            layout.Background = new LinearGradientBrush(Color.FromRgb(16, 30, 57), Color.FromRgb(52, 80, 134), 42);
            Native.Call(controller.GetType(), "LoadUI", controller);
            window.Show();
            window.UpdateLayout();
            page.InitializeNativeLoader();
            GlassPageLayout.Apply(layout, GlassPageLayout.Mode.Settings);
            ((GlassUpdateBanner)Native.Get(page, "_updateBanner")!).Show(3, " Mod ");
            VisualAssetChecks.Observe(450);
            var row = list.Items.Cast<GlassLocalModRow>().First(item => item.Entry.Display == "Iris Shaders");
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", row, true);
            var filters = (FrameworkElement)page.FindName("PanFilter");
            var all = (RadioButton)page.FindName("BtnFilterAll");
            var listCard = (Border)page.FindName("PanListBack");
            var commandCard = (Border)page.FindName("PanManage");
            var buttons = (Panel)page.FindName("ManageActions");
            var banner = (GlassUpdateBanner)Native.Get(page, "_updateBanner")!;
            var sort = (Button)page.FindName("BtnSort");
            foreach (int width in new[] { 870, 560, 370, 270, 740 })
            {
                window.Width = width;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                var visible = buttons.Children.OfType<Button>().Where(button => button.IsVisible).ToArray();
                string Position(FrameworkElement element) => $"{element.TranslatePoint(new Point(), buttons).X:F1}+{element.ActualWidth:F1}";
                var first = visible[0].TranslatePoint(new Point(), commandCard);
                var inset = all.TranslatePoint(new Point(), listCard);
                Console.WriteLine($"TOOLBAR {width} DIP / {buttons.ActualWidth:F1}: {string.Join(" / ", visible.Select(Position))} TAB {inset.X:F1}x{inset.Y:F1}");
                Native.Check(Math.Abs(inset.X - inset.Y) <= 1 && Math.Abs(inset.X - first.X) <= 1 &&
                    Math.Abs(first.X - first.Y) <= 1 && inset.X is >= 11 and <= 14,
                    "Header margins accumulated between the outer card and the first filter.");
                CheckSpacing(visible, buttons);
                Native.Check(visible.Length == 5 && (width < 400 || visible[3].ActualWidth + 25 < visible[0].ActualWidth),
                    "The toolbar lost a command or allocated an equal column to the shortest label.");
                Native.Check(banner.ActualHeight < 100 && sort.TranslatePoint(new Point(sort.ActualWidth, 0), listCard).X <= listCard.ActualWidth - 11,
                    "The update message or sort button overflowed its card.");
                if (width == 560)
                {
                    Native.Check(filters.ActualHeight < 40 && sort.ActualWidth < 45,
                        "The compact sort affordance forced a fourth filter onto its own row.");
                    var commands = (StackPanel)Native.Get(row, "_actions")!;
                    var actions = commands.Children.OfType<Button>().Where(button => button.IsVisible).ToArray();
                    Native.Check(actions.Length >= 5 && actions.All(button => button.ActualWidth >= 25 && button.ActualHeight >= 28),
                        "Hover actions lost their click targets.");
                    double previousX = double.NaN;
                    foreach (var action in actions) {
                        double x = action.TranslatePoint(new Point(action.ActualWidth / 2, 0), commands).X;
                        Native.Check(double.IsNaN(previousX) || Math.Abs(x - previousX - 26) <= 1,
                            "The icons do not have a consistent center-to-center distance.");
                        previousX = x;
                    }
                }
                if (width == 270)
                {
                    var more = (Button)Native.Get(row, "_more")!;
                    var title = (TextBlock)Native.Get(row, "_title")!;
                    Native.Check(more.IsVisible && title.ActualWidth > 30 && more.TranslatePoint(new Point(), row).X > 105,
                        "Commands hid the mod name on a narrow screen.");
                }
                if (string.IsNullOrEmpty(capture)) continue;
                Directory.CreateDirectory(capture);
                foreach (double scale in new[] { 1d, 1.25, 1.5 })
                {
                    double bottom = Math.Min(layout.ActualHeight, listCard.TranslatePoint(new Point(0, listCard.ActualHeight), layout).Y + 12);
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(layout.ActualWidth * scale),
                        (int)Math.Ceiling(bottom * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bitmap.Render(layout);
                    VisualAssetChecks.Save(bitmap, Path.Combine(capture, $"mods-{width}-{scale * 100:0}.png"));
                }
            }
            var hidden = (Button)page.FindName("BtnManageIndex");
            hidden.Visibility = Visibility.Collapsed;
            window.UpdateLayout();
            CheckSpacing(buttons.Children.OfType<Button>().Where(b => b.IsVisible).ToArray(), buttons);
            hidden.Visibility = Visibility.Visible;
            hidden.Content = "Update dependency index";
            window.UpdateLayout();
            CheckSpacing(buttons.Children.OfType<Button>().ToArray(), buttons);
            var translated = new[] { "Open folder", "Install from file", "Get more mods", "Select all", "Update dependency index" };
            for (int i = 0; i < translated.Length; i++) ((Button)buttons.Children[i]).Content = translated[i];
            foreach (var width in new[] { 980, 550, 270 }) {
                window.Width = width;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                CheckSpacing(buttons.Children.OfType<Button>().ToArray(), buttons);
            }
            // Invoke a real temporary lock only after the preview has been captured.
            CheckOverflow(row, (Button)Native.Get(row, "_more")!);
            Native.Check(list.Items.Count == 4, "Completing the overflow command removed a mod.");
            VisualAssetChecks.Pump(() => list.Items.Count == 4 &&
                list.Items.Cast<GlassLocalModRow>().All(item => item.IsVisible && item.Opacity > .99),
                "All four rows must finish entering after a lock change.", sampleRendering: true);
            hidden.Visibility = Visibility.Collapsed;
            window.UpdateLayout();
            window.Width = 980;
            window.UpdateLayout();
            hidden.Visibility = Visibility.Visible;
            window.UpdateLayout();
            Native.Check(ReferenceEquals(hidden.ContentTemplate, buttons.FindResource("GlassResourceCommandLabel")),
                "A re-enabled toolbar command got stranded in compact mode.");
            CheckSpacing(buttons.Children.OfType<Button>().ToArray(), buttons);
        }
        finally
        {
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckSpacing(Button[] buttons, FrameworkElement panel)
    {
        double next = 0;
        foreach (var button in buttons)
        {
            Point position = button.TranslatePoint(new Point(), panel);
            Native.Check(Math.Abs(position.X - next) <= 1 && Math.Abs(position.Y) <= 1 &&
                button.ActualWidth >= 24 && position.X + button.ActualWidth <= panel.ActualWidth + 1 &&
                !string.IsNullOrEmpty(AutomationProperties.GetName(button)),
                $"Command {button.Name} either clipped, wrapped or lost the 8 DIP gap.");
            next = position.X + button.ActualWidth + 8;
        }
    }

    private static void CheckOverflow(GlassLocalModRow row, Button more)
    {
        var actions = (StackPanel)Native.Get(row, "_actions")!;
        var first = actions.Children.OfType<Button>().First();
        bool invoked = false;
        // Only invoke the update-lock command for this temporary file.
        first.Click += (_, _) => invoked = true;
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, more));
        var popup = GlassChoicePopup.Current(more)!;
        try
        {
            VisualAssetChecks.Pump(() => popup.IsOpen && popup.Child.IsVisible, "Open the compact mod command list");
            var options = Descend(popup.Child).OfType<Grid>().Where(grid => !string.IsNullOrEmpty(AutomationProperties.GetName(grid))).ToArray();
            Native.Check(options.Length == actions.Children.OfType<Button>().Count(button => button.IsEnabled && button.Visibility == Visibility.Visible)
                && AutomationProperties.GetName(options[0]) == AutomationProperties.GetName(first),
                "A compact mod action was omitted or renamed.");
            options[0].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Native.Check(invoked && !popup.IsOpen && row.Entry.UpdateLocked, "The compact command did not reach the original handler.");
            ResourceUpdateLocks.SetLocked([row.Entry.StorageKey], false);
        }
        finally { popup.IsOpen = false; }
        static IEnumerable<DependencyObject> Descend(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var next in Descend(child)) yield return next;
            }
        }
    }
}
