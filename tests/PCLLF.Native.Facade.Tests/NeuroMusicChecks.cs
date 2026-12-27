// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PCLLF.Wpf.Motion;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroMusic(FormMain window, GlassLauncherView view, Action<double,double> size,
        Action<string> capture, Action<string> log)
    {
        var root = Path.GetFullPath(AppContext.BaseDirectory);
        var fixture = Directory.GetParent(Path.TrimEndingDirectorySeparator(root))!.FullName;
        Program.ValidateRoot(fixture);
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2" &&
            Native.Full(root) == Native.Full(Path.Combine(fixture, "output")), "Expected isolated music output.");
        var fixtures = Path.Combine(root, "PCL", "Musics");
        Directory.CreateDirectory(fixtures);
        string[] singers = ["Neuro", "Evil", "Neuro & Evil", "Local"];
        string[] names = ["夏日信号", "夜色回声", "双星轨迹", "青空来信", "星光电台", "深海航线", "粉蓝约定", "旅途记录"];
        string[] covers = ["neuro-full-code.jpg", "evil-do-not-reboot.jpg", "HW730eFaQAAFs_U.jpg", "HINa5hnXIAAlcpQ.jpg"];
        for (int i = 0; i < 80; i++) {
            string suffix = i < 8 ? "" : $" {i + 1:00}";
            string song = Path.Combine(fixtures, $"{i+1:00} · {singers[i%4]} - {names[i%8]}{suffix}.wav");
            int bytes = 32000 * (i < 3 ? 90 : 1);
            using var writer = new BinaryWriter(File.Open(song, FileMode.CreateNew));
            writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
            writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
            writer.BaseStream.SetLength(44 + bytes);
            if (i >= 16) continue;
            File.WriteAllText(Path.ChangeExtension(song,".lrc"), "[00:00.00]本地音乐 · 同步预览\n[00:20.00]时间轴 · 定位测试\n[00:40.00]播放进度 · 同步测试");
            File.Copy(Path.Combine(root,"NeuroScene","Postcards",covers[i%4]),Path.ChangeExtension(song,".jpg"));
        }
        string[] files = Directory.GetFiles(fixtures, "*.wav").OrderBy(f => f).ToArray();
        Native.Check(files.Length >= 60 && ModMusic.MusicNAudio == null, "Expected a silent standalone fixture.");
        var catalogType = Native.Type("PCL.NeuroMusicLibrary");
        var lib = Native.State(catalogType, "Current").GetValue(null)!;
        var file = (string)Native.Get(lib, "file")!;
        Native.Check(file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !File.Exists(file),
            "Refusing to touch an existing music library.");
        object? Call(string name, params object?[] args) => Native.Call(catalogType, name, lib, args);
        void Observe(int ms = 360) { Refresh(window); VisualAssetChecks.Observe(ms); window.UpdateLayout(); }
        void Click(Button button) {
            Native.Check(button.IsVisible && button.IsEnabled, $"Inaccessible: {AutomationProperties.GetName(button)}, {button.Visibility} {button.IsVisible} {button.IsEnabled}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        T Find<T>(string id) where T: FrameworkElement => Descendants<T>(view)
            .First(item => AutomationProperties.GetAutomationId(item) == "Neuro.Music." + id);
        Button RailSettings() => Descendants<Button>(Part<StackPanel>(view, "SidebarPanel"))
            .Single(b => AutomationProperties.GetName(b) == "音乐设置");
        static void DoubleClickRow(FrameworkElement row) {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            };
            Native.Property(args.GetType(), "ClickCount").SetValue(args, 2);
            row.RaiseEvent(args);
            Native.Check(args.Handled, "The song row did not consume a double-click.");
        }
        void Select(int index)
        {
            window.PageChange(FormMain.PageType.Music, (FormMain.PageSubType)index);
            Observe(550);
        }
        using var proc=Process.GetCurrentProcess();
        void Stat(string state) {
            proc.Refresh();
            log($"Music {state}: private={proc.PrivateMemorySize64/1048576d:F1} MiB, heap={GC.GetTotalMemory(false)/1048576d:F1} MiB.");
        }
        void CheckHomeDock(object shell)
        {
            var player = (GlassMusicPlayer)Native.Get(shell, "_music")!;
            var restore = ((GlassFloatingAction)Native.Get(shell, "_musicButton")!).View;
            var collapse = Descendants<Button>(player.Bar).Single(b => AutomationProperties.GetName(b) == "收起");
            var card = Part<GlassSurface>(view, "SecondarySurface");
            var launch = Part<Button>(view, "LaunchButton");
            var instances = Part<Button>(view, "SelectInstanceButton");
            var recent = Part<Button>(view, "RecentWorldButton");
            string song = ModMusic.MusicCurrentPath;
            Rect Bounds(FrameworkElement part) => part.TransformToAncestor(view).TransformBounds(new Rect(part.RenderSize));
            // Visual offsets reflect arrangement without mouse parallax or the sidebar's entrance transform.
            double Top() => VisualTreeHelper.GetOffset(card).Y;
            void Verify(int width, int height, int cycles)
            {
                size(width, height);
                Observe(650);
                VisualAssetChecks.Pump(() => player.OnHome && player.IsDocked && player.Bar.IsVisible &&
                    launch.IsVisible && instances.IsVisible && !view.IsTransitioning, "home player and launch panel");
                double initial = Top(), drift = 0;
                double Gap() => Bounds(view.MusicDock).Top - Bounds(card).Bottom;
                double gap = Gap();
                Native.Check(gap >= 6 && Bounds(launch).Bottom <= Bounds(instances).Top,
                    $"Home {width}x{height}: launch {Bounds(launch)}, instances {Bounds(instances)}, card {Bounds(card)}, dock {Bounds(view.MusicDock)}.");
                capture($"neuro-music-home-{width}");
                Native.Check(recent.IsVisible && Bounds(launch).Bottom <= Bounds(recent).Top &&
                    Bounds(recent).Bottom <= Bounds(instances).Top,
                    $"Home {width}x{height}: recent world {Bounds(recent)} overlaps launch {Bounds(launch)} or actions {Bounds(instances)}.");

                void Toggle(Button button, bool docked)
                {
                    Click(button);
                    Refresh(window);
                    window.UpdateLayout();
                    var elapsed = Stopwatch.StartNew();
                    VisualAssetChecks.Pump(() => {
                        drift = Math.Max(drift, Math.Abs(Top() - initial));
                        return elapsed.ElapsedMilliseconds >= 500 && player.IsDocked == docked &&
                            player.Bar.IsVisible == docked && restore.IsVisible != docked &&
                            (docked || restore.IsEnabled);
                    }, $"home dock {(docked ? "expand" : "collapse")}", sampleRendering: true);
                }
                for (int i = 0; i < cycles; i++) {
                    Toggle(collapse, false);
                    Toggle(restore, true);
                }
                if (cycles > 0) {
                    Click(Part<Button>(view, "NavSettings")); Observe(850);
                    Native.Check(!player.OnHome, "Settings did not leave the home layout.");
                    Click(Part<Button>(view, "NavLaunch")); Observe(950);
                    VisualAssetChecks.Pump(() => player.OnHome && player.IsDocked && launch.IsVisible &&
                        !view.IsTransitioning, "restore home with the expanded player");
                    drift = Math.Max(drift, Math.Abs(Top() - initial));
                }
                Native.Check(drift <= 1 && Gap() >= 6,
                    $"Home {width}x{height}: launch panel drifted {drift:F2} DIP, final gap {Gap():F2} DIP.");
                log($"PASS home music {width}x{height}: gap {gap:F2} DIP, {cycles} dock cycles, top drift {drift:F2} DIP.");
            }
            try {
                _sceneRecent = true;
                Refresh(window);
                Verify(1312, 860, 2);
                Verify(1152, 720, 1);
                Verify(980, 620, 1);
            } finally { _sceneRecent = false; size(1312, 860); Observe(500); }
            Native.Check(ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicCurrentPath == song,
                "Changing the home layout interrupted playback.");
        }
        Native.Cache("UiMusicRandom", false);
        Native.Cache("UiMusicRepeatOne", false);
        Native.Cache("UiMusicAuto", false);
        Native.Cache("UiMusicStart", false);
        Native.Cache("UiMusicStop", true);
        Native.Cache("UiMusicVisualizerEnabled", true);
        Native.Cache("UiMusicVolume", 0);
        if (Environment.GetEnvironmentVariable("PCLLF_NEURO_INSTANCE_PREVIEW") == "1") {
            try {
                ModMusic.MusicRescanLibrary();
                Native.Check(ModMusic.MusicPlayQueue(files, files[0]), "Could not start silent instance navigation fixture.");
                VisualAssetChecks.Pump(() => ModMusic.MusicNAudio != null && ModMusic.MusicPosition > TimeSpan.Zero,
                    "navigation fixture audio");
                Observe(550);
                CheckNeuroInstanceMusic(window, view, capture, log, size);
            } finally { ModMusic.MusicClosePlayer(); }
            return;
        }
        Native.Check(!ModMusic.MusicIsLocalTrack("https://example.invalid/music.ogg") &&
            !ModMusic.MusicIsLocalTrack(@"\\offline.invalid\share\track.wav"), "Network track accepted.");
        try {
            NeuroCatalogChecks.Verify(log);
            size(1312, 860); Observe(2200); Stat("home");
            Click(Part<Button>(view, "NavSettings")); Observe(900);
            var personal = (GlassPersonalizationPage)view.PageContentHost.Content;
            var words = Descendants<TextBlock>(personal).Select(b => b.Text).ToArray();
            Native.Check(words.Contains("背景") && !words.Any(t=>t.StartsWith("背景音乐") || t == "音频可视化配色"),
                "Personalization must have one Background group and no music settings.");
            capture("neuro-background-merged");
            Click(Part<Button>(view, "NavMusic")); Observe(800);
            Native.Check(window.PageCurrent.Page == FormMain.PageType.Music, "Rail did not navigate to music.");
            var postcard = Descendants<Button>(view).Single(b => AutomationProperties.GetAutomationId(b) == "Neuro.Postcard");
            Native.Check(postcard.IsVisible && postcard.IsHitTestVisible && postcard.ToolTip is StackPanel tip &&
                tip.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("X · @", StringComparison.Ordinal)),
                "The sidebar illustration has no accessible source and artist ID.");
            log("PASS postcard tooltip: " + AutomationProperties.GetName(postcard));
            var hit = view.InputHitTest(postcard.TranslatePoint(new Point(postcard.ActualWidth / 2, postcard.ActualHeight / 2), view));
            Native.Check(hit == postcard || hit is DependencyObject target && postcard.IsAncestorOf(target),
                "The scroller intercepts illustration hover or clicks.");
            string firstArtist = AutomationProperties.GetName(postcard);
            capture("neuro-music-postcard");
            Click(Part<Button>(view, "NavSettings")); Observe(750);
            Click(Part<Button>(view, "NavMusic")); Observe(800);
            Native.Check(postcard.IsVisible && AutomationProperties.GetName(postcard) != firstArtist,
                "Revisiting music did not rotate the artwork and its byline.");
            log("PASS postcard pointer hit and rotation: " + AutomationProperties.GetName(postcard));
            capture("neuro-music-empty");
            var list = Find<ListBox>("Library");
            var page = view.PageContentHost.Content;
            bool realCatalog = Environment.GetEnvironmentVariable("PCLLF_TEST_KARAOKE_LIVE") == "1";
            int transports = 0;
            if (!realCatalog) {
                Func<System.Net.Http.HttpMessageHandler> factory = () => { transports++; return NeuroCatalogChecks.FakeCatalog(); };
                Native.Property(page.GetType(), "CatalogTransport").SetValue(page, factory);
            }
            void Glass(string name) {
                var surface = Find<GlassSurface>(name);
                Native.Check(surface.IsVisible && surface.BlurRadius >= 20 && surface.WallpaperSource != null && surface.IsTransparencyActive,
                    $"No live wallpaper frost under {name}.");
            }
            Glass("Toolbar"); Glass("Footer");
            int requests = 0;
            Action<string> open = address => { Native.Check(address == "https://neurokaraoke.com/", "Unexpected site."); requests++; };
            Native.Check(!(bool)Call("OpenKaraoke", open)! && requests == 0, "Default offline mode opened a site.");
            Click(Find<Button>("Online")); Observe();
            VisualAssetChecks.Pump(() => list.Items.Count >= 2, "catalogue response", 34000);
            Observe();
            Native.Check((realCatalog || list.Items.Count == 80 && transports == 1) &&
                Descendants<ListBoxItem>(list).Count() < list.Items.Count && ModMusic.MusicNAudio == null,
                "Invalid page count, eager layout or unintended audio.");
            log($"PASS {(realCatalog ? "live" : "offline stub")} online catalogue, {list.Items.Count} songs, {Descendants<ListBoxItem>(list).Count()} realized.");
            var indexFile = new FileInfo(Path.Combine(root, "PCL", "NeuroCatalog.v2.json"));
            Native.Check(indexFile.Exists && indexFile.Length < 4 * 1024 * 1024, "Missing local catalog index.");
            var indexText = File.ReadAllText(indexFile.FullName);
            Native.Check(!indexText.Contains("storage.neurokaraoke.com") && !indexText.Contains("catalog-fixture.invalid") &&
                !indexText.Contains("absolutePath") && !indexText.Contains("lyricsUrl") && !indexText.Contains("https://") &&
                indexText.Contains("\"AudioPath\""), "A remote media URL survived metadata filtering or lost its relative audio path.");
            log($"PASS typed local index {indexFile.Length} bytes.");
            var play = Find<Button>("Catalog.Play");
            var download = Find<Button>("Catalog.Download");
            Native.Check(play.IsVisible && download.IsVisible && play.Content is System.Windows.Shapes.Path &&
                download.Content is System.Windows.Shapes.Path && play.TranslatePoint(new Point(), list).X <
                download.TranslatePoint(new Point(), list).X, "The two inline track actions overlap or are absent.");
            string? destination = null;
            Native.Property(page.GetType(), "CatalogOpener").SetValue(page, (Action<string>)(url => destination = url));
            Click(download);
            Native.Check(destination != null && destination.StartsWith("https://www.neurokaraoke.com/song/", StringComparison.Ordinal) &&
                Guid.TryParse(destination.Split('/')[^1], out _) && ModMusic.MusicNAudio == null,
                "Download did not route to the selected item's source page.");
            capture("neuro-catalog");
            Click(Find<Button>("Sort")); Observe();
            Glass("SortMenu"); capture("neuro-catalog-sort");
            Click(Find<Button>("Order.1")); Observe();
            Click(Find<Button>("Catalog.Favorite")); Observe();
            Select(6);
            Native.Check(list.Items.Count == 1, "Online favorite did not survive a section switch.");
            Select(3);
            Native.Check(list.Items.Count > 0, "No duet entries.");
            capture("neuro-catalog-duet");
            Select(4);
            Native.Check(list.Items.Count > 0, "No original entries.");
            var body = (Grid)Native.Get(page, "host")!;
            window.PageChange(FormMain.PageType.Music, (FormMain.PageSubType)1);
            Refresh(window);
            bool animate = MotionPreferences.AllowsAnimation && !GlassPerformance.Enabled &&
                (bool)Native.Property(view.GetType(), "AnimateInnerPageChanges").GetValue(view)!;
            if (animate) VisualAssetChecks.Pump(() => (Native.Get(page, "sectionMotion") as SpringMotion)?.IsRunning == true &&
                body.Opacity is > 0 and < 1 && body.RenderTransform.Value.OffsetY < 0, "upward category transition");
            Observe(580);
            Native.Check(list.Items.Count > 0, "No Neuro entries.");
            window.PageChange(FormMain.PageType.Music, (FormMain.PageSubType)2);
            Refresh(window);
            if (animate) VisualAssetChecks.Pump(() => body.Opacity is > 0 and < 1 &&
                body.RenderTransform.Value.OffsetY > 0, "downward category transition");
            if (animate) {
                VisualAssetChecks.Observe(75);
                capture("neuro-music-transition");
            }
            VisualAssetChecks.Pump(() => body.Opacity == 1 && body.RenderTransform.Value.IsIdentity, "music pane settled");
            Observe(280);
            log($"PASS content pane navigation and settling, animation enabled={animate}.");
            Native.Check(list.Items.Count > 0, "No Evil entries.");
            Select(0);
            Click(Part<Button>(view, "ThemeToggleButton")); Observe(820);
            Native.Check(AutomationProperties.GetName(postcard) != firstArtist,
                "A theme change should not revert to the first illustration.");
            capture("neuro-catalog-dark");
            Click(Find<Button>("Sort")); Observe(); capture("neuro-sort-dark");
            Click(Find<Button>("Order.0")); Observe();
            Native.Check(!Descendants<Button>(view).Any(b => AutomationProperties.GetAutomationId(b) == "Neuro.Music.Settings"),
                "The old music toolbar settings button remains.");
            Click(RailSettings()); Observe(650);
            var settings = Find<FrameworkElement>("Preferences");
            Native.Check(settings.IsVisible && Descendants<ComboBox>(settings).Any(c =>
                AutomationProperties.GetAutomationId(c) == "Neuro.Music.PlaybackMode") &&
                Descendants<Slider>(settings).Any(), "Missing music controls.");
            capture("neuro-music-preferences");
            var leftCard = Find<GlassSurface>("Panel.Playback");
            var rightCard = Find<GlassSurface>("Panel.Folders");
            Native.Check(rightCard.TranslatePoint(new Point(), leftCard).X >= leftCard.ActualWidth, "Wide settings did not use two columns.");
            var limit = Find<ComboBox>("CacheLimit");
            Native.Check((limit.SelectedItem as ComboBoxItem)?.Tag is 8 && !Find<Button>("ClearCache").IsEnabled &&
                Find<Button>("ChooseDownloadFolder").IsEnabled && Find<Button>("OpenDownloadFolder").IsEnabled &&
                Find<TextBlock>("DownloadFolder").Text.EndsWith(@"PCL\MusicDownloads", StringComparison.OrdinalIgnoreCase),
                "Incorrect idle music storage controls.");
            limit.SelectedIndex = 0;
            Native.Check((int)Native.Property(catalogType, "CacheLimitMiB").GetValue(lib)! == 0 &&
                File.ReadAllText(file).Contains("\"CacheLimitMiB\":0", StringComparison.Ordinal), "Cache setting was not persisted.");
            limit.SelectedIndex = 2;
            var remember = Find<CheckBox>("RememberHistory");
            Native.Check(remember.IsChecked == true, "Existing playback history default changed.");
            remember.IsChecked = false;
            remember.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Call("Record", files[0]);
            Call("RecordCatalog", Guid.NewGuid());
            Native.Check(!(bool)Native.Property(catalogType, "HasHistory").GetValue(lib)!, "History opt-out was ignored.");
            remember.IsChecked = true;
            remember.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Call("Record", files[0]);
            Call("RecordCatalog", Guid.NewGuid());
            Native.Check((bool)Native.Property(catalogType, "HasHistory").GetValue(lib)!, "History did not resume.");
            Call("ClearHistory");
            Native.Check(!(bool)Native.Property(catalogType, "HasHistory").GetValue(lib)!, "Playback history was not cleared.");
            log("PASS playback history privacy controls for local and online metadata.");
            var scroll = (ScrollViewer)Native.Property(settings.GetType(), "Scroll").GetValue(settings)!;
            scroll.ScrollToVerticalOffset(limit.TranslatePoint(new Point(), scroll).Y + scroll.VerticalOffset - 75);
            Observe(450);
            capture("neuro-music-storage");
            size(980,620); Observe(550);
            scroll.ScrollToTop(); Observe(320);
            Native.Check(rightCard.TranslatePoint(new Point(), leftCard).Y >= leftCard.ActualHeight &&
                scroll.ScrollableWidth < 1, "Narrow music settings overflowed or failed to stack.");
            capture("neuro-music-settings-small");
            size(1312,860); Observe(450);
            Click(Part<Button>(view, "ThemeToggleButton")); Observe(750);
            capture("neuro-music-settings-light");
            Click(Part<Button>(view, "ThemeToggleButton")); Observe(750);
            Click(Find<Button>("Back")); Observe(600);
            size(980,620); Observe(550); capture("neuro-catalog-small");
            size(1312,860);
            Click(Part<Button>(view, "ThemeToggleButton")); Observe(820);
            Native.Check(realCatalog || transports == 1,"A local search or category change sent another request.");
            Native.Check(Find<Button>("Karaoke").IsVisible && requests == 0 && (bool)Call("OpenKaraoke", open)! &&
                requests == 1, "Online toggle or explicit opener failed.");
            Click(Find<Button>("Online")); Observe();
            Native.Check(!Find<Button>("Karaoke").IsVisible && !(bool)Call("OpenKaraoke", open)! && requests == 1, "Offline toggle failed.");
            ModMusic.MusicRescanLibrary();
            Native.Check(ModMusic.MusicLibrary.Count == files.Length && ModMusic.MusicNAudio == null &&
                ModMusic.MusicLibrary.OrderBy(path => path).SequenceEqual(files), "PCL music discovery lost a song or included a sidecar.");
            Select(5); Select(0);
            if (!realCatalog) {
                Click(Find<Button>("Online")); Observe(620);
                var searchLocal = Find<TextBox>("Search");
                searchLocal.Text = "夏日信号"; Observe(470);
                Native.Check(list.Items.Count == 10 && transports == 1 &&
                    Descendants<Button>(list).Any(b => AutomationProperties.GetAutomationId(b) == "Neuro.Music.Catalog.Play"),
                    "Local cache, filter or exact matching failed.");
                capture("neuro-catalog-local");
                var localDownload = Descendants<Button>(list).First(b => AutomationProperties.GetAutomationId(b) ==
                    "Neuro.Music.Catalog.Download" && AutomationProperties.GetItemStatus(b) == "已有本地文件");
                var matchedRow = (Grid)localDownload.Parent;
                var matchedPath = (string)Native.Property(matchedRow.DataContext.GetType(), "LocalFile").GetValue(matchedRow.DataContext)!;
                Native.Check(files.Contains(matchedPath), "Double-click fixture must be a local silent wave.");
                DoubleClickRow(matchedRow);
                VisualAssetChecks.Pump(() => ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicCurrentPath == matchedPath &&
                    ModMusic.MusicNAudio != null, "double-click on locally matched catalogue row");
                Observe();
                var playButton = Descendants<Button>(matchedRow).Single(b => AutomationProperties.GetAutomationId(b) == "Neuro.Music.Catalog.Play");
                Native.Check((string)playButton.ToolTip == "暂停", "Current track action did not become pause.");
                Click(playButton); Observe();
                Native.Check(ModMusic.MusicState == ModMusic.MusicStates.Pause, "Pause button failed.");
                DoubleClickRow(matchedRow); Observe();
                Native.Check(ModMusic.MusicState == ModMusic.MusicStates.Play, "Double-click did not resume a paused song.");
                ModMusic.MusicClosePlayer(); Observe();
                Click(RailSettings()); Observe(600);
                Click(Find<Button>("Back")); Observe(650);
                Native.Check(searchLocal.Text == "夏日信号" && list.Items.Count == 10, "Settings reset the selected catalogue or search.");
                log("PASS music sidebar settings round trip, catalogue actions, double-click play and resume.");
                searchLocal.Clear(); Observe();
                Click(Find<Button>("Online")); Observe();
                Native.Check(transports == 1 && !Find<Button>("Karaoke").IsVisible, "Offline switch requested a page.");
            }
            Native.Check(list.Items.Count == files.Length && Descendants<ListBoxItem>(list).Count() < files.Length, "Music rows were not recycled.");
            string custom = Directory.CreateDirectory(Path.Combine(root, "Downloaded songs")).FullName;
            string sample = Path.Combine(custom, "Saved track.wav");
            File.Copy(files[0], sample);
            File.WriteAllText(Path.Combine(custom, "note.txt"), "ignored");
            Native.Check(!(bool)Call("SetDownloadFolder", fixtures, "")! && (bool)Call("SetDownloadFolder", custom, "")!,
                "Downloaded music must remain outside the managed library.");
            Observe(500);
            Native.Check(list.Items.Count == files.Length + 1, "Custom download folder not indexed.");
            Native.Check((bool)Call("SetDownloadFolder", null, "")!, "Unable to reset download location.");
            Observe(500);
            Native.Check(File.Exists(sample) && list.Items.Count == files.Length, "Reset moved files or retained stale downloads.");
            log("PASS storage settings: limits, path safety, scan/reset and original files preserved.");
            Click(Find<Button>("Row.Favorite")); Observe();
            Native.Check((bool)Call("Favorite", files[0])!, "Favorite action not persisted.");
            Native.Check((bool)Call("Rename", null, "夜间收藏")!, "Create playlist failed.");
            Call("ToggleInPlaylist", "夜间收藏", files[0]);
            Call("ToggleInPlaylist", "夜间收藏", files[1]);
            Call("Move", "夜间收藏", files[1], -1);
            Call("ToggleOriginal", files[3]);
            Call("Record", files[1]);
            Observe();
            var reloaded = Activator.CreateInstance(catalogType, Native.Flags, null, new object[] {file}, null)!;
            Native.Check((bool)Native.Call(catalogType, "Favorite", reloaded, files[0])! &&
                (bool)Native.Call(catalogType, "InPlaylist", reloaded, "夜间收藏", files[0])!, "Persistence failed.");
            for (int i = 1; i <= 8; i++) {
                Select(i);
                int count = list.Items.Count;
                log($"Music route {i}: {count} rows.");
                Native.Check(count == (i switch { 4 or 6 or 8 => 1, 7 => 2, 5 => files.Length, _ => count }) && count > 0,
                    "Missing music category " + i);
                if (i is 2 or 7) capture(i == 2 ? "neuro-music-evil" : "neuro-music-lists");
            }
            Select(5);
            var search = Find<TextBox>("Search");
            search.Text = "01 ·"; Observe();
            Native.Check(list.Items.Count > 0 && list.Items.Count < files.Length, "Filtering failed.");
            search.Clear(); Observe();
            Stat("browsing");
            log($"Queued test items={list.Items.Count}, first={Path.GetFileName(ModMusic.MusicLibrary[0])}");
            Click(Find<Button>("PlayAll"));
            VisualAssetChecks.Pump(() => ModMusic.MusicState == ModMusic.MusicStates.Play &&
                ModMusic.MusicDuration.TotalSeconds > 15 && ModMusic.MusicPosition.TotalMilliseconds > 100,
                "real local silent WAV playback", 12000);
            Observe(900);
            Stat("playing");
            CheckNeuroMusicCapsule(window,view,capture,log);
            Select(0);
            capture("neuro-music");
            size(980, 620); Observe(700); capture("neuro-music-small");
            size(1312,860); Observe(300);
            Click(Part<Button>(view, "ThemeToggleButton")); Observe(850); capture("neuro-music-dark");
            window.PageChange(FormMain.PageType.Launch);
            Observe(1000);
            var shell = Native.Get(window, "glassShell")!;
            var pets = Native.Get(shell, "_companions");
            if (pets != null && (bool)Native.State(pets.GetType(), "IsAnimating").GetValue(pets)!) {
                // Feed a synthetic level only into the analysis ring. The WAV
                // and the actual output device remain silent throughout.
                var tap = ModMusic.MusicSamples;
                var history = Native.Get(tap, "history")!;
                Native.Check(history != null, "Missing live sample capture.");
                var ring = (float[])Native.Get(history!, "Ring")!;
                Array.Fill(ring, .35f);
                Native.Call(pets.GetType(), "FollowMusic", pets, .033);
                double beat = (double)Native.State(pets.GetType(), "MusicPulse").GetValue(pets)!;
                Array.Clear(ring);
                Native.Check(beat > 0, "A signal did not reach the companion animation.");
                log($"PASS shared sample pulse={beat:F2}.");
            }
            CheckHomeDock(shell);
            CheckNeuroInstanceMusic(window, view, capture, log, size);
            var duration = ModMusic.MusicDuration;
            var resumeFrom = ModMusic.MusicPosition;
            ModMusic.MusicSetGameActive(true);
            VisualAssetChecks.Pump(() => ModMusic.MusicNAudio == null && ModMusic.MusicState == ModMusic.MusicStates.Pause,
                "game releases audio");
            ModMusic.MusicSetGameActive(false);
            VisualAssetChecks.Pump(() => ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicNAudio != null &&
                ModMusic.MusicDuration == duration && ModMusic.MusicPosition >= resumeFrom, "game resumes at saved position");
            ModMusic.MusicPause(); ModMusic.MusicSetGameActive(true); ModMusic.MusicSetGameActive(false);
            Native.Check(ModMusic.MusicState == ModMusic.MusicStates.Pause && ModMusic.MusicNAudio == null,
                "Manual pause was lost on game exit.");
            log("PASS Music rail, nine pages, local playback, no-network gate, recycling, persistence and game lifecycle.");
        } finally {
            if(ModMusic.MusicNAudio != null) { ModMusic.MusicPause(); ModMusic.MusicSetGameActive(true); }
            if(File.Exists(file)) File.Delete(file);
        }
    }
}
