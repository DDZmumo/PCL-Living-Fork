using System.Collections;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class DependencyGraphChecks {
    internal static void Run(FixtureEnvironment environment) {
        string[] names = ["InspectionContext", "ModInfo", "Dependency", "DependencyEdge", "InspectionIssue", "RemovalImpact", "InspectionReport", "OnlineProjectInfo", "OnlineDependency", "OnlineFileInfo"];
        Type[] types = names.Select(name => Native.Type("PCL.ModDependencyInspector+" + name)).Concat(new[] { Native.Type("PCL.ModDependencyOnline+LookupOptions"), Native.Type("PCL.ModDependencyOnline+LookupCache") }).ToArray();
        Native.Check(types.All(type => type.Assembly == Native.Main), "Graph fixture must close over the actual twelve Main DTOs.");
        Native.Call(typeof(DependencyCases<,,,,,,,,,,,>).MakeGenericType(types), "Graph", null, environment);
    }
}

internal static partial class DependencyCases<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile,TOptions,TCache> {
    private static readonly List<Grid> GraphViews = new();
    private static string GraphRoot = "";
    internal static void Graph(FixtureEnvironment environment) {
        DependencyGraphSourceChecks.Reset();
        using Scope scope = new(environment, "dependency-graph");
        GraphRoot = scope.Folder("mods");
        try {
            var fixture = GraphLocal();
            StarChecks(fixture.Report, fixture.Selected);
            var peer = GraphPlatform(fixture.Report, fixture.Selected, fixture.Config);
            GraphPinned(fixture.Report.Context);
            GraphBundles(fixture.Report.Context);
            GraphNested(fixture.Report.Context);
            GraphLayout(fixture.Report, fixture.Selected, fixture.Config, peer.Peer, peer.Match);
            DependencyGraphSourceChecks.Complete();
            DependencyEvidenceChecks.Run(GraphRoot);
            environment.AssertNoForbiddenIo();
        } finally {
            foreach (Grid graph in GraphViews) {
                Native.Check(!graph.IsLoaded, "Offscreen graph unexpectedly started Loaded/icon background work.");
                if (graph.Parent is Panel panel) panel.Children.Remove(graph);
                else if (graph.Parent is ContentControl content) content.Content = null;
                graph.Children.Clear();
            }
            GraphViews.Clear(); GraphRoot = "";
        }
    }
    private static void StarChecks(TReport report, string path) {
        var local = report.Stars(path);
        var selection = local.Select(local.Origin, 50);
        Native.Check(selection.Nodes.Count(n => n.Name == "Consumer") == 1 &&
            selection.Nodes.Any(n => n.Name == "Unrelated renderer user") &&
            selection.Nodes.All(n => n.Name != "Optional consumer"),
            "Stars must include the renderer's other dependents without counting aliases or optional mods.");
        var dense = new TReport { Context = GContext() };
        var center = GModel("world", "World Explorer");
        dense.Mods.Add(center);
        foreach (var id in new[] { "renderer", "platform", "library" }) {
            var provider = GModel(id, char.ToUpperInvariant(id[0]) + id.Substring(1));
            if (id == "renderer") provider.IconPath = "icon.png";
            dense.Mods.Add(provider);
            center.Dependencies.Add(GRequired(id));
        }
        var names = new[] { "Overlays", "Minimap", "Camera", "Lighting", "Map Tools", "Waypoints", "Preview", "Compass", "Blocks", "Paths", "Entity HUD" };
        for (int i = 0; i < 62; i++) {
            var consumer = GModel("extra" + i, i < names.Length ? names[i] : "Extension " + i);
            consumer.Dependencies.Add(GRequired(i < 5 ? "world" : "renderer"));
            dense.Mods.Add(consumer);
        }
        GRebuild(dense);
        var data = dense.Stars(center.RootPath);
        var sample = data.Select(data.Origin, 15);
        Native.Check(sample.Total == 66 && sample.Nodes.Count == 15 && sample.Nodes[0].Name == "World Explorer" &&
            sample.Links.Count(e => e.Owner == data.Origin) == 3 && sample.Links.Count(e => e.Provider == data.Origin) == 5,
            "Star limits or direction is incorrect.");
        var map = new ModStarMap(data, true, () => new ComboBox { Style = (Style)PCL.GlassPageResources.GetSharedResources()["GlassPresentationComboBox"] }, (s, action) => {
            var btn = PCL.GlassControls.Command(s);
            btn.Click += (_, _) => action();
            return btn;
        });
        var frame = new Border { Background = Brushes.WhiteSmoke, Child = map, Padding = new Thickness(14) };
        frame.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
        var limit = (ComboBox)Native.Get(map, "limit")!;
        var scene = (Canvas)Native.Get(map, "scene")!;
        Native.Check(Equals(limit.SelectedItem, 50), "Expected fifty nodes in the default star overview.");
        foreach (int size in new[] { 100, 50, 30, 15 }) {
            limit.SelectedItem = size;
            GMeasure(frame, 850, 480);
            var boxes = scene.Children.OfType<Border>().ToArray();
            Native.Check(boxes.Length == Math.Min(size, sample.Total), "Wrong number of nodes in the viewport.");
            if (size == 50 && Environment.GetEnvironmentVariable("PCLLF_STAR_PREVIEW") is { Length: > 0 } folder)
                VisualAssetChecks.Render(frame, Path.Combine(folder, "hub-50.png"), 850, 480);
            foreach (var box in boxes) {
                var slot = new Rect(Canvas.GetLeft(box), Canvas.GetTop(box), box.Width, box.Height);
                Native.Check(!boxes.Any(b => b != box && slot.IntersectsWith(new Rect(Canvas.GetLeft(b), Canvas.GetTop(b), b.Width, b.Height))),
                    "Overlapping star nodes.");
            }
        }
        var renderer = scene.Children.OfType<Border>().Single(b => b.Tag is ModStarNetwork.Node { Name: "Renderer" });
        var icon = (Border)((DockPanel)renderer.Child).Children[0];
        icon.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        VisualAssetChecks.Pump(() => icon.Background is ImageBrush { ImageSource: BitmapSource { IsFrozen: true } },
            "the star node loads its real JAR icon");
        if (Environment.GetEnvironmentVariable("PCLLF_STAR_PREVIEW") is { Length: > 0 } dir)
            VisualAssetChecks.Render(frame, Path.Combine(dir, "local.png"), 850, 480);
        var other = scene.Children.OfType<Border>().Single(b => b.Tag is ModStarNetwork.Node { Name: "Renderer" });
        other.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
            System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Native.Check(((ModStarNetwork.Node)scene.Children.OfType<Border>().First().Tag).Name == "Renderer", "Star refocus failed.");
        ((WrapPanel)map.Children[0]).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(((ModStarNetwork.Node)scene.Children.OfType<Border>().First().Tag).Key == data.Origin, "Star reset failed.");
        Console.WriteLine("PASS multi-hop mod graph, deduplication, limits, refocus, reset and non-overlapping nodes.");
    }
    private static void G(int id, bool condition) => DependencyGraphSourceChecks.Check(id, condition);
    private static Grid GView(TReport report, string file) {
        Grid graph = (Grid)Activator.CreateInstance(Native.Type("PCL.ModDependencyGraphView"), Native.Flags, null, [report, file], null)!;
        Native.Check(!graph.IsLoaded && Native.Get(graph, "Controller")!.GetType().Assembly.GetName().Name == "PCLLF.WPF.Core", "Graph did not use the actual offscreen Core controller.");
        GraphViews.Add(graph); return graph;
    }
    private static Canvas GCanvas(Grid graph) => (Canvas)Native.Get(graph, "GraphCanvas")!;
    private static List<Border> GNodes(Grid graph) {
        List<Border> nodes = GCanvas(graph).Children.OfType<Border>().ToList();
        Native.Check(nodes.All(node => node.Tag is ModDependencyGraphNodeData && node.Tag.GetType().Assembly == Native.Main), "Graph nodes replaced original Main GraphNode identities."); return nodes;
    }
    private static ModDependencyGraphNodeData GD(Border node) => (ModDependencyGraphNodeData)node.Tag;
    private static string GT(Border node) => GD(node).Title ?? "";
    private static TMod GModel(string id, string name, string version = "1") => new() { Id = id, Name = name, Version = version, Enabled = true, RootPath = Path.Combine(GraphRoot, id + ".jar"), MetadataPath = "fabric.mod.json" };
    private static TDependency GRequired(string id) => new() { Id = id };
    private static void GRebuild(TReport report) { report.Edges.Clear(); report.Issues.Clear(); report.ReverseDependencies.Clear(); Native.Call(Inspector, "BuildReport", null, report, CancellationToken.None); }
    private static void GMap(TReport report) => Native.Call(OnlineApi, "MapRelations", null, report);
    private static TContext GContext() { TContext context = new() { MinecraftVersion = "1.21.11", LoaderKnown = true }; context.LoaderVersions.Add("fabricloader", "0.19.3"); return context; }
    private static string GJar(string id, string name, string version = "1.0", JObject? extra = null) {
        JObject data = new() { ["schemaVersion"] = 1, ["id"] = id, ["name"] = name, ["version"] = version };
        if (extra is not null) foreach (JProperty item in extra.Properties()) data[item.Name] = item.Value.DeepClone();
        Dictionary<string, object> entries = Entries(("fabric.mod.json", data.ToString()));
        if ((string?)data["icon"] == "icon.png") {
            DrawingVisual visual = new(); using (DrawingContext drawing = visual.RenderOpen()) drawing.DrawRectangle(Brushes.Orange, null, new Rect(0, 0, 32, 32));
            RenderTargetBitmap bitmap = new(32, 32, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual); PngBitmapEncoder encoder = new(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using MemoryStream output = new(); encoder.Save(output); entries.Add("icon.png", output.ToArray());
        }
        return Jar(GraphRoot, id + ".jar", entries);
    }
    private static void GMeasure(FrameworkElement element, double width, double height) { element.Measure(new Size(width, height)); element.Arrange(new Rect(0, 0, width, height)); element.UpdateLayout(); }
}
