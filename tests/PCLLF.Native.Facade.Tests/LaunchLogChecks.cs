using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static class LaunchLogChecks {
    internal static void Run(FixtureEnvironment environment) {
        if (Environment.GetEnvironmentVariable("PCLLF_MOTION_REPLAY") == "1") {
            WindowMotionChecks.Run();
            environment.AssertNoForbiddenIo();
            return;
        }
        GlassWindowIntegrationChecks.Run(environment, logOnly: true);
    }

    // The optional Neuro assembly members do not exist on ordinary builds.
    private static int? SelectedPreset() => Native.Main.GetType("PCL.NeuroLogArt") is { } art
        ? (int?)Native.Call(art, "SelectedPreset", null) : null;

    private static void CheckWallpaper(PCL.FormMain launcher, Window window, int? preset) {
        var view = launcher.GlassView;
        var image = (Image)Native.Get(window, "_wallpaper")!;
        var body = (Grid)Native.Get(window, "_bodyFrame")!;
        var main = (Image)view.FindName("WallpaperImage");
        var centre = image.TranslatePoint(new Point(image.ActualWidth / 2, image.ActualHeight / 2), body);
        Native.Check(image.Stretch == Stretch.UniformToFill && Math.Abs(centre.X - body.ActualWidth / 2) < 1 &&
            Math.Abs(centre.Y - body.ActualHeight / 2) < 1, "Log wallpaper is not centred on the body.");
        if (preset == null) {
            Native.Check(ReferenceEquals(image.Source, main.Source), "Log lost the configured launcher wallpaper.");
            return;
        }
        var root = (FrameworkElement)window.Content;
        var card = (GlassSurface)Native.Get(window, "_logCard")!;
        var poster = Native.Call(Native.Type("PCL.NeuroLogArt"), "Poster", null, preset.Value) as BitmapSource;
        Native.Check(poster is { IsFrozen: true, PixelWidth: > 0, PixelHeight: > 0 },
            $"Missing static log artwork for preset {preset}.");
        var frost = view.PerformanceMode ? null : poster;
        VisualAssetChecks.Pump(() => ReferenceEquals(image.Source, poster) &&
            ReferenceEquals(GlassMaterial.GetWallpaperSource(root), frost) && ReferenceEquals(card.WallpaperSource, frost),
            $"log poster and frost for preset {preset}", 3500);
        var liveFrost = GlassMaterial.GetWallpaperSource((FrameworkElement)view.FindName("ShellRoot"));
        Native.Check(!ReferenceEquals(image.Source, main.Source) && (frost == null || !ReferenceEquals(frost, liveFrost)) &&
            ReferenceEquals(GlassMaterial.GetWallpaperHost(root), image),
            $"Log preset {preset} did not isolate its wallpaper and glass from the launcher's live frame.");
    }

    // A production, unowned log HWND fed only synthetic lines. Do not invoke
    // Start, ClosePrevious, attach a game process or write persistent settings.
    internal static void CheckNeuroLaunchLog(PCL.FormMain launcher, string? output, Action<string> log) {
        Native.Check(launcher.GlassPreviewState != null && launcher.IsLoaded &&
            Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2", "Expected an isolated scene replay.");
        int preset = SelectedPreset() ?? throw new InvalidOperationException("Expected a selected scene preset.");
        string key = preset == 1 ? "machine-love" : "composition";
        var window = new PCL.MinecraftLaunchLogWindow(launcher, "Minecraft 1.21.4 · 预览") { ShowInTaskbar = false };
        var type = window.GetType();
        try {
            Native.Call(type, "ShowBehindLauncher", window, new WindowInteropHelper(launcher).Handle,
                new Int32Rect(-31000, -31000, 2100, 1300), VisualTreeHelper.GetDpi(launcher));
            var source = (PCLCS.MinecraftLaunchLog)Native.Get(window, "_log")!;
            source.Write("[12:34:50] [main/INFO]: Loading Minecraft 1.21.4 with Fabric Loader 0.16.10");
            source.Write("[12:34:51] [main/INFO]: Java 21 · Windows 11 (amd64)");
            source.Write("[12:34:52] [Render thread/INFO]: Loading resource packs");
            source.Write("[12:34:53] [Render thread/WARN]: Optional resource pack unavailable");
            source.Write("[12:34:54] [Render thread/INFO]: Reloading ResourceManager: vanilla, fabric");
            source.Write("[12:34:55] [Sound engine/INFO]: Sound engine started");
            source.Write("[12:34:56] [Render thread/INFO]: Created: 1024x1024x4 minecraft:textures/atlas/blocks.png-atlas");
            var root = (FrameworkElement)window.Content;
            void Save(string stage) {
                if (string.IsNullOrWhiteSpace(output)) return;
                Directory.CreateDirectory(output);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                VisualAssetChecks.Save(bitmap, Path.Combine(output, $"neuro-log-{key}{stage}.png"));
            }
            FrameworkElement? Find(string id) => GlassFeedbackChecks.Visuals(root).OfType<FrameworkElement>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == id);
            if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation && !launcher.GlassView.PerformanceMode &&
                SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast) {
                VisualAssetChecks.Pump(() => Find("Neuro.Log.Intro") is { Opacity: > .93, IsVisible: true },
                    "independent log paired marks fade in", 3000, sampleRendering:true);
                Native.Check(Find("Neuro.Log.Intro.PCL")?.OpacityMask is ImageBrush &&
                    Find("Neuro.Log.Intro.Wordmark")?.OpacityMask is ImageBrush, "Missing one of the two log entrance marks.");
                VisualAssetChecks.Observe(465);
                Save("-intro");
            }
            var text = Native.Property(type, "DisplayedText");
            VisualAssetChecks.Pump(() => window.IsLoaded && Native.Get(window, "_entranceDone") == null &&
                ((string)text.GetValue(window)!).Contains("blocks.png-atlas"), "independent launch log ready", 6500);
            window.UpdateLayout();
            Native.Check(!window.IsActive && window.Owner == null &&
                PresentationSource.FromVisual(root) is HwndSource hwnd && hwnd.Handle != new WindowInteropHelper(launcher).Handle,
                "The preview log must remain a separate, non-activating window.");
            CheckWallpaper(launcher, window, preset);
            var watermark = GlassFeedbackChecks.Visuals(root).OfType<FrameworkElement>().Single(item =>
                AutomationProperties.GetAutomationId(item) == "Neuro.Log.Watermark");
            Native.Check(watermark.IsVisible && !watermark.IsHitTestVisible && !watermark.Focusable &&
                watermark.ActualWidth > 0 && watermark.ActualHeight > 0, "Missing or interactive log watermark.");
            if (!SystemParameters.HighContrast) {
                foreach (string id in new[] { "Neuro.LogGear", "Neuro.LogDrone" }) {
                    var accent = GlassFeedbackChecks.Visuals(root).OfType<Image>().Single(item =>
                        AutomationProperties.GetAutomationId(item) == id);
                    Native.Check(accent.IsVisible && !accent.IsHitTestVisible && accent.Source is { IsFrozen: true },
                        $"Missing or interactive launch log accent {id}.");
                }
            }
            // Exercise one theme-sync interval and observe more live frames before
            // asserting that neither layer acquired the main window's source.
            var count = Native.Property(Native.Type("PCL.NeuroSceneOptions"), "Frames");
            int before = (int)count.GetValue(null)!;
            VisualAssetChecks.Observe(800);
            if (!launcher.GlassView.PerformanceMode && !SystemParameters.HighContrast)
                VisualAssetChecks.Pump(() => (int)count.GetValue(null)! > before, "live launcher behind the static log");
            CheckWallpaper(launcher, window, preset);
            var mark = Find("Neuro.Log.Wordmark") ?? throw new InvalidOperationException("Missing persistent Neuro-sama watermark.");
            var outputBox = (ListBox)Native.Get(window, "_output")!;
            var center = mark.TranslatePoint(new Point(mark.ActualWidth / 2, mark.ActualHeight / 2), outputBox);
            Native.Check(Find("Neuro.Log.Intro") == null && Find("Neuro.Log.Intro.PCL") == null &&
                watermark.Opacity is > .05 and < .24 && mark.OpacityMask is ImageBrush &&
                Math.Abs(center.X - outputBox.ActualWidth / 2) < 2 && Math.Abs(center.Y - outputBox.ActualHeight / 2) < 2,
                "The permanent watermark must be the single Neuro wordmark centered in the log viewport.");
            Save("");
            for (int i = 0; i < 80; i++) source.Write($"[12:35:01] [main/INFO]: Loaded local resource entry {i:D2}");
            VisualAssetChecks.Pump(() => ((string)text.GetValue(window)!).Contains("entry 79"), "scrolling log output");
            VisualAssetChecks.Observe(300);
            var scroller = GlassFeedbackChecks.Visuals(outputBox).OfType<ScrollViewer>().First();
            scroller.ScrollToTop();
            VisualAssetChecks.Observe(120);
            Native.Check(scroller.ScrollableHeight > 0 && (mark.TranslatePoint(new Point(mark.ActualWidth / 2, mark.ActualHeight / 2),
                outputBox) - center).Length < 1, "Scrolling moved the log watermark.");
            Save("-scroll");
            log($"PASS {key} launch log: separate HWND, frozen wallpaper and frost, non-interactive watermark.");
        } finally {
            window.Close();
        }
        Native.Check(launcher.IsLoaded && !window.IsVisible && Native.Get(window, "_launcher") == null,
            "Closing the fixture log retained or closed the launcher.");
    }

    internal static void CheckLaunchLogWindow(Window launcher) {
        var type = launcher.GetType().Assembly.GetType("PCL.MinecraftLaunchLogWindow", true)!;
        var window = (Window)Activator.CreateInstance(type, Native.Flags, null, [launcher, "Fixture"], null)!;
        var output = (ListBox)Native.Get(window, "_output")!;
        var log = (PCLCS.MinecraftLaunchLog)Native.Get(window, "_log")!;
        var shownText = type.GetProperty("DisplayedText", Native.Flags)!;
        string Shown() => (string)shownText.GetValue(window)!;
        ScrollViewer Scroller() => Descendants(output).OfType<ScrollViewer>().First();
        Native.Check(!window.ShowActivated && window.Owner is null, "The log would activate or stay above the launcher.");
        window.ShowInTaskbar = false;
        try {
            var work = new Int32Rect(-31000, -31000, 2100, 1300);
            var dpi = VisualTreeHelper.GetDpi(launcher);
            var launcherHandle = new System.Windows.Interop.WindowInteropHelper(launcher).Handle;
            var anchor = (nint)Native.Call(type, "BehindLauncher", null, launcherHandle)!;
            Native.Call(type, "ShowBehindLauncher", window, launcherHandle, work, dpi);
            var logHandle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            nint Next(nint handle) => (nint)Native.Call(type, "GetWindow", null, handle, 2u)!;
            Native.Check(!window.IsActive && (launcher.Topmost || Next(anchor) == logHandle),
                $"Log placement active={window.IsActive} main={launcherHandle} anchor={anchor} log={logHandle} next={Next(launcherHandle)} afterLog={Next(logHandle)} afterAnchor={Next(anchor)}.");
            var bounds = (Int32Rect)Native.Call(type, "LogBounds", null, new Int32Rect(-1920, 30, 1920, 1040), new DpiScale(1.25, 1.25))!;
            Native.Check(bounds.X + bounds.Width == -20 && bounds.Y + bounds.Height == 1050, "Log ignored the launcher monitor work area or DPI.");
            var export = (FrameworkElement)Native.Get(window, "_exportButton")!;
            Native.Check(export.IsVisible && export.IsEnabled, "Early launch output must be exportable before Java starts.");
            log.Write("--accessToken fixture-secret");
            log.Write("fixture-stdout");
            log.Write("[12:34:56] [Render thread/WARN]: fixture-warning");
            VisualAssetChecks.Pump(() => Shown().Contains("fixture-warning"), "the independent Minecraft log window to flush");
            Native.Check(output.ActualWidth > 200 && output.ActualHeight > 100 &&
                !Shown().Contains("fixture-secret") && window.Title.Contains("Fixture"), "Unusable or unfiltered launch output.");
            // Each part of a game line takes its own colour: the time, the thread, the level and the message differ.
            window.UpdateLayout();
            // The prefix (time, thread, level) and the message are separate columns, so wrapping never runs under the time.
            var warning = Descendants(output).OfType<Grid>().Where(row => row.GetType().Name == "LaunchLogLineView")
                .Select(row => row.Children.OfType<TextBlock>().SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Run>()).ToList())
                .FirstOrDefault(runs => string.Concat(runs.Select(run => run.Text)).Contains("fixture-warning"));
            Native.Check(warning is not null && warning.Select(run => ((SolidColorBrush)run.Foreground).Color).Distinct().Count() >= 3,
                "The game line was not split into coloured parts.");
            // Hit-test actual text, including the coloured, separately laid-out timestamp and message.
            object Position(string part, int column) {
                var run = Descendants(output).OfType<TextBlock>().SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Run>())
                    .First(r => r.Text.Contains(part));
                var pointer = run.ContentStart.GetPositionAtOffset(run.Text.IndexOf(part, StringComparison.Ordinal) + column)!;
                var bounds = pointer.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
                Point p = ((TextBlock)run.Parent).TranslatePoint(new Point(bounds.X + .1, bounds.Y + bounds.Height / 2), output);
                return Native.Call(type, "PositionAt", window, p)!;
            }
            string Copy(bool selection) => (string)Native.Call(type, "CopyText", window, selection)!;
            var start = Position("fixture-stdout", 8);
            var end = Position("fixture-warning", 7);
            Native.Call(type, "SelectRange", window, end, start);
            Native.Check(Copy(true) == "stdout" + Environment.NewLine + "[12:34:56] [Render thread/WARN]: fixture" &&
                Copy(false).Contains("fixture-warning") && !Copy(false).Contains("fixture-secret"),
                $"Reverse multi-line selection or full-log copy failed: [{Copy(true)}]");
            window.UpdateLayout();
            Native.Call(type, "SelectRange", window, Position("12:34", 1), Position("12:34", 4));
            Native.Check(Copy(true) == "2:3", "A partial selection inside the prefix lost character offsets.");
            // Filtering by kind keeps the warning and hides the plain output.
            var setKinds = type.GetMethod("SetShownKinds", Native.Flags)!;
            var kindType = type.Assembly.GetType("PCL.LaunchLogKind", true)!;
            setKinds.Invoke(window, [Enum.Parse(kindType, "Warn")]);
            Native.Check(Copy(true) == "" && Copy(false).Contains("fixture-stdout"), "Filtering lost hidden lines from toolbar copy.");
            Native.Check(Shown().Contains("fixture-warning") && !Shown().Contains("fixture-stdout"), "The kind filter did not filter the log.");
            setKinds.Invoke(window, [Enum.Parse(kindType, "All")]);
            Native.Check(Shown().Contains("fixture-stdout"), "Showing all kinds again lost lines.");
            var root = (Grid)window.Content;
            var wrap = (FrameworkElement)Native.Get(window, "_wrapSwitch")!;
            Native.Check(wrap.TranslatePoint(default, root).Y > ((FrameworkElement)Native.Get(window, "_stopButton")!).TranslatePoint(default, root).Y,
                "Wrap was not moved to the filter row.");
            {
                var view = ((PCL.FormMain)launcher).GlassView;
                var frame = (Grid)Native.Get(window, "_bodyFrame")!;
                var header = (GlassSurface)Native.Get(window, "_header")!;
                var rail = (GlassSurface)view.FindName("NavigationSurface");
                var card = Descendants(root).OfType<GlassSurface>().Single(surface => surface.IsAncestorOf(output));
                CheckWallpaper((PCL.FormMain)launcher, window, SelectedPreset());
                Native.Check(window.AllowsTransparency && GlassMaterial.GetDesktopBackdropEnabled(window) &&
                    header.WallpaperSource is null && header.TintOpacity == rail.TintOpacity &&
                    ReferenceEquals(header.Background, rail.Background), "Log chrome lost the desktop or the live rail tint.");
                Native.Check(GlassMaterial.GetMinimumBackdropOpacity(card) >= .7 && GlassMaterial.GetOpacityMultiplier(card) == 1,
                    "Log contrast was lost or the launcher density was applied twice.");
                if (PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation && !view.PerformanceMode) {
                    var splash = root.Children.OfType<Grid>().Single(element => Panel.GetZIndex(element) == 100);
                    Native.Check(splash.Children[0] is GlassSurface frost && Grid.GetRow(frost) == Grid.GetRow(frame) &&
                        splash.Children.OfType<StackPanel>().Any(panel => System.Windows.Automation.AutomationProperties.GetName(panel) == "欢迎使用 PCL-LF") &&
                        frost.BlurRadius > 0 && GlassMaterial.GetMinimumBackdropOpacity(frost) >= .85 &&
                        ReferenceEquals(frost.Background, view.FindResource("GlassSplashBrush")), "The launch logo lost its neutral frost.");
                }
                if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 } directory) {
                    void Save(string stage) {
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(root);
                        var ink = (SolidColorBrush)root.FindResource("GlassTextBrush");
                        VisualAssetChecks.Save(bitmap, System.IO.Path.Combine(directory, stage + (ink.Color.R > 128 ? "-dark.png" : "-light.png")));
                    }
                    VisualAssetChecks.Observe(540);
                    Save("splash");
                    VisualAssetChecks.Observe(1500);
                    Save("log");
                }
            }
            for (int i = 0; i < 3000; i++) log.Write("line " + i);
            VisualAssetChecks.Pump(() => Shown().Contains("line 2999"), "the latest output after a burst");
            Native.Check(Shown().Contains("已略过") && !Shown().Contains("line 1000"), "The pending log was unbounded.");
            {
                var follow = Descendants(root).OfType<CheckBox>().Single(box =>
                    System.Windows.Automation.AutomationProperties.GetName(box) == "自动滚动");
                var host = Native.Get(Native.Field(typeof(PCL.Settings), "Backend").GetValue(null)!, "host")!;
                var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
                Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) => {
                    if (key != "LaunchLogAutoScroll") write(path, key, value);
                }));
                try {
                    Native.Check(follow.IsChecked == true, "Automatic scrolling should start enabled.");
                    bool AtTail() => Scroller().ScrollableHeight > 0 && Scroller().VerticalOffset >= Scroller().ScrollableHeight - .5;
                    VisualAssetChecks.Pump(AtTail, "following the end of a log burst");
                    follow.IsChecked = false;
                    double before = Scroller().VerticalOffset;
                    for (int i = 0; i < 40; i++) log.Write("paused " + i);
                    VisualAssetChecks.Pump(() => Shown().Contains("paused 39"), "appending with auto-scroll off");
                    VisualAssetChecks.Drain();
                    Native.Check(!AtTail() && Math.Abs(Scroller().VerticalOffset - before) < 1,
                        $"Auto-scroll moved the log while disabled: {before} -> {Scroller().VerticalOffset} of {Scroller().ScrollableHeight}.");
                    follow.IsChecked = true;
                    VisualAssetChecks.Pump(AtTail, "resuming automatic scrolling");
                    log.Write("animated-tail");
                    VisualAssetChecks.Pump(() => Descendants(output).OfType<Grid>().Any(row =>
                        row.GetType().Name == "LaunchLogLineView" && row.Children.OfType<TextBlock>().Any(t => t.Text == "animated-tail") &&
                        (!PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation || row.RenderTransform is TransformGroup)),
                        "a newly realised line with its depth transform");
                } finally { Native.Set(host, "WriteRegistry", write); }
            }
            Native.Call(type, "SetWrap", window, true, false);
            var viewport = Descendants(output).OfType<ScrollContentPresenter>().First();
            void CheckLastLine(string stage) {
                VisualAssetChecks.Observe(230);
                var last = output.ItemContainerGenerator.ContainerFromIndex(output.Items.Count - 1) as ListBoxItem;
                double edge = last?.TranslatePoint(new Point(0, last.ActualHeight), viewport).Y ?? double.NaN;
                Native.Check(edge > 0 && edge <= viewport.ActualHeight + 2,
                    $"Wrapped tail missing after {stage}: bottom={edge}, height={viewport.ActualHeight}, scroll={Scroller().VerticalOffset}/{Scroller().ScrollableHeight}.");
            }
            for (int i = 0; i < 3; i++) {
                for (int row = 0; row < 12; row++) log.Write($"[12:34:56] [Render thread/INFO]: {new string('宽', 100 + row * 18)} {i}-{row}-tail");
                VisualAssetChecks.Pump(() => Shown().Contains($"{i}-11-tail"), "appending wrapped lines");
                CheckLastLine($"batch {i}");
            }
            window.Width = 735;
            window.Height = 418;
            window.UpdateLayout();
            CheckLastLine("narrowing the window");
            log.Write(new string('x', 3600) + " long-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("long-tail"), "appending a line taller than the viewport");
            CheckLastLine("one oversized line");
            for (int row = 0; row < 200; row++) log.Write($"burst {new string('W', row + 95)} {row}-wrapped-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("199-wrapped-tail"), "a wrapped burst");
            CheckLastLine("rebuilding the visible list");
            Scroller().ScrollToVerticalOffset(Scroller().VerticalOffset - 135);
            VisualAssetChecks.Pump(() => Scroller().ScrollableHeight - Scroller().VerticalOffset > 40 &&
                !(bool)Native.Get(window, "_atTail")!, "manual scroll suspending follow despite virtualized height changes");
            log.Write("reading-above-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("reading-above-tail"), "appending while reading above the wrapped tail");
            VisualAssetChecks.Observe(150);
            Native.Check(Scroller().VerticalOffset < Scroller().ScrollableHeight - 40, "Wrapped output pulled a reader back to the tail.");
            Scroller().ScrollToBottom();
            VisualAssetChecks.Observe(160);
            log.Write("resumed-wrapped-tail");
            VisualAssetChecks.Pump(() => Shown().Contains("resumed-wrapped-tail"), "resumed wrapped scrolling");
            CheckLastLine("manual return to bottom");
            Console.WriteLine("PASS wrapped auto-scroll: consecutive batches, narrow layout and oversized last line.");
            Scroller().ScrollToHome();
            VisualAssetChecks.Drain();
            log.Write("new-while-reading");
            VisualAssetChecks.Pump(() => Shown().Contains("new-while-reading"), "appending below a manually scrolled position");
            Native.Check(Scroller().VerticalOffset < 1, "Appending output moved the user away from older lines.");
            var sampleType = type.Assembly.GetType("PCL.GameResourceSample", true)!;
            var stateType = type.Assembly.GetType("PCL.GameProcessState", true)!;
            void Sample(string state) => Native.Call(type, "OnSample", window, Activator.CreateInstance(sampleType, Native.Flags, null,
                [Enum.Parse(stateType, state), null, null, null, null], null)!);
            var game = System.IO.Directory.CreateTempSubdirectory("PCLLF-game-log-");
            var logs = game.CreateSubdirectory("logs");
            try {
                Native.Call(log.GetType(), "WatchStarted", log, game.FullName);
                Sample("Running");
                window.UpdateLayout();
                var exportPosition = export.TranslatePoint(default, root);
                Native.Check(export.IsVisible && export.IsEnabled && export.ActualWidth > 0,
                    "Cannot capture a running game's stack.");
                Sample("Exited");
                Native.Check(export.IsVisible && export.IsEnabled, "A relay process gap disabled export.");
                Native.Call(log.GetType(), "WatchFinished", log);
                Sample("Exited");
                window.UpdateLayout();
                Native.Check(export.IsVisible && export.IsEnabled && export.TranslatePoint(default, root) == exportPosition &&
                    exportPosition.Y < wrap.TranslatePoint(default, root).Y, "Stack export moved or disappeared on exit.");
                if (Environment.GetEnvironmentVariable("PCLLF_LOG_PREVIEW") is { Length: > 0 } exitDirectory) {
                    window.Width = 980;
                    window.Height = 620;
                    window.UpdateLayout();
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    VisualAssetChecks.Save(bitmap, System.IO.Path.Combine(exitDirectory, "modern-exit.png"));
                }
                logs.Delete();
                string zip = System.IO.Path.Combine(game.FullName, "run.zip");
                try {
                    var result = log.ExportStackAsync(zip).GetAwaiter().GetResult();
                    Native.Check(result.Success, result.Message);
                    using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
                    using var reader = new StreamReader(archive.GetEntry("运行输出.log")!.Open());
                    string text = reader.ReadToEnd();
                    Native.Check(text.Contains("fixture-stdout") && text.Contains("new-while-reading") &&
                        !text.Contains("fixture-secret") && archive.GetEntry("JVM线程栈.txt") is null,
                        "Export lost earlier lines, exposed a token or fabricated a thread dump.");
                } finally { File.Delete(zip); }
                Console.WriteLine("PASS stack export before launch, while running and after exit.");
            } finally {
                if (System.IO.Directory.Exists(logs.FullName)) logs.Delete();
                game.Delete();
            }
        } finally {
            var entrance = Native.Get(window, "_entranceDone") as System.Windows.Threading.DispatcherTimer;
            bool stoppedGame = false;
            log.AttachGame(() => null, () => stoppedGame = true);
            Native.Call(type, "ClosePrevious", null);
            Native.Check(!window.IsVisible && !stoppedGame && launcher.IsLoaded, "A new launch must close only the old log window.");
            Native.Check(Native.Get(window, "_launcher") is null && output.ItemsSource is null,
                "A closed launch log still retains the launcher or visible output.");
            Native.Check(entrance?.IsEnabled != true, "Closing the log left the opening timer active.");
        }
        log.Write("after-close");
        Native.Check(!log.HasOutput && launcher.IsLoaded, "Closing the log left a running consumer or closed its launcher.");
        Console.WriteLine($"PASS modern launch log window, wallpaper, colours, redaction, bounded burst and close.");

        static IEnumerable<DependencyObject> Descendants(DependencyObject parent) {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject nested in Descendants(child)) yield return nested;
            }
        }
    }
}
