extern alias classic;
using System.Collections;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Wpf.Motion;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

internal static partial class ModFavoriteChecks {
    internal static void ResourceEntrance(FixtureEnvironment environment) {
        using var scope = new Scope(environment);
        using var page = new GlassResourceBrowserPage(null!, null);
        var rows = (StackPanel)Native.Get(page, "_rows")!;
        var window = new Window { Content = page, Width = 840, Height = 780,
            Left = -26000, Top = -26000, ShowActivated = false, ShowInTaskbar = false };
        bool suppressed = MotionPreferences.Suppressed;
        int pageSize = Settings.Get<int>(LauncherResourceBrowser.PageSizeSetting);
        int samples = 0, batches = 0, previous = 0;
        var starts = Enumerable.Repeat(-1, 9).ToArray();
        string? error = null;
        void Sample(object? sender, EventArgs args) {
            if (rows.Children.Count < starts.Length) return;
            samples++;
            int realized = 0;
            double above = 1;
            for (int i = 0; i < starts.Length; i++) {
                var slot = (Grid)rows.Children[i];
                if (slot.Children[0] is GlassResourceProjectRow) realized++;
                double opacity = slot.IsVisible ? slot.Opacity : 0;
                if (opacity > above + .001) error ??= $"Frame {samples}, row {i + 1} overtook its predecessor ({opacity:F3} > {above:F3}).";
                if (opacity > .001 && starts[i] < 0) starts[i] = samples;
                above = opacity;
            }
            if (realized > previous) batches++;
            previous = realized;
        }
        try {
            MotionPreferences.Suppressed = false;
            Native.Cache(LauncherResourceBrowser.PageSizeSetting, 15);
            for (int i = 0; i < 20; i++) {
                var favorite = ResourceFavorite.FromMetadata(Project("Order" + i).ToJson(), DateTime.UtcNow);
                Native.Check(scope.Store.TryToggle(favorite, out bool saved, out _) && saved, "Cannot seed animation fixture.");
            }
            window.Show();
            CompositionTarget.Rendering += Sample;
            page.Open(null, null);
            Wait(() => rows.Children.Count >= starts.Length && rows.Children.Cast<Grid>().Take(starts.Length)
                .All(slot => slot.Children[0] is GlassResourceProjectRow && slot.IsVisible && slot.Opacity == 1) && samples > 0);
            CompositionTarget.Rendering -= Sample;
            if (MotionPreferences.AllowsAnimation) {
                Native.Check(error is null, error ?? "");
                Native.Check(starts[4] > starts[2] && starts[8] > starts[6] && starts[0] > 0,
                    "The browser lost the stagger between dispatcher batches: " + string.Join(",", starts));
            }
            Console.WriteLine($"Browser frames={samples}, observed batches={batches}, starts={string.Join(",", starts)}");

            var first = (Grid)rows.Children[0];
            var content = first.Children[0];
            page.Reload();
            Wait(() => Native.Get(page, "_readingFavorites") is false);
            Native.Check(rows.Children[0] == first && first.Children[0] == content,
                "An unchanged disk snapshot recreated the visible favorite controls.");
            // Reverse an exit while the original page is still on screen.
            var current = Native.Get(page, "_displayed")!;
            Native.Call(page.GetType(), "ChangePage", page, 1);
            if (MotionPreferences.AllowsAnimation) Native.Check(!rows.IsHitTestVisible, "Expected an in-flight page exit.");
            Native.Call(page.GetType(), "Present", page, current);
            Wait(() => rows.IsHitTestVisible && rows.Opacity > .999);

            var local = new GlassResourceEntrance(page.Scroll);
            var items = Enumerable.Range(0, 1000).Select(_ => new Border { Opacity = .8 }).ToArray();
            local.Play(items);
            int animated = items.Count(row => row.Opacity == 0);
            if (MotionPreferences.AllowsAnimation)
                Native.Check(animated > 4 && animated < 24, $"Unexpected compact list animation count: {animated}.");
            page.Scroll.ScrollToBottom();
            window.UpdateLayout();
            Wait(() => page.Scroll.VerticalOffset > 0);
            Native.Check(items.All(row => row.Opacity == .8 && row.RenderTransform.Value.IsIdentity),
                "Scrolling did not restore all active compact rows.");
            MotionPreferences.Suppressed = true;
            local.Play(items);
            Native.Check(items.All(row => row.Opacity == .8), "Reduced motion hid rows.");
            Console.WriteLine($"PASS ordered browser entrance, {animated}/1000 compact rows animated, scroll cancellation and reduced motion.");
        } finally {
            CompositionTarget.Rendering -= Sample;
            MotionPreferences.Suppressed = suppressed;
            Native.Cache(LauncherResourceBrowser.PageSizeSetting, pageSize);
            page.Leave();
            window.Close();
        }
    }

    private static bool HasStatistics(GlassResourceProjectRow row) {
        var content = row.Children.OfType<Button>().Select(button => button.Content).OfType<Grid>().Single();
        var labels = content.Children.OfType<StackPanel>().Single(panel => Grid.GetColumn(panel) == 1);
        var metadata = labels.Children.OfType<TextBlock>().Last();
        Native.Check(metadata.Text.Contains(row.Project.Platform.ToString()), "Resource source label was lost.");
        return content.Children.OfType<StackPanel>().Any(panel => Grid.GetColumn(panel) == 2);
    }

    private static void CheckListStatistics(ResourceProject project, GlassResourceBrowserPage page) {
        var palette = new GlassPageResources(page);
        var name = palette.Text("DeceasedCraft - Urban Zombie Apocalypse");
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        string[] tags = ["多人", "冒险", "轻量", "性能优化", "魔法", "科技"];
        var panel = new ProjectTitlePanel(name, tags, palette);
        var more = (Border)panel.Children[panel.Children.Count - 1];
        foreach (double width in new double[] { 800, 365, 200, 82, 33, 380, 800 }) {
            panel.Measure(new Size(width, 24));
            panel.Arrange(new Rect(0, 0, width, 24));
            panel.UpdateLayout();
            var visible = panel.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).ToArray();
            double right = 0;
            foreach (var element in visible) {
                var bounds = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(element);
                Native.Check(bounds.Left >= right - .01 && bounds.Right <= width + .01, "Overlapping project tags at " + width);
                right = bounds.Right;
            }
            Native.Check(width == 800 ? visible.Length == tags.Length + 1 && more.Visibility == Visibility.Hidden :
                width < 40 ? visible.Length == 1 : more.Visibility == Visibility.Visible &&
                tags.All(tag => more.ToolTip.ToString()!.Contains(tag)), "Incorrect tag overflow at " + width);
        }
        Console.WriteLine("PASS resource labels: whole badges, overflow tooltip and width recovery.");
        Native.Check(HasStatistics(new GlassResourceProjectRow(project, new GlassPageResources(page), true, true, () => { })),
            "Online search rows lost their download statistics.");
        var filtered = new ResourceSearcher.SearchRequest(ResourceTypes.Mod, new(), 15) { GameVersion = "1.20.1" };
        var preview = new GlassResourceProjectRow(project, palette, false, true, null, search: filtered);
        string pending = LauncherText.Get("兼容性待确认");
        Native.Check(RowMetadataText(preview) == pending + " · Modrinth", "Preview claimed project-wide loader support.");
        void Resolve(object request) =>
            ((TaskCompletionSource<IReadOnlyDictionary<string, string>>)Native.Get(request, "labels")!)
                .SetResult(new Dictionary<string, string> { [project.Id!] = "Fabric / Quilt" });
        Resolve(filtered);
        Wait(() => RowMetadataText(preview) == "Fabric / Quilt · Modrinth");
        var resources = Application.Current.Resources;
        try {
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var item = new classic::PCL.ResourceProject(project.ToJson());
            var online = item.ToResourceItem(true, true).Init();
            Native.Check(online.LabDownload.Parent is Grid && online.LabTime.Parent is Grid,
                "Classic online search rows lost their download statistics.");
            var search = new classic::PCL.ResourceSearcher.SearchRequest(ResourceTypes.Mod, new(), 15) { GameVersion = "1.20.1" };
            var result = item.ToResourceItem(false, true, Search: search).Init();
            Native.Check(result.LabVersion.Text == pending, "Classic search claimed project-wide loader support.");
            Resolve(search);
            Wait(() => result.LabVersion.Text == "Fabric / Quilt");
            Native.Check(item.ToResourceItem(false, true).Init().LabVersion.Text != "Fabric / Quilt",
                "Classic search label leaked to the unfiltered project.");
            foreach (bool showVersion in new[] { true, false }) {
                var saved = item.ToResourceItem(showVersion, showVersion, ShowStatistics: false).Init();
                Native.Check(saved.LabDownload.Parent is null && saved.LabTime.Parent is null &&
                    saved.PathDownload.Parent is null && saved.PathTime.Parent is null &&
                    saved.LabSource.Text == item.Platform.ToString() && saved.LabSource.Parent is Grid &&
                    (saved.LabVersion.Parent is not null) == showVersion, "Classic favorite metadata layout is incorrect.");
            }
        } finally { Application.Current.Resources = resources; }
    }

    internal static void BrowseManyFavorites(FixtureEnvironment environment) {
        using (var scope = new Scope(environment)) {
            // This scroll test needs all 24 fixtures on one page, regardless of the user default.
            int pageSize = Settings.Get<int>(LauncherResourceBrowser.PageSizeSetting);
            Native.Cache(LauncherResourceBrowser.PageSizeSetting, 30);
            using var page = new GlassResourceBrowserPage(null!, null);
            var window = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false,
                Width = 620, Height = 380, Left = -26000, Top = -26000 };
            var projects = Enumerable.Range(0, 24).Select(index => index % 2 == 0
                ? Project("Bulk" + index) : Project((100 + index).ToString(), platform: ResourcePlatforms.CurseForge)).ToArray();
            var rows = (StackPanel)Native.Get(page, "_rows")!;
            var viewportTimer = (System.Windows.Threading.DispatcherTimer)Native.Get(page, "_viewportTimer")!;
            try {
                window.Show();
                page.Open(null, null);
                foreach (var project in projects) ResourceFavorites.Toggle(project);
                Wait(() => Pending == 0 && rows.Children.Count == scope.Store.Snapshot.Count && rows.Children.Count >= projects.Length &&
                    page.Scroll.ViewportHeight > 0);
                Native.Check(projects.All(ResourceFavorites.IsFavorite), "Rapid favorites were lost before the view read them.");
                CheckListStatistics(projects[0], page);

                var realized = new HashSet<string>(StringComparer.Ordinal);
                double step = Math.Max(1, page.Scroll.ViewportHeight / 2);
                for (double offset = 0; ; offset += step) {
                    double position = Math.Min(offset, page.Scroll.ScrollableHeight);
                    page.Scroll.ScrollToVerticalOffset(position);
                    Wait(() => Math.Abs(page.Scroll.VerticalOffset - position) < 1 && !viewportTimer.IsEnabled);
                    foreach (var slot in rows.Children.OfType<Grid>())
                        if (slot.Children[0] is GlassResourceProjectRow row) {
                            Native.Check(!HasStatistics(row), "A saved project displayed stale download statistics.");
                            realized.Add(row.Project.Id!);
                        }
                    if (position >= page.Scroll.ScrollableHeight - 1) break;
                }
                Native.Check(projects.All(project => realized.Contains(project.Id!)), "Scrolling the favorites page left saved projects as placeholders.");
                int RealizedRows() => rows.Children.OfType<Grid>().Count(slot => slot.Children[0] is GlassResourceProjectRow);
                var icons = rows.Children.OfType<Grid>().Select(slot => slot.Children[0]).OfType<GlassResourceProjectRow>()
                    .Select(row => ((Image)Native.Get(row, "_image")!).Source).ToArray();
                Native.Check(icons.Length == projects.Length && icons[0] is { IsFrozen: true } &&
                    icons.All(icon => ReferenceEquals(icon, icons[0])), "Resource placeholders decoded a separate bitmap for each row.");

                var filterButton = (Button)Native.Get(page, "_filter")!;
                var filters = (FrameworkElement)Native.Get(page, "_filterPlate")!;
                Native.Check(filters.Visibility == Visibility.Collapsed, "The first favorites visit must start with the filter settings closed.");
                filterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(() => filters.Visibility == Visibility.Visible && filters.Opacity > .999 && filters.ActualHeight > 0);
                double savedOffset = page.Scroll.ScrollableHeight / 2;
                page.Scroll.ScrollToVerticalOffset(savedOffset);
                Wait(() => Math.Abs(page.Scroll.VerticalOffset - savedOffset) < 1);
                var beforeDetail = scope.Store.Snapshot.Select(entry => entry.Identity).ToArray();
                page.Leave();
                Native.Check(RealizedRows() == icons.Length, "Leaving removed the rows before the outgoing page was detached.");
                window.Content = new Border(); // Show another route before returning to the cached list.
                Drain();
                Native.Check(rows.Children.Count == icons.Length && RealizedRows() == 0,
                    "An inactive browser retained the realized row controls and their thumbnails.");
                Console.WriteLine($"PASS browser releases all {icons.Length} realized rows after detach and shares one frozen placeholder.");
                page.Open(null, null);
                window.Content = page;
                Wait(() => page.IsLoaded && Native.Get(page, "_readingFavorites") is false &&
                    ReferenceEquals(scope.Store.Snapshot, Native.Get(page, "_favorites")) &&
                    ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")));
                Native.Check(scope.Store.Snapshot.Select(entry => entry.Identity).SequenceEqual(beforeDetail),
                    "Returning from a detail changed the favorite list or its ordering.");
                window.UpdateLayout();
                Native.Check(Math.Abs(page.Scroll.VerticalOffset - savedOffset) < 1,
                    $"Returning from a detail must keep the favorites scroll position. Expected {savedOffset:0.0}, got {page.Scroll.VerticalOffset:0.0}.");
                Wait(() => RealizedRows() > 0);
                Native.Check(filters.Visibility == Visibility.Visible && filters.Opacity == 1,
                    "Returning must respect a manually expanded filter panel.");

                var source = (ComboBox)Native.Get(page, "_source")!;
                source.SelectedIndex = 1; // Edit the source without applying the filter.
                ResourceFavorites.Toggle(Project("BulkLater"));
                Wait(() => Pending == 0 && ReferenceEquals(Native.Get(page, "_favorites"), scope.Store.Snapshot));
                Native.Check(((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Length == scope.Store.Snapshot.Count,
                    "Saving a favorite silently applied the draft filter and hid other saved projects.");

                var query = (TextBox)Native.Get(page, "_query")!;
                var search = (GlassSearchField)query.Parent;
                Button ActionButton(string name) => ((Panel)search.Children[^1]).Children.OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == name);
                query.Text = "unmatched favorites fixture";
                ActionButton("搜索").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Native.Check(((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Length == 0,
                    "The favorites Search button did not apply the current keyword.");
                ActionButton("清空搜索").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var result = (ResourceFavorite[])Native.Get(page, "_filteredFavorites")!;
                Native.Check(query.Text.Length == 0 && result.Length == 12 && result.All(entry => entry.Identity.Platform == ResourcePlatforms.CurseForge),
                    "Clearing the favorites search did not restore all matches for the selected source.");
            } finally {
                Native.Cache(LauncherResourceBrowser.PageSizeSetting, pageSize);
                window.Content = null;
                window.Close();
                Drain();
            }
        }
        RefreshPreservesLoaderFilter(environment);
        CombinedVersionLoaderFilterUi(environment);
    }

    private static ModLoaders SelectedLoader(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Tag: ModLoaders value } ? value : ModLoaders.None;

    private static void PickLoader(ComboBox combo, ModLoaders value) =>
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, value));

    private static Button FilterApplyButton(GlassResourceBrowserPage page) =>
        ((Panel)((StackPanel)Native.Get(page, "_filterContent")!).Children[^1]).Children.OfType<Button>()
            .Single(button => Equals(button.Content, "应用筛选"));

    private static string RowMetadataText(GlassResourceProjectRow row) {
        var content = row.Children.OfType<Button>().Select(button => button.Content).OfType<Grid>().Single();
        var labels = content.Children.OfType<StackPanel>().Single(panel => Grid.GetColumn(panel) == 1);
        return labels.Children.OfType<TextBlock>().Last().Text;
    }

    private static void RefreshPreservesLoaderFilter(FixtureEnvironment environment) {
        using var scope = new Scope(environment);
        using var page = new GlassResourceBrowserPage(null!, null);
        var window = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false,
            Width = 640, Height = 420, Left = -26000, Top = -26000 };
        var forgeA = RichProject("ForgeA1", ResourcePlatforms.Modrinth, "Forge A", "fixture", ["1.20.1"], ModLoaders.Forge);
        var fabricB = RichProject("FabricB1", ResourcePlatforms.Modrinth, "Fabric B", "fixture", ["1.20.1"], ModLoaders.Fabric);
        var forgeC = RichProject("ForgeC1", ResourcePlatforms.Modrinth, "Forge C", "fixture", ["1.20.1"], ModLoaders.Forge);
        var forgeD = RichProject("ForgeD1", ResourcePlatforms.Modrinth, "Forge D", "fixture", ["1.20.1"], ModLoaders.Forge);
        try {
            window.Show();
            page.Open(ResourceBrowserCatalog.Find(FormMain.PageSubType.DownloadMod), null);
            foreach (var project in new[] { forgeA, fabricB, forgeC }) ResourceFavorites.Toggle(project);
            Wait(() => Pending == 0 && Native.Get(page, "_readingFavorites") is false &&
                ReferenceEquals(Native.Get(page, "_favorites"), scope.Store.Snapshot) && scope.Store.Snapshot.Count == 3);

            var filterButton = (Button)Native.Get(page, "_filter")!;
            var filters = (FrameworkElement)Native.Get(page, "_filterPlate")!;
            filterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => filters.Visibility == Visibility.Visible && filters.Opacity > .999 && filters.ActualHeight > 0);
            window.UpdateLayout();

            var version = (ComboBox)Native.Get(page, "_version")!;
            var loader = (ComboBox)Native.Get(page, "_loader")!;
            var loaderField = (FrameworkElement)Native.Get(page, "_loaderField")!;
            var apply = FilterApplyButton(page);

            version.Text = "1.20.1";
            window.UpdateLayout();
            Native.Check(loaderField.Visibility == Visibility.Visible, "Loader selector did not appear for a valid Mod game version.");
            PickLoader(loader, ModLoaders.Forge);
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            string[] Hits() => ((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Select(entry => entry.Identity.ProjectId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            ResourceFavoriteFilter Applied() => (ResourceFavoriteFilter)Native.Get(page, "_favoriteFilter")!;
            Native.Check(version.Text == "1.20.1" && SelectedLoader(loader) == ModLoaders.Forge &&
                Applied().Loader == ModLoaders.Forge && Hits().SequenceEqual(["ForgeA1", "ForgeC1"]),
                "Initial 1.20.1 + Forge favorites filter did not match Forge A and Forge C.");

            // Seed an additional matching Forge favorite externally so page.Reload() must genuinely reload the store.
            var external = new ResourceFavoriteStore(scope.File);
            Native.Check(external.TryToggle(ResourceFavorite.FromMetadata(forgeD.ToJson(), DateTime.UtcNow), out bool externalSaved, out _) && externalSaved,
                "Unable to seed external Forge D favorite before reload.");
            Native.Check(scope.Store.Snapshot.Count == 3 && !Hits().Contains("ForgeD1", StringComparer.Ordinal),
                "External store write unexpectedly updated the page before Reload().");

            // Repro #126: reload favorites and verify Forge remains selected in both UI and applied filter while observing ForgeD1.
            page.Reload();
            Wait(() => Native.Get(page, "_readingFavorites") is false &&
                ReferenceEquals(Native.Get(page, "_favorites"), scope.Store.Snapshot) &&
                scope.Store.Snapshot.Count == 4 &&
                Hits().Contains("ForgeD1", StringComparer.Ordinal) &&
                ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")));
            Native.Check(version.Text == "1.20.1" && loaderField.Visibility == Visibility.Visible &&
                SelectedLoader(loader) == ModLoaders.Forge && Applied().Loader == ModLoaders.Forge &&
                Hits().SequenceEqual(["ForgeA1", "ForgeC1", "ForgeD1"]),
                "Refreshing Mod favorites reset the loader dropdown, desynced it from the filtered list, or did not observe the reloaded favorite.");

            // Removing Forge A triggers store-change UpdateFavorites(); loader selection must still stay Forge.
            ResourceFavorites.Toggle(forgeA);
            Wait(() => Pending == 0 && ReferenceEquals(Native.Get(page, "_favorites"), scope.Store.Snapshot) && scope.Store.Snapshot.Count == 3);
            Native.Check(version.Text == "1.20.1" && loaderField.Visibility == Visibility.Visible &&
                SelectedLoader(loader) == ModLoaders.Forge && Applied().Loader == ModLoaders.Forge &&
                Hits().SequenceEqual(["ForgeC1", "ForgeD1"]),
                "Removing a Mod favorite reset the loader dropdown while keeping the list filtered by Forge.");

            // Group membership and platform filters must intersect, even when the project snapshots are identical.
            var folders = (ComboBox)Native.Get(page, "_favoriteFolders")!;
            var selection = (HashSet<ResourceFavoriteIdentity>)Native.Get(page, "_selectedFavorites")!;
            var selectPage = (Button)Native.Get(page, "_selectFavoritePage")!;
            var removeFromFolder = (Button)Native.Get(page, "_removeFromFolder")!;
            scope.Store.CreateGroup("Mixed", scope.Store.Snapshot.Select(entry => entry.Identity)
                .Where(id => id.ProjectId is "FabricB1" or "ForgeC1"));
            Wait(() => folders.Items.Count == 3);
            selectPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(selection.Count == 2, "Select page ignored the active Forge filter.");
            folders.SelectedItem = folders.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Mixed"));
            Native.Check(selection.Count == 0 && Hits().SequenceEqual(["ForgeC1"]) &&
                removeFromFolder.Visibility == Visibility.Visible && !removeFromFolder.IsEnabled,
                "Selecting a folder retained a hidden selection or dropped the loader filter.");
            selectPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(selection.Single().ProjectId == "ForgeC1" && removeFromFolder.IsEnabled,
                "The folder batch actions did not use the filtered page.");
            folders.SelectedItem = folders.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, ""));
            Native.Check(selection.Count == 0 && Hits().SequenceEqual(["ForgeD1"]) && removeFromFolder.Visibility == Visibility.Collapsed,
                "The default folder must contain only ungrouped favorites and cannot remove membership.");
            scope.Store.DeleteGroup("Mixed");
            Wait(() => folders.Items.Count == 2 && Hits().SequenceEqual(["ForgeC1", "ForgeD1"]));
            folders.SelectedIndex = 0;
            Console.WriteLine("PASS modern favorites: named and default folders, loader intersection, selection reset and membership-only refresh.");

            // Directly editing the version to hide the loader selector must reset the applied loader filter in lockstep.
            version.Text = ResourceBrowserCatalog.AnyVersion;
            window.UpdateLayout();
            Native.Check(loaderField.Visibility == Visibility.Collapsed && SelectedLoader(loader) == ModLoaders.None &&
                Applied().Loader == ModLoaders.None && Hits().SequenceEqual(["FabricB1", "ForgeC1", "ForgeD1"]),
                "Collapsing the loader selector via version edit left the previous loader filter applied.");

            // Re-apply 1.20.1 + Forge, then verify UpdateFavoriteChoices also clears an applied loader when the selector is collapsed even if _loader was already reset to None.
            version.Text = "1.20.1";
            window.UpdateLayout();
            Native.Check(loaderField.Visibility == Visibility.Visible, "Loader selector did not reappear after restoring 1.20.1.");
            PickLoader(loader, ModLoaders.Forge);
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(Applied().Loader == ModLoaders.Forge && Hits().SequenceEqual(["ForgeC1", "ForgeD1"]),
                "Reapplying 1.20.1 + Forge did not restore the Forge-filtered favorites.");

            Native.Set(page, "_synchronizingChoices", true);
            version.Text = ResourceBrowserCatalog.AnyVersion;
            loader.SelectedIndex = 0;
            Native.Set(page, "_synchronizingChoices", false);
            Native.Call(typeof(GlassResourceBrowserPage), "UpdateFavoriteChoices", page);
            Native.Call(typeof(GlassResourceBrowserPage), "PresentFavorites", page);
            Native.Check(loaderField.Visibility == Visibility.Collapsed && SelectedLoader(loader) == ModLoaders.None &&
                Applied().Loader == ModLoaders.None && Hits().SequenceEqual(["FabricB1", "ForgeC1", "ForgeD1"]),
                "UpdateFavoriteChoices left the previous loader filter applied after the dropdown was already reset.");

            // Re-selecting 1.20.1 + Any shows Fabric B, Forge C and Forge D.
            version.Text = "1.20.1";
            window.UpdateLayout();
            PickLoader(loader, ModLoaders.None);
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(Hits().SequenceEqual(["FabricB1", "ForgeC1", "ForgeD1"]), "Reapplying 1.20.1 + Any did not show Fabric B, Forge C and Forge D.");
            Console.WriteLine("PASS favorites refresh preserves Forge loader selection and stays synchronized on removal/reset.");
        } finally {
            window.Content = null;
            window.Close();
            Drain();
        }
    }

    private static void CombinedVersionLoaderFilterUi(FixtureEnvironment environment) {
        using var scope = new Scope(environment);
        using var page = new GlassResourceBrowserPage(null!, null);
        var window = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false,
            Width = 640, Height = 420, Left = -26000, Top = -26000 };
        var sodiumUnverified = RichProject("AANobbMI", ResourcePlatforms.Modrinth, "Sodium", "fixture", ["1.20.1", "1.21.1"], ModLoaders.Fabric | ModLoaders.NeoForge);
        JObject neoExactJson = RichProject("NeoExact1", ResourcePlatforms.Modrinth, "Neo Exact", "fixture", ["1.20.1"], ModLoaders.NeoForge).ToJson();
        ResourceFavorite.WriteVersionLoaders(neoExactJson, new Dictionary<string, ModLoaders>(StringComparer.Ordinal) { ["1.20.1"] = ModLoaders.NeoForge });
        var neoExact = new ResourceProject(neoExactJson);
        JObject mismatchJson = RichProject("FabSplit1", ResourcePlatforms.Modrinth, "Fabric Split", "fixture", ["1.20.1", "1.21.1"], ModLoaders.Fabric | ModLoaders.NeoForge).ToJson();
        ResourceFavorite.WriteVersionLoaders(mismatchJson, new Dictionary<string, ModLoaders>(StringComparer.Ordinal) {
            ["1.20.1"] = ModLoaders.Fabric, ["1.21.1"] = ModLoaders.NeoForge
        });
        var mismatch = new ResourceProject(mismatchJson);
        var rows = (StackPanel)Native.Get(page, "_rows")!;
        var warningPlate = (FrameworkElement)Native.Get(page, "_warningPlate")!;
        try {
            window.Show();
            page.Open(ResourceBrowserCatalog.Find(FormMain.PageSubType.DownloadMod), null);
            foreach (var project in new[] { mismatch, sodiumUnverified, neoExact }) ResourceFavorites.Toggle(project);
            Wait(() => Pending == 0 && Native.Get(page, "_readingFavorites") is false &&
                ReferenceEquals(Native.Get(page, "_favorites"), scope.Store.Snapshot) && scope.Store.Snapshot.Count == 3);

            var filterButton = (Button)Native.Get(page, "_filter")!;
            var filters = (FrameworkElement)Native.Get(page, "_filterPlate")!;
            filterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => filters.Visibility == Visibility.Visible && filters.Opacity > .999 && filters.ActualHeight > 0);
            window.UpdateLayout();

            var version = (ComboBox)Native.Get(page, "_version")!;
            var loader = (ComboBox)Native.Get(page, "_loader")!;
            var loaderField = (FrameworkElement)Native.Get(page, "_loaderField")!;
            var apply = FilterApplyButton(page);

            version.Text = "1.20.1";
            window.UpdateLayout();
            Native.Check(loaderField.Visibility == Visibility.Visible, "Loader selector did not appear for 1.20.1 Mod favorites.");
            PickLoader(loader, ModLoaders.NeoForge);
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")) &&
                rows.Children.Count == 2 && rows.Children.OfType<Grid>().All(slot => slot.Children[0] is GlassResourceProjectRow));

            var filteredIds = ((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Select(entry => entry.Identity.ProjectId).ToArray();
            Native.Check(filteredIds.SequenceEqual(["NeoExact1", "AANobbMI"]),
                "Combined 1.20.1 + NeoForge filter failed to exclude verified mismatch or order exact matches before unverified entries.");
            var realized = rows.Children.OfType<Grid>().Select(slot => (GlassResourceProjectRow)slot.Children[0]).ToArray();
            Native.Check(!RowMetadataText(realized[0]).Contains("兼容性待确认", StringComparison.Ordinal) &&
                RowMetadataText(realized[1]).Contains("Modrinth", StringComparison.Ordinal) &&
                RowMetadataText(realized[1]).Contains("兼容性待确认", StringComparison.Ordinal) &&
                warningPlate.Visibility == Visibility.Visible,
                "Unverified project-level Mod favorite was not labeled as 「兼容性待确认」.");

            // Once file-level versions for Sodium are cached (1.20.1 Fabric + 1.21.1 NeoForge),
            // Refresh() immediately invalidates stale compatibility without needing a store reload or snapshot change.
            var versionCache = (ResourceVersionListCache<ResourceVersion>)Native.Field(typeof(ResourceVersion), "ProjectFilesCache").GetValue(null)!;
            try {
                var snapshotBeforeCache = scope.Store.Snapshot;
                long revisionBeforeStore = versionCache.Revision;
                var sodium1201 = Version("sodium-1201"); sodium1201.GameVersions = ["1.20.1"]; sodium1201.ExactGameVersions = ["1.20.1"]; sodium1201.ModLoaders = ModLoaders.Fabric;
                var sodium1211 = Version("sodium-1211"); sodium1211.GameVersions = ["1.21.1"]; sodium1211.ExactGameVersions = ["1.21.1"]; sodium1211.ModLoaders = ModLoaders.NeoForge;
                versionCache.Store(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), new List<ResourceVersion> { sodium1201, sodium1211 });
                Native.Check(versionCache.Revision > revisionBeforeStore, "Storing cached project files did not advance Revision.");
                Wait(() => ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")) &&
                    rows.Children.Count == 1 && rows.Children.OfType<Grid>().All(slot => slot.Children[0] is GlassResourceProjectRow));
                Native.Check(ReferenceEquals(scope.Store.Snapshot, snapshotBeforeCache), "Expected favorite store snapshot to remain unchanged during ProjectFilesCache invalidation check.");
                filteredIds = ((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Select(entry => entry.Identity.ProjectId).ToArray();
                Native.Check(filteredIds.SequenceEqual(["NeoExact1"]) && warningPlate.Visibility == Visibility.Collapsed,
                    "Cached Sodium file list did not invalidate stale compatibility on Refresh() without a store reload.");

                // Invalidating ProjectFilesCache immediately restores Sodium as Unverified without a store reload.
                versionCache.InvalidateProject("AANobbMI");
                Wait(() => ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")) &&
                    rows.Children.Count == 2 && rows.Children.OfType<Grid>().All(slot => slot.Children[0] is GlassResourceProjectRow));
                realized = rows.Children.OfType<Grid>().Select(slot => (GlassResourceProjectRow)slot.Children[0]).ToArray();
                Native.Check(warningPlate.Visibility == Visibility.Visible &&
                    RowMetadataText(realized[1]).Contains("兼容性待确认", StringComparison.Ordinal),
                    "Invalidating cached project files did not restore the 「兼容性待确认」 state on Refresh().");

                // Replacing cached files with a matching 1.20.1 + NeoForge release immediately clears 「兼容性待确认」 even when matching IDs stay the same.
                var sodium1201Neo = Version("sodium-1201-neo"); sodium1201Neo.GameVersions = ["1.20.1"]; sodium1201Neo.ExactGameVersions = ["1.20.1"]; sodium1201Neo.ModLoaders = ModLoaders.NeoForge;
                versionCache.Store(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), new List<ResourceVersion> { sodium1201Neo });
                page.Refresh();
                Wait(() => ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")) &&
                    rows.Children.Count == 2 && rows.Children.OfType<Grid>().All(slot => slot.Children[0] is GlassResourceProjectRow));
                filteredIds = ((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Select(entry => entry.Identity.ProjectId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                realized = rows.Children.OfType<Grid>().Select(slot => (GlassResourceProjectRow)slot.Children[0]).ToArray();
                Native.Check(filteredIds.SequenceEqual(["AANobbMI", "NeoExact1"]) && warningPlate.Visibility == Visibility.Collapsed &&
                    realized.All(row => !RowMetadataText(row).Contains("兼容性待确认", StringComparison.Ordinal)),
                    "Updating cached project files did not clear the stale 「兼容性待确认」 notice without a store reload.");

                // Restore 1.20.1 Fabric + 1.21.1 NeoForge and verify 1.21.1 + NeoForge exact matches.
                versionCache.Store(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AANobbMI"), new List<ResourceVersion> { sodium1201, sodium1211 });
                page.Refresh();
                Wait(() => ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")) &&
                    rows.Children.Count == 1 && rows.Children.OfType<Grid>().All(slot => slot.Children[0] is GlassResourceProjectRow));

                version.Text = "1.21.1";
                window.UpdateLayout();
                PickLoader(loader, ModLoaders.NeoForge);
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(() => ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")) &&
                    rows.Children.Count == 2 && rows.Children.OfType<Grid>().All(slot => slot.Children[0] is GlassResourceProjectRow));
                filteredIds = ((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Select(entry => entry.Identity.ProjectId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                realized = rows.Children.OfType<Grid>().Select(slot => (GlassResourceProjectRow)slot.Children[0]).ToArray();
                Native.Check(filteredIds.SequenceEqual(["AANobbMI", "FabSplit1"]) && warningPlate.Visibility == Visibility.Collapsed &&
                    realized.All(row => !RowMetadataText(row).Contains("兼容性待确认", StringComparison.Ordinal)),
                    "Verified 1.21.1 + NeoForge favorites did not match as exact pairs.");
                Console.WriteLine("PASS combined version+loader favorites UI: exact pair filtering, 「兼容性待确认」 labeling and live ProjectFilesCache invalidation.");
            } finally {
                versionCache.InvalidateProject("AANobbMI");
            }
        } finally {
            window.Content = null;
            window.Close();
            Drain();
        }
    }

    private static void ResourceRows(Scope s) {
        foreach (ResourcePlatforms platform in new[] { ResourcePlatforms.Modrinth, ResourcePlatforms.CurseForge })
        foreach (string kindName in new[] { "ResourcePacks", "ShaderPacks" }) {
            bool shader = kindName == "ShaderPacks";
            object kind = Native.Enum("PCL.InstanceResourceKind", kindName)!;
            string root = Path.Combine(s.Root, "resource-" + platform + "-" + kindName);
            Directory.CreateDirectory(root);
            var files = new List<string>();
            for (int i = 0; i < 3; i++) {
                string file = Path.Combine(root, "Different filename " + i + ".zip");
                using (ZipArchive zip = ZipFile.Open(file, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(zip.CreateEntry(shader ? "shaders/fixture.glsl" : "pack.mcmeta").Open()))
                    writer.Write(shader ? "// " + i : "{\"pack\":{\"pack_format\":15,\"description\":\"Fixture " + i + "\"}}");
                files.Add(file); s.ModBytes.Add(file, File.ReadAllBytes(file));
            }
            string id = platform == ResourcePlatforms.Modrinth ? shader ? "Shader123" : "Pack123" : shader ? "43" : "42";
            string[] hashes = files.Select(file => Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(file))).ToLowerInvariant()).ToArray();
            JObject project = platform == ResourcePlatforms.Modrinth
                ? new JObject { ["id"] = id, ["slug"] = "fixture", ["title"] = "Matched resource", ["description"] = "An authoritative fixture", ["project_type"] = shader ? "shader" : "resourcepack", ["date_modified"] = "2025-01-01T00:00:00Z", ["downloads"] = 7, ["categories"] = new JArray(), ["game_versions"] = new JArray("1.20.1") }
                : new JObject { ["id"] = int.Parse(id), ["slug"] = "fixture", ["name"] = "Matched resource", ["summary"] = "An authoritative fixture", ["isAvailable"] = true, ["links"] = new JObject { ["websiteUrl"] = "https://www.curseforge.com/minecraft/" + (shader ? "shaders" : "texture-packs") + "/fixture" }, ["dateReleased"] = "2025-01-01T00:00:00Z", ["downloadCount"] = 7, ["logo"] = new JObject(), ["categories"] = new JArray() };
            bool wrongIdentity = false;
            JObject Version(int i) => platform == ResourcePlatforms.Modrinth
                ? new JObject { ["id"] = "File" + i, ["project_id"] = id, ["name"] = "Version " + i, ["version_number"] = i + ".0", ["date_published"] = "2025-01-01T00:00:00Z", ["version_type"] = "release", ["downloads"] = 1, ["game_versions"] = new JArray("1.20.1"), ["loaders"] = new JArray(shader ? "iris" : "minecraft"), ["dependencies"] = new JArray(), ["files"] = new JArray(new JObject { ["filename"] = "Author " + i + ".zip", ["url"] = "https://cdn.modrinth.com/data/" + id + "/author.zip", ["size"] = new FileInfo(files[i]).Length, ["primary"] = true, ["hashes"] = new JObject { ["sha1"] = hashes[i] } }) }
                : new JObject { ["id"] = 1234567 + i, ["gameId"] = 432, ["modId"] = wrongIdentity ? 999 : int.Parse(id), ["displayName"] = "Version " + i, ["fileName"] = "Author " + i + ".zip", ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["gameVersions"] = new JArray("1.20.1"), ["downloadUrl"] = "https://edge.forgecdn.net/files/1234/567/author.zip", ["fileFingerprint"] = 11 + i, ["dependencies"] = new JArray(), ["isAvailable"] = true, ["fileLength"] = new FileInfo(files[i]).Length, ["hashes"] = new JArray(new JObject { ["algo"] = 1, ["value"] = hashes[i] }) };
            int requests = 0;
            Func<string,HttpMethod,string,JToken> request = (url, _, _) => {
                requests++;
                if (url == "https://api.modrinth.com/v2/version_files") return platform == ResourcePlatforms.Modrinth ? new JObject { [hashes[0]] = Version(0), [hashes[1]] = Version(1) } : new JObject();
                if (url.StartsWith("https://api.modrinth.com/v2/projects?", StringComparison.Ordinal)) return new JArray(project);
                if (url == "https://api.modrinth.com/v2/version_files/update_individual") return new JObject();
                if (url == "https://api.curseforge.com/v1/fingerprints/432") return new JObject { ["data"] = new JObject { ["exactMatches"] = platform == ResourcePlatforms.CurseForge ? new JArray(Enumerable.Range(0,2).Select(i => new JObject { ["id"] = int.Parse(id), ["file"] = Version(i) })) : new JArray() } };
                if (url == "https://api.curseforge.com/v1/mods") return new JObject { ["data"] = new JArray(project) };
                if (url.StartsWith("https://api.curseforge.com/v1/mods/" + id + "/files?", StringComparison.Ordinal)) return new JObject { ["data"] = new JArray(), ["pagination"] = new JObject { ["totalCount"] = 0 } };
                throw new InvalidOperationException("Unexpected resource matching request: " + url);
            };
            var items = (IList)Native.Static("PCL.InstanceResourceStore", "Scan", root, root, kind, CancellationToken.None)!;
            IList Check() => (IList)Native.Static("PCL.InstanceResourceUpdates", "Check", root, items, kind, "1.20.1", CancellationToken.None, request,
                new Func<string,uint>(file => (uint)(Array.IndexOf(files.ToArray(),file)+11)))!;
            IList infos = Check();
            var matched = infos.Cast<object>().Where(info => Native.Get(info,"Project") is ResourceProject).ToArray();
            Native.Check(matched.Length == 2 && infos.Count == 3, "Exact resource matcher did not retain both recognized project copies and the unmatched entry.");
            var resourceProject = (ResourceProject)Native.Get(matched[0],"Project")!;
            Native.Check(resourceProject.Platform == platform && resourceProject.Id == id && !ReferenceEquals(Native.Get(matched[0],"ProjectMetadata"),project), "Matched project lost provider identity or kept a shared response object.");
            Native.Check(matched.All(info => !((bool)Native.Property(info.GetType(),"HasUpdate").GetValue(info)!)), "No-update fixture unexpectedly gained an update.");
        }
    }
}
