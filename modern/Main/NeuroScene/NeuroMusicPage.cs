// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using ShapePath = System.Windows.Shapes.Path;
using Sub = PCL.FormMain.PageSubType;
using Section = PCL.NeuroMusicSection;

namespace PCL;

internal sealed partial class NeuroMusicPage : ContentControl
{
    private static readonly (string Name, string Glyph)[] Categories = [
        ("推荐", "M10,1 L12.6,7.2 L19,10 L12.6,12.8 L10,19 L7.4,12.8 L1,10 L7.4,7.2 Z"),
        ("Neuro", "M10,18 C6,15 1,11 1,6.5 A4.5,4.5 0 0 1 10,6 A4.5,4.5 0 0 1 19,6.5 Q19,11 10,18 Z"),
        ("Evil", "M10,18 C6,15 1,11 1,6.5 A4.5,4.5 0 0 1 10,6 A4.5,4.5 0 0 1 19,6.5 Q19,11 10,18 Z M11,4 L8,9 L12,11 L9,16"),
        ("合唱", "M2,5 A3,3 0 1 0 8,5 A3,3 0 1 0 2,5 M12,5 A3,3 0 1 0 18,5 A3,3 0 1 0 12,5 M0,17 Q0,8 10,13 Q20,8 20,17"),
        ("原创曲", "M6,15 V4 L18,1 V13 M6,7 L18,4 M6,15 A3,2.5 0 1 0 0,15 A3,2.5 0 1 0 6,15 M18,13 A3,2.5 0 1 0 12,13 A3,2.5 0 1 0 18,13"),
        ("本地音乐", "M1,4 H8 L11,7 H19 V18 H1 Z M1,9 H19"),
        ("我的收藏", "M10,1 L13,7 L19,8 L14.5,12.5 L15.5,19 L10,15.8 L4.5,19 L5.5,12.5 L1,8 L7,7 Z"),
        ("我的歌单", "M1,3 H18 M1,9 H10 M1,15 H8 M18,7 V15 A3,2.5 0 1 1 12,15 A3,2.5 0 1 1 18,15"),
        ("最近播放", "M19,10 A9,9 0 1 1 1,10 A9,9 0 1 1 19,10 M10,5 V10 L14,12"),
        ("音乐设置", "M9,3 L15,3 16,6 19,7 21,10 19,12 21,15 19,18 16,18 14,21 10,21 8,18 5,18 3,15 5,12 3,9 5,6 8,6 Z M15.5,12 A3.5,3.5 0 1 1 8.5,12 A3.5,3.5 0 1 1 15.5,12")
    ];

    // The shared sidebar expects a filled path. Expand the line icons once so
    // open strokes (the clock hands, playlist rules and notes) remain visible.
    private static readonly string[] Icons = Categories.Select(item => {
        var pen = new Pen(Brushes.Black, 1.65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round };
        return Geometry.Parse(item.Glyph).GetWidenedPathGeometry(pen).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }).ToArray();

    internal static IReadOnlyList<GlassSidebarItem> Sidebar(FormMain owner)
    {
        var items = new List<GlassSidebarItem>();
        for (int i = 0; i < Categories.Length; i++) {
            if (i == (int)Section.Local) items.Add(new GlassSidebarItem { Label = "我的音乐", IsHeader = true });
            var sub = (Sub)i;
            items.Add(new GlassSidebarItem {
                Label = Categories[i].Name, IconData = Icons[i], IsSelected = sub == owner.GlassMusicSubPage,
                Invoked = () => owner.PageChange(FormMain.PageType.Music, sub)
            });
        }
        return items;
    }

    internal readonly NeuroMusicLibrary Library = NeuroMusicLibrary.Current;
    internal FrameworkElement GuideHeader { get; }
    private readonly FormMain owner;
    private readonly GlassPageResources ui;
    private readonly Grid layout = new();
    private readonly ListBox list;
    private readonly TextBox search = new();
    private readonly GlassSearchField input;
    private readonly TextBlock heading, detail, noTracks, lyrics, emptyTitle;
    private readonly FrameworkElement emptyRecord;
    private readonly Button all, import, sort, online, playlist, newList, karaoke, edit;
    private readonly DockPanel foot = new();
    private readonly Image duo = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly StackPanel playlists = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel message = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DispatcherTimer debounce = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(130) };
    private readonly DispatcherTimer lyricClock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
    private string[] tracks = [], shown = [];
    private string? selectedList, playing;
    private ModMusic.MusicStates playbackState;
    private NeuroLyrics lines = NeuroLyrics.Empty;
    private Section section;
    private bool open, live, narrow, selecting;
    private int libraryRevision, lyricRevision, selectionRevision;
    private (int, bool, bool, int, bool)? _settingsSnapshot;
    internal event Action? PlayingChanged;
    private void HistoryUpdated() { if (section == Section.Recent) Reload(); }

    internal NeuroMusicPage(FormMain owner)
    {
        this.owner = owner;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        ui = new GlassPageResources(this);
        AutomationProperties.SetAutomationId(this, "Neuro.Music.Page");
        layout.Margin = new Thickness(0, 4, 12, 0);
        for (int i = 0; i < 3; i++) layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        host.Children.Add(layout);
        Content = host;

        var hero = new Grid { ClipToBounds = true };
        heading = ui.Text("");
        heading.FontWeight = FontWeights.Bold;
        heading.FontSize = 24;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.TextWrapping = TextWrapping.NoWrap;
        detail = ui.Note("", 12);
        detail.Margin = new Thickness(0, 4, 0, 12);
        detail.TextWrapping = TextWrapping.Wrap;
        var buttons = new WrapPanel();
        all = Command("播放全部", "PlayAll", PlayAll, true);
        import = Command("添加音乐", "Import", Import);
        sourceToggle = Command("在线曲库", "Source", ToggleSource);
        refreshCatalog = Command("刷新曲库", "RefreshCatalog", () => LoadCatalog(force: true), true);
        buttons.Children.Add(refreshCatalog);
        buttons.Children.Add(all);
        buttons.Children.Add(import);
        buttons.Children.Add(sourceToggle);
        var intro = new StackPanel { Margin = new Thickness(17, 13, 8, 13), VerticalAlignment = VerticalAlignment.Center };
        intro.Children.Add(heading);
        intro.Children.Add(detail);
        intro.Children.Add(buttons);
        duo.VerticalAlignment = VerticalAlignment.Bottom;
        duo.Margin = new Thickness(0, 4, 10, 0);
        hero.Children.Add(duo);
        hero.Children.Add(intro);
        hero.SizeChanged += (_, _) => {
            double w = hero.ActualWidth;
            double art = Math.Clamp(w - 262, 0, 222);
            duo.Visibility = art < 80 ? Visibility.Collapsed : Visibility.Visible;
            duo.Width = art;
            duo.MaxHeight = 128;
            intro.Margin = new Thickness(17, 14, art < 80 ? 10 : art + 10, 14);
        };
        GuideHeader = Plate(hero);
        AutomationProperties.SetAutomationId(GuideHeader, "Neuro.Music.GuideHeader");
        Add(GuideHeader, 0);
        playlist = Command("选择歌单", "SelectList", PickPlaylist);
        newList = Command("新建歌单", "NewList", () => CreatePlaylist(null));
        playlists.Children.Add(playlist);
        playlists.Children.Add(newList);
        edit = Command("管理", "EditList", EditPlaylist);
        playlists.Children.Add(edit);
        playlists.Margin = new Thickness(0, 10, 0, 0);
        Add(playlists, 1);

        var toolbar = new DockPanel();
        sort = ToolButton("排序", "Sort", SortMenu);
        DockPanel.SetDock(sort, Dock.Right);
        toolbar.Children.Add(sort);
        input = new GlassSearchField(search, "搜索曲名或文件夹", Filter, live: true) { Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(search, "Neuro.Music.Search");
        search.TextChanged += (_, _) => { debounce.Stop(); if (open) debounce.Start(); };
        debounce.Tick += (_, _) => { debounce.Stop(); Filter(); };
        toolbar.Children.Add(input);
        var toolGlass = ToolSurface(toolbar, "Toolbar");
        toolGlass.Margin = new Thickness(0, 9, 0, 9);
        Add(toolGlass, 2);

        list = new ListBox {
            Style = ui.Style("GlassPresentationPickerList"), Background = Brushes.Transparent,
            BorderThickness = new Thickness(), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = localTemplate
        };
        AutomationProperties.SetAutomationId(list, "Neuro.Music.Library");
        AutomationProperties.SetName(list, "曲目");
        var item = new Style(typeof(ListBoxItem));
        item.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        item.Setters.Add(new Setter(PaddingProperty, new Thickness()));
        item.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        }));
        list.ItemContainerStyle = item;
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(list, new VirtualizationCacheLength(.5));
        ScrollViewer.SetCanContentScroll(list, true);
        list.KeyDown += (_, e) => {
            if (e.Key != Key.Enter || e.OriginalSource is not ListBoxItem) return;
            if (list.SelectedItem is NeuroSong entry) Play(entry.File);
            else if (list.SelectedItem is NeuroCatalogItem remote) {
                if (NeuroCatalogPlayback.IsPlayable(remote)) PlayCatalogItem(remote);
                else OpenCatalogSong(remote.Song);
            }
            e.Handled = true;
        };
        var box = new Grid();
        box.Children.Add(list);
        emptyRecord = EmptySleeve();
        emptyRecord.Margin = new Thickness(0, 0, 0, 10);
        message.Children.Add(emptyRecord);
        emptyTitle = ui.Text("添加第一首歌");
        emptyTitle.FontSize = 17;
        emptyTitle.FontWeight = FontWeights.SemiBold;
        emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        message.Children.Add(emptyTitle);
        box.SizeChanged += (_, args) => {
            emptyRecord.Visibility = args.NewSize.Height >= 218 ? Visibility.Visible : Visibility.Collapsed;
            emptyTitle.Visibility = args.NewSize.Height >= 136 ? Visibility.Visible : Visibility.Collapsed;
        };
        noTracks = ui.Note("", 13);
        noTracks.TextWrapping = TextWrapping.Wrap;
        noTracks.TextAlignment = TextAlignment.Center;
        noTracks.Margin = new Thickness(12, 8, 12, 10);
        message.Children.Add(noTracks);
        var folder = Command("打开音乐文件夹", "Folder", LauncherAppearanceSettings.OpenMusic);
        folder.HorizontalAlignment = HorizontalAlignment.Center;
        emptyButtons.HorizontalAlignment = HorizontalAlignment.Center;
        emptyButtons.Children.Add(Command("添加音乐", "EmptyImport", Import, true));
        emptyButtons.Children.Add(folder);
        message.Children.Add(emptyButtons);
        box.Children.Add(message);
        Add(Plate(box, 6), 3);

        // The existing bottom-right player remains the only playback surface.
        foot.Margin = new Thickness();
        online = ToolButton("在线曲库", "Online", ToggleOnline);
        karaoke = ToolButton("NeuroKaraoke", "Karaoke", () => Library.OpenKaraoke(ModBase.OpenWebsite));
        karaoke.Content = ToolLabel("NeuroKaraoke", LinkPath, trailing: true);
        karaoke.ToolTip = "在浏览器打开社区站点 neurokaraoke.com";
        DockPanel.SetDock(online, Dock.Left);
        DockPanel.SetDock(karaoke, Dock.Left);
        foot.Children.Add(online);
        foot.Children.Add(karaoke);
        lyrics = ui.Note("", 13);
        lyrics.TextWrapping = TextWrapping.NoWrap;
        lyrics.TextTrimming = TextTrimming.CharacterEllipsis;
        lyrics.VerticalAlignment = VerticalAlignment.Center;
        lyrics.Margin = new Thickness(6,0,0,0);
        AutomationProperties.SetAutomationId(lyrics, "Neuro.Music.PageLyric");
        foot.Children.Add(lyrics);
        footerGlass = ToolSurface(foot, "Footer");
        footerGlass.HorizontalAlignment = HorizontalAlignment.Left;
        Add(footerGlass, 4);
        PreviewKeyDown += (_, e) => {
            if (e.Key != Key.Escape) return;
            if (sortFlyout != null) { CloseSort(); e.Handled = true; }
            else if (settingsView != null) { ReturnToLibrary(); e.Handled = true; }
        };
        lyricClock.Tick += (_, _) => UpdateLine();
        IsVisibleChanged += (_, _) => SyncClock();
        SizeChanged += (_, _) => {
            if (sortFlyout != null) CloseSort();
            narrow = ActualWidth < 530;
            UpdateTools();
            UpdateDockInset();
        };
    }

    private static FrameworkElement EmptySleeve()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) {
            var rose = new SolidColorBrush(Color.FromRgb(248, 129, 171));
            var cyan = new SolidColorBrush(Color.FromRgb(101, 205, 211));
            var vinyl = new Point(97, 43);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(49, 38, 66)), new Pen(rose, 1.2), vinyl, 36, 36);
            var groove = new Pen(new SolidColorBrush(Color.FromArgb(63, 249, 212, 238)), 1);
            for (int r = 20; r < 35; r += 4) dc.DrawEllipse(null, groove, vinyl, r, r);
            dc.DrawEllipse(rose, null, vinyl, 14, 14);
            dc.DrawEllipse(Brushes.White, null, vinyl, 4, 4);
            dc.PushTransform(new RotateTransform(-9, 58, 44));
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(200,244,248), Color.FromRgb(255,204,229), 60),
                new Pen(Brushes.White, 1.5), new Rect(19, 5, 76, 76), 9, 9);
            dc.DrawImage(NeuroMotifs.Gear.Value, new Rect(32, 22, 50, 46));
            dc.Pop();
            dc.DrawGeometry(cyan, null, Geometry.Parse("M142,8 L144,15 L151,17 L144,19 L142,26 L140,19 L133,17 L140,15Z"));
            dc.DrawGeometry(rose, null, Geometry.Parse("M6,51 L8,57 L14,59 L8,61 L6,67 L4,61 L-2,59 L4,57Z"));
        }
        group.Freeze();
        return new Image { Source = new DrawingImage(group), Width = 140, Height = 80, IsHitTestVisible = false };
    }

    private static FrameworkElement Plate(UIElement child, double padding = 0)
    {
        var surface = GlassPageResources.Plate(child, new Thickness());
        surface.Padding = new Thickness(padding);
        return surface;
    }

    private void Add(UIElement control, int row) { Grid.SetRow(control, row); layout.Children.Add(control); }

    private static Button Command(string caption, string id, Action action, bool primary = false)
    {
        var button = GlassControls.Command(caption, action, primary ? GlassControls.Tone.Primary : GlassControls.Tone.Normal,
            GlassControls.Size.Compact);
        button.Margin = new Thickness(0, 0, 6, 0);
        button.Padding = new Thickness(12, 0, 12, 0);
        AutomationProperties.SetName(button, caption);
        AutomationProperties.SetAutomationId(button, "Neuro.Music." + id);
        return button;
    }

    internal void Open(Section target)
    {
        Section? previous = !open ? null : settingsView != null ? Section.Settings : section;
        ModMusic.MusicSetCacheLimit(Library.CacheLimitMiB);
        if (Library.Online) ModMusic.MusicEnableOnline();
        // Keep the existing search, sort, playlist and in-flight catalogue load
        // behind settings. A real category change still retires the old view.
        if (target == Section.Settings) {
            if (!open) { section = Section.Settings; open = live = true; }
            OpenSettings();
            RefreshPlayback();
            AnimateSection(previous, target);
            return;
        }
        if (settingsView != null && section == target) {
            CloseSettings();
            RefreshPlayback();
            AnimateSection(previous, target);
            return;
        }
        if (open) Leave();
        section = target;
        open = true;
        if (target == Section.Local) localOnly = false;
        Library.Changed -= Reload;
        Library.Changed += Reload;
        Library.HistoryUpdated -= HistoryUpdated;
        Library.HistoryUpdated += HistoryUpdated;
        search.Text = "";
        live = true;
        Reload();
        RefreshPlayback();
        AnimateSection(previous, target);
    }

    internal void Leave()
    {
        StopSectionMotion();
        open = false;
        CloseSort();
        CloseSettings();
        CancelCatalog();
        guideLocal = false;
        selectionRevision++;
        selecting = false;
        if (owner.PageCurrent.Page != FormMain.PageType.Music) {
            catalog = null;
            catalogError = null;
        }
        indexed = [];
        Library.HistoryUpdated -= HistoryUpdated;
        Library.Changed -= Reload;
        debounce.Stop();
        lyricClock.Stop();
        libraryRevision++;
        lyricRevision++;
        playing = null;
        lines = NeuroLyrics.Empty;
        tracks = shown = [];
        catalogShown = [];
        localFiles = [];
        ResetDownloadScan();
        list.ItemsSource = null;
    }

    internal void RefreshPalette() { ui.ApplyPalette(); settingsView?.RefreshPalette(); if (open) RenderTitle(); }
    internal void SetActive(bool active) { if (live == active) return; live = active; SyncClock(); }
    private void UpdateDockInset()
    {
        // Reserve a row for the dock at the bottom on compact layouts.
        bool dock = ModMusic.MusicPlayerAvailable;
        double bottom = dock ? 65 : 0;
        if (layout.Margin.Bottom != bottom) layout.Margin = new Thickness(0, 4, 12, bottom);
        double settingsBottom = dock ? 106 : 0;
        if (settingsPanel != null && settingsPanel.Margin.Bottom != settingsBottom)
            settingsPanel.Margin = new Thickness(0, 4, 0, settingsBottom);
        double gap = dock ? Math.Min(270, Math.Max(0, ActualWidth - (Library.Online ? 298 : 136))) : 0;
        double room = Math.Max(0, ActualWidth - gap - 12);
        footerGlass.MaxWidth = room > 0 ? room : double.PositiveInfinity;
        footerGlass.Margin = new Thickness(0, 8, 0, 4);
    }

    private void UpdateLine() => lyrics.Text = lines.At(ModMusic.MusicPosition);
    private void SyncClock()
    {
        bool run = open && settingsView == null && live && IsVisible && ModMusic.MusicState == ModMusic.MusicStates.Play &&
            !ReferenceEquals(lines, NeuroLyrics.Empty);
        if (run && !lyricClock.IsEnabled) lyricClock.Start();
        if (!run && lyricClock.IsEnabled) lyricClock.Stop();
    }

    internal void RefreshPlayback()
    {
        if (!open) return;
        UpdateDockInset();
        if (settingsView != null) {
            settingsView.RefreshMusicCacheUsage();
            var prefs = (Settings.Get<int>("UiMusicVolume"), Settings.Get<bool>("UiMusicRandom"),
                Settings.Get<bool>("UiMusicRepeatOne"), ModMusic.MusicAllList?.Count ?? 0, GlassPerformance.Enabled);
            if (_settingsSnapshot != prefs) {
                _settingsSnapshot = prefs;
                settingsView.Refresh();
            }
        }
        var path = ModMusic.MusicCurrentPath;
        var state = ModMusic.MusicState;
        bool changed = !NeuroMusicLibrary.PathsEqual.Equals(playing, path);
        if (changed) {
            playing = path;
            _ = ReadLyrics(path, ++lyricRevision);
        }
        if (changed || state != playbackState) {
            playbackState = state;
            PlayingChanged?.Invoke();
        }
        if (!lyricClock.IsEnabled && !ReferenceEquals(lines, NeuroLyrics.Empty)) UpdateLine();
        SyncClock();
    }

    private async System.Threading.Tasks.Task ReadLyrics(string? path, int revision)
    {
        lines = NeuroLyrics.Empty;
        lyrics.Text = "";
        if (string.IsNullOrWhiteSpace(path)) return;
        var next = await NeuroMusicMedia.LyricsAsync(path).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() => {
            if (!open || revision != lyricRevision) return;
            lines = next;
            UpdateLine();
            SyncClock();
        });
    }

    private string? scannedDownloads;
    private Task<string[]>? downloadScan;
    private CancellationTokenSource? downloadScanCancel;

    private void ResetDownloadScan()
    {
        downloadScanCancel?.Cancel();
        downloadScanCancel?.Dispose();
        downloadScanCancel = null;
        downloadScan = null;
        scannedDownloads = null;
    }

    private Task<string[]> DownloadedFiles()
    {
        var folder = Library.DownloadFolder;
        if (downloadScan != null && NeuroMusicLibrary.PathsEqual.Equals(scannedDownloads, folder)) return downloadScan;
        ResetDownloadScan();
        scannedDownloads = folder;
        downloadScanCancel = new();
        var cancellation = downloadScanCancel.Token;
        return downloadScan = Task.Run(() => {
            if (!NeuroMusicLibrary.TryDownloadFolder(folder, false, out var local, out _)) return Array.Empty<string>();
            var songs = new List<string>();
            try {
                foreach (var file in Directory.EnumerateFiles(local)) {
                    if (cancellation.IsCancellationRequested) return Array.Empty<string>();
                    if (ModMusic.MusicIsLocalTrack(file)) songs.Add(file);
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // An unavailable downloads drive must not hide the primary library.
                return Array.Empty<string>();
            }
            return songs.ToArray();
        });
    }

    private async void Reload()
    {
        if (!open || section == Section.Settings) return;
        int mine = ++libraryRevision;
        playlists.Visibility = section == Section.Playlists ? Visibility.Visible : Visibility.Collapsed;
        if (selectedList == null || !Library.Playlists.Contains(selectedList)) selectedList = Library.Playlists.FirstOrDefault();
        playlist.Content = selectedList ?? "选择歌单";
        playlist.ToolTip = selectedList;
        edit.IsEnabled = selectedList != null;
        playlist.MaxWidth = Math.Min(176, Math.Max(95, ActualWidth - 180));
        UpdateCatalogControls();
        if (ShowCatalog) LoadCatalog();
        try {
            // Scan local files off the dispatcher. Reject obsolete results after a
            // category switch, without keeping one worker per keystroke.
            var snapshot = ModMusic.MusicLibrary;
            var imports = Library.ImportedPaths();
            var downloaded = await DownloadedFiles();
            if (!open || libraryRevision != mine) return;
            var next = imports.Length == 0 && downloaded.Length == 0 ? snapshot : await Task.Run(() =>
                snapshot.Concat(downloaded).Concat(imports.Where(ModMusic.MusicIsLocalTrack))
                    .Distinct(NeuroMusicLibrary.PathsEqual).ToArray());
            if (Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() => {
                if (!open || libraryRevision != mine) return;
                tracks = Library.Tracks(next, section, selectedList);
                localFiles = next;
                ReindexCatalog();
                Filter();
            });
        } catch (Exception ex) {
            if (open && libraryRevision == mine) ModMain.Hint("读取曲库失败，" + ex.Message, ModMain.HintType.Red);
        }
    }

    private Section? artSection;
    private void RenderTitle()
    {
        heading.Text = section == Section.Discover ? "双子精选" : section == Section.Playlists ?
            selectedList ?? "我的歌单" : Categories[(int)section].Name;
        detail.Text = (search.Text.Length > 0 ? "匹配 " : "共 ") + shown.Length + " 首" +
            (section == Section.Discover ? "   ·   Neuro & Evil" : "");
        if (artSection != section) {
            duo.Source = NeuroPostcards.Models(true, section is Section.Neuro or Section.Evil ? section == Section.Evil : null);
            artSection = section;
        }
        if (ShowCatalog) RenderCatalogTitle();
        UpdateTools();
    }

    private void Filter()
    {
        if (!open) return;
        string query = search.Text.Trim();
        if (ShowCatalog) { FilterCatalog(query); return; }
        catalogShown = [];
        list.ItemTemplate = localTemplate;
        emptyButtons.Visibility = Visibility.Visible;
        IEnumerable<string> rows = tracks;
        if (query.Length > 0) rows = rows.Where(path =>
            Path.GetFileNameWithoutExtension(path).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (Path.GetFileName(Path.GetDirectoryName(path)) ?? "").Contains(query, StringComparison.OrdinalIgnoreCase));
        rows = Library.Sort switch {
            NeuroMusicSort.Title => rows.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.CurrentCultureIgnoreCase),
            NeuroMusicSort.Reverse => rows.OrderByDescending(Path.GetFileNameWithoutExtension, StringComparer.CurrentCultureIgnoreCase),
            NeuroMusicSort.Artist => rows.OrderBy(Library.Singer).ThenBy(Path.GetFileNameWithoutExtension, StringComparer.CurrentCultureIgnoreCase),
            _ => rows
        };
        shown = rows.ToArray();
        list.ItemsSource = shown.Select((file, i) => new NeuroSong(this, file, i + 1)).ToArray();
        if (shown.Length > 0) list.ScrollIntoView(list.Items[0]);
        all.IsEnabled = !selecting && shown.Length > 0;
        emptyTitle.Text = query.Length > 0 ? "未找到曲目" : section switch {
            Section.Playlists => selectedList == null ? "创建第一张歌单" : "歌单中还没有歌曲",
            Section.Favorites => "收藏喜欢的音乐", Section.Recent => "还没有播放记录",
            _ => "添加第一首歌"
        };
        message.Visibility = shown.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        noTracks.Text = query.Length > 0 ? "没有匹配的曲目" : section switch {
            Section.Playlists when selectedList == null => "新建歌单后，即可从曲目菜单添加歌曲。",
            Section.Recent => Library.RememberHistory ? "播放过的曲目会显示在这里。" : "已暂停记录，可在音乐设置中重新开启。",
            Section.Favorites => "点击曲目旁的心形图标即可收藏。",
            Section.Neuro or Section.Evil or Section.Duet or Section.Originals => "在这里添加音乐，或在本地音乐中为曲目标记分类。",
            _ => "添加本地歌曲，或把文件放进 PCL\\Musics 后刷新。"
        };
        RenderTitle();
    }

    internal async void Play(string? path)
    {
        if (path == null || !open || selecting) return;
        selecting = true;
        int revision = ++selectionRevision;
        all.IsEnabled = false;
        var selection = shown;
        Func<bool>? commit = null;
        string? failure = null;
        try {
            commit = await System.Threading.Tasks.Task.Run(() => ModMusic.MusicPrepareQueue(selection, path)).ConfigureAwait(false);
        } catch (Exception error) { failure = error.Message; }
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() => {
            if (revision != selectionRevision) return;
            try {
                if (!open || !ReferenceEquals(selection, shown)) return;
                if (failure != null) ModMain.Hint("读取曲库失败，" + failure, ModMain.HintType.Red);
                else if (commit?.Invoke() != true) ModMain.Hint("找不到该音频，请刷新曲库。", ModMain.HintType.Red);
            } catch (Exception error) { ModMain.Hint("开始播放失败，" + error.Message, ModMain.HintType.Red); }
            finally { selecting = false; all.IsEnabled = open && shown.Length > 0; }
        });
    }

    private void PlayAll()
    {
        if (ShowCatalog) PlayCatalogAll();
        else Play(shown.FirstOrDefault());
    }

    private void Import()
    {
        var dialog = new OpenFileDialog {
            Title = "添加本地音乐", Multiselect = true, CheckFileExists = true,
            Filter = "音频文件|*.mp3;*.ogg;*.oga;*.wav;*.aac;*.m4a;*.flac;*.wma;*.opus;*.aif;*.aiff|所有文件|*.*"
        };
        if (dialog.ShowDialog(owner) != true) return;
        NeuroSinger? singer = section switch {
            Section.Neuro => NeuroSinger.Neuro, Section.Evil => NeuroSinger.Evil, Section.Duet => NeuroSinger.Duet, _ => null
        };
        int count = Library.Import(dialog.FileNames, singer, section == Section.Originals,
            section == Section.Playlists ? selectedList : null);
        if (count == 0) ModMain.Hint("未找到支持的本地音频。", ModMain.HintType.Red);
        else {
            if (section is Section.Favorites or Section.Recent || section == Section.Playlists && selectedList == null)
                owner.PageChange(FormMain.PageType.Music, (Sub)Section.Local);
            search.Text = "";
            ModMain.Hint($"已添加 {count} 首，原文件保留在原处。");
        }
    }

    private GlassActionMenu Menu(FrameworkElement button) => new(button, !ModTheme.IsDarkTheme) {
        Placement = PlacementMode.Bottom, CanActivateOwner = () => open && button.IsVisible
    };

    private void PickPlaylist()
    {
        var popup = Menu(playlist);
        foreach (var name in Library.Playlists) popup.AddCommand(name, () => { selectedList = name; Reload(); }, check: name == selectedList);
        popup.AddCommand("＋ 新建歌单", () => CreatePlaylist(null));
        popup.Show();
    }

    private void CreatePlaylist(string? file)
    {
        string? name = ModMain.MyMsgBoxInput("新建歌单", "歌单名称", "");
        if (name == null) return;
        name = name.Trim();
        var previous = selectedList;
        if (section == Section.Playlists) selectedList = name;
        if (!Library.Rename(null, name)) { selectedList = previous; ModMain.Hint("请输入 1 到 60 字且未使用的歌单名称。"); return; }
        if (file != null) Library.ToggleInPlaylist(name, file);
    }

    private void EditPlaylist()
    {
        if (selectedList is not { } name) { CreatePlaylist(null); return; }
        var popup = Menu(edit);
        popup.AddCommand("重命名", () => {
            var next = ModMain.MyMsgBoxInput("重命名歌单", "歌单名称", name)?.Trim();
            if (next == null || next == name) return;
            selectedList = next;
            if (!Library.Rename(name, next)) { selectedList = name; ModMain.Hint("歌单名称无效或已存在。"); }
        });
        popup.AddCommand("删除歌单", () => {
            if (ModMain.MyMsgBox($"删除「{name}」？本地音频会保留。", "删除歌单", "删除", "取消", IsWarn:true) == 1)
                Library.Delete(name);
        });
        popup.Show();
    }

    private static readonly string[] SortNames = ["默认顺序", "曲名升序", "曲名降序", "歌手分类"];
    private string SortLabel() => SortNames[(int)Library.Sort];
    private bool rescanning;
    private async void Rescan()
    {
        if (rescanning) return;
        rescanning = true;
        try {
            NeuroMusicMedia.Trim();
            await Task.Run(ModMusic.MusicRescanLibrary);
            ResetDownloadScan();
            if (!open || Dispatcher.HasShutdownStarted) return;
            Reload();
            await DownloadedFiles();
            if (open) ModMain.Hint("曲库已刷新。");
        } catch (Exception error) { ModMain.Hint("刷新曲库失败，" + error.Message, ModMain.HintType.Red); }
        finally { rescanning = false; }
    }

    internal void SongMenu(FrameworkElement button, string path)
    {
        var popup = Menu(button);
        popup.AddCommand("添加到歌单…", () => {
            var choices = Menu(button);
            foreach (var name in Library.Playlists)
                choices.AddCommand(name, () => Library.ToggleInPlaylist(name, path), check: Library.InPlaylist(name, path));
            choices.AddCommand("＋ 新建歌单并添加", () => CreatePlaylist(path));
            choices.Show();
        });
        if (section == Section.Playlists && selectedList != null) {
            var name = selectedList;
            popup.AddCommand("上移", () => Library.Move(name, path, -1));
            popup.AddCommand("下移", () => Library.Move(name, path, 1));
            popup.AddCommand("从此歌单移除", () => Library.ToggleInPlaylist(name, path));
        }
        popup.AddSeparator();
        foreach (var singer in Enum.GetValues<NeuroSinger>())
            popup.AddCommand(NeuroMusicLibrary.Name(singer), () => Library.Tag(path, singer), check: Library.Singer(path) == singer);
        popup.AddCommand("原创曲", () => Library.ToggleOriginal(path), check: Library.Original(path));
        if (Library.Imported(path)) {
            popup.AddSeparator();
            popup.AddCommand("从曲库移除引用，保留文件", () => Library.RemoveImport(path));
        }
        popup.Show();
    }
}
