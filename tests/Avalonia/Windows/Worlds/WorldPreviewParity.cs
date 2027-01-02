// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using fNbt;
using PCLLF.Desktop.Backend;
using PCLLF.Host.Windows;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // The same single-section Anvil and Sponge v3 formats as WorldPreviewTests.
    // Program.Main owns the entire temporary profile, including these three files.
    private static void PreparePreviewFiles(Instance game)
    {
        var profile = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME") ?? throw new IOException("Missing test profile.");
        var temp = Directory.GetParent(profile);
        Check(temp != null && temp.Name.StartsWith("lf-ava-", StringComparison.Ordinal) &&
            string.Equals(temp.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase),
            "preview requires the temporary Win32 test profile");
        var root = LibraryFiles.Child(profile, "game");
        Check(game.Root == root && game.Id == "1.21.1" && game.HasDataDirectory &&
            game.Data == (game.Isolated ? LibraryFiles.Child(root, "versions/1.21.1") : root),
            "preview requires the disposable game");
        void Write(string relative, byte[] data)
        {
            var file = LibraryFiles.Child(game.Data, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(data);
        }
        Write("saves/Atlas/level.dat", new NbtFile(new NbtCompound("") { new NbtCompound("Data")
        {
            new NbtString("LevelName", "Atlas · 出生点"), new NbtInt("SpawnX", 8), new NbtInt("SpawnZ", 8),
            new NbtLong("RandomSeed", 42), new NbtInt("DataVersion", 3105)
        }}).SaveToBuffer(NbtCompression.GZip));
        var chunk = new NbtFile(new NbtCompound("")
        {
            new NbtInt("xPos", 0), new NbtInt("zPos", 0), new NbtInt("yPos", -4),
            new NbtList("sections", [new NbtCompound
            {
                new NbtByte("Y", 4),
                new NbtCompound("block_states") { new NbtList("palette", [
                    new NbtCompound { new NbtString("Name", "minecraft:grass_block") }]) },
                new NbtCompound("biomes") { new NbtList("palette", [new NbtString("minecraft:plains")]) }
            }]),
            new NbtInt("DataVersion", 3105), new NbtString("Status", "minecraft:full")
        }).SaveToBuffer(NbtCompression.ZLib);
        var region = new byte[12288];
        region[2] = 2;
        region[3] = 1;
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(4096), 1);
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(8192), chunk.Length + 1);
        region[8196] = 2;
        chunk.CopyTo(region, 8197);
        Write("saves/Atlas/region/r.0.0.mca", region);
        Write("schematics/Atlas.schem", new NbtFile(new NbtCompound("") { new NbtCompound("Schematic")
        {
            new NbtInt("Version", 3), new NbtShort("Width", 3), new NbtShort("Height", 2), new NbtShort("Length", 3),
            new NbtCompound("Blocks")
            {
                new NbtCompound("Palette")
                {
                    new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 1), new NbtInt("minecraft:sand", 2)
                },
                new NbtByteArray("Data", [1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 2, 0, 0, 0, 0])
            }
        }}).SaveToBuffer(NbtCompression.GZip));
    }

    private static async Task CheckWorldPreviewParity(Window window, Workbench vm)
    {
        var game = vm.Selected!;
        PreparePreviewFiles(game);
        bool hardware = await CheckVoxelRendering(game);
        var create = MainWindow.CreateVoxelRenderer!;
        WindowsVoxelRenderer? currentDevice = null;
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Missing desktop lifetime");
        var saved = (window.Width, window.Height, vm.Data.Motion, vm.Expanded);
        int opened = 0;
        using var watch = Window.WindowOpenedEvent.AddClassHandler<Window>((_, _) => opened++,
            RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        IEnumerable<T> Visible<T>() where T : Control =>
            host.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);
        T? Find<T>(string id) where T : Control => Visible<T>().SingleOrDefault(c =>
            AutomationProperties.GetAutomationId(c) == "WorldPreview." + id);
        T Part<T>(string id) where T : Control => Find<T>(id) ?? throw new InvalidOperationException("Missing preview " + id);
        CheckBox? Match() => Visible<CheckBox>().SingleOrDefault(c => c.Classes.Contains("resourceRowCheck") &&
            AutomationProperties.GetName(c)?.Contains("Atlas", StringComparison.Ordinal) == true);
        async Task Layout() => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        void Click(Button button)
        {
            Check(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"disabled preview action {AutomationProperties.GetName(button)}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
            Part<Control>("Viewport").RaiseEvent(args);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
            Check(args.Handled, $"unhandled preview key {modifiers} {key}");
        }
        Button SelectedTab() => Visible<Button>().Single(b => b.Classes.Contains("tab") && b.Classes.Contains("chosen"));
        void CheckOwner(Route route, Button tab, Instance? expected)
        {
            Check(opened == 0 && desktop.Windows.Count == 1 && desktop.MainWindow == window &&
                vm.Page == route && ReferenceEquals(expected, vm.Selected) && tab.IsAttachedToVisualTree() &&
                tab.IsEffectivelyVisible && tab.IsEffectivelyEnabled && tab.Classes.Contains("chosen"),
                $"{route} lost its window, sidebar or selection; opened {opened} new windows");
        }
        async Task Frame(string kind)
        {
            await Layout();
            Check(opened == 0 && Find<Control>(kind) != null, $"{kind} did not open inside the workspace");
            Check(window is MainWindow { CanLeaveWorkbench: false } main && main.WorkbenchSwitchBlockReason?.Contains("预览") == true,
                $"{kind} preview did not block shell switching");
            await Until(() => Find<Button>("Retry") != null ||
                Find<Image>("Image")?.Source is Bitmap && Find<Button>("Cancel") == null, $"render {kind}");
            await Layout();
            Check(Find<Button>("Retry") == null && Find<TextBlock>("Message") == null &&
                Part<Image>("Image").Source is Bitmap { PixelSize.Width: > 0, PixelSize.Height: > 0 },
                $"{kind} missing frame: {Find<TextBlock>("Message")?.Text}");
            if (kind == "Schematic" && hardware)
                Check(ToolTip.GetTip(Part<TextBlock>("Title")) is string tip && tip.EndsWith("\nD3D11", StringComparison.Ordinal),
                    "textured and untextured schematics use hardware");
        }
        async Task OpenRow(string command)
        {
            // Row actions are enabled only on hover or keyboard focus.
            var row = Match()!;
            Check(row.IsFocused || row.Focus(NavigationMethod.Tab), $"focus row for {command}");
            await Layout();
            Click(Visible<Button>().Single(b => AutomationProperties.GetName(b) == command ||
                b.Content as string == PCLCS.LauncherText.Get(command)));
        }
        Rect Box(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        Rect Bounds(string id) => Box(Part<Control>(id));
        void Separate(Rect area, params string[] ids)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                var box = Bounds(ids[i]);
                Check(box.Width > 0 && box.Height > 0 && area.Inflate(1.5).Contains(box),
                    $"{ids[i]} {box} outside {area} at {window.Bounds.Size}");
                for (int j = 0; j < i; j++)
                {
                    var overlap = box.Intersect(Bounds(ids[j]));
                    Check(overlap.Width < 1 || overlap.Height < 1, $"{ids[i]} overlaps {ids[j]} by {overlap} at {window.Bounds.Size}");
                }
            }
        }
        string[] modes = ["ModeAuto", "ModePlan", "ModeThreeD", "ModeFree"];
        void MapLayout()
        {
            var view = Bounds("Viewport");
            var controls = new List<string> { "Commands", "Rail", "HeightSlider", "MapStatus", "MapNavigation", "MapReadout" };
            if (view.Width >= 452 || view.Height >= 430) controls.Add("MapJump");
            else Check(Find<Control>("MapJump") == null, "compact map should hide the 3D hint");
            Separate(view, controls.ToArray());
            Separate(Bounds("Commands"), modes);
            Separate(Bounds("Rail"), "Biomes", "Structures", "Search", "Pins", "Display", "Travel");
            Separate(Bounds("MapNavigation"), "Compass", "ZoomIn", "ZoomOut");
            var height = Part<Slider>("HeightSlider");
            Check(height.Orientation == Orientation.Vertical && height.Minimum < height.Maximum &&
                Bounds("HeightSlider").Center.X > view.Center.X && Bounds("Commands").Center.Y < view.Center.Y &&
                Bounds("MapStatus").Center.Y < view.Center.Y && Bounds("MapStatus").Right <= Bounds("Commands").Left + 1 &&
                Bounds("MapNavigation").Center.Y > view.Center.Y && Bounds("MapNavigation").Center.X > view.Center.X &&
                !Part<Canvas>("Markers").IsHitTestVisible, "map corners, height range or marker hit testing");
        }
        async Task MapActions(string kind)
        {
            foreach (var id in new[] { "ModePlan", "ModeThreeD", "ModeFree", "ModePlan", "ModeAuto" })
            {
                Click(Part<Button>(id));
                await Frame(kind);
                Check(modes.All(mode => Part<Button>(mode).Classes.Contains("activeSegment") == (id == mode)),
                    $"{kind} mode selection {id}");
                if (id is "ModeThreeD" or "ModeFree")
                {
                    var tip = ToolTip.GetTip(Part<TextBlock>("Title")) as string;
                    Check(tip != null && (hardware ? tip.EndsWith("\nD3D11", StringComparison.Ordinal) :
                        tip.Contains("\nCPU · ", StringComparison.Ordinal)), $"{kind} {id} backend diagnostic");
                    Snapshot(window, $"windows-world-preview-{kind.ToLowerInvariant()}-{id}");
                    if (id == "ModeThreeD" && kind == "Save")
                    {
                        var before = Volatile.Read(ref currentDevice);
                        Check(!hardware || before is { IsDisposed: false }, "missing live device before minimize");
                        var preMinimize = Part<Image>("Image").Source;
                        Press(Key.OemPlus);
                        window.WindowState = WindowState.Minimized;
                        await Until(() => PCLCS.LauncherActivity.For(window).Sleeping && (before == null || before.IsDisposed),
                            "minimize drains in-flight requests and releases GPU resources");
                        await Task.Delay(160);
                        Check(Volatile.Read(ref currentDevice) == before, "hidden preview restarted rendering");
                        ((MainWindow)window).ShowFromHost();
                        // A Win32 restore can transiently report Normal before the last
                        // native minimize event. Let the host settle and verify both states
                        // before routing input, including the software-rendering path.
                        await Task.Delay(310);
                        // Resuming the activity can precede the asynchronously queued
                        // replacement frame. The old bitmap is still visible until then.
                        await Until(() => window.WindowState == WindowState.Normal &&
                            !PCLCS.LauncherActivity.For(window).Sleeping && Find<Image>("Image")?.Source is Bitmap resumed &&
                            !ReferenceEquals(resumed, preMinimize), "resume preview with a newly rendered frame");
                        await Frame(kind);
                        Check(!hardware || Volatile.Read(ref currentDevice) is { IsDisposed: false } after && after != before,
                            "restore recreates a device for the pending frame");

                        // Cancel while zoom is debounced, then minimize in the
                        // same UI turn, before the canceled request drains.
                        var settled = Part<Image>("Image").Source;
                        var canceledDevice = Volatile.Read(ref currentDevice);
                        Press(Key.OemMinus);
                        Click(Part<Button>("Cancel"));
                        window.WindowState = WindowState.Minimized;
                        await Until(() => PCLCS.LauncherActivity.For(window).Sleeping &&
                            (canceledDevice == null || canceledDevice.IsDisposed), "release manually canceled preview");
                        await Task.Delay(160);
                        ((MainWindow)window).ShowFromHost();
                        // A Win32 restore can transiently report Normal before the last
                        // native minimize event. Let the host settle and verify both states
                        // before routing input, including the software-rendering path.
                        await Task.Delay(310);
                        await Until(() => window.WindowState == WindowState.Normal &&
                            !PCLCS.LauncherActivity.For(window).Sleeping, "restore canceled preview");
                        await Task.Delay(180);
                        Check(Find<Button>("Retry") != null && Find<Button>("Cancel") == null &&
                            Find<TextBlock>("Message")?.Text == "已取消预览。" && Part<Image>("Image").Source == settled &&
                            Volatile.Read(ref currentDevice) == canceledDevice, "restore restarted a manually canceled preview");
                        Click(Part<Button>("Retry"));
                        await Frame(kind);
                        Check(Part<Image>("Image").Source != settled, "manual retry renders the canceled camera");
                        Console.WriteLine("PASS pause resumes interrupted requests and preserves explicit cancellation until retry");
                    }
                }
                // The save's initial .4 blocks/pixel is below the Auto 3D threshold.
                if (kind == "Save" && id == "ModePlan")
                {
                    Press(Key.OemMinus);
                    await Frame(kind);
                }
            }
            var view = Part<Control>("Viewport");
            Click(Part<Button>("Travel"));
            await Layout();
            Separate(Box(view), "Rail", "Drawer");
            Check(Part<TextBox>("TravelX").Text?.Length > 0 && Part<TextBox>("TravelZ").Text?.Length > 0 &&
                Part<Button>("TravelGo").IsEffectivelyEnabled, "map coordinate controls");
            Snapshot(window, $"windows-world-preview-{kind.ToLowerInvariant()}-travel");
            Press(Key.Escape);
            await Layout();
            Check(Find<Control>("Drawer") == null && Part<Control>("Viewport") == view,
                "Escape must dismiss travel before leaving the map");
        }
        byte[] SchematicPixels()
        {
            // Compare the rendered model alone, excluding changing labels and controls.
            using var stream = new MemoryStream();
            ((Bitmap)Part<Image>("Image").Source!).Save(stream, new PngBitmapEncoderOptions());
            return stream.ToArray();
        }
        async Task SchematicActions()
        {
            var details = Part<Button>("Details");
            Click(details);
            await Layout();
            var card = window.GetVisualDescendants().OfType<Border>().Single(b =>
                b.IsEffectivelyVisible && b.Classes.Contains("messageCard"));
            Check(opened == 0 && !details.IsEffectivelyEnabled && card.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Atlas"), "in-window schematic details for the selected file");
            Snapshot(window, "windows-world-preview-schematic-details");
            Click(card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, PCLCS.LauncherText.Get("确定"))));
            await Until(() => details.IsEffectivelyEnabled && !card.IsAttachedToVisualTree(), "return to the schematic from details");

            var toggle = Part<ToggleButton>("LayerSwitch");
            var layers = Part<Slider>("Layers");
            var label = Part<TextBlock>("LayerLabel");
            var all = PCLCS.LauncherText.Get("全部层");
            Check(toggle.IsChecked == false && !layers.IsEffectivelyEnabled && layers.Minimum == 0 && layers.Maximum == 1 &&
                label.Text == all, "two-layer schematic initial state");
            var lit = SchematicPixels();
            foreach (var (id, off) in new[] { ("SmoothLighting", "平滑已关"), ("DirectionalShadows", "阴影已关") })
            {
                var button = Part<Button>(id);
                var original = button.Content;
                Click(button);
                await Frame("Schematic");
                // Rendering a voxel frame and animating the independent 160 ms
                // lighting control can finish in either order on a fast GPU.
                await Until(() => Math.Abs(button.Opacity - .58) < .001, $"finish fading {id} off");
                Check(Equals(button.Content, PCLCS.LauncherText.Get(off)) &&
                    !lit.SequenceEqual(SchematicPixels()), $"turn off {id} and redraw the sand block's shadow");
                Click(button);
                await Frame("Schematic");
                await Until(() => button.Opacity == 1, $"finish restoring {id} opacity");
                Check(Equals(original, button.Content) && lit.SequenceEqual(SchematicPixels()),
                    $"restore {id} and the original lighting");
            }
            async Task ToggleLayers()
            {
                Check(toggle.IsFocused || toggle.Focus(NavigationMethod.Tab), "focus schematic layer switch");
                toggle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
                toggle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
                await Frame("Schematic");
            }
            await ToggleLayers();
            Check(toggle.IsChecked == true && layers.IsEffectivelyEnabled && label.Text == "Y = 1", "enable layer clipping");
            var full = SchematicPixels();
            layers.Value = 0;
            await Frame("Schematic");
            Check(label.Text == "Y = 0" && !full.SequenceEqual(SchematicPixels()), "remove the top sand block");
            Snapshot(window, "windows-world-preview-schematic-layer-zero");
            Click(Part<Button>("SmoothLighting"));
            Click(Part<Button>("DirectionalShadows"));
            Press(Key.OemPlus);
            await Frame("Schematic");
            var zoomed = SchematicPixels();
            Click(Part<Button>("Reset"));
            await Frame("Schematic");
            Check(toggle.IsChecked == true && layers.IsEffectivelyEnabled && layers.Value == 0 && label.Text == "Y = 0" &&
                Part<Button>("SmoothLighting").Opacity < 1 && Part<Button>("DirectionalShadows").Opacity < 1 &&
                !zoomed.SequenceEqual(SchematicPixels()), "camera reset must preserve clipping and lighting choices");
            await ToggleLayers();
            Check(toggle.IsChecked == false && !layers.IsEffectivelyEnabled && label.Text == all, "restore all schematic layers");
        }
        async Task CheckFallback()
        {
            await Until(() => Find<TextBlock>("BlockName.minecraft:stone") != null, "realize fallback material rows");
            Check(Find<TextBlock>("MissingNotice")?.Text?.Contains(PCLCS.LauncherText.Get("预览使用近似色显示。"),
                    StringComparison.Ordinal) == true &&
                Find<Image>("BlockIcon.minecraft:stone") == null && Find<Image>("BlockIcon.minecraft:sand") == null,
                "missing textures must show the fallback notice without invented icons");
        }
        async Task CheckTextures()
        {
            var files = new SchematicTextures(game);
            try
            {
                await vm.ChangeFolderAsync(files.Root);
                var instance = vm.Selected ?? throw new InvalidOperationException("Missing texture test game");
                files.Install(game, instance);
                foreach (bool packed in new[] { false, true })
                {
                    // The same pack is present on disk in both runs. Only options.txt changes.
                    if (packed) files.EnablePack();
                    var name = packed ? "pack" : "jar";
                    SetTestViewport(window, 1360, 840);
                    vm.Go(Route.InstanceSchematics);
                    await Until(() => Match() != null, $"find {name} schematic");
                    var tab = SelectedTab();
                    vm.Data.Motion = true;
                    await OpenRow("3D 预览");
                    await Until(() => Find<Image>("Image") is { Source: Bitmap, Opacity: > 0 and < 1 },
                        "schematic eases in with the first rendered camera frames");
                    var intro = Part<Image>("Image").Source;
                    if (packed) Press(Key.R);
                    await Frame("Schematic");
                    Check(!ReferenceEquals(intro, Part<Image>("Image").Source) && Part<Image>("Image").Opacity == 1,
                        "schematic settles after entrance or an early camera reset");
                    vm.Data.Motion = false;
                    CheckOwner(Route.InstanceSchematics, tab, instance);
                    files.CheckReleased(); // The loaded model must no longer depend on open archives.
                    var image = Part<Image>("Image");
                    async Task<Image[]> Inspect(string suffix)
                    {
                        bool compact = Bounds("Schematic").Width < 620;
                        if (compact) Click(Part<Button>("Materials"));
                        await Layout();
                        await Until(() => Find<TextBlock>("BlockName.minecraft:sand") != null, $"realize {name} statistics");
                        Check(Find<TextBlock>("MissingNotice") == null &&
                            Part<TextBlock>("BlockName.minecraft:stone").Text == (packed ? "Pack stone" : "Fixture stone") &&
                            Part<TextBlock>("BlockName.minecraft:sand").Text == "Fixture sand" &&
                            Part<TextBlock>("BlockCount.minecraft:stone").Text == "9" &&
                            Part<TextBlock>("BlockCount.minecraft:sand").Text == "1", $"{name} block names, fallback and counts");
                        var stone = Part<Image>("BlockIcon.minecraft:stone");
                        var sand = Part<Image>("BlockIcon.minecraft:sand");
                        await Until(() => stone.Source is Bitmap && sand.Source is Bitmap, $"load {name} block icons");
                        SchematicTextures.CheckPixels(image, stone, sand, packed);
                        Snapshot(window, $"windows-world-preview-schematic-{name}{suffix}");
                        if (compact) Click(Part<Button>("ClosePanel"));
                        return [stone, sand];
                    }
                    var icons = await Inspect("");
                    if (packed && Bounds("Schematic").Width >= 620)
                    {
                        SetTestViewport(window, 810, 620);
                        await Until(() => Bounds("Schematic").Width < 620, "collapse textured statistics");
                        await Frame("Schematic");
                        Check(icons.All(icon => !icon.IsAttachedToVisualTree() && icon.Source == null),
                            "release old material icons when changing statistics layout");
                        icons = await Inspect("-compact");
                    }
                    await CloseDuringZoom(name, () => Click(Part<Button>("Back")));
                    CheckOwner(Route.InstanceSchematics, tab, instance);
                    Check(icons.All(icon => !icon.IsAttachedToVisualTree() && icon.Source == null) && Match() != null,
                        $"release {name} material icons and restore library");
                    files.CheckReleased();
                    vm.Home();
                }
                Console.WriteLine("PASS local JAR and enabled ZIP, three-face icons, material colors, names and release");
            }
            finally
            {
                vm.Home();
                vm.Data.Folders.Remove(files.Root);
                vm.Data.Selections.Remove(files.Root);
                vm.Data.Games.Remove(files.Version);
            }
        }
        async Task Capture(Route route, Button tab, string kind)
        {
            var sizes = new HashSet<Size>();
            foreach (var (width, height, suffix) in new[] { (1360, 840, ""), (980, 620, "-narrow"), (810, 620, "-compact") })
            {
                var size = SetTestViewport(window, width, height);
                if (!sizes.Add(size)) continue;
                await Until(() => Math.Abs(window.Bounds.Width - size.Width) < 1.6 &&
                    Math.Abs(window.Bounds.Height - size.Height) < 1.6, $"{kind} viewport {size}");
                await Frame(kind);
                CheckOwner(route, tab, game);
                var bounds = Box(Part<Control>(kind));
                var sidebar = Box(tab.GetVisualAncestors().OfType<ScrollViewer>().First());
                var body = Box(Visible<Grid>().Single(g => g.Classes.Contains("workspaceBody")));
                Check(bounds.Left >= sidebar.Right - 1 && Math.Abs(bounds.Left - body.Left) < 1.6 &&
                    Math.Abs(bounds.Width - body.Width) < 1.6 && bounds.Top >= body.Top && bounds.Bottom <= body.Bottom,
                    $"{kind} {bounds} outside workspace {body} at {size}");
                void Inside(string id)
                {
                    var box = Box(Part<Control>(id));
                    Check(box.Width > 0 && box.Height > 0 && box.Left >= bounds.Left - 1 && box.Top >= bounds.Top - 1 &&
                        box.Right <= bounds.Right + 1 && box.Bottom <= bounds.Bottom + 1, $"{kind}.{id} {box} outside {bounds}");
                }
                Inside("Viewport");
                Inside("Image");
                if (route != Route.Worlds || WorldPreviewSession.CanPredictTerrain) Inside("Commands");
                if (route == Route.Worlds)
                {
                    Check(Find<Button>("Back") == null, $"standalone explorer has a list back button at {size}");
                    Inside("Title");
                    Inside("SeedInput");
                    Inside("Generate");
                    if (WorldPreviewSession.CanPredictTerrain)
                    {
                        Inside("Version");
                        Inside("Dimension");
                        Inside("Spawn");
                    }
                }
                else Inside("Back");
                if (route == Route.Saves) Inside("OpenSeed");
                if (route != Route.InstanceSchematics)
                {
                    if (route == Route.Saves || WorldPreviewSession.CanPredictTerrain) MapLayout();
                }
                else
                {
                    Separate(bounds, "Back", "Title", "Details", "Viewport");
                    Separate(Bounds("Viewport"), "Hint", "Commands", "LayerSwitch", "Layers", "LayerLabel");
                    Separate(Bounds("Commands"), "SmoothLighting", "DirectionalShadows", "Reset");
                }
                Snapshot(window, $"windows-world-preview-{kind.ToLowerInvariant()}{suffix}");
                if (route != Route.InstanceSchematics) continue;
                if (bounds.Width >= 620)
                {
                    Inside("SidePanel");
                    await CheckFallback();
                    Check(Bounds("Viewport").Right < Bounds("SidePanel").Left && Find<Button>("Materials") == null &&
                        Part<ItemsControl>("Statistics").ItemCount == 2, "docked statistics for both schematic materials");
                }
                else
                {
                    Check(Find<Control>("SidePanel") == null, "compact schematic should start with an unobstructed viewport");
                    Click(Part<Button>("Materials"));
                    await Layout();
                    Inside("SidePanel");
                    Inside("ClosePanel");
                    await CheckFallback();
                    Check(Part<ItemsControl>("Statistics").ItemCount == 1, "two-column compact statistics");
                    Snapshot(window, $"windows-world-preview-materials{suffix}");
                    Press(Key.Escape);
                    await Layout();
                    Check(Find<Control>("SidePanel") == null && Find<Control>("Schematic") != null,
                        "Escape must dismiss statistics before leaving the schematic");
                    Click(Part<Button>("Materials"));
                    await Layout();
                    Click(Part<Button>("ClosePanel"));
                    Check(Find<Control>("SidePanel") == null, "close the compact materials panel");
                }
            }
        }
        async Task CloseDuringZoom(string kind, Action close)
        {
            // A debounced zoom must never repopulate a detached image.
            var image = Part<Image>("Image");
            var device = Volatile.Read(ref currentDevice);
            Press(Key.OemPlus);
            Check(Find<Button>("Cancel") != null, $"{kind} zoom did not queue a new frame");
            bool lateFrame = false;
            image.PropertyChanged += (_, e) =>
            {
                if (e.Property == Image.SourceProperty && image.Source != null) lateFrame = true;
            };
            close();
            await Until(() => !image.IsAttachedToVisualTree() && image.Source == null, $"release {kind} frame");
            await Until(() => device == null || device.IsDisposed, $"release {kind} device");
            await Task.Delay(180);
            Check(!lateFrame && image.Source == null && Find<Control>("Viewport") == null && opened == 0,
                $"{kind} late frame or extra window");
        }
        async Task DirectExplorer(Instance? expected)
        {
            SetTestViewport(window, 1360, 840);
            vm.OpenGroup(Group.For(Route.Worlds).Row);
            await Layout();
            Click(Visible<Button>().Single(b => b.Classes.Contains("tab") &&
                AutomationProperties.GetName(b) == PCLCS.LauncherText.Get("种子探索器")));
            await Frame("Seed");
            var tab = SelectedTab();
            CheckOwner(Route.Worlds, tab, expected);
            Check(Part<TextBlock>("Title").Text == PCLCS.LauncherText.Get("种子探索器") &&
                Find<Button>("Back") == null && Part<TextBox>("SeedInput").Text == "0" &&
                !host.GetVisualDescendants().OfType<Control>().Any(c => c.Classes.Contains("resourceSearch") ||
                    c.Classes.Contains("resourceRowCheck") || c.Classes.Contains("resourceSelection")),
                "More > Seed Explorer must open directly without mounting a save picker");
            if (expected == null) Snapshot(window, "windows-world-preview-seed-no-instance");
            else
            {
                await Capture(Route.Worlds, tab, "Seed");
                if (WorldPreviewSession.CanPredictTerrain) await MapActions("Seed");
            }
            await CloseDuringZoom("Seed", () => Press(Key.Escape));
            Check(vm.IsHome && ReferenceEquals(vm.Selected, expected), "Escape leaves the standalone explorer via shell back");
        }
        try
        {
            MainWindow.CreateVoxelRenderer = () =>
            {
                var device = (WindowsVoxelRenderer)create();
                Volatile.Write(ref currentDevice, device);
                return device;
            };
            vm.Data.Motion = false;
            vm.Expanded = false;
            await DirectExplorer(game);
            foreach (var (route, kind, command) in new[]
            {
                (Route.Saves, "Save", "预览地图"),
                (Route.InstanceSchematics, "Schematic", "3D 预览")
            })
            {
                SetTestViewport(window, 1360, 840);
                vm.Go(route);
                await Layout();
                var tab = SelectedTab();
                var search = Visible<Control>().Single(c => c.Classes.Contains("resourceSearch"))
                    .GetVisualDescendants().OfType<TextBox>().Single();
                search.Text = "Atlas";
                await Until(() => Match() != null && Visible<CheckBox>().Count(c => c.Classes.Contains("resourceRowCheck")) == 1 &&
                    Visible<Button>().Any(b => b.Classes.Contains("resourceFilter") &&
                        AutomationProperties.GetName(b) == PCLCS.LauncherText.Get("搜索结果") + " (1)"), $"filter {kind}");
                Match()!.IsChecked = true;
                async Task Open()
                {
                    await OpenRow(command);
                    Check(!search.IsEffectivelyVisible && !Visible<Control>().Any(c => c.Classes.Contains("resourceSelection")),
                        $"{kind} did not hide list and selection dock");
                }
                await Open();
                await Frame(kind);
                if (route == Route.Saves)
                {
                    Check(Part<TextBlock>("Title").Text == "Atlas · 出生点", "selected save name");
                    await MapActions(kind);
                    Click(Part<Button>("ModePlan"));
                    await Frame(kind);
                    for (int i = 0; i < 5; i++) Press(Key.OemPlus);
                }
                await Capture(route, tab, kind);
                if (route == Route.InstanceSchematics) await SchematicActions();
                if (route == Route.Saves)
                {
                    var image = Part<Image>("Image");
                    // The page header also has a back button on instance routes.
                    Click(Visible<Button>().Single(b => AutomationProperties.GetName(b) == "返回"));
                    await Until(() => search.IsEffectivelyVisible && Match()?.IsChecked == true, "page back restores save list");
                    CheckOwner(route, tab, game);
                    Check(image.Source == null && !image.IsAttachedToVisualTree(), "release save on page back");
                    await Open();
                    await Frame(kind);
                    image = Part<Image>("Image");
                    Click(Part<Button>("OpenSeed"));
                    await Frame("Seed");
                    Check(Part<TextBox>("SeedInput").Text == "42" && !image.IsAttachedToVisualTree() &&
                        image.Source == null, "save to seed handoff");
                    CheckOwner(route, tab, game);
                }
                await CloseDuringZoom(kind, () =>
                {
                    if (route == Route.Saves) Click(Part<Button>("Back"));
                    else Press(Key.Left, KeyModifiers.Alt);
                });
                await Until(() => search.IsEffectivelyVisible && Match()?.IsChecked == true, $"restore selected {kind} row");
                CheckOwner(route, tab, game);
                Check(search.IsAttachedToVisualTree() && search.Text == "Atlas" && Match()?.IsChecked == true &&
                    Visible<Control>().Any(c => c.Classes.Contains("resourceSelection")), $"{kind} lost list state");
                Console.WriteLine($"PASS embedded {kind}, retained list and sidebar, no new window or late frame");
            }
            // Switching back to the original folder creates a fresh Instance, so
            // run this case after all checks that require the original reference.
            vm.Home();
            var empty = LibraryFiles.Child(Path.GetDirectoryName(game.Root)!, "empty-game");
            Directory.CreateDirectory(LibraryFiles.Child(empty, "versions"));
            try
            {
                await vm.ChangeFolderAsync(empty);
                Check(vm.Root == empty && vm.Selected == null && vm.Versions.Count == 0, "empty preview game folder");
                await DirectExplorer(null);
                await CheckTextures();
            }
            finally
            {
                vm.Home();
                vm.Data.Folders.Remove(empty);
                await vm.ChangeFolderAsync(game.Root);
            }
            Check(vm.Root == game.Root && vm.Selected?.Id == game.Id, "restore disposable game after seed explorer");
            Console.WriteLine("PASS direct Seed Explorer with and without an instance, Escape and in-flight cleanup");
        }
        finally
        {
            MainWindow.CreateVoxelRenderer = create;
            vm.Home();
            window.Width = saved.Width;
            window.Height = saved.Height;
            vm.Data.Motion = saved.Motion;
            vm.Expanded = saved.Expanded;
        }
    }
}
