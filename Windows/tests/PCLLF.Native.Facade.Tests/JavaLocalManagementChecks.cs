extern alias classic;
using System.Diagnostics;
using System.Windows;
using Application = System.Windows.Application;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using MeloongCore;
using Newtonsoft.Json;
using PCL;
using PCLCS;
using PCLLF.Presentation.Windowing;

namespace PCLLF.Native.Facade.Tests;

internal static class JavaLocalManagementChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckVersionFilter(environment);
        using var scope = new VisualAssetChecks.Scope(environment, "java-local-management");
        var previous = ConfigProviders.Default;
        ConfigProviders.Default = new JsonConfigProvider(Path.Combine(scope.Root, "java-profile.json"));
        try {
            Discovery(scope.Root);
            ProbeExitCode();
            OpenJ9LaunchOptions();
            X86Libraries();
            VendorMarks();
            ManagementView();
            UpdatePanel(false);
            UpdatePanel(true);
            environment.AssertNoForbiddenIo();
            Console.WriteLine("PASS local Java management: discovery, cached probes, launch validation and native priority menu ordering.");
        } finally { try { ConfigProviders.Default.Save(); } finally { ConfigProviders.Default = previous; } }
    }

    internal static void CheckVersionFilter(FixtureEnvironment environment) {
        using var scope = new VisualAssetChecks.Scope(environment, "java-version-filter");
        var previous = ConfigProviders.Default;
        var resources = Application.Current.Resources;
        ConfigProviders.Default = new JsonConfigProvider(Path.Combine(scope.Root, "java-profile.json"));
        try {
            var runtime = new Java(Path.Combine(scope.Root, "runtime", "bin"));
            Directory.CreateDirectory(runtime.Folder);
            File.WriteAllText(runtime.JavaExePath, "fixture");
            const string probe = """
                openjdk version "21.0.12"
                java.runtime.version = 21.0.12+7-LTS
                java.vendor = Eclipse Adoptium
                os.arch = amd64
                """;
            Native.Check(runtime.CheckAsync(default, (_, _) => Task.FromResult(probe)).GetAwaiter().GetResult(),
                "Could not probe the local filter fixture.");
            Configs.JavaList.Set([runtime]);
            var glass = new GlassJavaManagementPage(() => { });
            glass.Open(loadData: true);
            var input = (TextBox)Native.Get(glass, "_filter")!;
            var groups = (StackPanel)Native.Get(glass, "_groups")!;
            bool Matches(string query) { input.Text = query; return groups.Children.Count == 1; }
            Native.Check(Matches("21.0.12+7-LTS") && Matches("temurin 21.0.12+7-lts") &&
                Matches("21.0.12.0") && !Matches("21.0.12+8"), "Modern Java filtering lost the displayed build or normalized version.");

            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var page = new classic::PCL.PageSetupLaunch();
            Native.Call(page.GetType(), "RefreshJavaManagement", page);
            var row = page.PanJavaRows.Children.OfType<classic::PCL.MyListItem>().Single();
            bool ClassicMatches(string query) { page.TextJavaFilter.Text = query; return row.Visibility == Visibility.Visible; }
            Native.Check(ClassicMatches("21.0.12+7-LTS") && ClassicMatches("temurin 21.0.12+7-lts") &&
                ClassicMatches("21.0.12.0") && !ClassicMatches("21.0.12+8"), "Classic Java filtering lost the displayed build or normalized version.");
        } finally {
            Application.Current.Resources = resources;
            try { ConfigProviders.Default.Save(); } finally { ConfigProviders.Default = previous; }
        }
        environment.AssertNoForbiddenIo();
    }

    private static void Discovery(string root) {
        string temurin = CreateJava(Path.Combine(root, "temurin"));
        string semeru = CreateJava(Path.Combine(root, "semeru"));
        string aliasHome = Path.Combine(root, "jdk-alias");
        string alias = Path.Combine(aliasHome, "bin");
        Junction(aliasHome, Path.GetDirectoryName(temurin)!);
        try {
            var direct = (IEnumerable<string>)Native.Call(DiscoveryType(), "DirectFolders", null,
                string.Join(Path.PathSeparator, alias, temurin, @".\relative"), new[] { Path.GetDirectoryName(semeru) })!;
            string[] candidates = direct.ToArray();
            Native.Check(candidates.Length == 3 && candidates.Contains(semeru),
                "Explicit PATH entries and registered/java-home roots did not become Java candidates.");
            Native.Check(Identity(alias) == Identity(temurin), "The file identity did not resolve the parent junction.");

            // An existing alias fails to start. The same physical runtime is still discoverable via its valid bin path.
            Configs.JavaList.Set([new Java(alias)]);
            int probes = 0;
            Task<string> Probe(string executable, CancellationToken token) {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref probes);
                string folder = Path.GetDirectoryName(executable)!;
                if (folder.Equals(alias, StringComparison.OrdinalIgnoreCase)) return Task.FromResult("error: fixture alias");
                bool j9 = folder.Equals(semeru, StringComparison.OrdinalIgnoreCase);
                string vm = j9 ? "Eclipse OpenJ9 VM" : "OpenJDK 64-Bit Server VM";
                string vendor = j9 ? "IBM Semeru" : "Eclipse Adoptium";
                return Task.FromResult($"openjdk version \"21.0.7+6\"\n{vm}\n  java.vendor = {vendor}\n" +
                    $"  java.vm.name = {vm}\n  os.arch = amd64\n  sun.arch.data.model = 64\n  file.encoding = UTF-8\n");
            }
            var runner = (Func<string, CancellationToken, Task<string>>)Probe;
            void Refresh() => ((Task)Native.Call(typeof(JavaUtils), "RefreshCandidatesAsync", null, candidates,
                CancellationToken.None, null, runner)!).GetAwaiter().GetResult();

            Refresh();
            var entries = Configs.JavaList.Get()!.ToArray();
            Native.Check(entries.Length == 2 && probes == 3, "Aliased installations were duplicated or the valid fallback path was lost.");
            var t = entries.Single(java => java.Distribution == "Eclipse Temurin");
            var j = entries.Single(java => java.Distribution == "IBM Semeru");
            Native.Check(t.Architecture == "x64" && t.VirtualMachine == "HotSpot" && j.VirtualMachine == "OpenJ9",
                "The probe did not distinguish the distribution, architecture and VM.");
            string json = JsonConvert.SerializeObject(entries);
            Configs.JavaList.Set(new ConcurrentList<Java>(JsonConvert.DeserializeObject<Java[]>(json)!));
            Refresh();
            Native.Check(probes == 3, "An unchanged runtime was probed again after a catalogue round trip.");
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(temurin)!, "release"), "updated");
            Refresh();
            Native.Check(probes == 4, "Changing one installation did not invalidate just its cached probe.");
            t = Configs.JavaList.Get()!.Single(java => java.Distribution == "Eclipse Temurin");
            Native.Check(t.CheckAsync(CancellationToken.None, runner).GetAwaiter().GetResult() && probes == 5,
                "The persisted catalogue cache bypassed the independent launch probe.");
        } finally { Directory.Delete(aliasHome); }
    }

    private static void ProbeExitCode() {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "/d", "/c", "exit", "7" }) start.ArgumentList.Add(argument);
        var probe = (Task<string>)Native.Call(DiscoveryType(), "ReadProbeAsync", null, start,
            TimeSpan.FromSeconds(5), CancellationToken.None)!;
        try { _ = probe.GetAwaiter().GetResult(); }
        catch (IOException error) when (error.Message.EndsWith("7", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("A failed probe process was reported as usable.");
    }

    private static void OpenJ9LaunchOptions() {
        Type engine = Native.Field(typeof(ModLaunch), "Service").FieldType;
        int Region(int major, int heap) => (int)Native.Call(engine, "TunedG1RegionMiB", null, major, heap)!;
        Native.Check(Region(17, 2048) == 8 && Region(21, 2049) == 16 && Region(24, 4096) == 16 &&
            Region(21, 4097) == 32 && Region(8, 2048) == 32 && Region(26, 2048) == 32,
            "Tuned G1 selected the wrong region size at a heap or Java version boundary.");
        string[] original = ["-Xmx2048m", "-XX:+UseG1GC", "-XX:G1HeapRegionSize=32M",
            "-XX:+UseCompactObjectHeaders", "-XX:+UnlockExperimentalVMOptions", "-Xgcpolicy:gencon", "-Dtest.keep=1"];
        var managed = original.ToList();
        bool Apply(List<string> arguments, string vm, int mode, bool x86 = false) =>
            (bool)Native.Call(engine, "PrepareJavaGcArguments", null, arguments, vm, mode, x86)!;
        Native.Check(!Apply(managed, "OpenJ9", 4) && managed.SequenceEqual(["-Xmx2048m", "-Xgcpolicy:gencon", "-Dtest.keep=1"]),
            "OpenJ9 retained HotSpot flags or lost its own GC policy and other JVM arguments.");
        var manual = original.ToList();
        Native.Check(!Apply(manual, "OpenJ9", 3) && manual.SequenceEqual(original),
            "Choosing unmanaged GC changed the JVM arguments.");
        var hotspot = new List<string> { "-Xmx2048m", "-XX:+UseZGC" };
        Native.Check(Apply(hotspot, "HotSpot", 4) && hotspot.SequenceEqual(["-Xmx2048m"]),
            "Normal HotSpot GC replacement stopped working.");
        var x86 = new List<string> { "-Xmx1024m", "-XX:+UseZGC" };
        Native.Check(!Apply(x86, "HotSpot", 0, x86: true) && x86.SequenceEqual(["-Xmx1024m"]),
            "The 32-bit JVM retained a 64-bit GC option.");
    }

    private static void X86Libraries() {
        var source = Newtonsoft.Json.Linq.JObject.Parse("""
            {"libraries":[
              {"name":"org.lwjgl:lwjgl:3.3.3:natives-windows"},
              {"name":"org.lwjgl:lwjgl:3.3.3:natives-windows-arm64"},
              {"name":"org.lwjgl:lwjgl:3.3.3:natives-windows-x86","rules":[{"action":"allow","os":{"name":"windows","arch":"x86"}}]},
              {"name":"example:legacy:1.0","url":"https://example.invalid/","downloads":null,"natives":{"windows":"natives-windows-${arch}"}}
            ]}
            """);
        object service = Native.Field(typeof(ModMinecraft), "Service").GetValue(null)!;
        var libraries = (List<ModMinecraft.McLibEntry>)Native.Call(service.GetType(), "McLibListGetWithJson", service, source,
            false, Path.GetTempPath(), true)!;
        Native.Check(libraries.Count == 2 && libraries.Any(item => item.OriginalName?.EndsWith("natives-windows-x86", StringComparison.Ordinal) == true) &&
            libraries.Any(item => item.IsNatives && item.LocalPath.EndsWith("natives-windows-32.jar", StringComparison.Ordinal) &&
                item.Url?.EndsWith("natives-windows-32.jar", StringComparison.Ordinal) == true) &&
            source["libraries"]![3]!["downloads"]?.Type == Newtonsoft.Json.Linq.JTokenType.Null,
            "The x86 launch selected x64/ARM DLLs or expanded the legacy architecture incorrectly.");
    }

    private static void VendorMarks() {
        DrawingImage Mark(string identity) {
            object vendor = Native.Call(typeof(GlassJavaGraphics), "VendorOf", null, identity)!;
            return (DrawingImage)Native.Property(vendor.GetType(), "Logo").GetValue(vendor)!;
        }
        DrawingImage unknown = Mark("Unrecognized fixture distributor");
        foreach (string identity in new[] { "OpenLogic", "ojdk_build", "BiSheng JDK", "eliya", "mandrel",
            "gluon_graalvm", "trava", "redhat", "sap_machine", "aoj_openj9", "Oracle OpenJDK", "semeru_certified" }) {
            DrawingImage mark = Mark(identity);
            Native.Check(!ReferenceEquals(unknown, mark) && mark is { IsFrozen: true, Drawing: DrawingGroup },
                $"The Java distribution {identity} did not resolve a vector mark.");
        }
    }

    private static void ManagementView()
    {
        var page = new GlassJavaManagementPage(() => { });
        page.Open(loadData: true);
        Native.Check(Descendants(page).OfType<Button>().Any(button => Equals(button.Content, "下载 Java")),
            "The native Java page lost its catalogue entry.");
        var combo = Descendants(page).OfType<ComboBox>().Single(control => AutomationProperties.GetName(control) == "启动优先级");
        Native.Call(page.GetType(), "RenderPriority", page);
        var first = (ComboBoxItem)combo.Items[0];
        var runtime = (Java)first.Tag;
        var up = Descendants(first).OfType<Button>().Single(action => AutomationProperties.GetName(action) == "提高优先级");
        var down = Descendants(first).OfType<Button>().Single(action => AutomationProperties.GetName(action) == "降低优先级");
        Native.Check(!up.IsEnabled && down.IsEnabled && combo.SelectedIndex == -1, "Invalid boundary actions or retained Java selection.");
        down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(Configs.JavaList.Get()!.ElementAt(1).Folder == runtime.Folder, "The menu command did not persist the new runtime order.");

        var provider = PackGuard.ReadPolicy;
        var before = Configs.JavaList.Get()!.ToArray();
        try {
            var policy = new ModpackPolicy { [PackFeature.Java] = PackAccess.ReadOnly };
            PackGuard.ReadPolicy = () => policy;
            page.Refresh();
            Native.Check(!JavaRuntimeDownloads.CanManage && !combo.IsEnabled &&
                !Descendants(page).OfType<Button>().Single(button => Equals(button.Content, "导入")).IsEnabled,
                "Read-only Java management remained editable");
            ModJava.ManuallyRemoveJava(runtime);
            Native.Check(before.SequenceEqual(Configs.JavaList.Get()!), "Read-only Java was removed from the list");
            policy[PackFeature.Java] = PackAccess.Allow;
            page.Refresh();
            Native.Check(JavaRuntimeDownloads.CanManage && combo.IsEnabled, "Java management stayed disabled after unlock");
        } finally { PackGuard.ReadPolicy = provider; }
    }

    // Exercise the actual WPF controls. Only the catalogue response is synthetic.
    private static void UpdatePanel(bool classicShell) {
        var original = Application.Current.Resources;
        var window = new Window { Width = 460, Height = 360, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
        var context = SynchronizationContext.Current;
        var provider = PackGuard.ReadPolicy;
        try {
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(window.Dispatcher));
            if (classicShell) Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var rows = Configs.JavaList.Get()!.ToArray();
            Native.Check(rows.Length == 2, "Missing isolated local runtimes.");
            var package = new JavaRuntimePackage("abcdef", "temurin", "21.0.12+7", 21, "x64", "jre", "fixture.zip", 10);
            Func<Java, CancellationToken, Task<JavaUpdateResult>> query = (row, _) =>
                Task.FromResult(ReferenceEquals(row, rows[0]) ? new JavaUpdateResult(JavaUpdateState.Available, package) : new(JavaUpdateState.Current));
            Task<JavaUpdateResult> Fetch(Java java, CancellationToken token) => query(java, token);
            StackPanel panel = classicShell ? new classic::PCL.JavaUpdatePanel(Fetch) : new JavaUpdatePanel(Fetch);
            void Configure(Java[] entries, bool scanning = false, bool editable = true) {
                if (panel is JavaUpdatePanel glass) glass.SetEntries(entries, scanning, editable);
                else ((classic::PCL.JavaUpdatePanel)panel).SetEntries(entries, scanning, editable);
            }
            var body = new StackPanel { Children = { panel } };
            var frame = new Border { Child = body, Padding = new Thickness(14), Background = Brushes.White };
            if (!classicShell) {
                frame.Background = new SolidColorBrush(Color.FromRgb(39, 40, 43));
                frame.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
                frame.Resources[GlassTheme.ResourceKey] = GlassTheme.For(true);
                new GlassPageResources(frame).ApplyPalette();
            }
            FrameworkElement Command(string id) => Descendants(body).OfType<FrameworkElement>()
                .Single(x => AutomationProperties.GetAutomationId(x) == id);
            static void Click(FrameworkElement button) {
                if (button is Button glass) glass.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else ((classic::PCL.MyButton)button).PerformClick();
            }
            var summary = (TextBlock)Native.Get(panel, "_summary")!;
            var check = Command("Java.CheckUpdates");
            Configure(rows);
            // Use the real per-installation row builders. The classic settings shell itself
            // is detached so it cannot launch a discovery pass during this isolated check.
            object view = classicShell
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(classic::PCL.ClassicJavaManagementView))
                : new GlassJavaManagementPage(() => { });
            if (classicShell) Native.Set(view, "_jdk", new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase));
            Native.Set(view, "_updates", panel);
            foreach (var row in rows)
                body.Children.Add((FrameworkElement)Native.Call(view.GetType(), classicShell ? "Row" : "Installed", view, row)!);
            Border Slot(int index) => Descendants(body.Children[index + 1]).OfType<Border>()
                .Single(b => AutomationProperties.GetAutomationId(b) == "Java.UpdateStatus");
            bool Cleared() => Slot(0).Child == null && Slot(1).Child == null;
            window.Content = frame;
            window.Show();
            window.UpdateLayout();
            Click(check);
            VisualAssetChecks.Pump(() => check.IsEnabled && Slot(0).IsVisible && Slot(1).IsVisible, "inline Java catalogue result");
            window.UpdateLayout();
            Native.Check(summary.Text == LauncherText.Format("可更新 {0} · 已是最新 {1} · 未确认 {2}", 1, 1, 0) &&
                panel.Children.Count == 1 && Slot(0).Child == Command("Java.DownloadUpdate") &&
                AutomationProperties.GetName(Slot(1).Child) == LauncherText.Get("已是最新") &&
                Slot(0).ActualWidth > 0 && Slot(1).ActualWidth > 0,
                "The result list was duplicated above the installed rows, or the wrong row received the update.");
            if (Environment.GetEnvironmentVariable("PCLLF_JAVA_UPDATE_PREVIEW") is { Length: > 0 } path) {
                window.Width = 770;
                window.UpdateLayout();
                frame.HorizontalAlignment = HorizontalAlignment.Left;
                frame.VerticalAlignment = VerticalAlignment.Top;
                window.UpdateLayout();
                VisualAssetChecks.Render(frame, Path.Combine(path, classicShell ? "classic-java.png" : "modern-java.png"),
                    730, classicShell ? 180 : 235);
            }
            query = (row, _) => ReferenceEquals(row, rows[0]) ? Task.FromResult(new JavaUpdateResult(JavaUpdateState.Available, package)) :
                throw new InvalidDataException("Incomplete metadata");
            Click(check);
            VisualAssetChecks.Pump(() => check.IsEnabled && Slot(1).IsVisible, "partial Java result");
            Native.Check(summary.Text == LauncherText.Format("可更新 {0} · 已是最新 {1} · 未确认 {2}", 1, 0, 1) &&
                Slot(0).Child == Command("Java.DownloadUpdate") &&
                AutomationProperties.GetName(Slot(1).Child) == LauncherText.Get("查询失败"),
                "A single catalogue error discarded other updates.");
            Configure(rows, editable: false);
            Native.Check(!check.IsEnabled && Cleared(), "A read-only pack retained a Java update action.");
            Configure(rows, scanning: true);
            Native.Check(!check.IsEnabled, "Checked updates during a Java scan.");
            Configure([]);
            Native.Check(!check.IsEnabled, "An empty Java list allowed an update check.");

            foreach (var change in new[] { "cancel", "filter", "rescan", "lock", "policy", "detach" }) {
                Configure([rows[0]]);
                var response = new TaskCompletionSource<JavaUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                query = (_, token) => { started.SetResult(token); return response.Task; };
                var work = panel is JavaUpdatePanel glass ? glass.CheckAsync() : ((classic::PCL.JavaUpdatePanel)panel).CheckAsync();
                VisualAssetChecks.Pump(() => started.Task.IsCompleted, "Java update request");
                switch (change) {
                    case "cancel": Click(Command("Java.CancelCheck")); break;
                    case "filter": Configure([rows[1]]); break;
                    case "rescan": Configure(rows, scanning: true); break;
                    case "lock": Configure(rows, editable: false); break;
                    case "policy":
                        var policy = new ModpackPolicy { [PackFeature.Java] = PackAccess.ReadOnly };
                        PackGuard.ReadPolicy = () => policy;
                        response.SetResult(new(JavaUpdateState.Available, package));
                        break;
                    case "detach": window.Content = null; break;
                }
                VisualAssetChecks.Pump(() => started.Task.Result.IsCancellationRequested, "Java update cancellation: " + change);
                response.TrySetResult(new(JavaUpdateState.Available, package));
                VisualAssetChecks.Pump(() => work.IsCompleted, "late Java update response");
                work.GetAwaiter().GetResult();
                Native.Check(Cleared(), "Stale Java update after " + change);
                if (change == "policy") {
                    Native.Check(!check.IsEnabled, "A policy change during a check left the UI editable.");
                    PackGuard.ReadPolicy = provider;
                }
            }
            Console.WriteLine($"PASS {(classicShell ? "classic" : "modern")} Java update results, cancellation, filter, scan, lock and unload.");
        } finally {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(context);
            PackGuard.ReadPolicy = provider;
            Application.Current.Resources = original;
        }
    }

    private static Type DiscoveryType() => typeof(Java).Assembly.GetType("PCLCS.WindowsJavaDiscovery", throwOnError: true)!;

    private static string Identity(string bin) =>
        (string)Native.Call(DiscoveryType(), "ActualExecutable", null, Path.Combine(bin, "java.exe"))!;

    private static string CreateJava(string home) {
        string bin = Path.Combine(home, "bin");
        Directory.CreateDirectory(Path.Combine(bin, "server"));
        File.WriteAllText(Path.Combine(bin, "java.exe"), "Owned non-executable probe fixture");
        File.WriteAllText(Path.Combine(bin, "server", "jvm.dll"), "Owned runtime marker");
        File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"21.0.7\"");
        return bin;
    }

    internal static void Junction(string alias, string target) {
        foreach (string path in new[] { alias, target }) Native.Check(path.IndexOfAny(['"', '%', '!', '\r', '\n', '\0']) < 0,
            "Unsafe junction fixture path.");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
            UseShellExecute = false, CreateNoWindow = true, Arguments = $"/d /s /v:off /c \"mklink /J \"{alias}\" \"{target}\"\""
        };
        using Process process = Process.Start(start) ?? throw new IOException("Could not create the owned Java junction.");
        if (!process.WaitForExit(5000)) { process.Kill(); throw new TimeoutException("Java junction creation timed out."); }
        Native.Check(process.ExitCode == 0, "Java junction creation failed.");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) {
        var visited = new HashSet<DependencyObject>();
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0) {
            DependencyObject current = pending.Pop();
            if (!visited.Add(current)) continue;
            yield return current;
            foreach (DependencyObject child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>()) pending.Push(child);
            if (current is Visual)
                for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
                    pending.Push(VisualTreeHelper.GetChild(current, index));
        }
    }
}
