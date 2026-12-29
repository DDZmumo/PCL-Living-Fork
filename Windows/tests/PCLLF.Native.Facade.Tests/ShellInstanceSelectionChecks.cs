extern alias classic;
using System.Runtime.CompilerServices;
using PCL;
using PCLCS;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Instance = PCL.ModMinecraft.McInstance;
using Card = PCL.ModMinecraft.McInstanceCardType;
using FolderRules = PCLCS.FolderSelectionPageController<PCL.ModMinecraft.McFolder, PCL.ModMinecraft.McFolder.Types,
    PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstance.McInstanceState, PCL.ModMinecraft.McInstanceCardType>;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellInstanceSelectionChecks {
    internal static void Run(FixtureEnvironment environment) {
        string folder = Path.Combine(environment.Data, "shell-selected-instance");
        foreach (string name in new[] { "1.20.1", "1.21.1" }) {
            string instance = Path.Combine(folder, "versions", name);
            Directory.CreateDirectory(Path.Combine(instance, "PCL"));
            File.WriteAllText(Path.Combine(instance, name + ".json"),
                $$"""{"id":"{{name}}","type":"release","mainClass":"fixture.Main","libraries":[]}""");
            File.WriteAllText(Path.Combine(instance, "PCL", "Setup.ini"), $"VersionVanillaName:{name}\n");
        }

        var runtime = LauncherApplicationServices.SelectionOwner.Runtime;
        string? previousFolder = runtime.FolderCache;
        bool previousPackMode = Settings.Get<bool>("LivingModpackMode");
        string ini = Path.Combine(folder, "PCL.ini");
        try {
            Native.Cache("LivingModpackMode", false);
            runtime.FolderCache = folder + Path.DirectorySeparatorChar;
            var classicPage = RuntimeHelpers.GetUninitializedObject(typeof(classic::PCL.PageLaunchLeft));
            var classicHost = Native.Call(classicPage.GetType(), "CreateHost", classicPage)!;
            var readClassic = (Func<string, string>)Native.Get(classicHost, "ReadIniVersion")!;
            ModBase.WriteIni(ini, "Version", "1.20.1");
            Native.Check(LauncherStartupSelection.Resolve(checkStartupPack: false)?.Name == "1.20.1" &&
                readClassic(ini) == "1.20.1", "Both startup entry points should open the first selected instance.");

            classic::PCL.ModBase.WriteIni(ini, "Version", "1.21.1");
            Native.Check(LauncherStartupSelection.Resolve(checkStartupPack: false)?.Name == "1.21.1",
                "The modern launcher restored its old selection after writing a different instance from classic.");

            ModBase.WriteIni(ini, "Version", "1.20.1");
            Native.Check(readClassic(ini) == "1.20.1", "Classic restored an old selection after a modern change.");
            CheckLayout(environment);
            environment.AssertNoForbiddenIo();
        } finally {
            runtime.FolderCache = previousFolder;
            Native.Cache("LivingModpackMode", previousPackMode);
            ModBase.IniClearCache(ini);
            classic::PCL.ModBase.IniClearCache(ini);
        }
    }

    private static void CheckAddedFolder(GlassInstanceSelectionPage page, string game) {
        var runtime = LauncherApplicationServices.SelectionOwner.Runtime;
        var groups = (StackPanel)Native.Get(page, "_groups")!;
        Native.Check(groups.Children.Count > 0, "Missing old folder rows.");
        string? previous = runtime.FolderCache;
        string saved = "";
        int refreshes = 0;
        var host = new FolderSelectionPageHost<ModMinecraft.McFolder, Instance> {
            ModpackEnabled = () => false, Permission = _ => true, RunThread = work => work(), UiWait = work => work(),
            SelectedFolder = () => runtime.FolderCache!, SetSelectedFolder = path => runtime.FolderCache = path,
            ReadFolders = () => saved, WriteFolders = value => saved = value,
            RefreshFolders = () => { }, Hint = (_, _) => { },
            RefreshInstances = force => { refreshes++; LauncherGameFolders.RefreshInstances(force); }
        };
        Native.Set(page, "_loadData", true);
        try {
            foreach (string name in new[] { "empty-B", "empty-C" }) {
                string folder = Directory.CreateDirectory(Path.Combine(game, name)).FullName;
                FolderRules.AddFolder(folder, name, true, host);
                var loader = ModMinecraft.McInstanceListLoader;
                Native.Check(MeloongCore.PathUtils.IsSame(loader.Input, folder), "Adding a folder did not start its instance scan.");
                VisualAssetChecks.Pump(() => loader.State == ModBase.LoadState.Finished && groups.Children.Count == 0 &&
                    ((FrameworkElement)((StackPanel)Native.Get(page, "_empty")!).Parent).IsVisible, "Refresh to the empty folder.");
                Native.Check(ModMinecraft.McInstanceList.Count == 0 && runtime.Instance is null,
                    "New folder retained the old instance list or selection.");
                FolderRules.AddFolder(folder, name, true, host);
            }
            Native.Check(refreshes == 2, "Duplicate folder registration reloaded the instance list.");
            Console.WriteLine("PASS #172: populated folder to two empty roots without versions directories, no stale rows or selection.");
        } finally {
            Native.Set(page, "_loadData", false);
            runtime.FolderCache = previous;
        }
    }

    private static void CheckLayout(FixtureEnvironment environment) {
        using var scope = new FileTaskScope(environment);
        var old = ModMinecraft.McInstanceList;
        var runtime = LauncherApplicationServices.SelectionOwner.Runtime;
        var selected = runtime.Instance;
        string game = Path.Combine(scope.Root, "instance-layout");
        Directory.CreateDirectory(game);
        scope.SelectMinecraft(game);
        Instance Make(string name, string version, string icon, string info, ModLoaders loader = ModLoaders.None) {
            string path = Path.Combine(game, "versions", name);
            Directory.CreateDirectory(path);
            var item = new Instance(path) {
                Version = new McVersion(version, true), State = Instance.McInstanceState.Original,
                IsLoaded = true, Info = info, Logo = $"pack://application:,,,/images/Blocks/{icon}.png"
            };
            if (loader != ModLoaders.None) item.Version.ModLoaderVersions[loader] = "1.0";
            return item;
        }
        using var page = new GlassInstanceSelectionPage(FileTaskShell.Install());
        var root = new Grid { Children = { page }, Background = new SolidColorBrush(Color.FromRgb(229,234,243)) };
        var window = new Window { Content = root, Width = 940, Height = 740, Top = -30000, Left = -30000,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        try {
            var a = Make("Fabulously Optimized", "1.21.11", "Grass", "生存主世界", ModLoaders.Fabric);
            var b = Make("Create · 机械动力", "1.20.1", "Anvil", "与朋友联机", ModLoaders.Forge);
            var c = Make("All the Mods 10 - 测试副本 - 一段很长的实例名称", "1.21.1", "NeoForge", "测试环境", ModLoaders.NeoForge);
            var d = Make("原版生存", "1.21.4", "Grass", "正式版 1.21.4");
            var e = Make("Sky Factory", "1.12.2", "CommandBlock", "空岛生存", ModLoaders.Forge);
            var f = Make("方块实验室", "1.21.5", "Grass", "正式版 1.21.5");
            e.Version.OptiFine = "HD_U_G5";
            runtime.Instance = a;
            a.IsStar = b.IsStar = true;
            ModMinecraft.McInstanceList = new() { [Card.Star] = [a, b], [Card.API] = [c, e], [Card.OriginalLike] = [d, f] };
            page.Open(false);
            page.RenderInstances();
            bool depthSeen = false;
            void ObserveColumns(object? sender, EventArgs args) {
                if (depthSeen) return;
                var pair = Descendants(root).OfType<Grid>().Where(g => g.Tag is Instance).Take(2).ToArray();
                depthSeen = pair.Length == 2 && pair[0].Opacity > pair[1].Opacity && pair[0].Opacity < 1 &&
                    pair[0].RenderTransform.Value.M11 < 1;
            }
            CompositionTarget.Rendering += ObserveColumns;
            window.Show();
            try { VisualAssetChecks.Observe(550); }
            finally { CompositionTarget.Rendering -= ObserveColumns; }
            Native.Check(!PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation || depthSeen, "Instance columns did not stagger with depth.");
            var rows = Descendants(root).OfType<Grid>().Where(g => g.Tag is Instance).ToArray();
            Native.Check(rows.Length == 6, $"Expected 6 instance rows, found {rows.Length}.");
            Point Position(int i) => rows[i].TranslatePoint(new Point(), page);
            Native.Check(Position(1).X > Position(0).X + 250 && Math.Abs(Position(0).Y - Position(1).Y) < 1, "Wide chooser did not use cards.");
            void Capture(string name, int width) {
                if (Environment.GetEnvironmentVariable("PCLLF_SELECTION_PREVIEW") is { Length: > 0 } dir)
                    VisualAssetChecks.Render(root, Path.Combine(dir, name + ".png"), width, 720);
            }
            Capture("cards", 940);
            var chipLabels = Descendants(rows[3]).OfType<TextBlock>().Select(label => label.Text).ToArray();
            Native.Check(new[] { "1.12.2", "Forge", "OptiFine" }.All(chipLabels.Contains), "Component chips are missing.");
            var chips = Descendants(rows[3]).OfType<WrapPanel>().Single().Children.OfType<Border>().ToArray();
            Native.Check(chips.Length == 3 && chips.All(chip => chip.CornerRadius == new CornerRadius(6) &&
                chip.ActualHeight >= 22), "Component badges have inconsistent shape or size.");
            var search = (TextBox)Native.Get(page, "_query")!;
            Native.Check(Math.Abs(search.ActualHeight - ((FrameworkElement)search.Parent).ActualHeight) < .1,
                "The frosted search backdrop shows above and below the input.");
            search.Text = "1.21.11 fabric";
            window.UpdateLayout();
            Native.Check(rows.Count(row => row.IsVisible) == 1 && rows[0].IsVisible, "Version + loader search returned unrelated instances.");
            search.Text = "not-in-the-list";
            Native.Check(((TextBlock)Native.Get(page, "_noMatch")!).IsVisible, "Missing empty search feedback.");
            search.Clear();
            ((Button)Native.Get(page, "_list")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            VisualAssetChecks.Observe(580);
            Native.Check(Position(1).Y > Position(0).Y && rows[0].ActualHeight < 90, "List toggle did not compact the rows.");
            Capture("compact", 940);
            ((Button)Native.Get(page, "_tiles")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Width = root.Width = 446;
            window.UpdateLayout();
            VisualAssetChecks.Observe(580);
            Native.Check(Position(1).Y > Position(0).Y && rows[0].ActualWidth < 446, "Narrow chooser failed to reflow.");
            Capture("narrow", 446);
            PCLLF.Wpf.Glass.GlassMaterial.SetFallbackColor(root, Color.FromRgb(42, 45, 52));
            root.Resources["GlassTextBrush"] = Brushes.White;
            root.Background = new SolidColorBrush(Color.FromRgb(25, 27, 35));
            page.RefreshPalette();
            root.Width = window.Width = 740;
            VisualAssetChecks.Observe(580);
            Capture("dark", 740);
            search.Text = "OptiFine";
            VisualAssetChecks.Observe(550);
            Native.Check(rows[3].IsVisible && rows.Count(row => row.IsVisible) == 1, "OptiFine search lost its instance.");
            search.Clear();
            VisualAssetChecks.Observe(550);
            Native.Check(rows.All(row => row.IsVisible && row.ActualHeight > 0), "Clearing the search failed to restore all cards.");
            b.Logo = "pack://application:,,,/images/Blocks/MissingSelectionIcon.png";
            page.RenderInstances();
            window.UpdateLayout();
            Native.Check(Descendants(root).OfType<Grid>().Count(g => g.Tag is Instance) == 6,
                "One missing icon interrupted the remaining groups.");

            var copy1 = Make(a.Name + " - 测试1", "1.21.11", "Grass", "测试副本 · 来自 " + a.Name, ModLoaders.Fabric);
            var copy2 = Make(a.Name + " - 测试", "1.21.11", "Grass", "光影测试", ModLoaders.Fabric);
            foreach (var copy in new[] { copy1, copy2 }) {
                var location = Directory.CreateDirectory(Path.Combine(copy.PathVersion, "PCL"));
                File.WriteAllText(Path.Combine(location.FullName, "CloneOrigin.json"),
                    System.Text.Json.JsonSerializer.Serialize(new { schema = 1, sourceVersionFolder = a.PathVersion }));
            }
            runtime.Instance = copy1;
            a.IsStar = false;
            ModMinecraft.McInstanceList = new() { [Card.API] = [a, copy1, copy2, e, c], [Card.OriginalLike] = [d, f] };
            page.RenderInstances();
            VisualAssetChecks.Observe(650);
            Grid Row(Instance item) => Descendants(root).OfType<Grid>().Single(g => ReferenceEquals(g.Tag, item));
            void CheckIndent() {
                var parent = (Border)Native.Get(Row(a), "_surface")!;
                double left = parent.TranslatePoint(new Point(), page).X;
                foreach (var copy in new[] { copy1, copy2 }) {
                    var row = Row(copy);
                    var surface = (Border)Native.Get(row, "_surface")!;
                    double indent = surface.TranslatePoint(new Point(), page).X - left;
                    var branch = row.Children.OfType<System.Windows.Shapes.Path>().Single();
                    Native.Check(indent >= 20 && Math.Abs(indent + surface.ActualWidth - parent.ActualWidth) <= 1 &&
                        branch.TranslatePoint(new Point(branch.ActualWidth, 0), page).X < left + indent,
                        "Clone arrow should sit in a separate gutter and right edges should align.");
                }
            }
            var source = Row(a);
            var first = Row(copy1);
            var second = Row(copy2);
            var neighbor = Row(e);
            Point neighborPosition = neighbor.TranslatePoint(new Point(), page);
            var toggle = Descendants(source).OfType<Button>().Single(btn => btn.ToolTip is string s && s.Contains("测试副本"));
            Native.Check(first.IsVisible && second.IsVisible && source.ActualWidth < 370 && first.ActualHeight < 90,
                "Selected clone was not expanded inside its source column.");
            Native.Check(!Descendants(first).OfType<TextBlock>().Any(t => t.Text.Contains("来自") || t.Text.Contains("来源：")) &&
                Descendants(second).OfType<TextBlock>().Any(t => t.Text == "光影测试"), "Duplicated origin or lost custom clone note.");
            CheckIndent();
            Capture("copies", 740);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Observe(650);
            Native.Check(!first.IsVisible && !second.IsVisible && source.IsVisible, "Source toggle did not hide the copies.");
            Native.Check(neighbor.TranslatePoint(new Point(), page) == neighborPosition,
                "Folding a clone moved an unrelated instance in another column.");
            Capture("folded", 740);
            search.Text = "光影测试";
            VisualAssetChecks.Observe(650);
            Native.Check(source.IsVisible && second.IsVisible && !first.IsVisible && toggle.ToolTip is "收起测试副本（1）",
                "Clone search did not keep the parent in context or count matching copies.");
            Capture("filtered", 740);
            search.Clear();
            VisualAssetChecks.Observe(650);
            Native.Check(!first.IsVisible && !second.IsVisible, "Clearing search lost the previous fold state.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            root.Width = window.Width = 610;
            VisualAssetChecks.Observe(650);
            Capture("copies-narrow", 610);
            Native.Check(new[] { source, first, second }.All(row => Descendants(row).OfType<WrapPanel>().Single().ActualHeight < 32),
                "The copies button or row commands displaced the Fabric chip.");
            ((Button)Native.Get(page, "_list")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            root.Width = window.Width = 940;
            VisualAssetChecks.Observe(650);
            CheckIndent();
            Capture("copies-list", 940);
            Native.Check(first.IsVisible && first.ActualWidth > 800 && first.ActualHeight < 75,
                "List view did not preserve the expanded compact clone row.");
            ((Button)Native.Get(page, "_tiles")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var one = Make("26.3.1", "26.3", "Grass", "", ModLoaders.Fabric);
            var two = Make("26.3-Forge_66.1.9", "26.3", "Anvil", "", ModLoaders.Forge);
            var three = Make("1.21.11-Fabric 0.20.1", "1.21.11", "Grass", "", ModLoaders.Fabric);
            var four = Make("1.20.1-Fabric 0.20.1", "1.20.1", "Grass", "", ModLoaders.Fabric);
            var five = Make("风暴来人（新）", "1.20.1", "Anvil", "", ModLoaders.Forge);
            runtime.Instance = one;
            ModMinecraft.McInstanceList = new() { [Card.API] = [one, two, a, copy1, copy2, three, four, five] };
            page.RenderInstances();
            VisualAssetChecks.Observe(550);
            foreach (int width in new[] { 894, 920, 990, 1060 }) {
                root.Width = window.Width = width;
                window.UpdateLayout();
                var parent = Row(a);
                var chip = Descendants(parent).OfType<WrapPanel>().Single().Children.OfType<Border>().First();
                var action = Descendants(parent).OfType<Button>().Single(btn => btn.ToolTip is string s && s.Contains("测试副本"));
                var copiesChip = (Border)action.Content;
                double topDelta = chip.TranslatePoint(new Point(), parent).Y - copiesChip.TranslatePoint(new Point(), parent).Y;
                Native.Check(action.ActualHeight >= 30 && chip.CornerRadius == copiesChip.CornerRadius &&
                    Math.Abs(chip.ActualHeight - copiesChip.ActualHeight) < .5 && Math.Abs(topDelta) <= 1,
                    $"Clone badge differs at {width}: heights {chip.ActualHeight}/{copiesChip.ActualHeight}, delta {topDelta}.");
                Native.Check(parent.TranslatePoint(new Point(), page).X > 550 &&
                    Math.Abs(parent.ActualHeight - Row(one).ActualHeight) < 1 &&
                    Math.Abs(Row(three).TranslatePoint(new Point(), page).Y - Row(five).TranslatePoint(new Point(), page).Y) < 1,
                    $"Three-column source card changed height or offset at {width}.");
                if (width == 920) {
                    Capture("three-columns", width);
                    action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    VisualAssetChecks.Observe(650);
                    CheckIndent();
                    Capture("copies-three", width);
                    action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    VisualAssetChecks.Observe(650);
                }
            }
            runtime.Instance = d;
            ModMinecraft.McInstanceList = new() { [Card.OriginalLike] = [d, f], [Card.Rubbish] = [one, two], [Card.Error] = [c] };
            page.RenderInstances();
            VisualAssetChecks.Observe(550);
            var folded = Descendants(root).OfType<Expander>().Where(group => !group.IsExpanded).ToArray();
            Native.Check(folded.Length == 2, "Expected two collapsed groups.");
            foreach (var group in folded) {
                var panel = (Border)group.Parent;
                var header = (DockPanel)group.Header;
                var arrow = (FrameworkElement)group.Template.FindName("HeaderToggle", group);
                foreach (var element in header.Children.Cast<FrameworkElement>().Append(arrow)) {
                    double center = element.TranslatePoint(new Point(0, element.ActualHeight / 2), panel).Y;
                    Native.Check(Math.Abs(center - panel.ActualHeight / 2) <= 1,
                        $"Collapsed header is not vertically centered: {center} vs {panel.ActualHeight / 2}.");
                }
            }
            Capture("group-centers", 1060);
            CheckAddedFolder(page, game);
            var originalLoader = Native.Get(page, "_instanceLoader")!;
            try {
                var busy = new ModLoader.LoaderTask<string, int>("Fixture", _ => { }) { State = ModBase.LoadState.Loading };
                Native.Set(page, "_instanceLoader", busy);
                Native.Set(page, "_loadData", true);
                Native.Call(page.GetType(), "Regenerate", page);
                window.UpdateLayout();
                var plate = (PCLLF.Wpf.Glass.GlassSurface)Native.Get(page, "_status")!;
                Native.Check(plate.IsVisible && plate.BlurRadius > 0 && plate.ActualWidth > 130 &&
                    plate.ActualWidth < 520 && plate.ActualHeight > 72, "Missing compact instance loading backdrop.");
                Capture("instance-loading", 1060);
            } finally {
                Native.Set(page, "_instanceLoader", originalLoader);
                Native.Set(page, "_loadData", false);
            }
        } finally {
            window.Content = null;
            window.Close();
            runtime.Instance = selected;
            ModMinecraft.McInstanceList = old;
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root) {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i) {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }
    }
}
