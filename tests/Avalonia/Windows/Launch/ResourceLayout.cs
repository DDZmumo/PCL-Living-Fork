// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private sealed record ResourceGeometry(Route Page, Rect Search, Rect Commands, Rect FirstButton,
        Rect Filter, Rect Sort, Rect Check, Rect Row);

    private static async Task CheckResourceLayout(Window window, Workbench vm, WorkspaceHost host, Size wide)
    {
        const double tolerance = 1.1;
        var game = vm.Selected!;
        var previous = vm.Page;
        var profile = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME") ?? throw new IOException("Missing preview home.");
        var fixture = Directory.GetParent(profile);
        Check(fixture != null && fixture.Name.StartsWith("lf-ava-", StringComparison.Ordinal) &&
            string.Equals(fixture.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase),
            "resource layout requires the test runner's temporary directory");
        var root = LibraryFiles.Child(profile, "game");
        Check(game.Root == root && game.Id == "1.21.1" && game.HasDataDirectory &&
            game.Data == (game.Isolated ? LibraryFiles.Child(root, "versions/1.21.1") : root),
            "resource layout requires the disposable Win32 preview game");
        var files = new List<string>();
        var folders = new List<string>();
        var pages = new[]
        {
            (Route.Packs, "resourcepacks", ".zip"), (Route.Shaders, "shaderpacks", ".zip"),
            (Route.InstanceSchematics, "schematics", ".nbt"), (Route.Mods, "mods", ".jar")
        };
        var icon = TestIcon();
        Rect? firstDock = null;
        try
        {
            foreach (var (route, name, extension) in pages)
            {
                var directory = LibraryFiles.Child(game.Data, name);
                if (!Directory.Exists(directory)) folders.Add(Directory.CreateDirectory(directory).FullName);
                foreach (var slug in new[] { "amber", "forest", "sunrise" })
                {
                    var file = LibraryFiles.Child(directory, "layout-" + slug + extension);
                    using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    files.Add(file);
                    if (route == Route.InstanceSchematics)
                    {
                        // Empty unnamed NBT compound, for the file list only.
                        stream.Write([10, 0, 0, 0]);
                        continue;
                    }
                    using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
                    void Add(string path, byte[] bytes)
                    {
                        using var entry = archive.CreateEntry(path).Open();
                        entry.Write(bytes);
                    }
                    if (route == Route.Mods)
                    {
                        Add("fabric.mod.json", JsonSerializer.SerializeToUtf8Bytes(new
                        {
                            schemaVersion = 1, id = "layout_" + slug, version = "1.0.0", name = "Layout " + slug,
                            description = "Win32 layout fixture", icon = "icon.png"
                        }));
                        Add("icon.png", icon);
                    }
                    else
                    {
                        Add("pack.png", icon);
                        if (route == Route.Packs)
                            Add("pack.mcmeta", """{"pack":{"pack_format":34,"description":"Win32 layout fixture"}}"""u8.ToArray());
                        else Add("shaders/shaders.properties", "# layout fixture\n"u8.ToArray());
                    }
                }
            }

            ResourceGeometry? baseline = null;
            foreach (var (route, _, _) in pages)
            {
                vm.Go(route);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                await Until(() => Find<CheckBox>("resourceRowCheck").Count() == 3,
                    "materialize three layout fixtures on " + route);
                await Task.Delay(180); // Match the gallery's settling interval for deferred thumbnail and metadata reads.
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                window.UpdateLayout();
                Check(vm.Page == route && ReferenceEquals(vm.Selected, game), "selection changed during " + route);
                Near(window.Bounds.Width, wide.Width, route + " window width");
                Near(window.Bounds.Height, wide.Height, route + " window height");
                Snapshot(window, "windows-" + route.ToString().ToLowerInvariant() + "-layout");
                var search = Find<Control>("resourceSearch").Single();
                var commands = Find<WrapPanel>("resourceCommands").Single();
                var buttons = commands.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                Check(buttons.Length > 0, route + " missing toolbar buttons");
                foreach (var button in buttons) Near(Box(button).Height, 34, route + " command height");
                var trash = PCLCS.LauncherText.Get("回收站");
                var document = commands.GetVisualAncestors().OfType<ScrollViewer>().First();
                foreach (var button in document.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                    Check(AutomationProperties.GetName(button) != trash && button.Content as string != trash &&
                        ToolTip.GetTip(button) as string != trash &&
                        !button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == trash),
                        route + " exposes an internal recycle bin button");
                var filters = Find<Button>("resourceFilter").Select(Box).OrderBy(b => b.X).ToArray();
                Check(filters.Length > 0, route + " missing filters");
                foreach (var filter in filters) Near(filter.Height, 30, route + " filter height");
                var sort = Box(Find<Button>("resourceSort").Single());
                var checks = Find<CheckBox>("resourceRowCheck").OrderBy(b => Box(b).Y).ToArray();
                var rows = new List<Rect>();
                foreach (var check in checks)
                {
                    var bounds = Box(check);
                    Near(bounds.Width, 28, route + " checkbox width");
                    Near(bounds.Height, 44, route + " checkbox height");
                    var row = check.GetVisualAncestors().OfType<Grid>().SelectMany(grid =>
                        grid.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("row"))).First();
                    var rowBounds = Box(row);
                    Near(rowBounds.Height, 44, route + " row height");
                    Near(rowBounds.Y, bounds.Y, route + " checkbox/row baseline");
                    if (rows.Count > 0) Near(rowBounds.Y - rows[^1].Y, 44, route + " row spacing");
                    rows.Add(rowBounds);
                }
                var current = new ResourceGeometry(route, Box(search), Box(commands), Box(buttons.First()),
                    filters[0], sort, Box(checks.First()), rows[0]);
                Console.WriteLine($"Resource layout {current}");
                baseline ??= current;
                Align(current.Search, baseline.Search, "search");
                Near(current.Search.Height, baseline.Search.Height, route + " search height");
                Near(current.Search.Width, baseline.Search.Width, route + " search width");
                Align(current.Commands, baseline.Commands, "commands");
                Align(current.FirstButton, baseline.FirstButton, "first command");
                Align(current.Filter, baseline.Filter, "filter");
                Align(current.Check, baseline.Check, "checkbox");
                Align(current.Row, baseline.Row, "row");
                Near(current.Filter.Height, baseline.Filter.Height, route + " filter height");
                Near(current.Sort.Right, baseline.Sort.Right, route + " sort right edge");
                Near(current.Sort.Height, baseline.Sort.Height, route + " sort height");
                Near(current.Sort.Y - current.Filter.Y, baseline.Sort.Y - baseline.Filter.Y, route + " sort alignment");
                Near(current.Row.Y - current.Filter.Y, baseline.Row.Y - baseline.Filter.Y, route + " row offset after filters");

                var selectAll = buttons.Single(b => AutomationProperties.GetName(b) == PCLCS.LauncherText.Get("全选"));
                void ToggleAll() => selectAll.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                ToggleAll();
                window.UpdateLayout();
                Check(checks.All(c => c.IsChecked == true), route + " select all");
                var dock = Box(Find<Control>("resourceSelection").Single());
                firstDock ??= dock;
                Near(dock.Center.X, firstDock.Value.Center.X, route + " selection dock center");
                Near(dock.Bottom, firstDock.Value.Bottom, route + " selection dock bottom");
                Near(dock.Height, firstDock.Value.Height, route + " selection dock height");
                Snapshot(window, "windows-" + route.ToString().ToLowerInvariant() + "-selected");
                ToggleAll();
                window.UpdateLayout();
                Check(checks.All(c => c.IsChecked == false), route + " deselect all");
                Check(!Find<Control>("resourceSelection").Any(), route + " dismiss selection dock");

                // A high-DPI monitor can map several targets onto the original
                // viewport. Still check the toolbar there, but capture it once.
                var sizes = new HashSet<Size> { wide };
                CheckToolbar(wide);
                foreach (var (width, height, suffix) in new[] { (980, 620, "narrow"), (810, 620, "compact"), (760, 540, "minimum") })
                {
                    var compact = TestViewport(window, width, height);
                    if (!sizes.Add(compact)) continue;
                    SetTestViewport(window, width, height);
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    CheckToolbar(compact);
                    Snapshot(window, $"windows-{route.ToString().ToLowerInvariant()}-{suffix}");
                    ToggleAll();
                    window.UpdateLayout();
                    var plate = Find<Control>("resourceSelection").Single();
                    var bounds = Box(plate);
                    var actions = plate.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(Box).ToArray();
                    Check(actions.Length > 1 && actions.All(b => b.Left >= bounds.Left && b.Right <= bounds.Right + tolerance &&
                        Math.Abs(b.Center.Y - bounds.Center.Y) < tolerance), $"{route} clipped selection toolbar at {compact}");
                    if (suffix == "minimum") Snapshot(window, $"windows-{route.ToString().ToLowerInvariant()}-selection-minimum");
                    ToggleAll();
                    window.UpdateLayout();
                }
                SetTestViewport(window, wide.Width, wide.Height);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                CheckToolbar(wide);
                Near(Box(commands).Width, current.Commands.Width, route + " restored toolbar width");
                Near(Box(buttons[0]).Width, current.FirstButton.Width, route + " restored first command width");

                var query = search.GetVisualDescendants().OfType<TextBox>().Single();
                query.Text = "layout-forest";
                await Until(() => Find<CheckBox>("resourceRowCheck").ToArray() is [var match] &&
                    AutomationProperties.GetName(match)?.Contains("forest", StringComparison.OrdinalIgnoreCase) == true,
                    route + " filter to the same fixture");
                query.Clear();
                await Until(() => Find<CheckBox>("resourceRowCheck").Count() == 3, route + " reset layout search");

                void Align(Rect actual, Rect expected, string part)
                {
                    Near(actual.X, expected.X, route + " " + part + " X");
                    Near(actual.Y, expected.Y, route + " " + part + " Y");
                }

                void CheckToolbar(Size size)
                {
                    Near(window.Bounds.Width, size.Width, route + " window width");
                    Near(window.Bounds.Height, size.Height, route + " window height");
                    var panel = Box(commands);
                    double edge = panel.Left;
                    foreach (var button in buttons)
                    {
                        var box = Box(button);
                        Check(button.IsEffectivelyVisible && box.Width > 0 && box.Left >= edge - tolerance &&
                            box.Right <= panel.Right + tolerance, $"{route} toolbar button clipped or overlapping at {size}");
                        Near(box.Y, panel.Y, $"{route} toolbar baseline at {size}");
                        Near(box.Height, 34, $"{route} command height at {size}");
                        edge = box.Right;
                    }
                }
            }
        }
        finally
        {
            // Detach the page and its thumbnail readers before CheckLists counts the mod files.
            try
            {
                vm.Go(previous);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            }
            finally
            {
                foreach (var file in files)
                {
                    // A cancelled thumbnail task can still be finishing a local archive read.
                    for (int attempt = 0; ; attempt++)
                    {
                        try { File.Delete(file); break; }
                        catch (IOException) when (attempt < 10) { await Task.Delay(30); }
                    }
                }
                foreach (var folder in folders)
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
        Console.WriteLine("PASS resource layout alignment, 44 DIP rows, 28 × 44 checks, no internal recycle bin.");

        IEnumerable<T> Find<T>(string style) where T : Control => host.GetVisualDescendants().OfType<T>()
            .Where(control => control.IsEffectivelyVisible && control.Classes.Contains(style));
        Rect Box(Control control) => new(control.TranslatePoint(default, window) ??
            throw new InvalidOperationException("Detached layout control"), control.Bounds.Size);
        static void Near(double actual, double expected, string name) =>
            Check(Math.Abs(actual - expected) <= tolerance, $"{name}: observed {actual:F2}, expected {expected:F2} DIP");
    }
}
