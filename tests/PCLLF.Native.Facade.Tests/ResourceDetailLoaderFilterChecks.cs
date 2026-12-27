// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicWpf;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceDetailLoaderFilterChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        CheckModern(environment);
        CheckClassic();
        CheckStarExpansion();
        CheckStarLimit();
        CheckDownloadProgress();
        CheckModernVersionActions();
        CheckModernDeepScrollWallpaper();
        environment.AssertNoForbiddenIo();
    }

    private static void CheckDualFile<TVersion>(object controller, List<TVersion> files, Panel loaders, FrameworkElement stars)
        where TVersion : ResourceVersionModelData {
        var dual = files.Single(file => file.Id == "both");
        dual.ResourceType = ResourceTypes.ModOrDataPack;
        Native.Set(controller, "TargetResourceType", ResourceTypes.DataPack);
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        var packs = (List<TVersion>)Native.Call(controller.GetType(), "GetResults", controller)!;
        Native.Check(packs.Count == 1 && ReferenceEquals(packs[0], dual) && loaders.Visibility == Visibility.Collapsed &&
            stars.Visibility == Visibility.Collapsed && !stars.IsEnabled,
            "Data pack detail must include dual files, exclude mod-only files and hide mod loaders.");
        Native.Set(controller, "TargetResourceType", ResourceTypes.Mod);
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        var mods = (List<TVersion>)Native.Call(controller.GetType(), "GetResults", controller)!;
        Native.Check(mods.Count == files.Count && mods.Contains(dual) && loaders.Visibility == Visibility.Visible &&
            stars.Visibility == Visibility.Visible && stars.IsEnabled,
            "Returning to mod detail must retain dual files and restore the loader choices.");
    }

    private static void CheckModernVersionActions() {
        var root = new Grid();
        root.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        var resources = new GlassPageResources(root);
        resources.ApplyPalette();
        var row = new GlassResourceVersionRow(resources);
        root.Children.Add(row);
        var version = File<ResourceVersion>("PackFile", "1.21.1", ModLoaders.Fabric);
        row.Configure(version, "Fixture modpack", ModBase.PathImage + "ReleaseTypes/Release.png");
        int installed = 0, saved = 0;
        row.Handle = (_, _) => installed++;
        row.ShowSave((sender, _) => {
            Native.Check(sender is Button { Parent: GlassResourceVersionRow parent } &&
                ReferenceEquals(parent.Tag, version), "Save action lost the version row expected by the downloader.");
            saved++;
        });
        Native.Check(row.Children.Count == 1, "An unvisited version row constructed its save button.");
        double saveSlot = row.ColumnDefinitions[1].Width.Value;
        void Hover(bool over) {
            row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) {
                RoutedEvent = over ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent
            });
        }
        Hover(true);
        var save = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "另存为");
        Native.Check(save.Visibility == Visibility.Visible && save.Content is System.Windows.Shapes.Path &&
            ReferenceEquals(row.Background, row.TryFindResource("GlassPresentationHoverBand")),
            "Modpack version hover must use the shared band and show the compact save action.");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(saved == 1 && installed == 1, "Install and save actions did not stay independent.");
        Hover(false);
        Native.Check(save.Visibility == Visibility.Hidden && row.Background == Brushes.Transparent &&
            row.ColumnDefinitions[1].Width.Value == saveSlot, "Leaving the row changed its layout or left hover chrome visible.");
        var ordinary = new GlassResourceVersionRow(resources);
        root.Children.Add(ordinary);
        ordinary.Configure(version, "Fixture resource", ModBase.PathImage + "ReleaseTypes/Release.png");
        Native.Check(ReferenceEquals(((Image)Native.Get(row, "_logo")!).Source, ((Image)Native.Get(ordinary, "_logo")!).Source),
            "Matching release icons were decoded separately for identical version rows.");
    }

    private static void CheckModernDeepScrollWallpaper()
    {
        object[] arguments = Arguments(new ResourceProject(ProjectMetadata()));
        arguments[2] = "";
        arguments[3] = ModLoaders.None;
        using var page = new GlassResourceDetailPage(null!, arguments);
        const int width = 840, height = 560;
        var colors = new DrawingVisual();
        using (DrawingContext drawing = colors.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Crimson, null, new Rect(0, 0, width / 2, height));
            drawing.DrawRectangle(Brushes.DeepSkyBlue, null, new Rect(width / 2, 0, width / 2, height));
        }
        var wallpaper = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        wallpaper.Render(colors);
        wallpaper.Freeze();
        var image = new Image { Source = wallpaper, Stretch = Stretch.Fill };
        var root = new Grid { Width = width, Height = height, Children = { image, page } };
        if (!GlassMaterial.AllowsTransparency(root)) return;
        GlassMaterial.SetWallpaperSource(root, wallpaper);
        GlassMaterial.SetWallpaperHost(root, image);
        var window = new Window {
            Width = width, Height = height, Left = -26000, Top = -26000, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false, Content = root
        };
        try {
            page.Open(loadData: false);
            var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
            loader.Output = (from minor in Enumerable.Range(8, 14)
                             from patch in Enumerable.Range(1, 6)
                             let version = $"1.{minor}.{patch}"
                             select File<ResourceVersion>(version, version, ModLoaders.Forge | ModLoaders.Fabric)).ToList();
            object controller = Native.Get(page, "_detail")!;
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            var panel = (Panel)Native.Get(page, "_groups")!;
            var cards = panel.Children.OfType<GlassResourceVersionCard>().ToArray();
            Native.Check(cards.Length >= 120, "The deep-scroll fixture did not create a long resource version list.");
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Rect?[] previousSamples = cards.Select(BrushViewport).ToArray();

            foreach (int index in new[] { 0, 16, 42, 85, 120, cards.Length - 5, 42, 0 })
            {
                var surface = (GlassSurface)cards[index].Content;
                double position = surface.TranslatePoint(new Point(), root).Y + page.Scroll.VerticalOffset;
                double offset = Math.Clamp(position - 175, 0, page.Scroll.ScrollableHeight);
                page.Scroll.ScrollToVerticalOffset(offset);
                VisualAssetChecks.Pump(() => Math.Abs(page.Scroll.VerticalOffset - offset) < 1.1, "scroll resource details to " + cards[index].Title);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                double center = surface.TranslatePoint(new Point(0, surface.ActualHeight / 2), root).Y;
                var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                rendered.Render(root);
                Rect?[] currentSamples = cards.Select(BrushViewport).ToArray();
                int updates = currentSamples.Where((sample, i) => sample != previousSamples[i]).Count();
                int visibleCards = cards.Count(card => {
                    double top = card.TranslatePoint(new Point(), root).Y;
                    return top < height && top + card.ActualHeight > 0;
                });
                Native.Check(updates <= visibleCards, $"Scrolling updated {updates} wallpaper samples for {visibleCards} visible version cards.");
                previousSamples = currentSamples;
                var left = new byte[4];
                var right = new byte[4];
                rendered.CopyPixels(new Int32Rect(width * 3 / 8, (int)center, 1, 1), left, 4, 0);
                rendered.CopyPixels(new Int32Rect(width * 5 / 8, (int)center, 1, 1), right, 4, 0);
                Native.Check(left[2] > right[2] + 24 && right[0] > left[0] + 24,
                    $"The resource detail card lost its frost sample at offset {offset:F0} ({cards[index].Title}). " +
                    $"Red {left[2]}/{right[2]}, blue {left[0]}/{right[0]}.");
                var transition = new byte[16];
                rendered.CopyPixels(new Int32Rect(width / 2 - 2, (int)center, 4, 1), transition, 16, 0);
                Native.Check(Math.Abs(transition[2] - transition[14]) < 36,
                    $"The resource detail card showed a sharp wallpaper edge after scrolling to {cards[index].Title}.");
            }
            Console.WriteLine($"PASS wallpaper frost through {cards.Length} download detail cards at eight down/up scroll positions.");
        } finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }

        static Rect? BrushViewport(GlassResourceVersionCard card) {
            object material = Native.Get(card.Content, "_material")!;
            object plane = Native.Get(material, "_wallpaper")!;
            return (Native.Get(plane, "_brush") as ImageBrush)?.Viewport;
        }
    }

    private static void CheckDownloadProgress()
    {
        var version = Files<ResourceVersion>()[0];
        Native.Check(ModDownloadInstaller.MatchesEnvironment(version, "1.21.1", ModLoaders.Forge) &&
            !ModDownloadInstaller.MatchesEnvironment(version, "1.20.1", ModLoaders.Forge) &&
            !ModDownloadInstaller.MatchesEnvironment(version, "1.21.1", ModLoaders.NeoForge),
            "Basic compatibility must require both Minecraft and loader matches, including multi-loader files.");
        try {
            ModDownloadInstaller.ModTarget("mods", "../outside.jar");
            throw new InvalidOperationException("Direct download accepted a path outside mods.");
        } catch (IOException) { }

        int runs = 0;
        var view = new ModDownloadProgressView("Fixture", true, true, panel => {
            runs++;
            return Task.CompletedTask;
        });
        Native.Check(view.Children[0] is BlockCurveLoader { IsActive: true } && !view.Children.OfType<ProgressBar>().Any(),
            "Modern Mod checks must reuse the workspace loading icon.");
        var request = new ModMain.MyMsgBoxConverter { Title = "正在检测 Mod", Text = "",
            Button1 = "跳过兼容性检测", Button2 = "取消下载", ContentFactory = () => view };
        using var dialog = Native.Dialog(request);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Native.Call(dialog.GetType(), "Invoke", dialog, 1);
        Native.Check(runs == 0 && !request.IsExited && view.Compatibility.IsCancellationRequested &&
            !view.Cancellation.IsCancellationRequested, "Skip dismissed prerequisite checks or blocked the first render.");
        VisualAssetChecks.Pump(() => request.IsExited, "automatic download check dialog completion");
        Native.Check(runs == 1 && view.Completed && view.Failure is null, "Skip must finish required checks exactly once.");
        view.Detach();

        var canceled = new ModDownloadProgressView("Canceled", false, true, _ => { runs++; return Task.CompletedTask; });
        canceled.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        canceled.Detach();
        VisualAssetChecks.Drain();
        Native.Check(!canceled.Completed && canceled.Cancellation.IsCancellationRequested && runs == 1,
            "A dismissed check started late or submitted a download.");
    }

    private static void StarEntry<TVersion>(object controller) where TVersion : ResourceVersionModelData, new() {
        var files = Files<TVersion>();
        files[0].Display = files[1].Display = "Same title";
        files[0].RequiredDependencyReferences = [new("FirstLib", null)];
        files[1].RequiredDependencyReferences = [new("SecondLib", null)];
        var project = new ResourceProject(ProjectMetadata());
        var first = ModStarNetwork.ForVersion(project, files[0], _ => null);
        var second = ModStarNetwork.ForVersion(project, files[1], _ => null);
        Native.Check(first.Select(first.Origin, 50).Nodes.Last().Name == "FirstLib" &&
            second.Select(second.Origin, 50).Nodes.Last().Name == "SecondLib", "Different file requirements were merged.");
        var rows = new StackPanel { Tag = files.ToList() };
        Native.Call(controller.GetType(), "InitializeStackResourceVersions", controller, rows);
        Native.Check(rows.Children.OfType<FrameworkElement>().Count(row =>
            AutomationProperties.GetAutomationId(row) == "Resource.ModStars") == 1, "Missing download star map.");
        Grid dialog = files is List<ResourceVersion> modern
            ? new ModStarDialog(project, modern)
            : new classic::PCL.ModStarDialog(new classic::PCL.ResourceProject(ProjectMetadata()),
                files.Cast<classic::PCL.ResourceVersion>().ToList());
        var picker = ((StackPanel)dialog.Children[0]).Children.OfType<ComboBox>().Single();
        Native.Check(picker.Items.Count == 3 && !Equals(picker.Items[0], picker.Items[1]), "Ambiguous version names in the star picker.");
        var scene = (Canvas)Native.Get(dialog.Children[1], "scene")!;
        string[] Shown() => scene.Children.OfType<Border>().Select(b => ((ModStarNetwork.Node)b.Tag).Name).ToArray();
        Native.Check(Shown().Contains("FirstLib") && !Shown().Contains("SecondLib"), "Wrong initial star version.");
        picker.SelectedIndex = 1;
        Native.Check(!Shown().Contains("FirstLib") && Shown().Contains("SecondLib"), "The star picker kept stale dependencies.");
        picker.SelectedIndex = 2;
        Native.Check(Shown().Length == 1, "A file without dependencies reused another file's graph.");
    }

    private static void CheckProjectAction<TVersion>(object controller, FrameworkElement stars, List<TVersion> files)
        where TVersion : ResourceVersionModelData, new() {
        IReadOnlyList<TVersion> Current() => (IReadOnlyList<TVersion>)Native.Property(controller.GetType(), "StarVersions").GetValue(controller)!;
        Native.Check(AutomationProperties.GetAutomationId(stars) == "Resource.ProjectStars" &&
            stars.Visibility == Visibility.Visible, "The project star action is missing or hidden.");
        Native.Check(stars.IsEnabled, "A successful file list left the project star action disabled.");
        Native.Check(Current().SequenceEqual(files), "The star picker was restricted to a filter or expanded card.");
        var foreign = Files<TVersion>()[0];
        foreign.ProjectId = "another-project";
        foreign.Id = "foreign";
        Native.Call(controller.GetType(), "RefreshStars", controller, new List<TVersion> { files[0], files[0], foreign });
        Native.Check(Current().Count == 1 && Current()[0] == files[0], "A duplicate or unrelated file leaked into the star picker.");
        Native.Call(controller.GetType(), "RefreshStars", controller, new List<TVersion>());
        Native.Check(!stars.IsEnabled && Current().Count == 0, "An empty reply left the previous project's graph enabled.");
        Native.Set(controller, "TargetResourceType", ResourceTypes.ModPack);
        Native.Call(controller.GetType(), "RefreshStars", controller, files);
        Native.Check(stars.Visibility == Visibility.Collapsed && Current().Count == 0, "A modpack exposed a Mod star map.");
        Native.Set(controller, "TargetResourceType", ResourceTypes.Mod);
        Native.Call(controller.GetType(), "RefreshStars", controller, files);
    }

    private static void CheckStarExpansion() {
        var project = new ResourceProject(ProjectMetadata());
        var files = Files<ResourceVersion>();
        files[0].RequiredDependencyReferences = [new("shared", "pinned")];
        var edges = Enumerable.Range(1, 64).Select(i => new ModStarNetwork.Relation("Extension" + i, "shared", "Fixture source")).ToList();
        edges.Add(new("shared", "optional", "Fixture association", Related: true));
        edges.Add(new(project.Id!, "stale", "Wrong version"));
        var graph = ModStarNetwork.ForVersion(project, files[0], _ => null, edges);
        var all = graph.Select(graph.Origin, 100);
        Native.Check(all.Total == 67 && all.Nodes.All(n => n.Name != "stale") &&
            all.Nodes.Single(n => n.Name == "shared").Detail.Contains("pinned") &&
            all.Links.Count(l => l.Related) == 1 && graph.Select(graph.Origin, 50).Nodes.Count == 50,
            "Platform expansion discarded exact-file evidence or mixed in another version.");

        var slow = new TaskCompletionSource<ModStarRelations.Page>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var detached = new TaskCompletionSource<ModStarRelations.Page>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pages = 0;
        int attempts = 0;
        Action<IReadOnlyList<ModStarNetwork.Relation>>? stale = null;
        var dialog = new ModStarDialog(project, files, (owner, file, previous, publish, token) => {
            if (file == files[0]) {
                if (started.TrySetResult(token)) {
                    stale = publish;
                    publish([new("Preview", owner.Id!, "Fixture source"), new("Sibling", "shared", "Fixture library")]);
                    return slow.Task;
                }
                unloading.TrySetResult(token);
                return detached.Task;
            }
            if (file == files[2]) {
                if (++attempts == 1) throw new IOException("Synthetic graph lookup error.");
                if (attempts == 2) return Task.FromResult(new ModStarRelations.Page(
                    [new("Retained", owner.Id!, "First partial response")], Incomplete: true));
                Native.Check(previous?.Incomplete == true && previous.Relations.Any(r => r.OwnerId == "Retained"),
                    "The dialog forgot a partial first page.");
                return Task.FromResult(new ModStarRelations.Page(
                    [.. previous!.Relations, new("Recovered", owner.Id!, "Retried source")]));
            }
            if (previous != null) return Task.FromResult(++pages switch {
                1 => previous with { Incomplete = true },
                2 => previous with { NextOffset = 72 },
                _ => new ModStarRelations.Page([.. previous.Relations, new("Added", owner.Id!, "Fixture file")])
            });
            return Task.FromResult(new ModStarRelations.Page([new("Active", owner.Id!, "Fixture source")], NextOffset: 36));
        });
        dialog.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        var picker = ((StackPanel)dialog.Children[0]).Children.OfType<ComboBox>().Single();
        var note = ((StackPanel)dialog.Children[0]).Children.OfType<TextBlock>().Single();
        var map = (ModStarMap)dialog.Children[1];
        var scene = (Canvas)Native.Get(map, "scene")!;
        var actions = ((WrapPanel)map.Children[0]).Children.OfType<StackPanel>().Single();
        var retry = actions.Children.OfType<Button>().Single();
        Native.Check(AutomationProperties.GetAutomationId(retry) == "ModStars.Retry", "Manual paging is still present.");
        string failed = LauncherText.Get("部分查询未完成，已保留查到的关系。");
        var count = (TextBlock)Native.Get(map, "summary")!;
        bool Has(string name) => scene.Children.OfType<Border>().Any(n => ((ModStarNetwork.Node)n.Tag).Name == name);
        var window = new Window { Width = 960, Height = 540, Left = -26000, Top = -26000, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false, Content = dialog };
        try {
            window.Show();
            VisualAssetChecks.Pump(() => Has("Preview"), "the first batch without waiting for the whole query");
            Native.Check(count.Text == LauncherText.Format("已找到 {0} 个模组", 4), "The initial graph presented an incomplete count as final.");
            Border Node(string name) => scene.Children.OfType<Border>().Single(n => ((ModStarNetwork.Node)n.Tag).Name == name);
            Native.Check(Node("Preview").BorderBrush != Node("Sibling").BorderBrush &&
                Node("Sibling").ToolTip.ToString()!.Contains(LauncherText.Format("需要 {0}", "shared")),
                "An unrelated consumer of the same library looked like a direct add-on.");
            // Programmatic selection does not necessarily provide a WPF synchronization context.
            var context = SynchronizationContext.Current;
            try {
                SynchronizationContext.SetSynchronizationContext(null);
                picker.SelectedIndex = 1;
            } finally { SynchronizationContext.SetSynchronizationContext(context); }
            VisualAssetChecks.Pump(() => Has("Active"), "the current file's reverse dependencies");
            stale!(edges);
            slow.TrySetResult(new(edges));
            VisualAssetChecks.Observe(80);
            Native.Check(started.Task.Result.IsCancellationRequested && Has("Active") && !Has("shared"),
                "A late graph reply replaced the selected file.");
            VisualAssetChecks.Pump(() => note.Text.Contains(failed), "automatic page failure notice");
            Native.Check(pages == 1 && Has("Active") && retry.IsVisible && retry.IsEnabled && !map.IsSearching,
                "A failed automatic page erased results or started an unbounded retry.");
            Native.Call(typeof(ModStarMap), "Zoom", map, new Point(120, 100), 1.4);
            var camera = (MatrixTransform)Native.Get(map, "camera")!;
            double scale = camera.Matrix.M11;
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => Has("Added") && !map.IsSearching, "retry and advance past a duplicate-only page");
            Native.Check(pages == 3 && Has("Active") && !retry.IsVisible && Math.Abs(scale - camera.Matrix.M11) < .001,
                "Retry did not resume at the failed cursor, preserve earlier results and keep the zoom.");
            picker.SelectedIndex = 2;
            VisualAssetChecks.Pump(() => note.Text.Contains(failed), "failed expansion fallback");
            Native.Check(scene.Children.OfType<Border>().Count() == 1, "A lookup failure kept a previous version's associations.");
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => Has("Retained") && !map.IsSearching, "partial first page");
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => !map.IsSearching, "first-page retry completion");
            Native.Check(Has("Retained") && Has("Recovered") && !retry.IsVisible, "Retry lost a confirmed first-page relationship.");
            picker.SelectedIndex = 0;
            VisualAssetChecks.Pump(() => unloading.Task.IsCompleted, "the next graph expansion");
            window.Content = null;
            VisualAssetChecks.Pump(() => unloading.Task.Result.IsCancellationRequested, "graph unload cancels the old request");
            detached.TrySetResult(new(edges));
            VisualAssetChecks.Observe(80);
            Native.Check(Has("shared") && !Has("Extension1"), "A detached graph accepted network results.");
            picker.SelectedIndex = 1;
            window.Content = dialog;
            VisualAssetChecks.Pump(() => Has("Active"), "a reloaded graph retrieves the active version");
        } finally {
            slow.TrySetResult(new(edges));
            detached.TrySetResult(new(edges));
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckStarLimit() {
        var project = new ResourceProject(ProjectMetadata());
        var files = Files<ResourceVersion>();
        var inFlight = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<ModStarRelations.Page>(TaskCreationOptions.RunContinuationsAsynchronously);
        var offsets = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var dialog = new ModStarDialog(project, files, (owner, file, previous, publish, token) => {
            int offset = previous?.NextOffset ?? 0;
            offsets.Enqueue(offset);
            if (offset == 108 && inFlight.TrySetResult(token)) return delayed.Task;
            int count = offset switch { 0 => 18, 36 => 41, 72 => 62, 108 => 80, _ => 105 };
            var rows = Enumerable.Range(1, count - 1).Select(i =>
                new ModStarNetwork.Relation("Consumer" + i, owner.Id!, "Fixture")).ToArray();
            return Task.FromResult(new ModStarRelations.Page(rows, NextOffset: offset + 36));
        });
        dialog.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        var map = (ModStarMap)dialog.Children[1];
        var limit = (ComboBox)Native.Get(map, "limit")!;
        var scene = (Canvas)Native.Get(map, "scene")!;
        int Shown() => scene.Children.OfType<Border>().Count();
        var host = new Window { Width = 960, Height = 540, Left = -26000, Top = -26000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Content = dialog };
        try {
            host.Show();
            VisualAssetChecks.Pump(() => Shown() == 50 && !map.IsSearching, "automatic fill to default cap");
            Native.Check(map.TotalNodes == 62 && offsets.SequenceEqual([0, 36, 72]), "Continued past the default cap.");
            limit.SelectedItem = 15;
            limit.SelectedItem = 30;
            Native.Check(Shown() == 30 && offsets.Count == 3 && !map.IsSearching, "A covered limit restarted the search.");
            limit.SelectedItem = 100;
            VisualAssetChecks.Pump(() => inFlight.Task.IsCompleted, "resume at cursor 108");
            limit.SelectedItem = 50;
            Native.Check(inFlight.Task.Result.IsCancellationRequested && !map.IsSearching && Shown() == 50,
                "Lowering the limit did not cancel the excess request.");
            limit.SelectedItem = 100;
            VisualAssetChecks.Pump(() => Shown() == 100 && !map.IsSearching, "auto-fill the raised limit");
            delayed.TrySetResult(new([]));
            VisualAssetChecks.Observe(80);
            Native.Check(map.TotalNodes == 105 && Shown() == 100 && offsets.SequenceEqual([0, 36, 72, 108, 108, 144]),
                "Stale result leaked through, extra request was started or the canceled cursor was skipped.");
        } finally {
            delayed.TrySetResult(new([]));
            host.Close();
            VisualAssetChecks.Drain();
        }
        Console.WriteLine("PASS automatic star paging: fill, reuse, cancel, resume and reject stale results.");
    }

    private static void CheckModern(FixtureEnvironment environment)
    {
        using var page = new GlassResourceDetailPage(null!, Arguments(new ResourceProject(ProjectMetadata())));
        page.Open(loadData: false);
        var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
        loader.Output = Files<ResourceVersion>();
        object controller = Native.Get(page, "_detail")!;
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        var versions = (Panel)Native.Get(page, "_filtration")!;
        var loaders = (Panel)Native.Get(page, "_loaderFiltration")!;
        var results = (Panel)Native.Get(page, "_groups")!;
        Check(versions, loaders, results,
            panel => panel.Children.OfType<RadioButton>().Single(button => button.IsChecked == true).Content.ToString()!,
            (panel, text) => {
                var button = panel.Children.OfType<RadioButton>().Single(candidate => Equals(candidate.Content, text));
                button.IsChecked = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            },
            panel => panel.Children.OfType<GlassResourceVersionCard>().Select(card => card.Title).ToArray());
        var stars = (FrameworkElement)Native.Get(page, "_stars")!;
        CheckProjectAction(controller, stars, loader.Output);
        loader.Output.RemoveAll(file => file.Id == "older");
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        CheckSingleVersion(versions, loaders, (FrameworkElement)Native.Get(page, "_filterCard")!);
        CheckDualFile(controller, loader.Output, loaders, stars);
        StarEntry<ResourceVersion>(controller);
        var downloads = (ResourceDetailDownloadHost<ModLoader.LoaderBase, ModNet.NetFile, ResourceVersion, ModMinecraft.McInstance>)
            Native.Get(controller, "download")!;
        var selected = BackupResourceChecks.Instance(Path.Combine(environment.Data, "versions", "selected"));
        var target = BackupResourceChecks.Instance(Path.Combine(environment.Data, "versions", "target"));
        var rows = new StackPanel { Tag = Files<ResourceVersion>() };
        Native.Call(controller.GetType(), "InitializeStackResourceVersions", controller, rows);
        var row = rows.Children.OfType<GlassResourceVersionRow>().First();
        int picked = 0, blocked = 0, submitted = 0;
        var installs = new List<ModMinecraft.McInstance?>();
        downloads.SelectedInstance = () => selected;
        downloads.InstallMod = (_, _, leaf, _, instance) => {
            Native.Check(Path.GetFileName(leaf) == leaf && leaf.EndsWith(".jar"), "Expected a safe Mod leaf.");
            installs.Add(instance);
        };
        downloads.CachedFolders = new ResourceDownloadFolderHistory();
        string destination = Path.Combine(selected.PathIndie, "mods", "nested", "test.jar");
        downloads.SaveFile = (_, _, _, _) => { picked++; return destination; };
        downloads.Hint = (_, kind) => { if (kind == 1) blocked++; };
        downloads.NetFile = (_, _, _, _, _) => { submitted++; throw new InvalidOperationException(); };
        void Install() => ((Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Install();
        Native.Set(controller, "DownloadTargetInstance", target);
        var previous = PackGuard.ReadPolicy;
        int prompts = 0;
        try {
            PackGuard.ReadPolicy = () => new ModpackPolicy { [PackFeature.Mods] = PackAccess.Warn };
            downloads.ConfirmModAction = _ => ++prompts == 2;
            Install();
            Native.Check(prompts == 1 && installs.Count == 1, "Canceling the Mod warning still started installation");
            Install();
            Native.Check(prompts == 2, "The detail page must ask exactly once per attempt");
        } finally { downloads.ConfirmModAction = null; PackGuard.ReadPolicy = previous; }
        Native.Check(picked == 0 && installs.SequenceEqual([selected, target]), "Click did not directly use the selected or explicit instance.");
        row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
        var save = row.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "另存为");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        destination = Path.Combine(target.PathIndie, "MODS", "test.jar");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(picked == 2 && blocked == 2 && installs.Count == 2 && submitted == 0 &&
            !ResourceDownloadFolderHistory.IsModDestination(Path.Combine(selected.PathIndie, "mods-old", "test.jar"),
                Path.Combine(selected.PathIndie, "mods")), "Save As did not enforce the mods directory boundary.");
    }

    private static void CheckClassicStarLimit() {
        int calls = 0;
        var project = new classic::PCL.ResourceProject(ProjectMetadata());
        var dialog = new classic::PCL.ModStarDialog(project, Files<classic::PCL.ResourceVersion>(), (owner, file, previous, _, _) => {
            int n = Interlocked.Increment(ref calls);
            var rows = Enumerable.Range(1, n == 1 ? 20 : 53)
                .Select(i => new ModStarNetwork.Relation("Test" + i, owner.Id!, "Fixture")).ToArray();
            return Task.FromResult(new classic::PCL.ModStarRelations.Page(rows, NextOffset: 36 * n));
        });
        var map = (classicWpf::PCLCS.ModStarMap)dialog.Children[1];
        var limit = (ComboBox)Native.Get(map, "limit")!;
        var scene = (Canvas)Native.Get(map, "scene")!;
        var host = new Window { Width = 930, Height = 510, Left = -26000, Top = -26000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Content = dialog };
        try {
            host.Show();
            VisualAssetChecks.Pump(() => !map.IsSearching && map.TotalNodes == 54, "classic automatic paging");
            Native.Check(calls == 2 && scene.Children.OfType<Border>().Count() == 50, "Classic missed the default cap.");
            limit.SelectedItem = 100;
            VisualAssetChecks.Pump(() => !map.IsSearching && calls >= 3, "classic no-progress stop");
            Native.Check(calls == 5 && scene.Children.OfType<Border>().Count() == 54,
                "Duplicate pages produced extra nodes or an unbounded lookup.");
            Console.WriteLine("PASS classic star paging and duplicate-only stopping condition.");
        } finally {
            host.Close();
            VisualAssetChecks.Drain();
        }
    }

    private static void CheckClassic()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        var originalWindow = classic::PCL.ModMain.FrmMain;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var window = (classic::PCL.FormMain)RuntimeHelpers.GetUninitializedObject(typeof(classic::PCL.FormMain));
            window.PageCurrent = new classic::PCL.FormMain.PageStackData {
                Page = classic::PCL.FormMain.PageType.ResourceDetail,
                Additional = Arguments(new classic::PCL.ResourceProject(ProjectMetadata()))
            };
            classic::PCL.ModMain.FrmMain = window;
            var page = new classic::PCL.PageDownloadResourceDetail(autoRun: false);
            var translate = (FrameworkElement)page.FindName("BtnIntroTranslate");
            var actions = (WrapPanel)translate.Parent;
            var notes = actions.Children.OfType<classic::PCL.MyButton>().Single(button => button.Text == "资源备注");
            foreach (int width in new[] { 850, 640 }) {
                actions.Measure(new Size(width, double.PositiveInfinity));
                actions.Arrange(new Rect(0, 0, width, actions.DesiredSize.Height));
                var end = translate.TranslatePoint(new Point(translate.ActualWidth, translate.ActualHeight), actions);
                var start = notes.TranslatePoint(new Point(), actions);
                Native.Check(width == 850 ? start.X - end.X >= 19 : start.Y - end.Y >= 7,
                    $"Translate and note actions are too close at width {width}.");
            }
            var loader = (classic::PCL.ModLoader.LoaderTask<int, List<classic::PCL.ResourceVersion>>)Native.Get(page, "ResourceFileLoader")!;
            Native.Check(loader.State == classic::PCL.ModBase.LoadState.Waiting, "The offline fixture started a real resource request.");
            loader.Output = Files<classic::PCL.ResourceVersion>();
            object controller = Native.Property(page.GetType(), "Service").GetValue(page)!;
            Native.Call(controller.GetType(), "LoadPageArguments", controller);
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            var loaders = (Panel)page.FindName("PanLoaderFilter");
            Check(page.PanFilter, loaders, page.PanResults,
                panel => panel.Children.OfType<classic::PCL.MyRadioButton>().Single(button => button.Checked).Text,
                (panel, text) => panel.Children.OfType<classic::PCL.MyRadioButton>().Single(button => button.Text == text).PerformClick(),
                panel => panel.Children.OfType<classic::PCL.MyCard>().Select(card => card.Title).ToArray());
            var stars = (FrameworkElement)page.FindName("BtnIntroStars");
            CheckProjectAction(controller, stars, loader.Output);
            loader.State = classic::PCL.ModBase.LoadState.Failed;
            Native.Call(controller.GetType(), "LoadState", controller);
            Native.Check(!stars.IsEnabled, "A failed request left the previous star action enabled.");
            loader.State = classic::PCL.ModBase.LoadState.Finished;
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            CheckProjectAction(controller, stars, loader.Output);
            loader.Output.RemoveAll(file => file.Id == "older");
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            CheckSingleVersion(page.PanFilter, loaders, page.CardFilter);
            CheckDualFile(controller, loader.Output, loaders, stars);
            StarEntry<classic::PCL.ResourceVersion>(controller);
            CheckClassicStarLimit();
            foreach (var type in new[] { ResourceTypes.Mod, ResourceTypes.Map, ResourceTypes.DataPack, ResourceTypes.Shader, ResourceTypes.ResourcePack, ResourceTypes.ModPack }) {
                var file = Files<classic::PCL.ResourceVersion>()[0];
                file.ResourceType = type;
                var rows = new StackPanel { Tag = new List<classic::PCL.ResourceVersion> { file } };
                Native.Set(controller, "TargetResourceType", type);
                Native.Call(controller.GetType(), "InitializeStackResourceVersions", controller, rows);
                var row = rows.Children.OfType<classic::PCL.MyVirtualizingElement<classic::PCL.MyListItem>>().First().Init();
                Native.Check(row.Buttons.Single().ToolTip?.ToString() == "另存为", $"Classic {type} row lost Save As.");
            }
            var progress = new classic::PCL.ModDownloadProgressView("Fixture", true, true, _ => Task.CompletedTask);
            Native.Check(progress.Children[0] is classic::PCL.MyLoading { ShowProgress: false } && !progress.Children.OfType<ProgressBar>().Any(),
                "Classic Mod checks must reuse the classic loading icon.");
            var request = new classic::PCL.ModMain.MyMsgBoxConverter { Title = "正在检测 Mod", Text = "",
                Button1 = "跳过兼容性检测", Button2 = "取消下载", ContentFactory = () => progress };
            var dialog = new classic::PCL.MyMsgText(request);
            dialog.Btn1_Click();
            Native.Check(!request.IsExited && progress.CompleteDialog is not null && progress.Compatibility.IsCancellationRequested &&
                !progress.Cancellation.IsCancellationRequested, "Classic Skip must keep the prerequisite dialog active.");
            progress.Detach();
        }
        finally {
            classic::PCL.ModMain.FrmMain = originalWindow;
            application.Resources = originalResources;
        }
    }

    private static void CheckSingleVersion(Panel versions, Panel loaders, FrameworkElement card)
    {
        Native.Check(versions.Visibility == Visibility.Collapsed && loaders.Visibility == Visibility.Visible &&
            card.Visibility == Visibility.Visible && loaders.Children.Count == 4,
            "A mod with one Minecraft version must still offer loader filtering.");
    }

    private static void Check(Panel versions, Panel loaders, Panel results,
        Func<Panel, string> selected, Action<Panel, string> choose, Func<Panel, string[]> titles)
    {
        Native.Check(loaders.Visibility == Visibility.Visible && loaders.Children.Count == 4 &&
            selected(versions) == "1.21.1" && selected(loaders) == "Fabric", "The details page did not preselect the target version and loader.");
        Native.Check(titles(results).SequenceEqual(["Fabric 1.21.1（所选版本）"]), "The loaded version groups did not respect the initial loader.");
        choose(loaders, "Forge");
        Native.Check(selected(versions) == "1.21.1" && selected(loaders) == "Forge" &&
            titles(results).SequenceEqual(["Forge 1.21.1"]), "A multi-loader file appeared under a different loader or lost the selected Minecraft version.");
        choose(versions, "1.20.1");
        Native.Check(selected(loaders) == "Forge" && titles(results).SequenceEqual(["Forge 1.20.1"]),
            "Changing Minecraft version cleared or bypassed the loader selection.");
        choose(loaders, "NeoForge");
        Native.Check(results.Children.Count == 0, "An unavailable loader/version combination retained unrelated versions.");
        choose(loaders, "全部加载器");
        Native.Check(selected(versions) == "1.20.1" && titles(results).SequenceEqual(["Forge 1.20.1"]),
            "Clearing the loader also cleared the Minecraft version filter.");
    }

    private static object[] Arguments(ResourceProjectModelData project) =>
        [project, new List<string>(), "1.21.1", ModLoaders.Fabric, ResourceTypes.Mod, null!];

    private static JObject ProjectMetadata() => new() {
        ["Id"] = "fixture-loader-detail", ["Platform"] = (int)ResourcePlatforms.Modrinth,
        ["Types"] = (int)ResourceTypes.Mod, ["RawName"] = "Loader filter fixture",
        ["Slug"] = "fixture-loader-detail", ["LastUpdate"] = new DateTime(2026, 11, 20), ["DownloadCount"] = 0,
        ["Description"] = "Offline fixture", ["Website"] = "https://example.invalid/fixture",
        ["ModLoaders"] = (int)(ModLoaders.Fabric | ModLoaders.NeoForge | ModLoaders.Forge),
        ["Tags"] = new JArray()
    };

    private static List<TVersion> Files<TVersion>() where TVersion : ResourceVersionModelData, new() =>
        [File<TVersion>("both", "1.21.1", ModLoaders.Forge | ModLoaders.Fabric), File<TVersion>("older", "1.20.1", ModLoaders.Forge),
            File<TVersion>("neo", "1.21.1", ModLoaders.NeoForge)];

    private static TVersion File<TVersion>(string id, string version, ModLoaders loaders) where TVersion : ResourceVersionModelData, new() =>
        new() { Id = id, FileName = id + ".jar", Display = id, GameVersions = [version], ModLoaders = loaders,
            ResourceType = ResourceTypes.Mod, ReleaseTypeCode = (int)ResourceReleaseTypes.Release, ReleaseDate = new DateTime(2026, 11, 20) };
}
