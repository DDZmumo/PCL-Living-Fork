// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLCS;
using Inspector = PCL.ModDependencyInspector;

namespace PCLLF.Native.Facade.Tests;

internal static class ConnectorChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        OptiFabricChecks(environment);
        foreach (bool neo in new[] { false, true })
        {
            string folder = Directory.CreateDirectory(Path.Combine(environment.Root, neo ? "neo-connector" : "forge-connector")).FullName;
            var context = Context(neo);
            string target = Path.Combine(folder, "test.jar");
            Jar(target, "fabric.mod.json", """{"schemaVersion":1,"id":"portable","name":"Portable","version":"1.0","depends":{"fabricloader":">=0.15.0","missing_lib":">=2.0"}}""");
            Jar(Path.Combine(folder, "implicit.jar"), "fabric.mod.json", """{"schemaVersion":1,"id":"implicit","name":"Implicit","version":"1.0"}""");
            var row = new PCL.PageInstanceMod().CreateItem(new PCL.LocalResourceFile(target), false);
            string quilt = Path.Combine(folder, "quilt.jar");
            Jar(quilt, "quilt.mod.json", """{"schema_version":1,"quilt_loader":{"group":"fixture","id":"quilt_only","version":"1.0"}}""");
            string service = Path.Combine(folder, "renamed.jar");
            string extra = Path.Combine(folder, "Connector-Extras.jar");
            Jar(extra, "META-INF/mods.toml", "modLoader=\"javafml\"\nloaderVersion=\"*\"\n[[mods]]\nmodId=\"connectorextras\"\nversion=\"1.0\"");
            Check(false);
            Connector(service, neo);
            Check(true);
            GraphChecks(Inspector.ScanRaw(folder, context, default, true));
            Check(true);
            File.Move(service, service + ".disabled");
            Check(false);
            File.Move(service + ".disabled", service);
            Check(true);
            var wrong = Context(neo);
            wrong.MinecraftVersion = "1.19.4";
            Native.Check(Inspector.ScanRaw(folder, wrong, default, true).Mods.Single(m => m.Id == "portable").IncompatibleLoader,
                "A Connector built for a different game version was accepted.");
            File.Delete(service);
            Check(false);
            void Check(bool compatible)
            {
                var report = Inspector.Inspect(folder, context);
                var item = report.Mods.Single(mod => mod.Id == "portable");
                Native.Check(item.ViaConnector == compatible && item.IncompatibleLoader != compatible &&
                    string.IsNullOrEmpty(Inspector.LoaderWarningFor(folder, target, context)) == compatible,
                    $"Wrong loader warning after changing {folder}: expected bridge={compatible}.");
                Native.Check(!string.IsNullOrEmpty(Inspector.LoaderWarningFor(folder, quilt, context)),
                    "Connector unexpectedly accepted Quilt-only metadata.");
                row.RefreshLoaderWarning(folder, context);
                row.Refresh();
                var labels = ((Panel)Native.Get(row, "_chips")!).Children.OfType<Border>().Select(chip => ((TextBlock)chip.Child).Text).ToArray();
                Native.Check(labels.All(label => !label.Contains('\n')) && labels.Contains("信雅互联") == compatible &&
                    labels.Any(label => label.Contains("不适用于")) != compatible, "Unexpected connector or warning chip.");
                if (compatible)
                    Native.Check(report.Issues.Any(i => i.Owner.Id == "portable" && i.Requirement?.Id == "missing_lib") &&
                        report.Edges.Any(e => e.Owner.Id == "portable" && e.Requirement.Id == "fabricloader" && e.StateValue == ModDependencyMatchState.Satisfied),
                        "Bridging hid a missing prerequisite or failed to expose the bundled loader.");
            }
        }
        Console.WriteLine("PASS Forge and NeoForge Connector presence, disabled/removed/renamed, wrong MC, missing dependencies, Quilt and index refresh.");
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_CONNECTOR_MODS") is { Length: > 0 } mods)
        {
            var report = Inspector.InspectForImpact(mods, Context(false));
            foreach (var mod in report.Mods.Where(m => m.SinytraConnector || m.ViaConnector || m.IncompatibleLoader && !m.IsNested))
                Console.WriteLine($"Mod {mod.Id} enabled={mod.Enabled} connector={mod.SinytraConnector} via={mod.ViaConnector} mismatch={mod.IncompatibleLoader}");
            foreach (var edge in report.Edges.Where(e => e.Owner.ViaConnector))
                Console.WriteLine($"{edge.Owner.Id} -> {edge.Requirement.Display}: {edge.StateValue}");
            Native.Check(report.Mods.Any(m => m.SinytraConnector && m.ConnectorActive), "No active Connector in sample.");
            GraphChecks(report, capture: true);
            var bridged = report.Mods.Where(m => m.ViaConnector && !m.IsNested).ToArray();
            if (Environment.GetEnvironmentVariable("PCLLF_CANDIDATE_SAMPLES") == "1") {
                var page = new PCL.PageInstanceMod();
                var panel = new StackPanel();
                var host = new Border { Background = new SolidColorBrush(Color.FromRgb(37, 37, 39)), Padding = new Thickness(8), Child = panel };
                host.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
                host.Resources[PCL.GlassTheme.ResourceKey] = PCL.GlassTheme.For(true);
                new PCL.GlassPageResources(host).ApplyPalette();
                foreach (var mod in report.Mods.Where(m => !m.IsNested && (m.SinytraConnector || m.ViaConnector || m.Id == "cloth_config"))) {
                    var item = page.CreateItem(new PCL.LocalResourceFile(mod.RootPath) { Display = mod.Name }, false);
                    item.RefreshLoaderWarning(mods, report.Context);
                    item.Refresh();
                    Native.Check(((Panel)Native.Get(item, "_chips")!).Children.OfType<Border>().Any(chip =>
                        ((TextBlock)chip.Child).Text == "信雅互联") == mod.ViaConnector, "Marker shown on the wrong file.");
                    panel.Children.Add(item);
                }
                var dir = Path.Combine(Environment.GetEnvironmentVariable("PCL_NATIVE_REPOSITORY_ROOT")!, "artifacts", "connector-check");
                Directory.CreateDirectory(dir);
                VisualAssetChecks.Render(host, Path.Combine(dir, "markers.png"), 710, panel.Children.Count * 44 + 16);
            }
            foreach (var module in report.Mods.Where(m => m.SinytraConnector)) module.Enabled = false;
            Inspector.Reevaluate(report, report.Context, default);
            Native.Check(bridged.Length > 0 && bridged.All(item => item.IncompatibleLoader &&
                report.Issues.Any(issue => issue.KindValue == ModDependencyIssueKind.LoaderMismatch && issue.Owner == item)),
                "A removed bridge continued to authorize a Fabric archive.");
            Console.WriteLine($"PASS restored {bridged.Length} loader warnings in the in-memory removal preview.");
        }
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_CONNECTOR_NEO") is { Length: > 0 } neoSample)
        {
            var report = Inspector.ScanRaw(neoSample, Context(true), default, true);
            var connector = report.Mods.Single(m => m.SinytraConnector);
            Native.Check(connector.ConnectorActive && !connector.IncompatibleLoader, "NeoForge Connector did not activate.");
            Console.WriteLine($"PASS NeoForge Connector {connector.Version}, embedded Fabric Loader {connector.ConnectorLoaderVersion}");
        }
    }

    private static void GraphChecks(Inspector.InspectionReport report, bool capture = false)
    {
        var bridge = report.Mods.Single(m => m.SinytraConnector && m.ConnectorActive);
        var translated = report.Mods.Where(m => m.ViaConnector && m.Enabled && !m.IsNested).ToArray();
        report.OnlineAttempted = true;
        // Exercise the exact-platform path even offline. A shared catalogue project is
        // insufficient evidence for treating the installed Forge file as a Fabric file.
        var cloth = new Inspector.OnlineDependency { Platform = "Modrinth", ProjectId = "9s6osm5g", ProjectName = "Cloth Config API", Kind = "required" };
        var api = new Inspector.OnlineDependency { Platform = "Modrinth", ProjectId = "P7dR8mSH", ProjectName = "Fabric API", Kind = "required" };
        foreach (var mod in report.Mods.Where(m => m.Enabled && !m.IsNested && (m.ViaConnector || m.Id == "cloth_config" || m.SinytraConnector))) {
            var project = new Inspector.OnlineProjectInfo { IsExact = true, Platform = "Modrinth",
                ProjectId = mod.Id == "cloth_config" ? cloth.ProjectId : mod.Id, ProjectName = mod.Name };
            if (mod.Id == "gammautils") project.Dependencies.AddRange([cloth, api]);
            report.OnlineFiles.Add(new Inspector.OnlineFileInfo { FullPath = mod.RootPath, Enabled = true, Matches = [project] });
        }
        Native.Static("PCL.ModDependencyOnline", "MapRelations", report);
        Native.Check(cloth.EnabledPaths.Count == 0 && cloth.MatchedPaths.Count == 0,
            "A Forge build was presented as an exact Fabric file.");
        List<ModDependencyGraphNodeData> Graph(Inspector.ModInfo mod)
        {
            var view = new PCL.ModDependencyGraphView(report, mod.RootPath);
            if (capture && Environment.GetEnvironmentVariable("PCLLF_CANDIDATE_SAMPLES") == "1") {
                var host = new Border { Background = new SolidColorBrush(Color.FromRgb(29, 30, 34)), Padding = new Thickness(16), Child = view };
                host.Resources.MergedDictionaries.Add(PCL.GlassPageResources.GetSharedResources());
                host.Resources[PCL.GlassTheme.ResourceKey] = PCL.GlassTheme.For(true);
                new PCL.GlassPageResources(host).ApplyPalette();
                view.LoadIconsForPreview();
                var dir = Path.Combine(Environment.GetEnvironmentVariable("PCL_NATIVE_REPOSITORY_ROOT")!, "artifacts", "connector-check");
                Directory.CreateDirectory(dir);
                VisualAssetChecks.Render(host, Path.Combine(dir, mod.Id + ".png"), 870, 550);
            }
            return view.GraphCanvas.Children.OfType<Border>().Select(b => b.Tag).OfType<ModDependencyGraphNodeData>().ToList();
        }
        var incoming = Graph(bridge);
        Native.Check(incoming.Count(n => n.IsBridgeLink) == translated.Length && translated.All(m =>
            incoming.Count(n => n.IsBridgeLink && n.FileName == m.RootPath) == 1), "Missing or duplicate Connector consumer.");
        foreach (var mod in translated) {
            var nodes = Graph(mod);
            Native.Check(nodes.Count(n => n.IsBridgeLink && n.FileName == bridge.RootPath) == 1 &&
                nodes.All(n => n.Title != "Fabric Loader"), "Platform metadata suppressed or duplicated the connector.");
            if (mod.Id == "gammautils")
                Native.Check(nodes.Count(n => n.Title == "Forgified Fabric API") == 1 && nodes.All(n => n.Title != "Fabric API") &&
                    nodes.Single(n => n.Title == "cloth-config")
                        is { IsCandidate: true, IsPlatformRequirement: false }, "Fabric alias was hidden or reported as a confirmed Forge dependency.");
        }
        foreach (var provider in report.Mods.Where(m => m.Id == "cloth_config" && !m.IsNested && m.Enabled)) {
            var consumers = Graph(provider);
            Native.Check(consumers.Count(n => n.Title == "Gamma Utils" && n.IsCandidate) == 1,
                "The Forge provider reversed an alias into a definite dependency.");
        }
        Console.WriteLine($"PASS Connector forward/reverse graph, {translated.Length} translated files with exact platform metadata.");
    }

    private static void OptiFabricChecks(FixtureEnvironment environment)
    {
        var context = new Inspector.InspectionContext { LoaderKnown = true, MinecraftVersion = "1.20.1", JavaVersion = "17" };
        context.LoaderVersions["fabricloader"] = "0.16.10";
        var root = Directory.CreateDirectory(Path.Combine(environment.Root, "fabric-bridge")).FullName;
        var input = Path.Combine(root, "optifine.jar");
        var bridge = Path.Combine(root, "optifabric.jar");
        Jar(input, "META-INF/mods.toml", "modLoader=\"javafml\"\nloaderVersion=\"*\"\n[[mods]]\nmodId=\"optifine\"\nversion=\"1.0\"");
        Jar(bridge, "fabric.mod.json", """{"schemaVersion":1,"id":"optifabric","version":"1.14.3"}""");
        var report = Inspector.Inspect(root, context);
        Native.Check(!string.IsNullOrEmpty(Inspector.LoaderWarningFor(root, input, context)),
            "Fabric must not accept a Forge file based on the two IDs alone.");
        var payload = report.Mods.Single(m => m.Id == "optifine");
        var plugin = report.Mods.Single(m => m.Id == "optifabric");
        Native.Check(payload.OptiFabric == OptiFabricRole.Unrelated && plugin.OptiFabric == OptiFabricRole.Unrelated,
            "Missing artifact evidence was accepted.");
        payload.OptiFabric = OptiFabricRole.Input;
        plugin.OptiFabric = OptiFabricRole.Bridge;
        foreach (var enabled in new[] { true, false, true })
        {
            plugin.Enabled = enabled;
            Inspector.Reevaluate(report, context, default);
            Native.Check(payload.IncompatibleLoader && report.Issues.Any(i =>
                i.KindValue == ModDependencyIssueKind.LoaderMismatch && i.Owner == payload) != enabled,
                "The bridge must only suppress the payload warning while it is enabled.");
        }
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_OPTIFABRIC_MODS") is { Length: > 0 } mods)
        {
            var actual = Inspector.InspectForImpact(mods, context);
            Native.Check(actual.Mods.Any(m => m.OptiFabric == OptiFabricRole.Input) &&
                actual.Mods.Any(m => m.OptiFabric == OptiFabricRole.Bridge) &&
                !actual.Issues.Any(i => i.KindValue == ModDependencyIssueKind.LoaderMismatch),
                "OptiFine and OptiFabric were not recognized by the native inspector.");
            Console.WriteLine("PASS real OptiFabric and OptiFine archives in native WPF inspector");
        }
        Console.WriteLine("PASS OptiFabric proof, active, disabled and re-enabled in native WPF inspector");
    }

    private static Inspector.InspectionContext Context(bool neo)
    {
        var context = new Inspector.InspectionContext { LoaderKnown = true, MinecraftVersion = neo ? "1.21.1" : "1.20.1", JavaVersion = "21" };
        context.LoaderVersions[neo ? "neoforge" : "forge"] = neo ? "21.1.150" : "47.4.18";
        return context;
    }

    private static void Jar(string path, string name, string text)
    {
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        Entry(jar, name, text);
    }

    private static void Entry(ZipArchive jar, string name, string text)
    {
        using var writer = new StreamWriter(jar.CreateEntry(name).Open());
        writer.Write(text);
    }

    private static void Connector(string path, bool neo)
    {
        string platform = neo ? "neoforge" : "forge";
        string id = neo ? "connector" : "connectormod";
        string nested = "META-INF/jarjar/org.sinytra.connector-test-mod.jar";
        string spi = neo ? "net.neoforged.neoforgespi" : "net.minecraftforge.forgespi";
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        Entry(jar, "META-INF/MANIFEST.MF", "Manifest-Version: 1.0\nAutomatic-Module-Name: org.sinytra.connector\nFabric-Loader-Version: 0.18.4\n" +
            (neo ? "" : "Embedded-Dependencies-Mod: " + nested + "\n"));
        Entry(jar, $"META-INF/services/{spi}.locating.IDependencyLocator", "org.sinytra.connector.locator.ConnectorLocator");
        Entry(jar, "org/sinytra/connector/locator/ConnectorLocator.class", "fixture");
        using var inner = new ZipArchive(jar.CreateEntry(nested).Open(), ZipArchiveMode.Create);
        Entry(inner, neo ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml",
            $"modLoader=\"javafml\"\nloaderVersion=\"*\"\n[[mods]]\nmodId=\"{id}\"\nversion=\"1.0\"\n" +
            $"[[dependencies.{id}]]\nmodId=\"minecraft\"\n" + (neo ? "type=\"required\"" : "mandatory=true") +
            $"\nversionRange=\"[1.20.1,1.22)\"\n[[dependencies.{id}]]\nmodId=\"{platform}\"\n" +
            (neo ? "type=\"required\"\nversionRange=\"[21,)\"" : "mandatory=true\nversionRange=\"[47,)\""));
    }
}
