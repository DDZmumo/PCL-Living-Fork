// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
extern alias classic;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using Modern = PCL.ModDependencyInspector;
using Legacy = classic::PCL.ModDependencyInspector;

namespace PCLLF.Native.Facade.Tests;

internal static class DependencyEvidenceChecks {
    internal static void Run(string root) {
        string mods = Directory.CreateDirectory(Path.Combine(root, "impact-cases")).FullName;
        string Write(string id, string? dependency = null) {
            var metadata = new JObject { ["id"] = id, ["name"] = id, ["version"] = "1.0.0", ["schemaVersion"] = 1 };
            if (dependency != null) metadata["depends"] = new JObject { [dependency] = "*" };
            string path = Path.Combine(mods, id + ".jar");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var entry = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            entry.Write(metadata);
            return path;
        }
        string provider = Write("provider");
        Write("consumer", "provider");
        Write("tail", "consumer");

        var modernContext = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.21.1" };
        modernContext.LoaderVersions["fabricloader"] = "0.16.14";
        var classicContext = new Legacy.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.21.1" };
        classicContext.LoaderVersions["fabricloader"] = "0.16.14";
        var modern = Modern.ScanRaw(mods, modernContext, CancellationToken.None);
        var legacy = Legacy.ScanRaw(mods, classicContext, CancellationToken.None);
        foreach (string action in new[] { "禁用", "删除" }) {
            var currentItems = PCL.ModDependencyImpactView.Collect(modern, [provider]);
            var oldItems = classic::PCL.ModDependencyImpactView.Collect(legacy, [provider]);
            foreach (var item in currentItems) item.Icon = new DrawingImage();
            foreach (var item in oldItems) item.Icon = new DrawingImage();
            CheckCounts(new PCL.ModDependencyImpactView(currentItems, action), "modern");
            CheckCounts(new classic::PCL.ModDependencyImpactView(oldItems, action), "classic");
        }
        CandidateViews(root, modernContext, classicContext);
        ArchiveRequirements(root);
        VersionNetwork(root);
        OtherLoaderNetworks(root);
        if (Environment.GetEnvironmentVariable("PCLLF_STAR_JAR") is { Length: > 0 } jar &&
            Environment.GetEnvironmentVariable("PCLLF_STAR_PREVIEW") is { Length: > 0 } output) {
            var context = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.21.11" };
            context.LoaderVersions["fabricloader"] = "0.19.3";
            var report = Modern.ScanRaw(Path.GetDirectoryName(jar)!, context, default, true);
            var graph = new PCL.ModDependencyGraphView(report, jar);
            var host = new Border { Child = graph, Padding = new Thickness(16), Background = new SolidColorBrush(Color.FromRgb(29, 30, 34)) };
            host.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
            host.Resources[PCL.GlassTheme.ResourceKey] = PCL.GlassTheme.For(true);
            new PCL.GlassPageResources(host).ApplyPalette();
            var open = Elements(graph).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Candidates.Stars");
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var map = Elements(graph).OfType<PCLCS.ModStarMap>().Single();
            var limit = Elements(map).OfType<ComboBox>().Single();
            limit.SelectedItem = 15;
            var scene = (Canvas)Native.Get(map, "scene")!;
            var icons = scene.Children.OfType<Border>().Select(b => (Border)((DockPanel)b.Child).Children[0]).ToArray();
            foreach (var icon in icons) icon.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            VisualAssetChecks.Pump(() => icons.Count(i => i.Background is ImageBrush) >= Math.Min(4, icons.Length), "mod archive icons in graph");
            VisualAssetChecks.Observe(200);
            VisualAssetChecks.Render(host, Path.Combine(output, "instance.png"), 900, 590);
            Console.WriteLine($"PASS local star preview: {icons.Count(i => i.Background is ImageBrush)}/{icons.Length} archive icons.");
        }
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_SODIUM") is { Length: > 0 } sodium) {
            var context = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.21.11" };
            context.LoaderVersions["fabricloader"] = "0.19.3";
            var inspection = Modern.ScanRaw(Path.GetDirectoryName(sodium)!, context, default, true);
            ShowNetwork(sodium, inspection, "sodium", "sodium-local", false);
        }
        if (Environment.GetEnvironmentVariable("PCLLF_CANDIDATE_PREVIEW_JAR") is { Length: > 0 } sample)
            PreviewLocalGraph(sample);
    }

    private static void ArchiveRequirements(string root) {
        var context = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.20.1" };
        context.LoaderVersions["forge"] = "47.4.29";
        var report = new Modern.InspectionReport { Context = context };
        string host = Path.Combine(root, "source.jar");
        report.Mods.Add(new() { Id = "source", Name = "Source", RootPath = host, Enabled = true,
            JarJarDeclarations = [new("org", "lib", "[0.4.1,)", "0.4.1", "a.jar", false, true)] });
        report.Mods.Add(new() { Id = "lib", Name = "Library", RootPath = host, Enabled = true, Version = "0.4.1",
            IsNested = true, JarJarArchive = "a.jar!", MetadataPath = "a.jar!META-INF/mods.toml" });
        report.Mods.Add(new() { Id = "other", Name = "Other", RootPath = Path.Combine(root, "other.jar"), Enabled = true,
            JarJarDeclarations = [new("org", "lib", "[0.5.4,)", "0.5.4", "b.jar", false, true),
                new("different", "lib", "[4,)", "4", "c.jar", false, true)] });
        report.Mods.Add(new() { Id = "off", RootPath = Path.Combine(root, "off.jar"), Enabled = false,
            JarJarDeclarations = [new("org", "lib", "[8,)", "8", "d.jar", false, true)] });
        var rules = Modern.CandidateGroups(report, host, default, "lib").Single().ArchiveRules;
        var copies = new[] { "1.0.6", "1.0.7" }.Select(version => new PCLCS.ModProviderCandidate(
            "lib", "Library", version, version, "NeoForge", $"carrier-{version}.jar", "lib.jar", true, "host", true,
            PCLCS.ModCandidateStatus.Unknown, PCLCS.ModCandidateReason.CompatibleAlternatives,
            "多个内嵌版本都满足要求，具体版本由加载器选择")).ToArray();
        var alternatives = new PCLCS.ModCandidateGroup("lib", [], copies);
        var cards = new PCL.GlassModCandidateList(report, new Canvas()).Render(alternatives, copies, null);
        Native.Check(copies.All(copy => PCLCS.ModCandidateBrowser.StatusLabel(copy, false) == "满足要求") &&
            Labels(cards).Any(text => text.Contains("2 份满足要求")) && !Labels(cards).Any(text => text.Contains("未确定")),
            "Compatible copies were shown as unresolved or as a uniquely selected provider.");
        Native.Check(rules.Count == 2 && PCL.GlassModCandidateList.CommonMinimum(rules) is
            { OwnerName: "Other", BundledVersion: "0.5.4", HasCandidate: false }, "An archive-only constraint was lost or unrelated requirements leaked.");
        Native.Check(PCL.GlassModCandidateList.CommonMinimum([rules[0] with { Range = "[0.3.5,)" },
            rules[0] with { Range = "[0.3.6,)" }, rules[0] with { Range = "[0.4.1,)" }])?.Range == "[0.4.1,)" &&
            PCL.GlassModCandidateList.CommonMinimum([rules[0] with { Range = "[1,2)" }]) == null &&
            PCL.GlassModCandidateList.DescribeRange("[1,2)") == "至少 1，且低于 2" &&
            PCL.GlassModCandidateList.DescribeRange("[1]") == "仅限 1", "Incorrect plain-language Maven interval.");
        Console.WriteLine("PASS readable archive requirements, shared minimum and archive-only library.");
    }

    private static void VersionNetwork(string root) {
        var folder = Directory.CreateDirectory(Path.Combine(root, "version-network")).FullName;
        string Write(string id, string name, params (string Kind, JToken Version)[] requirements) {
            var meta = new JObject { ["id"] = id, ["name"] = name, ["schemaVersion"] = 1, ["version"] = "0.8.12" };
            foreach (var (kind, version) in requirements) meta[kind] = new JObject { ["sodium"] = version };
            string path = Path.Combine(folder, id + ".jar");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var output = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            output.Write(meta);
            return path;
        }
        string sample = Write("sodium", "Sodium");
        Write("betterblockentities", "Better Block Entities", ("depends", ">=0.8.7"));
        Write("continuity", "Continuity", ("breaks", "<0.8.2"));
        Write("iris", "Iris", ("depends", new JArray("0.8.x")));
        Write("moreculling", "More Culling", ("breaks", "<=0.6.6"), ("suggests", ">=0.6.7"));
        Write("reeses-sodium-options", "Reese's Sodium Options", ("breaks", "<0.5.8"), ("depends", ">=0.8.11"));
        Write("sodium-extra", "Sodium Extra", ("depends", ">=0.8.1"));
        Write("sspb", "SSPB", ("depends", ">=0.8.0"));
        var context = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.21.11" };
        context.LoaderVersions["fabricloader"] = "0.20.1";
        var inspection = Modern.ScanRaw(folder, context, default, true);
        var group = Modern.CandidateGroups(inspection, sample, default, "sodium").Single();
        Native.Check(group.VersionRules.Count == 9 && group.VersionRules.Select(rule => rule.OwnerId).Distinct().Count() == 7 &&
            group.VersionRules.Single(rule => rule.OwnerId == "iris").Range == "0.8.x", "Lost source, range or a second constraint.");
        ShowNetwork(sample, inspection, "sodium", "fabric", true);
    }

    private static void PreviewLocalGraph(string sample) {
        var context = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.20.1" };
        context.LoaderVersions["forge"] = "47.4.29";
        var inspection = Modern.ScanRaw(Path.GetDirectoryName(sample)!, context, CancellationToken.None, true);
        ShowNetwork(sample, inspection, Environment.GetEnvironmentVariable("PCLLF_CANDIDATE_PREVIEW_ID"), "forge", false);
    }

    private static void OtherLoaderNetworks(string root) {
        foreach (string loader in new[] { "quilt_loader", "forge", "neoforge" }) {
            var folder = Directory.CreateDirectory(Path.Combine(root, "network-" + loader)).FullName;
            bool quilt = loader == "quilt_loader", neo = loader == "neoforge";
            var context = new Modern.InspectionContext { LoaderKnown = true, MinecraftVersion = neo ? "1.21.1" : "1.20.1" };
            context.LoaderVersions[loader] = quilt ? "0.28.0" : neo ? "21.1.150" : "47.4.18";
            string Write(string id, bool depends) {
                string file = Path.Combine(folder, id + ".jar");
                using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
                using var writer = new StreamWriter(zip.CreateEntry(quilt ? "quilt.mod.json" :
                    neo ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml").Open());
                if (quilt) {
                    var metadata = new JObject { ["group"] = "fixture", ["id"] = id, ["version"] = "1.5",
                        ["metadata"] = new JObject { ["name"] = id } };
                    if (depends) metadata["depends"] = new JArray(new JObject { ["id"] = "library", ["versions"] = ">=1.2" });
                    writer.Write(new JObject { ["schema_version"] = 1, ["quilt_loader"] = metadata }.ToString());
                } else {
                    writer.Write($"modLoader=\"javafml\"\nloaderVersion=\"*\"\n[[mods]]\nmodId=\"{id}\"\nversion=\"1.5\"\n");
                    if (depends) writer.Write($"[[dependencies.{id}]]\nmodId=\"library\"\nversionRange=\"[1.2,2.0)\"\n" +
                        (neo ? "type=\"required\"" : "mandatory=true"));
                }
                return file;
            }
            string sample = Write("library", false);
            Write("consumer", true);
            var inspection = Modern.ScanRaw(folder, context, default, true);
            var rule = Modern.CandidateGroups(inspection, sample, default, "library").Single().VersionRules.Single();
            Native.Check(rule.OwnerId == "consumer" && rule.Match == PCLCS.ModDependencyMatchState.Satisfied &&
                PCL.GlassRequirementGraph.DescribeRange(rule.Range, rule.Syntax) == (quilt ? "至少 1.2" : "至少 1.2，且低于 2.0"),
                "Unexpected range on " + loader);
            ShowNetwork(sample, inspection, "library", "network-" + loader, false);
        }
    }

    private static void ShowNetwork(string sample, Modern.InspectionReport inspection, string? requested, string label, bool fixture) {
        var graph = new PCL.ModDependencyGraphView(inspection, sample);
        var host = new Border { Child = graph, Padding = new Thickness(16), Background = new SolidColorBrush(Color.FromRgb(29, 30, 34)) };
        host.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
        host.Resources[PCL.GlassTheme.ResourceKey] = PCL.GlassTheme.For(true);
        new PCL.GlassPageResources(host).ApplyPalette();
        bool capture = Environment.GetEnvironmentVariable("PCLLF_CANDIDATE_SAMPLES") == "1";
        void Capture(string name, int width = 870) {
            if (!capture) return;
            var folder = Path.Combine(Environment.GetEnvironmentVariable("PCL_NATIVE_REPOSITORY_ROOT")!, "artifacts", "mod-candidates");
            Directory.CreateDirectory(folder);
            VisualAssetChecks.Render(host, Path.Combine(folder, label + "-" + name + ".png"), width, 730);
        }
        graph.LoadIconsForPreview();
        Capture("graph");
        var nodes = graph.GraphCanvas.Children.OfType<Border>().Where(b => b.Tag is PCLCS.ModDependencyGraphNodeData { IsEmbedded: true }).ToList();
        foreach (var tile in nodes) {
            var node = (PCLCS.ModDependencyGraphNodeData)tile.Tag;
            var source = ((Image)((Grid)tile.Child).Children[0]).Source;
            Console.WriteLine($"Nested {node.CandidateId} {node.Condition}: {node.IconPath} {source?.GetType().Name}");
        }
        var focus = graph.GraphCanvas.Children.OfType<Border>().FirstOrDefault(b =>
            b.Tag is PCLCS.ModDependencyGraphNodeData data && data.CandidateId == requested) ?? nodes.First();
        focus.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
            Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        VisualAssetChecks.Pump(() => Labels(graph).Contains("选择结果"), "render nested versions");
        Capture("candidates");
        var rules = Elements(graph).OfType<Button>().SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == "Candidates.Rules");
        rules?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        host.Measure(new Size(870, 730));
        host.Arrange(new Rect(0, 0, 870, 730));
        host.UpdateLayout();
        var network = Elements(graph).OfType<PCL.GlassRequirementGraph>().Single();
        if (fixture) Native.Check(Labels(network).Count(text => text == "不兼容") == 3 &&
            Labels(network).Contains("建议") && Labels(network).Contains("至少 0.8.11") &&
            Labels(network).Contains("0.8.x"), "The network conflated required, incompatible or suggested versions.");
        Capture("rules");
        Capture("narrow", 510);
        Console.WriteLine($"PASS {label} version network.");
    }

    private static void CandidateViews(string root, Modern.InspectionContext modern, Legacy.InspectionContext legacy) {
        string folder = Directory.CreateDirectory(Path.Combine(root, "view-evidence")).FullName;
        static void JsonEntry(ZipArchive archive, string name, JObject data) {
            using var stream = new StreamWriter(archive.CreateEntry(name).Open());
            stream.Write(data);
        }
        static JObject Mod(string id, string version) => new() {
            ["schemaVersion"] = 1, ["id"] = id, ["name"] = id, ["version"] = version
        };
        string host = Path.Combine(folder, "bundle.jar");
        using (var zip = ZipFile.Open(host, ZipArchiveMode.Create)) {
            var owner = Mod("owner", "1.0");
            owner["depends"] = new JObject { ["library"] = ">=2" };
            owner["jars"] = new JArray(new JObject { ["file"] = "nested/api.jar" });
            JsonEntry(zip, "fabric.mod.json", owner);
            using var nested = new ZipArchive(zip.CreateEntry("nested/api.jar").Open(), ZipArchiveMode.Create);
            var library = Mod("library", "2.5.0");
            library["icon"] = "assets/library.png";
            JsonEntry(nested, "fabric.mod.json", library);
            using var png = nested.CreateEntry("assets/library.png").Open();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgr32,
                null, new byte[32 * 32 * 4], 128)));
            using var data = new MemoryStream();
            encoder.Save(data);
            png.Write(data.ToArray());
        }
        using (var zip = ZipFile.Open(Path.Combine(folder, "reserve.jar"), ZipArchiveMode.Create)) {
            var owner = Mod("reserve", "1.0");
            owner["depends"] = new JObject { ["library"] = ">=2" };
            owner["jars"] = new JArray(new JObject { ["file"] = "nested/api.jar" });
            JsonEntry(zip, "fabric.mod.json", owner);
            using var nested = new ZipArchive(zip.CreateEntry("nested/api.jar").Open(), ZipArchiveMode.Create);
            JsonEntry(nested, "fabric.mod.json", Mod("library", "2.3.0"));
        }
        using (var zip = ZipFile.Open(Path.Combine(folder, "old.jar"), ZipArchiveMode.Create))
            JsonEntry(zip, "fabric.mod.json", Mod("library", "1.5.0"));
        for (int i = 0; i < 14; i++) {
            using var zip = ZipFile.Open(Path.Combine(folder, $"unused-{i:D2}.jar.disabled"), ZipArchiveMode.Create);
            JsonEntry(zip, "fabric.mod.json", Mod("library", $"3.0.{i}"));
        }
        var current = Modern.ScanRaw(folder, modern, CancellationToken.None);
        var old = Legacy.ScanRaw(folder, legacy, CancellationToken.None);
        var modernResult = PCL.LauncherAgentDiagnosticsBridge.DescribeMods("Test", folder, current, CancellationToken.None);
        var classicResult = classic::PCL.LauncherAgentDiagnosticsBridge.DescribeMods("Test", folder, old, CancellationToken.None);
        var firstGroup = modernResult.CandidateGroups.Single(group => group.Id == "library");
        var secondGroup = classicResult.CandidateGroups.Single(group => group.Id == "library");
        Native.Check(firstGroup.Candidates.Count == 17 && firstGroup.Candidates.SequenceEqual(secondGroup.Candidates) &&
            firstGroup.Requirements.SequenceEqual(secondGroup.Requirements) &&
            firstGroup.Candidates.Single(row => row.Status == PCLCS.ModCandidateStatus.Selected).Version == "2.5.0" &&
            firstGroup.Candidates.Any(row => row.Cause == PCLCS.ModCandidateReason.VersionMismatch && row.Reason.Contains(">=2")),
            "Different candidate evidence in LivingAgent and the dependency graph.");
        var modernTrial = PCL.LauncherAgentDiagnosticsBridge.DescribeMods("Test", folder, current, CancellationToken.None, "library");
        var classicTrial = classic::PCL.LauncherAgentDiagnosticsBridge.DescribeMods("Test", folder, old, CancellationToken.None, "library");
        Native.Check(modernTrial.Replacement is { Status: PCLCS.ModReplacementStatus.Available } &&
            modernTrial.Replacement == classicTrial.Replacement && modernTrial.CandidateGroups.Single().Id == "library",
            "The focused Agent query did not verify an actual replacement in both hosts.");
        var graph = new PCL.ModDependencyGraphView(current, host);
        graph.LoadIconsForPreview();
        var node = graph.GraphCanvas.Children.OfType<Border>().Single(b =>
            b.Tag is PCLCS.ModDependencyGraphNodeData { IsEmbedded: true, CandidateId: "library" });
        Native.Check(((Image)((Grid)node.Child).Children[0]).Source is BitmapSource { IsFrozen: true, PixelWidth: 32 } &&
            PCLCS.ModDependencyIconFiles.Read(host, "nested/api.jar!../assets/library.png") == null,
            "Nested provider icon was missed or accepted an unsafe entry path.");
        CheckBrowser(graph, false);
        var original = Application.Current.Resources;
        try {
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            CheckBrowser(new classic::PCL.ModDependencyGraphView(old, host), true);
        } finally { Application.Current.Resources = original; }
    }

    private static void CheckBrowser(Grid graph, bool legacy) {
        var viewport = (ScrollViewer)graph.Children[0];
        var host = new Border { Child = graph, Padding = new Thickness(12),
            Background = legacy ? Brushes.White : new SolidColorBrush(Color.FromRgb(31, 32, 36)) };
        if (!legacy) {
            host.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
            host.Resources[PCL.GlassTheme.ResourceKey] = PCL.GlassTheme.For(true);
            new PCL.GlassPageResources(host).ApplyPalette();
        }
        void Press(string id) {
            var control = Elements(graph).SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == id);
            switch (control) {
                case Button button: button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button)); break;
                case classic::PCL.MyButton old: old.PerformClick(); break;
                default: throw new InvalidOperationException("Missing candidate command: " + id);
            }
        }
        void Layout() {
            host.Measure(new Size(520, 420));
            host.Arrange(new Rect(0, 0, 520, 420));
            host.UpdateLayout();
        }
        Layout();
        Press("Candidates.Stars");
        Layout();
        Native.Check(viewport.Visibility != Visibility.Visible && Elements(graph).Any(item =>
            AutomationProperties.GetAutomationId(item) == "ModStars.View" && item.Visibility == Visibility.Visible),
            "The star map was not mounted.");
        Press("Candidates.Back");
        Native.Check(viewport.Visibility == Visibility.Visible, "The star map did not restore the original graph.");
        Press("Candidates.Open");
        VisualAssetChecks.Pump(() => Labels(graph).Contains("已选中"), "version choices on " + (legacy ? "classic" : "modern"));
        Layout();
        var labels = Labels(graph).ToArray();
        Native.Check(viewport.Visibility != Visibility.Visible && labels.Contains("已排除") &&
            labels.Any(text => text.Contains(">=2")) && labels.Any(text => text.Contains("nested/api.jar")) &&
            labels.Any(text => text.Contains("2.5.0")) && labels.Any(text => text.Contains("1.5.0")),
            "A chosen or rejected provider or provenance was not displayed.");
        if (!legacy) {
            Native.Check(labels.Contains("来源模组") && labels.Contains("提供版本") && labels.Contains("选择结果"),
                "Missing provider comparison headers.");
            var provider = Elements(graph).OfType<Button>().First(b => AutomationProperties.GetAutomationId(b) == "Candidates.Provider");
            var path = (FrameworkElement)((StackPanel)provider.Parent).Children[1];
            Native.Check(path.Visibility == Visibility.Collapsed, "Provenance should be collapsed initially.");
            provider.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(path.Visibility == Visibility.Visible && Labels(path).Any(value => value.Contains("nested/api.jar")),
                "Opening a candidate did not expose its nested path.");
            Press("Candidates.Rules");
            Layout();
            Press("Candidates.Rules");
        }
        Press("Candidates.Prove");
        VisualAssetChecks.Pump(() => Labels(graph).Any(text => text.Contains("接替")), "check the backup candidate");
        Layout();
        Native.Check(Labels(graph).Count(text => text == "可替代") == 1 && Labels(graph).Any(text => text.Contains("reserve.jar")),
            "Only a proven replacement should carry a fallback badge, and it should be on the first page.");
        Native.Check(Elements(graph).OfType<ScrollViewer>().Any(scroller => scroller.Visibility == Visibility.Visible &&
            scroller.ViewportHeight > 50 && scroller.ScrollableHeight > 0), "No usable candidate viewport.");
        if (Environment.GetEnvironmentVariable("PCLLF_CANDIDATE_SAMPLES") == "1") {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("PCL_NATIVE_REPOSITORY_ROOT")!,
                "artifacts", "mod-impact-local");
            Directory.CreateDirectory(folder);
            string prefix = legacy ? "classic" : "modern";
            VisualAssetChecks.Render(host, Path.Combine(folder, prefix + "-compact.png"), 520, 420);
            VisualAssetChecks.Render(host, Path.Combine(folder, prefix + "-choices.png"), 820, 520);
            host.ClearValue(FrameworkElement.WidthProperty);
            host.ClearValue(FrameworkElement.HeightProperty);
        }
        Press("Candidates.Next");
        Layout();
        Native.Check(Labels(graph).Any(label => label.Contains("unused-13.jar.disabled")), "Last version was unreachable.");
        Press("Candidates.Previous");
        Layout();
        var picker = Elements(graph).OfType<ComboBox>().Single(x => AutomationProperties.GetAutomationId(x) == "Candidates.Group");
        Native.Check(picker.Items.Count == 2 && picker.SelectedIndex == 0, "Incorrect candidate scope.");
        picker.SelectedIndex = 1;
        Layout();
        Native.Check(!Labels(graph).Contains("可替代"), "A previous replacement leaked across IDs.");
        Native.Check(Labels(graph).Any(text => text.Contains("bundle.jar")), "Selecting a different ID failed.");
        Press("Candidates.Back");
        Layout();
        Native.Check(viewport.Visibility == Visibility.Visible, "Graph was not restored.");
        var center = ((Canvas)viewport.Content).Children.OfType<Border>().Single(node =>
            AutomationProperties.GetName(node) == "查看 owner 的候选版本");
        center.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
            Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        VisualAssetChecks.Pump(() => picker.SelectedIndex == 1 && Labels(graph).Any(text => text.Contains("bundle.jar")),
            "drill into the selected graph node");
        Press("Candidates.Back");
        Press("Candidates.Open");
        Press("Candidates.Back");
        VisualAssetChecks.Drain();
        Native.Check(viewport.Visibility == Visibility.Visible, "Canceled lookup reopened the browser.");
        Console.WriteLine($"PASS {(legacy ? "classic" : "modern")} candidate drilldown, status, pagination, selection and back.");
    }

    private static IEnumerable<FrameworkElement> Elements(DependencyObject root) {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) {
            if (child is FrameworkElement el) yield return el;
            foreach (var nested in Elements(child)) yield return nested;
        }
    }

    private static void CheckCounts(Grid element, string shell) {
        var labels = Labels(element).ToArray();
        Native.Check(labels.Contains("直接影响 1 个") && labels.Contains("间接影响 1 个"),
            $"Wrong {shell} impact chips: {string.Join(" / ", labels)}");
    }

    private static IEnumerable<string> Labels(DependencyObject root) {
        if (root is TextBlock block) yield return block.Text;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var label in Labels(child)) yield return label;
    }
}
