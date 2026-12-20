// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
extern alias classic;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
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
            JsonEntry(nested, "fabric.mod.json", Mod("library", "2.5.0"));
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
        CheckBrowser(new PCL.ModDependencyGraphView(current, host), false);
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
        Press("Candidates.Open");
        VisualAssetChecks.Pump(() => Labels(graph).Contains("已选中"), "version choices on " + (legacy ? "classic" : "modern"));
        Layout();
        var labels = Labels(graph).ToArray();
        Native.Check(viewport.Visibility != Visibility.Visible && labels.Contains("已排除") &&
            labels.Any(text => text.Contains(">=2")) && labels.Any(text => text.Contains("nested/api.jar")) &&
            labels.Any(text => text.Contains("2.5.0")) && labels.Any(text => text.Contains("1.5.0")),
            "A chosen or rejected provider or provenance was not displayed.");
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
