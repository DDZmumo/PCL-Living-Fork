using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

// Genuine Main page, filter controls and mod rows with an isolated loader snapshot.
internal static partial class LocalModSortChecks
{
    internal static void Run(FixtureEnvironment environment) => Run(environment, false);
    internal static void RunToolbar(FixtureEnvironment environment) => Run(environment, true);

    private static void Run(FixtureEnvironment environment, bool toolbarOnly)
    {
        string root = Path.Combine(environment.Root, "local-mod-sort");
        Directory.CreateDirectory(root);
        // HasUpdate reads a genuine instance-scoped setting even when no
        // update exists. Supply its owner while keeping loader ports isolated.
        ModMinecraft.McInstance? previous = LauncherInstanceContext.Instance;
        string instanceRoot = Path.Combine(root, "instance"); Directory.CreateDirectory(instanceRoot);
        ModMinecraft.McInstance owner = new(instanceRoot);
        Native.Check(owner.Config.ContextStamp.Kind == MmcConfigurationContextKind.Unmanaged, "The ordinary mod-sort owner did not attach to its existing fixture directory.");
        IDictionary cache = (IDictionary)Native.Get(Native.Entries["VersionAdvanceDisableModUpdate"]!, "ValueCache")!;
        bool existed = cache.Contains(owner.PathVersion);
        object? oldValue = cache[owner.PathVersion];
        try
        {
            cache[owner.PathVersion] = false;
            LauncherInstanceContext.Instance = owner;
            if (toolbarOnly) {
                CheckResourceToolbar(root);
                return;
            }
            LocalModToggleChecks.Run(root);
            RunPage(environment, root);
        }
        finally
        {
            LauncherInstanceContext.Instance = previous;
            if (existed) cache[owner.PathVersion] = oldValue;
            else cache.Remove(owner.PathVersion);
        }
    }

    private static void RunPage(FixtureEnvironment environment, string root)
    {
        var page = new PageInstanceMod();
        Native.Check(page.FindName("BtnSort") is Button, "The native mod list lost the sort command.");
        var controller = Native.Get(page, "Native")!;
        var host = Native.Get(controller, "host")!;
        var entries = new List<LocalResourceFile>();
        string mods = Path.Combine(root, "mods");
        Directory.CreateDirectory(mods);
        LocalResourceFile Create(string name) {
            string path = Path.Combine(mods, name);
            File.WriteAllText(path, "fixture mod");
            return new LocalResourceFile(path);
        }
        for (int i = 0; i < 429; i++) entries.Add(Create($"Fixture{i:D3}.jar"));
        var current = Create("CustomSkinLoader_Universal-15.1.jar");
        current.ProjectVersion = new ResourceVersion { Version = "15.1", ReleaseDate = new DateTime(2026, 1, 1) };
        current.UpdateFile = new ResourceVersion { Version = "15.2", ReleaseDate = new DateTime(2026, 2, 1) };
        Native.Set(host, "Output", (Func<List<LocalResourceFile>>)(() => entries));
        Native.Set(host, "Instance", (Func<ModMinecraft.McInstance?>)(() => null));
        Native.Set(host, "LoaderRun", (Func<int, bool>)(_ => false));
        var list = (ItemsControl)page.FindName("PanList");
        var search = (TextBox)page.FindName("SearchBox");
        var all = (RadioButton)page.FindName("BtnFilterAll");
        var enabled = (RadioButton)page.FindName("BtnFilterEnabled");
        var updates = (RadioButton)page.FindName("BtnFilterCanUpdate");
        GlassPageLayout.Attach(page);
        var layout = (Grid)page.Child;
        page.Child = null;
        layout.Resources.MergedDictionaries.Add(page.Resources);
        var window = new Window {
            Content = layout, Width = 980, Height = 680,
            Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false
        };
        try {
            Native.Call(controller.GetType(), "LoadUI", controller);
            window.Show(); window.UpdateLayout(); VisualAssetChecks.Drain();
            page.InitializeNativeLoader();
            var pager = (GlassPagination)((ContentControl)page.FindName("ModPager")).Content;
            var next = pager.NextButton;
            var previous = pager.PreviousButton;
            Native.Check(list.Items.Count == 30 && page.ModItems.Count == 30 && pager.Number.Text == "1" &&
                !previous.IsEnabled && next.IsEnabled, "A large mod list did not limit materialized rows to the first page.");
            Native.Check(next.Content is System.Windows.Shapes.Path &&
                pager.SizeChoice.Items.OfType<ComboBoxItem>().Select(item => (int)item.Tag).SequenceEqual(LauncherResourceBrowser.PageSizes),
                "The mod pager did not reuse the resource browser's arrows and page sizes.");
            Native.Check(Math.Abs(pager.SizeChoice.ActualWidth - 106) < 1,
                $"The mod layout expanded the page size selector to {pager.SizeChoice.ActualWidth:0.#} DIP.");
            var first = (GlassLocalModRow)list.Items[0];
            // A fast swipe can skip MouseEnter on intermediate rows. Reversing direction
            // keeps the visited range selected, and starting checked clears it.
            var dragScroll = (ScrollViewer)page.FindName("RowsScroll");
            var dragBody = (Button)Native.Get(first, "_body")!;
            dragBody.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            });
            var third = (GlassLocalModRow)list.Items[2];
            page.TrackSelection(third.TranslatePoint(new Point(6, third.ActualHeight / 2), dragScroll), MouseButtonState.Pressed);
            Native.Check(list.IsMouseCaptured && page.SelectedMods.Count == 3, "Row press and drag did not capture the list or select three rows.");
            var timer = (System.Windows.Threading.DispatcherTimer)Native.Get(page, "_rangeScroll")!;
            page.TrackSelection(new Point(25, dragScroll.ActualHeight - 2), MouseButtonState.Pressed, scroll: true);
            Native.Check(timer.IsEnabled, "Dragging near the viewport edge failed to schedule scrolling.");
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent
            });
            Native.Check(!timer.IsEnabled && !list.IsMouseCaptured, "Releasing the drag retained scrolling or capture.");
            foreach (GlassLocalModRow dragRow in list.Items) dragRow.Checked = false;
            dragScroll.ScrollToHome();
            window.UpdateLayout();
            page.BeginSelectionRange(first);
            Native.Call(page.GetType(), "ExtendSelectionRange", page, 21);
            Native.Call(page.GetType(), "ExtendSelectionRange", page, 4);
            Native.Call(page.GetType(), "EndSelectionRange", page);
            Native.Check(page.SelectedMods.Count == 22 && list.Items.Cast<GlassLocalModRow>().Take(22).All(row => row.Checked),
                "Dragging across multiple mod rows skipped or inverted the selection.");
            page.BeginSelectionRange((GlassLocalModRow)list.Items[21]);
            Native.Call(page.GetType(), "ExtendSelectionRange", page, 0);
            Native.Call(page.GetType(), "EndSelectionRange", page);
            Native.Check(page.SelectedMods.Count == 0, "Swiping from a checked row did not clear the range.");
            string firstKey = first.Entry.StorageKey;
            first.Checked = true;
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, next));
            Native.Check(pager.Number.Text == "2" && list.Items.Count == 30 && page.ModItems.Count == 30 &&
                !page.ModItems.ContainsKey(firstKey) && page.SelectedMods.Contains(firstKey),
                "Changing pages did not recycle previous rows or retain the selection.");
            var outgoing = (GlassLocalModRow)list.Items[0];
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation)
                Native.Check(outgoing.Opacity == 0 && ((GlassLocalModRow)list.Items[29]).Opacity == 1,
                    "Mod paging did not restrict its entrance to the first screen.");
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, previous));
            Native.Check(outgoing.Opacity == 1, "Changing pages left an outgoing mod row animated.");
            Native.Check(page.ModItems[firstKey].Checked, "Returning to a previous page lost its selected row.");
            page.ModItems[firstKey].Checked = false;
            void ChooseSize(int size) => pager.SizeChoice.SelectedItem = pager.SizeChoice.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, size));
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, next));
            ChooseSize(15);
            Native.Check(pager.Number.Text == "1" && list.Items.Count == 15 && page.ModItems.Count == 15 &&
                Settings.Get<int>(PageInstanceMod.PageSizeSetting) == 15 && Settings.Get<int>(LauncherResourceBrowser.PageSizeSetting) == 15,
                "Changing the mod page size did not apply independently and return to the first page.");
            ChooseSize(30);
            Native.Check(list.Items.Count == 30 && Settings.Get<int>(PageInstanceMod.PageSizeSetting) == 30,
                "Returning to 30 mods per page did not restore the list.");
            int listChanges = 0;
            System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_, _) => listChanges++;
            ((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged += changed;
            try { page.RefreshUI(); }
            finally { ((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged -= changed; }
            Native.Check(listChanges == 0, $"Returning to the same ordered mod rows invalidated the virtual list {listChanges} times.");
            CheckManageActions(window, page);
            var scroll = (ScrollViewer)Native.Get(page, "_rowsScroll")!;
            window.Width = 560;
            window.Height = 480;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            GlassPageLayout.Apply(layout, GlassPageLayout.Mode.Settings);
            window.UpdateLayout();
            var viewport = (FrameworkElement)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            var content = (FrameworkElement)page.FindName("PanBack");
            double contentRight = content.TranslatePoint(new Point(content.ActualWidth, 0), viewport).X;
            Native.Check(contentRight <= viewport.ActualWidth + .5,
                $"The workbench layout clipped {contentRight - viewport.ActualWidth:0.#} DIP off the right side of the mod page.");
            Native.Check(pager.TranslatePoint(new Point(pager.ActualWidth, 0), viewport).X <= viewport.ActualWidth + .5,
                "The resource-style mod pager overflowed the narrow viewport.");
            var compactRow = (GlassLocalModRow)list.Items[0];
            var nextRow = (GlassLocalModRow)list.Items[1];
            string longDescription = string.Concat(Enumerable.Repeat("模组说明 Fixture description. ", 24)).TrimEnd();
            compactRow.Entry.Description = longDescription;
            compactRow.Refresh();
            window.UpdateLayout();
            var subtitle = (TextBlock)Native.Get(compactRow, "_subtitle")!;
            var body = (Button)Native.Get(compactRow, "_body")!;
            double rowHeight = compactRow.ActualHeight;
            double subtitleWidth = subtitle.ActualWidth;
            Native.Check(Math.Abs(rowHeight - 44) < 1 && Math.Abs(nextRow.ActualHeight - rowHeight) < 1 &&
                Math.Abs(all.ActualHeight - 30) < 1 &&
                subtitle.TextWrapping == TextWrapping.NoWrap && subtitle.TextTrimming == TextTrimming.CharacterEllipsis &&
                body.ToolTip is string tooltip && tooltip.Contains(longDescription),
                $"The narrow mod list lost its compact rows or full descriptions. Row height was {rowHeight:F1} DIP.");
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", compactRow, true);
            window.UpdateLayout();
            var actions = (StackPanel)Native.Get(compactRow, "_actions")!;
            Native.Check(actions.IsVisible && actions.ActualWidth > 0 &&
                Math.Abs(compactRow.ActualHeight - rowHeight) < 1 && Math.Abs(subtitle.ActualWidth - subtitleWidth) < 1,
                "Revealing mod row actions reflowed the compact row.");
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", compactRow, false);
            scroll.ScrollToVerticalOffset(620);
            window.UpdateLayout(); VisualAssetChecks.Drain();
            var bar = (System.Windows.Controls.Primitives.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            var track = (System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar);
            Native.Check(track.Thumb.ActualHeight >= 28 && scroll.VerticalOffset >= 610 &&
                ((FrameworkElement)page.FindName("PanMain")).TranslatePoint(new Point(), scroll).Y < 0,
                "The compact mod viewport lost its usable scroll thumb or could not scroll past the header.");
            var longListBar = new System.Windows.Controls.Primitives.ScrollBar {
                Style = bar.Style, Orientation = Orientation.Vertical, Maximum = 50000, ViewportSize = 300
            };
            longListBar.Measure(new Size(12, 260));
            longListBar.Arrange(new Rect(0, 0, 12, 260));
            var longListTrack = (System.Windows.Controls.Primitives.Track)longListBar.Template.FindName("PART_Track", longListBar);
            Native.Check(longListTrack.Thumb.ActualHeight >= 28, "The shared scroll style made a short viewport's thumb too small to drag.");
            page.RememberDetailsPosition();
            object position = Native.Get(page, "_detailsPosition")!;
            string key = (string)Native.Property(position.GetType(), "FileKey").GetValue(position)!;
            double savedTop = (double)Native.Property(position.GetType(), "Top").GetValue(position)!;
            var anchor = page.ModItems[key];
            var resized = list.Items.Cast<GlassLocalModRow>().Take(list.Items.IndexOf(anchor)).Where((_, i) => i % 2 == 0).ToArray();
            foreach (var mod in resized) mod.Height = 96;
            scroll.ScrollToTop();
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Call(typeof(PageInstanceMod), "RestoreDetailsPosition", page, position);
            VisualAssetChecks.Drain(); window.UpdateLayout();
            double restoredTop = anchor.TranslatePoint(new Point(), viewport).Y;
            Native.Check(Math.Abs(savedTop - restoredTop) < 1.5,
                $"Returning after row heights changed moved the visible mod from {savedTop:F1} to {restoredTop:F1}.");
            foreach (var mod in resized) mod.ClearValue(FrameworkElement.HeightProperty);
            window.Content = null;
            entries.Add(current);
            Native.Call(controller.GetType(), "LoadUI", controller);
            window.Content = layout;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            search.Text = "CustomSkinLoader";
            Native.Check(pager.SizeChoice.Visibility == Visibility.Visible && pager.NextButton.Visibility == Visibility.Collapsed,
                "Changing the page size should remain possible when a search fits on one page.");
            var row = page.ModItems[current.StorageKey];
            row.Checked = true;
            window.Content = null;
            VisualAssetChecks.Drain();
            window.Content = layout;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            page.RefreshUI();
            for (int i = 0; i < 8; i++) {
                updates.IsChecked = true;
                Native.Check(list.Items.Count == 1 && ReferenceEquals(list.Items[0], row), "The update filter lost the searched mod.");
                enabled.IsChecked = true;
                all.IsChecked = true;
                window.UpdateLayout(); VisualAssetChecks.Drain();
                Native.Check(page.SelectedMods.SequenceEqual(new[] { current.StorageKey }), "Returning or filtering dropped the visible selection.");
            }
            Console.WriteLine("PASS local mod page search, selection, details round trip and filter switches.");

            var disabled = Create("CustomSkinLoader_Universal-15.1.jar.disabled");
            entries.Add(disabled);
            Native.Call(controller.GetType(), "LoadUI", controller);
            search.Text = "CustomSkinLoader";
            window.UpdateLayout(); VisualAssetChecks.Drain();
            var filters = (Panel)page.FindName("PanFilter");
            ResourceSortChecks.CheckFilterIcons(filters);
            if (Environment.GetEnvironmentVariable("PCLLF_EXPORT_PREVIEW") is { Length: > 0 } dir) {
                void CaptureFilters(string file) {
                    var plate = new Border {
                        Background = (System.Windows.Media.Brush)filters.FindResource("GlassPresentationPopup"),
                        Padding = new Thickness(8),
                        Child = new Border { Background = new System.Windows.Media.VisualBrush(filters) {
                            ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute,
                            Viewbox = new Rect(filters.RenderSize), Stretch = System.Windows.Media.Stretch.None,
                            AlignmentX = System.Windows.Media.AlignmentX.Left
                        } }
                    };
                    VisualAssetChecks.Render(plate, Path.Combine(dir, file),
                        (int)Math.Ceiling(filters.ActualWidth) + 16, (int)Math.Ceiling(filters.ActualHeight) + 16);
                }
                CaptureFilters("mod-filters-narrow.png");
                double width = window.Width;
                string query = search.Text;
                window.Width = 980;
                search.Clear();
                window.UpdateLayout(); VisualAssetChecks.Drain();
                ResourceSortChecks.CheckFilterIcons(filters);
                CaptureFilters("mod-filters.png");
                search.Text = query;
                window.Width = width;
                window.UpdateLayout(); VisualAssetChecks.Drain();
            }
            var targetRow = page.ModItems[current.StorageKey];
            Native.Check(list.Items.OfType<GlassLocalModRow>().Count(row => row.Entry.EnabledName == current.EnabledName) == 2,
                "The two separate files must have independent rows before the move.");
            page.ModItems[disabled.StorageKey].Checked = true;
            var enable = (Button)Native.Get(page, "BtnSelectEnable")!;
            Native.Check(enable.IsEnabled, "The disabled fixture row did not enable its selection command.");
            Native.Set(host, "GameFolder", (Func<ModMinecraft.McInstance, string>)(_ => root));
            Native.Set(host, "Instance", (Func<ModMinecraft.McInstance?>)(() => LauncherInstanceContext.Instance));
            Native.Set(host, "IsCurrentPage", (Func<bool>)(() => true));
            Native.Set(host, "Hint", (Action<string, int, bool>)((_, _, _) => { }));
            try {
                enable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, enable));
                VisualAssetChecks.Pump(() => Native.Get(controller, "pendingFileAction") is null,
                    "The selected mod did not finish its background move.");
            }
            finally { Native.Set(host, "Instance", (Func<ModMinecraft.McInstance?>)(() => null)); }
            enabled.IsChecked = true;
            Native.Check(list.Items.OfType<GlassLocalModRow>().Count(row => row.Entry.StorageKey == current.StorageKey) == 1,
                "Enabling an identical disabled copy left two rows for one file.");
            Native.Check(entries.Count == 430 && entries.Count(mod => mod.StorageKey == current.StorageKey) == 1 &&
                !File.Exists(disabled.File.FullName) && File.ReadAllText(current.File.FullName) == "fixture mod",
                "The move did not reconcile the loader snapshot with the files.");
            updates.IsChecked = true;
            Native.Check(list.Items.Count == 1 && ReferenceEquals(list.Items[0], targetRow),
                "The existing identical file lost its update metadata or row.");
            Native.Check(page.SelectedMods.Count == 0, "The selection command left an orphaned selection.");
            Console.WriteLine("PASS local mod move onto an identical file followed by the real enabled filter.");

            entries.Add(new LocalResourceFile(current.StorageKey));
            search.Clear();
            search.Text = "CustomSkinLoader";
            enabled.IsChecked = true;
            Native.Check(list.Items.OfType<GlassLocalModRow>().Count(row => row.Entry.StorageKey == current.StorageKey) == 1,
                "A repeated file in the loader output was attached to the list twice.");

            search.Clear();
            all.IsChecked = true;
            List<LocalResourceFile> Snapshot(int updated) => Enumerable.Range(0, 165).Select(index => {
                string name = $"Reload{index:D3}-{(index < updated ? 2 : 1)}.jar";
                string path = Path.Combine(mods, name);
                var mod = File.Exists(path) ? new LocalResourceFile(path) : Create(name);
                mod.ProjectVersion = current.ProjectVersion;
                if (index >= updated && index < 12) mod.UpdateFile = current.UpdateFile;
                return mod;
            }).ToList();
            void Reload(int updated) {
                entries = Snapshot(updated);
                Native.Call(controller.GetType(), "RefreshFromOutput", controller);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
            }
            Native.Call(controller.GetType(), "SortChanged", controller, (int)LocalResourceSortOrder.NameAscending);
            Reload(0);
            var retained = page.ModItems[entries[10].StorageKey];
            retained.Checked = true;
            var original = retained.Entry;
            var chips = (StackPanel)Native.Get(retained, "_chips")!;
            var versionChip = chips.Children[0];
            var outgoingButton = (Button)Native.Get(page.ModItems[entries[0].StorageKey], "_body")!;
            var tip = new ToolTip { Content = "Mod", Style = GlassCommandChrome.ToolTipStyle(false) };
            outgoingButton.ToolTip = tip;
            ToolTipService.SetInitialShowDelay(outgoingButton, 0);
            object popup = Native.Property(typeof(FrameworkElement), "PopupControlService").GetValue(null)!;
            object mouse = Enum.Parse(typeof(ToolTipService).GetNestedType("TriggerAction", System.Reflection.BindingFlags.NonPublic)!, "Mouse");
            Native.Call(popup.GetType(), "BeginShowToolTip", popup, outgoingButton, mouse);
            VisualAssetChecks.Pump(() => tip.IsOpen, "The outgoing mod did not open its tooltip.");
            bool openAtUnload = false;
            outgoingButton.Unloaded += (_, _) => openAtUnload = tip.IsOpen;
            int unloads = 0;
            retained.Unloaded += (_, _) => unloads++;
            Reload(1);
            Native.Check(!openAtUnload && !tip.IsOpen, "The updated mod was detached with a live tooltip.");
            Native.Check(unloads == 0 && ReferenceEquals(retained.Entry, entries[10]) && retained.Checked,
                "A single update detached an unrelated selected mod or kept its old loader entry.");
            Native.Check(ReferenceEquals(chips.Children[0], versionChip), "The unchanged mod lost its version badge on reload.");
            Native.Check(Native.Get(original, "OnUpdate") is null && Native.Get(retained.Entry, "OnUpdate") is not null,
                "A retained row did not move its online update subscription to the new snapshot.");
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", retained, true);
            var updateLock = (Button)Native.Get(retained, "_updateLock")!;
            var arrow = (Button)Native.Get(retained, "_update")!;
            updateLock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, updateLock));
            Native.Check(!retained.Entry.HasUpdate && arrow.Visibility == Visibility.Collapsed &&
                new LocalResourceFile(retained.Entry.StorageKey).UpdateLocked,
                "Locking a mod did not suppress its update arrow or survive a new file snapshot.");
            updates.IsChecked = true;
            Native.Check(list.Items.Count == 10 && !page.ModItems.ContainsKey(retained.Entry.StorageKey),
                "The updates filter still included a locked mod.");
            all.IsChecked = true;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            retained = page.ModItems[entries[10].StorageKey];
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", retained, true);
            updateLock = (Button)Native.Get(retained, "_updateLock")!;
            updateLock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, updateLock));
            Native.Check(retained.Entry.HasUpdate && ((Button)Native.Get(retained, "_update")!).Visibility == Visibility.Visible,
                "Unlock did not immediately restore the cached update.");
            retained.Checked = true;
            retained.Unloaded += (_, _) => unloads++;
            updates.IsChecked = true;
            Native.Check(list.Items.Count == 11, "The update filter did not reflect the installed file.");
            unloads = 0;
            Reload(5);
            Native.Check(unloads == 0 && ReferenceEquals(retained.Entry, entries[10]) && retained.Checked && list.Items.Count == 7,
                "Batch update rebuilt unrelated rows or lost the active update filter.");
            Reload(12);
            Native.Check(list.Items.Count == 0 && page.SelectedMods.Count == 0, "Completing all updates left stale rows or selections.");
            all.IsChecked = true;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(list.Items.Count > 0, "The mod page did not respond after the last update.");
            var firstMod = (GlassLocalModRow)list.Items[0];
            var secondMod = (GlassLocalModRow)list.Items[1];
            var lockSelected = (Button)Native.Get(page, "BtnSelectLock")!;
            var unlockSelected = (Button)Native.Get(page, "BtnSelectUnlock")!;
            var locked = (RadioButton)page.FindName("BtnFilterLocked");
            firstMod.Checked = true;
            lockSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, lockSelected));
            secondMod.Checked = true;
            Native.Check(lockSelected.Visibility == Visibility.Visible && unlockSelected.Visibility == Visibility.Visible,
                "Mixed mod selection must allow either bulk action.");
            lockSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, lockSelected));
            locked.IsChecked = true;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(list.Items.Count == 2 && firstMod.Entry.UpdateLocked && secondMod.Entry.UpdateLocked &&
                locked.Content.ToString()!.Contains("(2)"), "Batch lock inverted an already locked mod or lost the filter count.");
            var art = (Image)Native.Get(firstMod, "_art")!;
            var overlay = ((Grid)art.Parent).Children.OfType<ResourceLockArtwork>().Single();
            var originalArt = art.Source;
            art.Source = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 20, 175, 255, 255 }, 4);
            VisualAssetChecks.Drain();
            var gray = (System.Windows.Media.Imaging.BitmapSource)((Image)overlay.Children[0]).Source;
            byte[] sample = new byte[4];
            gray.CopyPixels(sample, 4, 0);
            Native.Check(sample[0] == sample[1] && sample[1] == sample[2] && sample[0] > 0 && sample[3] == 255,
                "Late mod artwork must become grayscale while locked.");
            art.Source = originalArt;
            unlockSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, unlockSelected));
            Native.Check(!firstMod.Entry.UpdateLocked && !secondMod.Entry.UpdateLocked && list.Items.Count == 0 &&
                page.SelectedMods.Count == 0, "Bulk unlock left a locked row or stale selection.");
            all.IsChecked = true;
            Native.Call(controller.GetType(), "SelectAll", controller);
            lockSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, lockSelected));
            Native.Check(entries.All(entry => entry.UpdateLocked), "Bulk lock stopped at the first visible page.");
            locked.IsChecked = true;
            unlockSelected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, unlockSelected));
            Native.Check(entries.All(entry => !entry.UpdateLocked), "Bulk unlock stopped at the first visible page.");
            all.IsChecked = true;
            Console.WriteLine("PASS mixed mod locks, late grayscale artwork, lock filter, and 165-item cross-page selection.");
            Console.WriteLine("PASS 165-mod rescan with hover, single and batch updates, filter, selection and final empty update list.");
        } finally {
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }
        environment.AssertNoForbiddenIo();
    }

    private static void CheckManageActions(Window window, PageInstanceMod page)
    {
        var toolbar = (Panel)page.FindName("ManageActions");
        var buttons = toolbar.Children.OfType<Button>().ToArray();
        var index = (Button)page.FindName("BtnManageIndex");
        var icon = (DataTemplate)toolbar.FindResource("GlassResourceCommandIcon");
        double startingWidth = window.Width;
        try
        {
            foreach (int width in new[] { 740, 560, 370, 270, 740 })
            {
                window.Width = width;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                double right = 0;
                double top = buttons[0].TranslatePoint(new Point(), toolbar).Y;
                foreach (var button in buttons)
                {
                    Point p = button.TranslatePoint(new Point(), toolbar);
                    Native.Check(button.IsVisible && button.ActualWidth >= 24 &&
                        p.X >= right - .5 && Math.Abs(p.Y - top) < .5 && p.X + button.ActualWidth <= toolbar.ActualWidth + .5,
                        $"The mod toolbar command {button.Name} did not fit on the same row at width {width}.");
                    Native.Check(ReferenceEquals(button.ContentTemplate, icon) == (width < 400) &&
                        !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) && button.ToolTip is string,
                        $"The mod toolbar lost its compact representation or command label at width {width}.");
                    right = p.X + button.ActualWidth;
                }
                if (width == 270)
                {
                    Native.Call(typeof(PageInstanceMod), "SetIndexCaption", page, "读取声明 19/120");
                    Native.Check(Equals(index.ToolTip, "读取声明 19/120") && ReferenceEquals(index.ContentTemplate, icon),
                        "Index progress was lost while the mod toolbar showed icons.");
                }
            }
        }
        finally
        {
            Native.Call(typeof(PageInstanceMod), "SetIndexCaption", page, "更新依赖索引");
            window.Width = startingWidth;
        }
    }
}
