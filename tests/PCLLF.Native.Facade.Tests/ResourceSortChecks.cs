// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using Controller = PCLCS.ResourcePageController<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;
using ResourceHost = PCLCS.ResourcePageHost<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;
using View = PCLCS.ResourcePageView<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceSortChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string root = Path.Combine(environment.Data, "resource-sort");
        var owner = FileTaskShell.Install();
        try {
            foreach (var kind in new[] { InstanceResourceKind.ResourcePacks, InstanceResourceKind.ShaderPacks })
                CheckPackageOrdering(owner, root, kind);
            CheckWorldOrdering(owner, root);
            CheckBackupToggle(owner, root);
            CheckScreenshotOrdering(owner, root);
        } finally { FileTaskShell.CloseUnshownHosts(); }
        Console.WriteLine("PASS instance resource sorting: native buttons, order, selection, reload, filters and search on the Glass resource pages.");
    }

    private static void CheckPackageOrdering(FormMain owner, string root, InstanceResourceKind kind)
    {
        string folder = Path.Combine(root, kind.ToString());
        Directory.CreateDirectory(folder);
        const string newest = "match-newer.zip", middle = "folder-pack", oldest = "match-older.zip";
        bool resourcePack = kind == InstanceResourceKind.ResourcePacks;
        const string metadata = """{"pack":{"pack_format":46,"description":"sorting fixture"}}""";
        foreach (string name in new[] { newest, oldest }) {
            using var archive = ZipFile.Open(Path.Combine(folder, name), ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry(resourcePack ? "pack.mcmeta" : "shaders/fixture.vsh").Open());
            writer.Write(resourcePack ? metadata : "// fixture");
        }
        Directory.CreateDirectory(Path.Combine(folder, middle));
        if (resourcePack) File.WriteAllText(Path.Combine(folder, middle, "pack.mcmeta"), metadata);
        else Directory.CreateDirectory(Path.Combine(folder, middle, "shaders"));
        File.SetCreationTimeUtc(Path.Combine(folder, newest), Time(2020));
        Directory.SetCreationTimeUtc(Path.Combine(folder, middle), Time(2019));
        File.SetCreationTimeUtc(Path.Combine(folder, oldest), Time(2018));

        using var page = new GlassLocalResourcesPage(owner, kind);
        var (controller, view, sort) = Parts(page);
        var scanned = InstanceResourceStore.Scan(folder, folder, kind, default);
        string?[] scanOrder = scanned.Select(entry => entry.Name).ToArray();
        scanned[0].Description = string.Concat(Enumerable.Repeat("长资源描述 Resource information. ", 24));
        controller.ShowResources(folder, folder, scanned);
        AssertOrder(view.PanList, newest, middle, oldest);
        var lockRow = (GlassLocalResourceRow)view.PanList.Children[0];
        var actions = (Panel)Native.Get(lockRow, "_tools")!;
        Native.Check(actions.Visibility == Visibility.Collapsed, "Resource lock should be a hover action.");
        Native.Call(typeof(GlassLocalResourceRow), "ShowActions", lockRow);
        var updateLock = (Button)Native.Get(lockRow, "_updateLock")!;
        Click(updateLock);
        Native.Call(typeof(GlassLocalResourceRow), "HideActions", lockRow);
        Native.Check(ResourceUpdateLocks.IsLocked(lockRow.Entry.FullPath) &&
            ((Panel)Native.Get(lockRow, "_chips")!).Children.Count != 0 && actions.Visibility == Visibility.Collapsed,
            "Locked resource lost its persistent badge when the hover actions closed.");
        var icon = (Image)Native.Get(lockRow, "_icon")!;
        var overlay = ((Grid)icon.Parent).Children.OfType<ResourceLockArtwork>().Single();
        Native.Check(overlay.Visibility == Visibility.Visible && !overlay.IsHitTestVisible, "Missing lock over the package thumbnail.");
        Native.Call(typeof(GlassLocalResourceRow), "ShowActions", lockRow);
        Click(updateLock);
        Native.Check(!ResourceUpdateLocks.IsLocked(lockRow.Entry.FullPath), "Unlocking a package failed.");
        Native.Call(typeof(GlassLocalResourceRow), "HideActions", lockRow);
        Native.Check(overlay.Visibility == Visibility.Collapsed, "Unlock kept the icon overlay.");
        controller.ChangeAllSelected(true);
        Click((Button)view.BtnLock!.Element);
        Native.Check(!ResourceUpdateLocks.IsLocked(Path.Combine(folder, middle)), "A folder was locked as an archive.");
        Click((ButtonBase)view.FilterLocked!.Element);
        AssertOrder(view.PanList, newest, oldest);
        Native.Check(controller.SelectedPaths.Count == 2 && view.BtnUnlock!.Visibility == Visibility.Visible,
            "The lock filter lost the batch selection.");
        Click((Button)view.BtnUnlock!.Element);
        AssertOrder(view.PanList);
        Click((ButtonBase)view.FilterAll.Element);
        AssertOrder(view.PanList, newest, middle, oldest);
        AssertSort(sort, "添加时间 · 倒序", 1, controller);
        string descendingGlyph = SortGlyph(sort);
        Select(view.PanList.Children.OfType<GlassLocalResourceRow>().First());
        CheckCompactLayout(page, view, view.PanList);

        SelectSort(page, sort, "添加时间 · 最早在前");
        AssertSort(sort, "添加时间 · 正序", 2, controller);
        Native.Check(SortGlyph(sort) != descendingGlyph, "The resource sort glyph did not change direction.");
        AssertOrder(view.PanList, oldest, middle, newest);
        AssertSelection(view.PanList, controller, Path.Combine(folder, newest));

        controller.ShowResources(folder, folder, InstanceResourceStore.Scan(folder, folder, kind, default));
        AssertSort(sort, "添加时间 · 正序", 2, controller);
        AssertOrder(view.PanList, oldest, middle, newest);
        AssertSelection(view.PanList, controller, Path.Combine(folder, newest));

        Click((ButtonBase)view.FilterFolders.Element);
        AssertOrder(view.PanList, middle);
        Click((ButtonBase)view.FilterAll.Element);
        view.SetSearch("match");
        AssertOrder(view.PanList, oldest, newest);
        SelectSort(page, sort, "添加时间 · 最近在前");
        AssertSort(sort, "添加时间 · 倒序", 1, controller);
        AssertOrder(view.PanList, newest, oldest);
        view.SetSearch("");
        AssertOrder(view.PanList, newest, middle, oldest);
        Native.Check(scanned.Select(entry => entry.Name).SequenceEqual(scanOrder), "Sorting reordered the scanned source catalog.");
    }

    private static void CheckBackupToggle(FormMain owner, string root)
    {
        var instance = BackupResourceChecks.Instance(Path.Combine(root, "backup-ui"));
        string folder = Path.Combine(instance.PathIndie, "saves");
        const string world = "新的世界-A";
        WriteWorld(folder, world, Time(2026), Time(2026));
        WriteWorld(folder, "生存世界", Time(2025), Time(2025));
        using var page = new GlassLocalResourcesPage(owner, InstanceResourceKind.Saves);
        var (controller, view, _) = Parts(page);
        controller.Owner = instance;
        controller.WorldBackupPoints.Add(new JObject {
            ["world"] = world, ["id"] = new string('a', 32), ["created"] = Time(2026),
            ["reason"] = "手动备份", ["archiveBytes"] = 45367013L
        });
        var entries = InstanceResourceStore.Scan(folder, folder, InstanceResourceKind.Saves, default);
        controller.ShowResources(folder, folder, entries);
        GlassPageLayout.Attach(page);
        var rootPanel = new Grid { Background = new SolidColorBrush(Color.FromRgb(51, 53, 68)), Children = { page } };
        var window = new Window { Content = rootPanel, Width = 820, Height = 610, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        void Capture(string name)
        {
            if (Environment.GetEnvironmentVariable("PCLLF_BACKUP_PREVIEW") is { Length: > 0 } dir)
                VisualAssetChecks.Render(rootPanel, Path.Combine(dir, name + ".png"), (int)window.Width, 610);
        }
        try {
            window.Show();
            VisualAssetChecks.Observe(350);
            var host = (StackPanel)view.PanWorlds.Children[0];
            var row = (GlassLocalResourceRow)host.Children[0];
            var group = (GlassWorldBackupGroup)host.Children[1];
            var toggle = row.Children.OfType<GlassGroupToggle>().Single();
            var empty = ((GlassLocalResourceRow)((StackPanel)view.PanWorlds.Children[1]).Children[0])
                .Children.OfType<GlassGroupToggle>().Single();
            Native.Check(Math.Abs(host.ActualHeight - 44) < 1 && AutomationProperties.GetName(toggle).Contains('1') &&
                AutomationProperties.GetName(empty).Contains('0'), "Folded world backups added height or lost their count.");
            Capture("closed");
            Click(toggle);
            VisualAssetChecks.Observe(500);
            Native.Check(group.ActualHeight > 40 && !row.Checked && controller.SelectedPaths.Count == 0,
                "Opening a backup group selected its world or left the contents inaccessible.");
            Capture("open");
            PCLLF.Wpf.Glass.GlassMaterial.SetFallbackColor(rootPanel, GlassTheme.For(true).Main);
            rootPanel.Resources[GlassTheme.ResourceKey] = GlassTheme.For(true);
            rootPanel.Resources["GlassTextBrush"] = Brushes.White;
            rootPanel.Background = new SolidColorBrush(Color.FromRgb(25, 27, 35));
            page.PaletteChanged();
            VisualAssetChecks.Observe(400);
            Capture("dark");
            var backup = GlassFeedbackChecks.Visuals(group).OfType<CheckBox>().First();
            backup.IsChecked = true;
            Click(backup);
            Native.Check(group.SelectedIds.Single() == new string('a', 32) && !row.Checked, "Backup selection leaked into the world row.");
            controller.ClearSelection();
            Native.Check(backup.IsChecked == false && !group.SelectedIds.Any(), "Clearing selection left a backup checked.");
            Click(toggle);
            VisualAssetChecks.Observe(500);
            window.Width = 360;
            rootPanel.Width = 360;
            Native.Call(row.GetType(), "ShowActions", row);
            window.UpdateLayout();
            var tools = (Panel)Native.Get(row, "_tools")!;
            Native.Check(Math.Abs(host.ActualHeight - 44) < 1 && toggle.ActualWidth > 30 &&
                tools.TranslatePoint(new Point(tools.ActualWidth, 0), row).X <= toggle.TranslatePoint(new Point(), row).X + .5,
                "World actions overlap the backup toggle at narrow width.");
            Capture("narrow");
            Click(toggle);
            VisualAssetChecks.Observe(420);
            Capture("narrow-open");
            controller.ShowResources(folder, folder, entries.Where(entry => entry.Name != world));
            Native.Check(toggle.Parent is DockPanel orphan && orphan.Children.OfType<TextBlock>().Any(t => t.Text == world),
                "A world with only backups lost its inline restore entry.");
            controller.ShowResources(folder, folder, entries);
            Native.Check(toggle.Parent is GlassLocalResourceRow restored && restored.Entry.Name == world,
                "Restoring a world did not return its backup toggle to the row.");
            var older = new JObject {
                ["world"] = world.ToLowerInvariant(), ["id"] = new string('b', 32), ["created"] = Time(2024)
            };
            controller.WorldBackupPoints.Insert(0, older);
            controller.WorldBackupPoints.Add(new JObject {
                ["world"] = world, ["id"] = new string('b', 32), ["created"] = Time(2027)
            });
            controller.WorldBackupPoints.Add(new JObject { ["world"] = " " });
            controller.WorldBackupPoints.Add(new JObject());
            controller.ShowResources(folder, folder, entries);
            var points = (List<JObject>)Native.Get(group, "_points")!;
            Native.Check(view.PanWorlds.Children.Count == 2 && points.Count == 2 &&
                ReferenceEquals(points[0], controller.WorldBackupPoints[1]) && ReferenceEquals(points[1], older),
                "Case-insensitive grouping changed the first matching backup, its order or the orphan count.");
            var first = view.PanWorlds.Children[0];
            var backend = (ResourceHost)Native.Get(controller, "Host")!;
            var samePath = backend.SamePath;
            int comparisons = 0;
            backend.SamePath = (left, right) => { comparisons++; return samePath(left, right); };
            try { controller.SearchChanged(); }
            finally { backend.SamePath = samePath; }
            Native.Check(comparisons == 0 && ReferenceEquals(first, view.PanWorlds.Children[0]) &&
                ReferenceEquals(points, Native.Get(group, "_points")),
                "Refreshing unchanged worlds normalized paths again or rebuilt their rows or backup list.");
            controller.FilterChanged(2);
            Native.Check(view.PanWorlds.Children.Count == 0, "Filtering out a world created an orphan backup card.");
            controller.FilterChanged(0);
            controller.WorldBackupPoints.Clear();
            controller.SearchChanged();
            Native.Check(view.PanWorlds.Children.Count == 2 && AutomationProperties.GetName(toggle).Contains('0'),
                "Clearing all backups removed a world or kept stale backup counts.");
            Console.WriteLine("PASS inline world backups: 44 DIP collapsed, empty, expand, narrow actions and orphan round trip.");
        } finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }
    }

    private static void CheckWorldOrdering(FormMain owner, string root)
    {
        string folder = Path.Combine(root, "saves");
        const string newest = "newer-play", oldest = "older-play", unknown = "unknown-play";
        WriteWorld(folder, newest, Time(2020), Time(2018));
        WriteWorld(folder, oldest, Time(2019), Time(2021));
        WriteWorld(folder, unknown, null, Time(2022));
        using var page = new GlassLocalResourcesPage(owner, InstanceResourceKind.Saves);
        var (controller, view, sort) = Parts(page);
        void Reload() => controller.ShowResources(folder, folder, InstanceResourceStore.Scan(folder, folder, InstanceResourceKind.Saves, default));
        Reload();
        Native.Check(controller.Entries.Single(entry => entry.Name == unknown).LastPlayedUtc is null,
            "A world without LastPlayed gained a fabricated play time.");
        AssertSort(sort, "最后游玩 · 倒序", 3, controller);
        AssertOrder(view.PanWorlds, newest, oldest, unknown);
        string descendingGlyph = SortGlyph(sort);
        Select(view.PanWorlds.Children.OfType<StackPanel>()
            .SelectMany(host => host.Children.OfType<GlassLocalResourceRow>())
            .Single(row => row.Entry.Name == newest));
        CheckCompactLayout(page, view, view.PanWorlds);
        SelectSort(page, sort, "最后游玩 · 最早在前");
        AssertSort(sort, "最后游玩 · 正序", 4, controller);
        AssertOrder(view.PanWorlds, oldest, newest, unknown);
        Native.Check(SortGlyph(sort) != descendingGlyph, "The world sort glyph did not change direction.");
        Reload();
        AssertSort(sort, "最后游玩 · 正序", 4, controller);
        AssertOrder(view.PanWorlds, oldest, newest, unknown);
        AssertSelection(view.PanWorlds, controller, Path.Combine(folder, newest));
        SelectSort(page, sort, "最后游玩 · 最近在前");
        AssertOrder(view.PanWorlds, newest, oldest, unknown);
        Native.Check(Directory.GetLastWriteTimeUtc(Path.Combine(folder, newest)) == Time(2018),
            "World sorting rewrote a directory timestamp.");
    }

    private static void CheckScreenshotOrdering(FormMain owner, string root)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "screenshots")).FullName;
        const string newest = "new.png", oldest = "old.png";
        foreach (var (name, year) in new[] { (newest, 2020), (oldest, 2018) }) {
            string file = Path.Combine(folder, name);
            var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 10, 20, 30, 255 }, 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file)) encoder.Save(stream);
            File.SetCreationTimeUtc(file, Time(year));
        }
        using var page = new GlassLocalResourcesPage(owner, InstanceResourceKind.Screenshots);
        var (controller, view, sort) = Parts(page);
        void Reload() => controller.ShowResources(folder, folder, InstanceResourceStore.Scan(folder, folder, InstanceResourceKind.Screenshots, default));
        Reload();
        AssertOrder(view.PanScreenshots, newest, oldest);
        Select(view.PanScreenshots.Children.OfType<GlassResourceScreenshot>().First());
        CheckCompactLayout(page, view, view.PanScreenshots);
        AssertSelection(view.PanScreenshots, controller, Path.Combine(folder, newest));
        SelectSort(page, sort, "添加时间 · 最早在前");
        Reload();
        AssertSort(sort, "添加时间 · 正序", 2, controller);
        AssertOrder(view.PanScreenshots, oldest, newest);
        AssertSelection(view.PanScreenshots, controller, Path.Combine(folder, newest));
    }

    private static (Controller, View, Button) Parts(GlassLocalResourcesPage page)
    {
        // Open the real page, then supply local scan results at the normal render boundary.
        page.Open(loadData: false);
        var controller = (Controller)Native.Get(page, "_controller")!;
        var view = (View)Native.Get(controller, "View")!;
        var sort = view.SortControl as Button ?? throw new InvalidOperationException("The Glass page has no sort button.");
        return (controller, view, sort);
    }

    private static void Click(ButtonBase control)
    {
        Native.Check(control.IsEnabled, "The resource test action is disabled.");
        if (control is Button button) {
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            VisualAssetChecks.Drain();
        } else control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, control));
    }

    private static void SelectSort(GlassLocalResourcesPage page, Button anchor, string label)
    {
        var window = new Window { Content = page, Width = 800, Height = 540, Left = -30000, Top = -30000,
            ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show();
            VisualAssetChecks.Pump(() => anchor.IsLoaded && anchor.IsVisible, "load the resource sort button");
            Click(anchor);
            Popup popup = GlassChoicePopup.Current(anchor) ?? throw new InvalidOperationException("The sort menu did not open.");
            var option = GlassFeedbackChecks.Visuals(popup.Child).OfType<UIElement>()
                .Single(element => AutomationProperties.GetName(element) == label);
            var keyboard = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(option), Environment.TickCount, Key.Enter) {
                RoutedEvent = Keyboard.KeyDownEvent
            };
            option.RaiseEvent(keyboard);
            Native.Check(!popup.IsOpen, "Selecting a sort mode did not close the menu.");
        } finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }
    }

    private static void Select(Panel row)
    {
        var selector = row.Children.OfType<CheckBox>().Single();
        // The click toggles the actual checkbox and runs its selection callback.
        Native.Call(selector.GetType(), "OnClick", selector);
    }

    internal static void CheckFilterIcons(FrameworkElement filters)
    {
        foreach (var filter in ((Panel)filters).Children.OfType<RadioButton>()) {
            Native.Check(filter.Tag is Geometry icon && !icon.Bounds.IsEmpty &&
                filter.ContentTemplate == filter.FindResource("GlassResourceSelectionCommand"),
                "Missing shared resource filter icon for " + filter.Content);
            if (!filter.IsVisible) continue;
            Native.Check(GlassFeedbackChecks.Visuals(filter).OfType<System.Windows.Shapes.Path>().Any(path =>
                    path.Data != null && path.Fill != null && path.ActualWidth > 0) &&
                AutomationProperties.GetName(filter) == filter.Content?.ToString(),
                "Resource filter lost its glyph or live count: " + filter.Content);
        }
    }

    internal static void CheckCompactLayout(GlassLocalResourcesPage page, View view, Panel rows)
    {
        var window = new Window { Content = page, Width = 360, Height = 420, Left = -30000, Top = -30000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            GlassPageLayout.Attach(page);
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            CheckFilterIcons(view.PanFilter);
            var rowElements = GlassFeedbackChecks.Visuals(rows).OfType<FrameworkElement>()
                .Where(element => element is GlassLocalResourceRow or GlassResourceScreenshot).Distinct().ToArray();
            Native.Check(rowElements.Length > 0 && rowElements.All(row => Math.Abs(row.ActualHeight - 44) < 1),
                "A native resource row did not match the 44 DIP mod row height at narrow width.");
            Native.Check(ReferenceEquals(Native.Get(page, "_resourceRows"), rows), "The entrance targets the wrong list.");
            var entrance = (GlassResourceEntrance)Native.Get(page, "_entrance")!;
            var firstRow = rows.Children[0];
            entrance.Play(rows.Children);
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation)
                Native.Check(firstRow.Opacity == 0, "The first resource was not primed before rendering.");
            entrance.Stop();
            Native.Check(firstRow.Opacity == 1, "The resource entrance left a hidden row after cancellation.");

            if (rows == view.PanScreenshots)
            {
                var first = rowElements[0];
                var second = rowElements[1];
                Point position = second.TranslatePoint(new Point(), first);
                Native.Check(Math.Abs(position.X) < .5 && Math.Abs(position.Y - 44) < 1,
                    "The compact screenshot rows were not stacked in a single column.");
                VisualAssetChecks.Pump(() => GlassFeedbackChecks.Visuals(first).OfType<Image>().Any(image => image.Source is not null),
                    "load the compact screenshot thumbnail inside the viewport");
            }

            foreach (var row in rowElements.OfType<GlassLocalResourceRow>())
            {
                var description = (TextBlock)Native.Get(row, "_description")!;
                var body = (Button)Native.Get(row, "_select")!;
                double width = description.ActualWidth;
                Native.Call(typeof(GlassLocalResourceRow), "ShowActions", row);
                window.UpdateLayout();
                var tools = (Panel)Native.Get(row, "_tools")!;
                Native.Check(tools.IsVisible && tools.ActualWidth > 0 && Math.Abs(row.ActualHeight - 44) < 1 &&
                    Math.Abs(description.ActualWidth - width) < 1 && description.TextWrapping == TextWrapping.NoWrap &&
                    body.ToolTip is string tooltip && tooltip.Contains(row.Entry.Description ?? ""),
                    "Hovering a resource row moved its text or lost its single-line layout and full description.");
                Native.Call(typeof(GlassLocalResourceRow), "HideActions", row);
            }

            var toolbar = (Panel)view.PanManageButtons.Children[0];
            var buttons = toolbar.Children.OfType<Button>().Where(button => button.IsVisible).ToArray();
            double top = buttons[0].TranslatePoint(new Point(), toolbar).Y;
            Native.Check(buttons.Length >= 3 && buttons.All(button =>
                Math.Abs(button.TranslatePoint(new Point(), toolbar).Y - top) < .5 &&
                button.TranslatePoint(new Point(button.ActualWidth, 0), toolbar).X <= toolbar.ActualWidth + .5 &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) && button.ToolTip is string),
                "The narrow instance resource toolbar lost commands or wrapped off its single row.");
            var dock = (GlassSelectionDock)view.CardSelect;
            Native.Check(dock.KeepSingleRow && (!dock.IsVisible || dock.ActualHeight is >= 38 and <= 50),
                "The instance resource selection dock wrapped after selecting an item.");
        }
        finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }
    }

    private static void AssertSort(Button sort, string text, int mode, Controller controller) =>
        Native.Check(controller.SortMode == mode && AutomationProperties.GetName(sort) == text &&
            ((StackPanel)sort.Content).Children.OfType<TextBlock>().Single().Text == text,
            "The native resource sort action and controller disagree about the current sort.");

    private static string SortGlyph(Button sort) =>
        ((StackPanel)sort.Content).Children.OfType<System.Windows.Shapes.Path>().Single().Data.ToString();

    private static IEnumerable<(InstanceResourceEntry Entry, bool Selected)> Rows(Panel panel)
    {
        foreach (var child in panel.Children) {
            if (child is GlassLocalResourceRow row) yield return (row.Entry, row.Checked);
            else if (child is GlassResourceScreenshot screenshot) yield return (screenshot.Entry, screenshot.Checked);
            else if (child is Panel host)
                foreach (var nested in Rows(host)) yield return nested;
        }
    }

    private static void AssertOrder(Panel panel, params string[] expected)
    {
        var actual = Rows(panel).Select(row => row.Entry.Name).ToArray();
        Native.Check(actual.SequenceEqual(expected),
            $"Expected resource order [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");
    }

    private static void AssertSelection(Panel panel, Controller controller, string path) =>
        Native.Check(controller.SelectedPaths.SetEquals([path]) &&
            Rows(panel).Where(row => row.Selected).Select(row => row.Entry.FullPath).SequenceEqual([path], StringComparer.OrdinalIgnoreCase),
            "Sorting or reloading lost the resource selected by path.");

    private static DateTime Time(int year) => new(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static void WriteWorld(string root, string name, DateTime? lastPlayed, DateTime modified)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        using (var output = File.Create(Path.Combine(folder, "level.dat")))
        using (var zip = new GZipStream(output, CompressionMode.Compress)) {
            WorldChecks.Header(zip, 10, "");
            WorldChecks.Header(zip, 10, "Data");
            WorldChecks.Text(zip, "LevelName", name);
            if (lastPlayed is DateTime date) WorldChecks.Number(zip, 4, "LastPlayed", new DateTimeOffset(date).ToUnixTimeMilliseconds());
            zip.WriteByte(0);
            zip.WriteByte(0);
        }
        Directory.SetLastWriteTimeUtc(folder, modified);
    }
}
