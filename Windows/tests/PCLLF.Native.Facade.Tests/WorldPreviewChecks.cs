// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Buffers.Binary;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using fNbt;
using PCL;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Automation;
using PCLLF.WorldPreview.Wpf;
using PCLLF.WorldPreview.Core;
using SchematicKit;
using System.Diagnostics;
using System.Windows.Threading;

namespace PCLLF.Native.Facade.Tests;

internal static class WorldPreviewChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        using var scope = new FileTaskScope(environment);
        string game = Path.Combine(scope.Root, "world-preview-game");
        scope.SelectMinecraft(game);
        string version = Directory.CreateDirectory(Path.Combine(game, "versions", "fixture")).FullName;
        File.WriteAllText(Path.Combine(version, "fixture.json"), """{"id":"fixture","type":"release","libraries":[]}""");
        var instance = new ModMinecraft.McInstance(version);
        FileTaskScope.CacheInstance(instance);
        string folder = Path.Combine(instance.PathIndie, "saves", "preview");
        Native.Check(Native.Full(folder).StartsWith(Native.Full(game) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "world path");
        Directory.CreateDirectory(Path.Combine(folder, "region"));
        var nbt = new NbtFile(new NbtCompound("") { new NbtInt("DataVersion",3105),
            new NbtList("sections",NbtTagType.Compound) { new NbtCompound {
                new NbtByte("Y",0),new NbtCompound("block_states") {
                    new NbtList("palette",NbtTagType.Compound) { new NbtCompound { new NbtString("Name","minecraft:stone") } }
                } } } });
        byte[] chunk = nbt.SaveToBuffer(NbtCompression.None);
        byte[] region = new byte[12288];
        region[2] = 2; region[3] = 1;
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(8192), chunk.Length + 1);
        region[8196] = 3;
        chunk.CopyTo(region, 8197);
        for (int j = 0; j < 1024; j++) { region[j * 4 + 2] = 2; region[j * 4 + 3] = 1; }
        // One real Anvil column whose blockstate, model parent and texture come from two mod JARs.
        SchematicPreviewChecks.WriteModAssets(instance);
        var modChunk = new NbtFile(new NbtCompound("") { new NbtInt("DataVersion", 3105),
            new NbtList("sections", NbtTagType.Compound) { new NbtCompound {
                new NbtByte("Y", 0), new NbtCompound("block_states") {
                    new NbtList("palette", NbtTagType.Compound) { new NbtCompound {
                        new NbtString("Name", "machines:frame"), new NbtCompound("Properties") { new NbtString("axis", "y") }
                    } }
                }
            } } }).SaveToBuffer(NbtCompression.None);
        byte[] modRegion = new byte[16384];
        region.CopyTo(modRegion, 0);
        modRegion[(25 + 7 * 32) * 4 + 2] = 3;
        BinaryPrimitives.WriteInt32BigEndian(modRegion.AsSpan(12288), modChunk.Length + 1);
        modRegion[12292] = 3;
        modChunk.CopyTo(modRegion, 12293);
        File.WriteAllBytes(Path.Combine(folder, "region", "r.0.0.mca"), modRegion);
        // Adjacent region with a 64-block step, to catch terrain-following camera motion.
        var sections = (NbtList)nbt.RootTag["sections"]!;
        var upper = (NbtCompound)sections[0].Clone();
        ((NbtByte)upper["Y"]!).Value = 4;
        sections.Add(upper);
        var cliff = nbt.SaveToBuffer(NbtCompression.None);
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(8192), cliff.Length + 1);
        cliff.CopyTo(region, 8197);
        File.WriteAllBytes(Path.Combine(folder, "region", "r.1.0.mca"), region);
        var real = Environment.GetEnvironmentVariable("PCLLF_MAP_BENCHMARK");
        if (!string.IsNullOrEmpty(real))
        {
            var regions = Path.Combine(real, "dimensions", "minecraft", "overworld", "region");
            if (ModFavoriteChecks.HeavyPreview && !Directory.Exists(regions)) regions = Path.Combine(real, "region");
            int[] coords = ModFavoriteChecks.HeavyPreview ? [-1, 0] : [-4, -3, -2];
            foreach (int x in coords) foreach (int z in coords)
            {
                string filename = $"r.{x}.{z}.mca";
                string sample = Path.Combine(regions, filename);
                if (File.Exists(sample)) File.Copy(sample, Path.Combine(folder, "region", filename), true);
            }
            if (Environment.GetEnvironmentVariable("PCLLF_MAP_CLIENT") is string jar)
                File.Copy(jar, Path.Combine(version, "fixture.jar"));
        }
        var level = new NbtFile(new NbtCompound("") { new NbtCompound("Data") { new NbtString("LevelName", "测试地图"), new NbtLong("RandomSeed", 12345) } });
        level.SaveToFile(Path.Combine(folder, "level.dat"), NbtCompression.GZip);
        var entry = new InstanceResourceEntry { Name = "preview", FullPath = folder, IsDirectory = true, CreatedUtc = Directory.GetCreationTimeUtc(folder) };
        using var preview = new GlassWorldExplorerPage(instance, entry, () => { });
        // Host the visual tree without taking Application.MainWindow from the shell tests.
        using var window = new HwndSource(new HwndSourceParameters("World preview fixture", real == null ? 850 : 1410, real == null ? 600 : 890)
        {
            WindowStyle = unchecked((int)0x80000000),
            PositionX = -30000,
            PositionY = -30000
        });
        var sync = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        void Capture(FrameworkElement target, string name)
        {
            if (Environment.GetEnvironmentVariable("PCLLF_MAP_IMAGE") is not string path) return;
            target.UpdateLayout();
            var image = new RenderTargetBitmap((int)target.ActualWidth, (int)target.ActualHeight + 24, 96, 96, PixelFormats.Pbgra32);
            image.Render(target);
            VisualAssetChecks.Save(image, Path.Combine(Path.GetDirectoryName(path)!, name + ".png"));
        }
        try
        {
            if (Environment.GetEnvironmentVariable("PCLLF_PAGE_MEMORY") == "1") {
                LauncherEntryPoint.ConfigureClassic();
                ModFavoriteChecks.SamplePreview("initial");
                foreach (bool classicStyle in new[] { true, false }) {
                    var refs = new List<WeakReference>();
                    var pages = new List<WeakReference>();
                    var viewers = new List<WeakReference>();
                    for (int round = 1; round <= (ModFavoriteChecks.HeavyPreview ? 3 : 10); round++) {
                        CycleMap(classicStyle, refs, pages, viewers);
                        ModFavoriteChecks.ReportRetention(classicStyle ? "classic map" : "modern map", round, refs);
                    }
                    Console.WriteLine($"MEM map surviving pages={pages.Count(r => r.IsAlive)}, viewers={viewers.Count(r => r.IsAlive)}");
                    Native.Check(!refs.Any(reference => reference.IsAlive), "Detached world volume retained");
                }
                return;
            }
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            void CycleMap(bool classicStyle, List<WeakReference> refs, List<WeakReference> pages, List<WeakReference> viewers) {
                using var page = classicStyle
                    ? (GlassWorldExplorerPage)classic::PCLLF.Classic.ClassicFrontend.WorldFactory!(new(instance.Name, instance.PathVersion, instance.PathIndie, () => null, entry, () => { }))
                    : new GlassWorldExplorerPage(instance, entry, () => { });
                window.RootVisual = page;
                VisualAssetChecks.Pump(() => Status(page) == "存档实景", "map load", 10000);
                var viewport = (HybridMapViewport)Native.Get(page, "map")!;
                viewport.Animations = false;
                viewport.Navigate(0, ModFavoriteChecks.HeavyPreview ? 32 : 400, ModFavoriteChecks.HeavyPreview ? -80 : 120, 319, .23);
                VisualAssetChecks.Pump(() => viewport.Sharp && viewport.ExactColumns > 80, "map 3D", 24000);
                if (ModFavoriteChecks.HeavyPreview) {
                    VisualAssetChecks.Pump(() => !viewport.IsLoading && viewport.Sharp, "map settled", 30000);
                    Console.WriteLine($"MAP {viewport.ExactColumns} exact columns, {viewport.PresentedCount} frames, {viewport.Frame!.Image.GetType().Name}");
                    ModFavoriteChecks.SamplePreview("map active");
                }
                pages.Add(new WeakReference(page));
                viewers.Add(new WeakReference(viewport));
                refs.Add(new WeakReference(viewport.Frame!.View.Volume));
                window.RootVisual = null;
                page.Dispose();
                Native.Check(viewport.TileBytes == 0 && viewport.ChunkBytes == 0 && !viewport.HasFrame, "Scene retained after closing");
            }
            window.RootVisual = preview;
            string Status(GlassWorldExplorerPage page) => ((TextBlock)Native.Get(page, "status")!).Text;
            VisualAssetChecks.Pump(() => Status(preview) == "存档实景", "read save in WPF", timeout: 15000);
            void CheckSliceHint(GlassWorldExplorerPage page)
            {
                page.UpdateLayout();
                var slider = (Slider)Native.Get(page, "slice")!;
                var hint = (Grid)Native.Get(page, "sliceHint")!;
                var column = (Grid)Native.Get(page, "levelPlate")!;
                Native.Check(slider.ToolTip == null && AutomationProperties.GetHelpText(slider).Contains("方块"),
                    "The rotated slider must not open a separate tooltip.");
                slider.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
                page.UpdateLayout();
                Native.Check(hint.Visibility == Visibility.Visible && !hint.IsHitTestVisible &&
                    hint.TranslatePoint(new Point(hint.ActualWidth, 0), page).X < column.TranslatePoint(new Point(), page).X,
                    "Slice help must stay left of the height column and ignore the pointer.");
                foreach (double x in new[] { .1, .5, .9 })
                {
                    var point = slider.TranslatePoint(new Point(slider.ActualWidth * x, slider.ActualHeight * .5), page);
                    Native.Check(page.InputHitTest(point) is DependencyObject hit && (hit == slider || slider.IsAncestorOf(hit)),
                        "Slice hint intercepted the track.");
                }
                if (page == preview) Capture(page, "slice-hint");
                slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent });
                Native.Check(hint.Visibility == Visibility.Collapsed, "Press did not dismiss slice help.");
                slider.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
                slider.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
                Native.Check(hint.Visibility == Visibility.Collapsed, "Slice help remained on mouse leave.");
            }
            CheckSliceHint(preview);
            var local = (HybridMapViewport)Native.Get(preview, "map")!;
            Native.Check(local is VoxelPreviewSurface && Native.Get(preview, "stage") is GlassVoxelStage,
                "map bypassed shared preview controls");
            local.Animations = false;
            local.Navigate(0, 400, 120, 319, .23);
            VisualAssetChecks.Pump(() => local.Is3D && local.Sharp && local.ExactColumns > 80, "stream save in 3D", 25000);
            var volume = (PCLLF.WorldPreview.Core.VoxelEngine.ChunkedVoxelVolume)local.Frame!.View.Volume;
            var block = volume.At(400 - volume.OriginX, 15, 120 - volume.OriginZ, out _);
            Native.Check(block?.State == new WorldBlock("machines:frame", "axis=y") && block.Triangles.Length == 4 &&
                block.Triangles.All(t => (t.Texture.Sample(.5f, .5f, 0) & 0xffffff) == 0xff0000),
                $"Mod save block: {block?.State}, triangles={block?.Triangles.Length}, color={block?.Top.Sample(.5f,.5f,0):X8}");
            Console.WriteLine("PASS saved mod block: Anvil palette, state properties, cross-JAR model and texture.");
            Capture(preview, "world3d");
            var initialEye = local.Frame!.View.Camera.Eye.Y;
            var initialGround = local.GroundY;
            var camera = (HybridMapCamera)Native.Get(local, "camera")!;
            camera.Pan(337.25 / local.Scale, 8 * Math.Sin(camera.Pitch * Math.PI / 180) / local.Scale);
            Native.Call(typeof(HybridMapViewport), "Schedule", local);
            VisualAssetChecks.Pump(() => !local.IsLoading && local.Sharp && local.ExactColumns > 80 &&
                ((TextBlock)Native.Get(preview, "probe")!).Text.Contains("737"), "cross region while in 3D", 25000);
            Native.Check(local.GroundY == initialGround + 64 && Math.Abs(local.Frame!.View.Camera.Eye.Y - initialEye) < .001,
                $"Panning changed camera height at a cliff (ground {initialGround}->{local.GroundY}, eye {initialEye}->{local.Frame!.View.Camera.Eye.Y}).");
            Native.Check(local.ChunkBytes <= 192L * 1024 * 1024 && local.TileBytes <= 128L * 1024 * 1024, "map memory limit");
            ((Slider)Native.Get(preview, "slice")!).Value = 7;
            VisualAssetChecks.Pump(() => local.Sharp && local.DisplayedSlice == 7 && ((TextBlock)Native.Get(preview, "probe")!).Text.Contains("Y 7 "), "cut in 3D", 10000);
            local.Navigate(0, 737, 128, 319, .72);
            Native.Check(!local.Is3D && !local.HasFrame, "leave 3D by zooming");
            local.SelectMode(WorldCameraMode.ThreeD);
            local.Navigate(0, 800, 110, 319, .9);
            Native.Check(local.Is3D, "3D lock");
            if (!string.IsNullOrEmpty(real))
            {
                local.Navigate(0, -1400, -1264, 319, .13);
                local.SelectMode(WorldCameraMode.Free);
                local.ResetHeading(-33);
                VisualAssetChecks.Pump(() => local.DisplayCenter == new ChunkKey(0, -88, -79) && !local.IsLoading &&
                    local.Sharp && local.LoadedColumns > 125, "show actual village in shared viewport", 30000);
                Capture(preview, "world-village");
                local.SetSlice(0);
                VisualAssetChecks.Pump(() => local.Sharp && local.DisplayedSlice == 0 && !local.IsLoading, "show underground", 20000);
                Capture(preview, "world-slice");
                local.SetSlice(319);
                local.SelectMode(WorldCameraMode.ThreeD);
                local.Navigate(0, -1400, -1264, 319, .43);
                VisualAssetChecks.Pump(() => local.DisplayedSlice == 319 && local.Sharp && !local.IsLoading, "horizon map", 15000);
                Capture(preview, "world-horizon");
                var terrain = local.Frame!.Image;
                var snapshot = new RenderTargetBitmap((int)local.ActualWidth, (int)local.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                snapshot.Render(local);
                int[] pixels = new int[snapshot.PixelWidth * snapshot.PixelHeight];
                snapshot.CopyPixels(pixels, snapshot.PixelWidth * 4, 0);
                int holes = pixels.Count(p => p == 0);
                Native.Check(local.ChunkBytes <= 192L*1024*1024 && local.TileBytes <= 128L*1024*1024, "wide map exceeded RAM budget");
                Console.WriteLine($"Active CPU caches: columns {local.ChunkBytes/1048576d:F1} MiB, tiles {local.TileBytes/1048576d:F1} MiB.");
                Console.WriteLine($"Horizon coverage: {pixels.Length - holes}/{pixels.Length} pixels, {local.ExactColumns} exact, {terrain.GetType().Name}.");
                Native.Check(holes < pixels.Length / 100, "missing regions beyond loaded chunk window");
                if (local.Renderer is IWpfVoxelRenderer { Enabled: true })
                {
                    var clocks = Stopwatch.StartNew();
                    int frames = 0;
                    void Present()
                    {
                        if (++frames < 100) local.ResetHeading(-33 + frames * .5);
                    }
                    local.Presented += Present;
                    local.ResetHeading(-33);
                    try { VisualAssetChecks.Pump(() => frames >= 100, "interactive map rotation", 15000); }
                    finally { local.Presented -= Present; }
                    clocks.Stop();
                    Console.WriteLine($"Shared WPF page rotation: {frames / clocks.Elapsed.TotalSeconds:F1} frames/s, {local.ActualWidth:F0} x {local.ActualHeight:F0} DIP");
                }
                local.SelectMode(WorldCameraMode.Plan);
                local.Navigate(0, -1400, -1264, 319, .6);
                VisualAssetChecks.Pump(()=>!local.HasFrame && !local.IsLoading, "return to plan",15000);
                Capture(preview,"world-plan");
                VisualAssetChecks.Pump(()=>local.ChunkBytes==0 && !local.IsRendering,"release 3D memory in idle plan view",12000);
                Native.Check(!local.HasFrame && local.TileBytes>0,"idle release removed the 2D map");
                var overlay=(CheckBox)Native.Get(preview,"overlay")!;
                overlay.IsChecked=true;
                overlay.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                local.Navigate(0,1260,1120,319,.24);
                local.SelectMode(WorldCameraMode.ThreeD);
                VisualAssetChecks.Pump(()=>local.Sharp && local.LoadedColumns>=225 && !local.IsLoading,"fill missing terrain",20000);
                Native.Check(local.ExactColumns==0,"unexplored prediction was labelled exact");
            }
            preview.Dispose();
            Native.Check(local.TileBytes == 0 && local.ChunkBytes == 0, "released scene memory");
            LauncherEntryPoint.ConfigureClassic();
            var factory = classic::PCLLF.Classic.ClassicFrontend.WorldFactory!;
            using (var save = (GlassWorldExplorerPage)factory(new(instance.Name, instance.PathVersion, instance.PathIndie, () => null, entry, () => { })))
            {
                window.RootVisual = save;
                VisualAssetChecks.Pump(() => Status(save) == "存档实景", "classic save preview", 15000);
                Native.Check(((TextBlock)Native.Get(save, "title")!).Text == "测试地图", "Classic save picked the wrong instance.");
            }
            var classicPage = new classic::PCL.ClassicWorldPage();
            classicPage.Open();
            window.RootVisual = classicPage;
            var classicExplorer = (GlassWorldExplorerPage)classicPage.Child;
            VisualAssetChecks.Pump(() => Status(classicExplorer) == "群系预测", "classic seed explorer", 20000);
            Native.Check(classicExplorer.Children.OfType<classic::PCL.MyCard>().Count() == 2, "Classic map needs native cards.");
            Capture(classicExplorer, "classic-seed");
            CheckSliceHint(classicExplorer);
            OriginalClassicFrontendChecks.CheckClassicMotion(classicPage, 2);
            var cpuMode = Settings.Entries["UiPreviewForceCpu"].ValueCache;
            bool hadMode = cpuMode.TryGetValue("", out var oldMode);
            GlassWorldExplorerPage CreateForcedPreview()
            {
                try {
                    Native.Cache("UiPreviewForceCpu", true);
                    return new GlassWorldExplorerPage();
                } finally {
                    if (hadMode) cpuMode[""] = oldMode!; else cpuMode.TryRemove("", out _);
                }
            }
            using var explorer = CreateForcedPreview();
            window.RootVisual = explorer;
            VisualAssetChecks.Pump(() => Status(explorer) == "群系预测" && ((TextBlock)Native.Get(explorer, "probe")!).Text.Contains("X "),
                "predict biomes in WPF", timeout: 20000);
            Native.Check(classicPage.Child == null && (bool)Native.Get(classicExplorer, "disposed")!, "Classic explorer remained active after leaving.");
            Capture(explorer, "seed");
            var seed = (HybridMapViewport)Native.Get(explorer, "map")!;
            Native.Check(ReferenceEquals(seed.Renderer, PCLLF.WorldPreview.Core.VoxelEngine.VoxelRayRenderer.Shared) &&
                (bool)Native.Get(seed, "forceCpu")!, "Map did not retain the CPU-only policy.");
            seed.Animations = false;
            seed.Focus3D();
            VisualAssetChecks.Pump(() => seed.Is3D && seed.Sharp && !seed.IsLoading && seed.LoadedColumns >= 225,
                "seed L0 terrain and horizon", 30000);
            Capture(explorer, "seed3d");
            seed.SelectMode(WorldCameraMode.Free);
            seed.ResetHeading(46);
            seed.Navigate(0, 320, 480, 319, .12);
            VisualAssetChecks.Pump(() => seed.Sharp && !seed.IsLoading && seed.LoadedColumns >= 225 &&
                seed.DisplayCenter == new ChunkKey(0, 20, 30), "seed 3D after flying", 20000);
            Capture(explorer, "seed-free");
            Native.Call(explorer.GetType(), "ToggleDrawer", explorer, "显示");
            VisualAssetChecks.Observe(380);
            Capture(explorer, "seed-tools");
            Native.Call(explorer.GetType(), "CloseDrawer", explorer);
            foreach (var section in new[] { "群系", "结构", "查找", "标记", "前往", "高度" })
            {
                Native.Call(explorer.GetType(), "ToggleDrawer", explorer, section);
                explorer.UpdateLayout();
                Native.Check(((StackPanel)Native.Get(explorer, "panel")!).Children.Count > 0, "empty map drawer " + section);
            }
            Native.Call(explorer.GetType(), "CloseDrawer", explorer);
            seed.SelectMode(WorldCameraMode.Plan);
            Native.Call(typeof(HybridMapViewport), "CoolDown", seed);
            Native.Check(ReferenceEquals(seed.Renderer, PCLLF.WorldPreview.Core.VoxelEngine.VoxelRayRenderer.Shared),
                "Map cooldown re-enabled the GPU.");
            var dimension = (ComboBox)Native.Get(explorer, "dimension")!;
            dimension.SelectedIndex = 1;
            dimension.SelectedIndex = 2;
            VisualAssetChecks.Pump(() => ((TextBlock)Native.Get(explorer, "probe")!).Text.Contains("the_end"), "replace dimension without stale results", timeout: 15000);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(sync);
            window.RootVisual = null;
            VisualAssetChecks.Drain();
        }
        Console.WriteLine("PASS world preview: save, 3D, seed, dimension switch.");
    }
}
