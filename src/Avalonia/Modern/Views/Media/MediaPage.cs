// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class MediaPage : WorkspacePage, IDisposable
{
    internal MediaPage(WorkspacePages pages) : base(pages) { }

    private readonly MusicQueue music = new();
    private MediaMusic? audio;
    internal void PausePreviewAudio()
    {
        if (audio?.Playing == true) audio.Pause(true);
    }
    private Action? updatePlayer, openPlayer;
    private event Action? MusicChanged;
    private int musicRevision;
    private bool mediaClosed;
    private Action? detach;

    public void Dispose()
    {
        if (mediaClosed) return;
        mediaClosed = true;
        detach?.Invoke();
        detach = null;
        MusicChanged = null;
        updatePlayer = openPlayer = null;
        audio = null;
    }

    private static readonly string[] MusicModes = ["顺序播放", "随机播放", "单曲循环"];
    private const string PlayGlyph = "F1 M6,3 L21,12 6,21 Z";
    private const string PauseGlyph = "F1 M5,3 H10 V21 H5 Z M15,3 H20 V21 H15 Z";
    private const string NoteGlyph = "M8,17 V5 L20,2 V14 M8,17 A3,3 0 1 1 2,17 A3,3 0 0 1 8,17 M20,14 A3,3 0 1 1 14,14 A3,3 0 0 1 20,14";
    private static readonly string[] MusicModeIcons =
    [
        "M3,5 H16 M3,12 H21 M16,7 L21,12 L16,17 M3,19 H12",
        "M4,7 H7 C11,7 13,17 17,17 H20 M17,14 L20,17 L17,20 M4,17 H7 C8.5,17 9.6,15.6 10.6,14 M13.4,10 C14.4,8.4 15.5,7 17,7 H20 M17,4 L20,7 L17,10",
        "M3,11 V9 Q3,5 7,5 H19 M16,2 L19,5 L16,8 M21,13 V15 Q21,19 17,19 H5 M8,16 L5,19 L8,22 M10,10 L12,8.5 V15.5"
    ];

    // GlassMusicCapsule's 40 DIP progress disc. Share the same progress clock
    // with the compact button and avoid a second timer or per-frame layout.
    private sealed class ProgressDisc : Control
    {
        private double fraction;
        private StreamGeometry? arc;

        public ProgressDisc()
        {
            Width = Height = 40;
            IsHitTestVisible = false;
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }

        public void Set(double progress)
        {
            if (Math.Abs(fraction - progress) < .0005 && (progress != 0 || fraction == 0)) return;
            fraction = progress;
            arc = null;
            if (progress > .001)
            {
                double angle = Math.Min(.9999, progress) * Math.Tau;
                arc = new StreamGeometry();
                using var path = arc.Open();
                path.BeginFigure(new(20, 1.1), false);
                path.ArcTo(new Point(20 + 18.9 * Math.Sin(angle), 20 - 18.9 * Math.Cos(angle)),
                    new Size(18.9, 18.9), 0, angle > Math.PI, SweepDirection.Clockwise, true);
                path.EndFigure(false);
            }
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var pen = new Pen(this.FindResource("Ink") as IBrush ?? Brushes.Gray, 2.2, lineCap: PenLineCap.Round);
            using (context.PushOpacity(.2)) context.DrawEllipse(null, pen, new(20, 20), 18.9, 18.9);
            if (arc != null) context.DrawGeometry(null, pen, arc);
        }
    }

    private StackPanel? floatingTools;

    // This column sits outside the 920 DIP document. It must never remeasure a page,
    // move the heading, or intercept clicks in the instance list or its selection dock.
    internal void AttachFloatingTools(StackPanel stack, Workbench model)
    {
        floatingTools = stack;
        GlassPanel Tool(string path, string name, Action invoke, Control? overlay = null)
        {
            var button = Symbol(path, PCLCS.LauncherText.Get(name), invoke);
            button.Width = button.Height = 46;
            button.CornerRadius = new(23);
            button.Padding = default;
            if (button.Content is Control icon) icon.Width = icon.Height = 21;
            var layers = new Grid { Children = { button } };
            if (overlay != null) layers.Children.Add(overlay);
            var surface = new GlassPanel { Child = layers, CornerRadius = new(23), IsVisible = false };
            stack.Children.Add(surface);
            return surface;
        }
        backToTop = Tool("M4,3 H20 M5,14 L12,7 19,14 M12,8 V21", "返回顶部", () => scrollHome?.Invoke());
        backToTop.Classes.Add("workspaceScrollHome");
        var ring = new ProgressDisc { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var tasks = Tool(Icon(Route.Tasks), "任务管理", () => model.TasksCommand.Execute(null), ring);
        var taskButton = (Button)((Grid)tasks.Child!).Children[0];
        var hint = new TextBlock { MaxWidth = 260, TextWrapping = TextWrapping.Wrap };
        ToolTip.SetTip(taskButton, hint);
        void Progress()
        {
            tasks.IsVisible = model.ShowTaskButton;
            if (!tasks.IsVisible) return;
            ring.Set(model.Indeterminate ? 0 : Math.Clamp(model.Percent / 100, 0, 1));
            hint.Text = model.Indeterminate ? model.JobTitle : $"{model.JobTitle} · {model.Percent:0}%";
        }
        void TaskVisibility(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(model.ShowTaskButton)) Progress();
        }
        model.JobProgressChanged += Progress;
        model.PropertyChanged += TaskVisibility;
        detach += () =>
        {
            model.JobProgressChanged -= Progress;
            model.PropertyChanged -= TaskVisibility;
        };
        Progress();
    }

    internal void AttachMedia(MainWindow window, Workbench model)
    {
        var player = audio = new MediaMusic(action => Dispatcher.UIThread.Post(() => { if (!mediaClosed) action(); }),
            () => PlayTrack(music.Next(automatic: true)), error => { model.Notify(error); updatePlayer?.Invoke(); }, model.Services.Audio);
        player.Volume = model.Data.MusicVolume;
        model.Data.MusicFiles ??= [];
        if (!Enum.IsDefined(model.Data.MusicMode)) model.Data.MusicMode = MusicOrder.Sequential;
        if (!Enum.IsDefined(model.Data.MusicPolicy)) model.Data.MusicPolicy = MusicGamePolicy.Keep;
        var spectrum = new MediaVisualizer(player) { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, Height = 118 };
        window.WallpaperStage.Children.Insert(1, spectrum);
        var title = SingleLine("", 13, true);
        var place = SingleLine("", 11);
        var time = SingleLine("", 10.5);
        var length = SingleLine("", 10.5);
        foreach (var label in new[] { time, length, place }) label.Classes.Add("muted");
        length.TextAlignment = TextAlignment.Right;
        var position = new Slider { Minimum = 0, Maximum = 1, Height = 20, MinHeight = 0,
            SmallChange = .01, LargeChange = .1, IsSnapToTickEnabled = false };
        position.Classes.Add("compact");
        AutomationProperties.SetName(position, "播放进度");
        bool syncing = false, expanded = false, listing = false, seeking = false, homeMinimised = false;
        string? seekTrack = null;
        position.AddHandler(Control.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(position).Properties.IsLeftButtonPressed) return;
            seeking = true;
            seekTrack = music.Current;
        }, RoutingStrategies.Tunnel, true);
        void CommitSeek()
        {
            if (!seeking) return;
            seeking = false;
            if (seekTrack == music.Current) player.Seek(position.Value);
        }
        position.AddHandler(Control.PointerReleasedEvent, (_, _) => CommitSeek(), RoutingStrategies.Bubble, true);
        position.PointerCaptureLost += (_, _) => CommitSeek();
        static string Format(TimeSpan value) => value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes}:{value.Seconds:00}";
        position.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            if (seeking) time.Text = Format(TimeSpan.FromTicks((long)(player.Duration.Ticks * position.Value)));
            else player.Seek(position.Value);
        };
        var tracks = new ListBox
        {
            MaxHeight = 220, Background = Brushes.Transparent, BorderThickness = default,
            ItemTemplate = new FuncDataTemplate<string>((path, _) =>
            {
                if (path == null) return null;
                var text = SingleLine(Path.GetFileNameWithoutExtension(path) ?? "", 13);
                ToolTip.SetTip(text, path);
                return text;
            })
        };
        tracks.SelectionChanged += (_, _) =>
        {
            if (syncing || tracks.SelectedItem is not string track) return;
            PlayTrack(music.Select(track));
        };
        var volume = VolumeSlider();
        volume.Height = 20;
        volume.Classes.Add("compact");
        var speaker = Glyph("M5,9.5 H8 L12,6 V18 L8,14.5 H5 Z M15.5,9 C16.5,10 16.5,14 15.5,15 M18,7 C20.3,9.3 20.3,14.7 18,17");
        var listTitle = SingleLine("播放列表", 12, true);
        var add = Symbol("M12,4 V20 M4,12 H20", "添加音乐", () => _ = Guard(AddMusic));
        add.Width = add.Height = 26;
        var list = Stack(Pair(listTitle, add), Leading(speaker, volume, 6), tracks);
        list.Spacing = 6;
        var playlist = new GlassPanel { Child = list, Padding = new Thickness(12), CornerRadius = new(15), IsVisible = false };
        playlist.RenderTransformOrigin = new(1, 1, RelativeUnit.Relative);
        var listPose = new Pose(playlist);
        listPose.Apply(0, 14, .92);
        var listMotion = new Motion(playlist, 0, .44, .8, t =>
        {
            listPose.Apply(t, 14 * (1 - Motion.Unit(t)), .92 + .08 * Math.Clamp(t, 0, 1.1));
            playlist.IsHitTestVisible = listing && t > .5;
            if (t < .01 && !listing) playlist.IsVisible = false;
        });

        var play = Symbol(PlayGlyph, "播放", () =>
        {
            if (player.Loaded) player.Pause(player.Playing);
            else PlayTrack(music.Current ?? music.Next());
            updatePlayer?.Invoke();
        });
        var previous = Symbol("F1 M4,4 H7 V20 H4 Z M20,4 V20 L8,12 Z", "上一首", () =>
        {
            if (player.Position.TotalSeconds > 3) player.Seek(0);
            else PlayTrack(music.Previous());
        });
        var next = Symbol("F1 M17,4 H20 V20 H17 Z M4,4 L16,12 4,20 Z", "下一首", () => PlayTrack(music.Next()));
        void ToggleList()
        {
            listing = !listing;
            updatePlayer?.Invoke();
            if (listing && music.Current != null) tracks.ScrollIntoView(music.Current);
        }
        var toggleList = Symbol("M5,7 H19 M5,12 H19 M5,17 H13", "播放列表", ToggleList);
        var collapse = Symbol("M3,6 L12,15 21,6", "收起播放器", () =>
        {
            expanded = listing = false;
            if (model.IsHome && !model.Living) homeMinimised = true;
            updatePlayer?.Invoke();
        });
        var mode = Symbol(MusicModeIcons[0], "播放模式", () => ChangeOrder((MusicOrder)(((int)music.Order + 1) % 3)));
        var actions = new Grid { ColumnDefinitions = new("*,*,*,*,*,*") };
        foreach (var button in new[] { mode, previous, play, next, toggleList, collapse })
        {
            button.Width = button.Height = 32;
            button.CornerRadius = new(16);
            button.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(button, actions.Children.Count);
            actions.Children.Add(button);
        }
        play.Bind(Button.BackgroundProperty, new DynamicResourceExtension("GlassSelected"));
        var headerRing = new ProgressDisc();
        var disc = Symbol(NoteGlyph, "选择曲目", ToggleList);
        disc.Width = disc.Height = 32;
        disc.CornerRadius = new(16);
        disc.Bind(Button.BackgroundProperty, new DynamicResourceExtension("GlassSelected"));
        var names = Stack(title, place);
        names.Spacing = 2;
        var header = Leading(new Grid { Children = { disc, headerRing } }, names, 10);
        var timeline = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 6 };
        time.MinWidth = length.MinWidth = 30;
        Grid.SetColumn(position, 1);
        Grid.SetColumn(length, 2);
        timeline.Children.AddRange([time, position, length]);
        var controls = Stack(header, timeline, actions);
        controls.Spacing = 4;
        var bar = new GlassPanel { Child = controls, Padding = new(14, 10), CornerRadius = new(17) };
        var panel = Stack(playlist, bar);
        panel.Width = 280;
        panel.Spacing = 8;
        var launch = Symbol(NoteGlyph, "展开播放器", () => openPlayer?.Invoke());
        launch.RightTapped += (_, e) => { PlayTrack(music.Next()); e.Handled = true; };
        launch.Width = launch.Height = 44;
        launch.CornerRadius = new(22);
        var progress = new ProgressDisc();
        var compact = new GlassPanel { CornerRadius = new(22), Child = new Grid { Children = { launch, progress } } };
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            IsVisible = false, Children = { panel, compact } };
        window.WallpaperStage.Children.Add(host);
        void AlignTools()
        {
            if (floatingTools == null) return;
            double lift = host.IsVisible ? host.Margin.Bottom + host.Bounds.Height + 12 : 50;
            floatingTools.Margin = new Thickness(0, 0, 14, lift);
        }
        host.SizeChanged += (_, _) => AlignTools();
        host.RenderTransformOrigin = new(1, 1, RelativeUnit.Relative);
        var pose = new Pose(host);
        var motion = new Motion(host, 0, .42, .78, t => pose.Apply(t, (1 - t) * 9, .86 + t * .14));
        bool? wasPlaying = null;
        MusicOrder? shownMode = null;
        bool listOpen = false;
        string? shownTrack = null;
        IReadOnlyList<string>? shownTracks = null;
        int shownIndex = -1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        timer.Tick += (_, _) => UpdateProgress();
        player.PositionChanged += UpdateProgress;

        void UpdateProgress()
        {
            if (mediaClosed || !host.IsEffectivelyVisible || !window.IsVisible || window.WindowState == WindowState.Minimized) return;
            var duration = player.Duration;
            var elapsed = player.Position;
            syncing = true;
            try
            {
                var fraction = duration.Ticks <= 0 ? 0 : Math.Clamp((double)elapsed.Ticks / duration.Ticks, 0, 1);
                if (!expanded) { progress.Set(fraction); return; }
                headerRing.Set(fraction);
                position.IsEnabled = duration.Ticks > 0;
                if (!seeking)
                {
                    position.Value = fraction;
                    time.Text = Format(elapsed);
                }
                length.Text = Format(duration);
            }
            finally { syncing = false; }
        }

        void Update()
        {
            if (mediaClosed) return;
            bool visible = !PCLCS.LauncherActivity.For(window).Sleeping && window.IsVisible &&
                window.WindowState != WindowState.Minimized && host.IsAttachedToVisualTree();
            bool animate = !host.IsVisible || panel.IsVisible != expanded;
            host.IsVisible = audio?.Available == true && music.Tracks.Count != 0;
            const double bottom = 50;
            host.Margin = new(0, 0, 15, bottom);
            AlignTools();
            tracks.MaxHeight = Math.Clamp(window.ClientSize.Height - bottom - 295, 80, 220);
            panel.IsVisible = expanded;
            compact.IsVisible = !expanded;
            if (!expanded || !host.IsVisible) listing = false;
            if (listing != listOpen)
            {
                listOpen = listing;
                if (listing) playlist.IsVisible = true;
                playlist.IsHitTestVisible = false;
                listMotion.To(listing ? 1 : 0, !visible || !model.Data.Motion || !expanded || !host.IsVisible);
            }
            if (animate && host.IsVisible)
            {
                motion.To(0, true);
                motion.To(1, !visible || !model.Data.Motion);
            }
            if (visible && host.IsVisible && player.Playing) timer.Start();
            else timer.Stop();
            spectrum.Update(model, visible && player.Playing && model.IsHome && !model.Living);
            if (music.Tracks.Count == 0 && shownTracks != null)
            {
                shownTracks = null;
                shownTrack = null;
                seekTrack = null;
                seeking = false;
                tracks.ItemsSource = null;
                title.Text = "";
                ToolTip.SetTip(title, null);
            }
            if (!host.IsVisible) return;
            if (wasPlaying != player.Playing)
            {
                var icon = Glyph(player.Playing ? PauseGlyph : PlayGlyph);
                icon.Margin = default;
                play.Content = icon;
                string hint = player.Playing ? "暂停" : "播放";
                ToolTip.SetTip(play, hint);
                AutomationProperties.SetName(play, hint);
                var mark = Glyph(player.Playing ? NoteGlyph : PlayGlyph);
                mark.Margin = default;
                launch.Content = mark;
                wasPlaying = player.Playing;
            }
            if (shownTracks != music.Tracks || shownTrack != music.Current)
            {
                if (seekTrack != music.Current) seeking = false;
                shownTracks = music.Tracks;
                shownTrack = music.Current;
                shownIndex = shownTrack == null ? -1 : shownTracks.TakeWhile(p => !MusicLibrary.Paths.Equals(p, shownTrack)).Count();
                title.Text = Path.GetFileNameWithoutExtension(shownTrack ?? shownTracks[0]);
                ToolTip.SetTip(title, shownTrack ?? shownTracks[0]);
                listTitle.Text = $"播放列表 · 共 {shownTracks.Count} 首";
                if (!listing) tracks.ItemsSource = null;
            }
            place.Text = (player.Playing ? "正在播放" : player.Loaded ? "已暂停" : "待播放") +
                (shownIndex < 0 ? $" · 共 {music.Tracks.Count} 首" : $" · 第 {shownIndex + 1} / {music.Tracks.Count} 首");
            if (shownMode != music.Order)
            {
                shownMode = music.Order;
                int index = (int)music.Order;
                var hint = $"{MusicModes[index]}，点击切换到{MusicModes[(index + 1) % 3]}";
                var mark = Glyph(MusicModeIcons[index]);
                mark.Margin = default;
                mode.Content = mark;
                ToolTip.SetTip(mode, hint);
                AutomationProperties.SetName(mode, hint);
            }
            syncing = true;
            try
            {
                if (listing)
                {
                    tracks.ItemsSource = music.Tracks;
                    tracks.SelectedItem = music.Current;
                }
            }
            finally { syncing = false; }
            UpdateProgress();
        }

        updatePlayer = Update;
        host.DetachedFromVisualTree += (_, _) => { timer.Stop(); spectrum.Stop(); };
        host.AttachedToVisualTree += (_, _) => Update();
        openPlayer = () =>
        {
            if (model.IsHome && !model.Living) homeMinimised = false;
            expanded = true;
            Update();
        };
        void Resize(object? sender, SizeChangedEventArgs e)
        {
            if (listing) tracks.MaxHeight = Math.Clamp(window.ClientSize.Height - host.Margin.Bottom - 295, 80, 220);
        }
        void PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!expanded || e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Contains(host)) return;
            listing = false;
            if (!model.IsHome || model.Living) expanded = false;
            Update();
        }
        void KeyDown(object? sender, KeyEventArgs e)
        {
            if (!expanded || e.Key != Key.Escape || !host.IsVisible || (!listing && model.IsHome)) return;
            if (listing) listing = false;
            else expanded = false;
            e.Handled = true;
            Update();
        }
        void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (mediaClosed) return;
            switch (e.PropertyName)
            {
                case nameof(model.Page):
                case nameof(model.Living):
                    expanded = model.IsHome && !model.Living && !homeMinimised;
                    listing = false;
                    break;
                case nameof(model.ProcessActive):
                    if (audio?.Available == true && model.Data.MusicPolicy != MusicGamePolicy.Keep)
                    {
                        bool playNow = model.ProcessActive == (model.Data.MusicPolicy == MusicGamePolicy.PlayInGame);
                        if (playNow && !player.Loaded) PlayTrack(music.Current ?? music.Next());
                        else player.Pause(!playNow);
                    }
                    break;
                case nameof(model.ShowTaskButton): break;
                default: return;
            }
            Update();
        }
        void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty) Update();
        }
        void PageChanged()
        {
            player.Volume = model.Data.MusicVolume;
            if (music.Order != model.Data.MusicMode) music.SetOrder(model.Data.MusicMode);
            MusicChanged?.Invoke();
            Update();
        }
        window.SizeChanged += Resize;
        window.AddHandler(Control.PointerPressedEvent, PointerPressed, RoutingStrategies.Tunnel, true);
        window.AddHandler(Control.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel);
        model.PropertyChanged += ModelChanged;
        window.PropertyChanged += WindowChanged;
        model.PageUpdated += PageChanged;
        var activity = PCLCS.LauncherActivity.For(window);
        activity.Changed += Activity;
        void Activity(bool _) => Update();
        window.Opened += InitialScan;
        void InitialScan(object? sender, EventArgs e)
        {
            window.Opened -= InitialScan;
            expanded = model.IsHome && !model.Living;
            _ = Guard(() => ScanMusic(true));
        }
        detach += () =>
        {
            window.SizeChanged -= Resize;
            window.RemoveHandler(Control.PointerPressedEvent, PointerPressed);
            window.RemoveHandler(Control.KeyDownEvent, KeyDown);
            model.PropertyChanged -= ModelChanged;
            window.PropertyChanged -= WindowChanged;
            model.PageUpdated -= PageChanged;
            window.Opened -= InitialScan;
            activity.Changed -= Activity;
            window.WallpaperStage.Children.Remove(host);
            window.WallpaperStage.Children.Remove(spectrum);
            timer.Stop();
            player.PositionChanged -= UpdateProgress;
            spectrum.Stop();
            player.Dispose();
        };
    }

    private void PlayTrack(string? path)
    {
        if (path == null || mediaClosed || audio == null) return;
        if (audio?.Available == true) audio.Play(path);
        else MediaMusic.OpenExternal(vm.Services.Files, path);
        updatePlayer?.Invoke();
    }

    private void ChangeOrder(MusicOrder value)
    {
        music.SetOrder(Data.MusicMode = value);
        vm.Save();
        MusicChanged?.Invoke();
        updatePlayer?.Invoke();
    }

    private async Task ScanMusic(bool first = false)
    {
        int revision = ++musicRevision;
        var files = Data.MusicFiles.ToArray();
        var folder = Data.IncludeMusicFolder ? MusicLibrary.Folder : null;
        var token = vm.Lifetime.Token;
        var found = await Task.Run(() => MusicLibrary.Scan(folder, files, token), token);
        if (mediaClosed || revision != musicRevision || token.IsCancellationRequested) return;
        music.Replace(found, Data.MusicMode);
        if (music.Current == null) audio?.Stop();
        if (first && Data.MusicAuto && audio?.Available == true &&
            !(vm.ProcessActive && Data.MusicPolicy == MusicGamePolicy.PauseInGame)) PlayTrack(music.Next());
        MusicChanged?.Invoke();
        updatePlayer?.Invoke();
    }

    private async Task AddMusic()
    {
        var page = Token;
        var picked = await TopLevel.GetTopLevel(deck)!.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "添加本地音乐", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("音频文件")
                { Patterns = MusicLibrary.Extensions.Select(ext => "*" + ext).ToArray() }]
        });
        if (mediaClosed || page.IsCancellationRequested || picked.Count == 0) return;
        var files = picked.Select(file => file.TryGetLocalPath()).OfType<string>().Where(MusicLibrary.IsTrack).ToArray();
        if (files.Length == 0) { vm.Notify("请选择受支持的本地音频文件。"); return; }
        Data.MusicFiles = Data.MusicFiles.Concat(files).Distinct(MusicLibrary.Paths).ToList();
        vm.Save();
        await ScanMusic();
        if (!page.IsCancellationRequested && audio?.Available == true) openPlayer?.Invoke();
    }

    private Slider VolumeSlider(CancellationToken page = default)
    {
        var volume = new Slider { Minimum = 0, Maximum = 1000, Value = Data.MusicVolume, SmallChange = 10, LargeChange = 50 };
        AutomationProperties.SetName(volume, "音乐音量");
        void ShowVolume() => ToolTip.SetTip(volume, $"音量 {volume.Value / 10:0.#}%");
        void Sync() { if (!page.IsCancellationRequested) volume.Value = Data.MusicVolume; }
        ShowVolume();
        volume.AttachedToVisualTree += (_, _) => { Sync(); MusicChanged += Sync; };
        volume.DetachedFromVisualTree += (_, _) => MusicChanged -= Sync;
        volume.ValueChanged += (_, _) =>
        {
            ShowVolume();
            if (Data.MusicVolume == (int)volume.Value || audio == null) return;
            audio.Volume = Data.MusicVolume = (int)volume.Value;
            MusicChanged?.Invoke();
        };
        volume.PointerCaptureLost += (_, _) => vm.Save();
        volume.LostFocus += (_, _) => vm.Save();
        return volume;
    }

    internal Control MusicSettings()
    {
        var page = Token;
        var count = Hint("");
        var open = Btn("展开播放器", () => openPlayer?.Invoke());
        var clear = AsyncBtn("清空列表", async () =>
        {
            if (!await vm.Confirm("清空音乐列表", "将停止播放并移除列表记录，原始文件会保留。刷新后可重新读取音乐文件夹。")) return;
            if (page.IsCancellationRequested) return;
            Data.MusicFiles.Clear();
            Data.IncludeMusicFolder = false;
            vm.Save();
            await ScanMusic();
        });
        var actions = new WrapPanel();
        foreach (var item in new[] { AsyncBtn("添加音乐", AddMusic), Btn("打开文件夹", () => Open(MusicLibrary.Folder)),
            AsyncBtn("刷新列表", async () => { Data.IncludeMusicFolder = true; vm.Save(); await ScanMusic(); }), open, clear })
        {
            item.Margin = new(0, 0, 6, 4);
            actions.Children.Add(item);
        }
        var mode = Choice(MusicModes, (int)Data.MusicMode, i => { if (i != (int)Data.MusicMode) ChangeOrder((MusicOrder)i); });
        var system = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        IReadOnlyList<string>? shown = null;
        var external = Pair(system, Btn("系统播放器打开", () =>
        {
            if (system.SelectedIndex >= 0 && system.SelectedIndex < music.Tracks.Count)
                MediaMusic.OpenExternal(vm.Services.Files, music.Tracks[system.SelectedIndex]);
        }));
        void RefreshControls()
        {
            if (page.IsCancellationRequested) return;
            int n = music.Tracks.Count;
            count.Text = $"共 {n} 首 · 可直接添加本地音乐，也可将文件放入音乐文件夹。";
            open.IsVisible = n > 0 && audio?.Available == true;
            clear.IsVisible = n > 0;
            mode.SelectedIndex = (int)Data.MusicMode;
            external.IsVisible = n > 0;
            if (shown != music.Tracks)
            {
                shown = music.Tracks;
                system.ItemsSource = music.Tracks.Select(Path.GetFileName).ToArray();
                system.SelectedIndex = n > 0 ? 0 : -1;
            }
        }
        count.AttachedToVisualTree += (_, _) => { RefreshControls(); MusicChanged += RefreshControls; };
        count.DetachedFromVisualTree += (_, _) => MusicChanged -= RefreshControls;
        RefreshControls();
        var library = Stack(count, actions, external);
        library.Margin = new(0, 12);
        if (audio?.Available != true)
            return SectionBox("背景音乐", Hint("没有可用的内置音频输出。可以管理曲目并交给系统播放器打开。"), library);
        if (vm.Services.Audio?.Formats is { } formats) library.Children.Add(Hint(formats));
        var visual = Toggle("音频可视化", Data.VisualMode != 2 && Data.MusicVisualizer,
            value => { Data.MusicVisualizer = value; updatePlayer?.Invoke(); });
        visual.IsEnabled = Data.VisualMode != 2;
        var style = Choice(["柱状", "线式"], Data.MusicLineStyle ? 1 : 0,
            value => { Data.MusicLineStyle = value == 1; updatePlayer?.Invoke(); });
        var color = MusicColorSettings();
        color.IsVisible = visual.IsChecked == true;
        style.IsEnabled = visual.IsChecked == true;
        visual.IsCheckedChanged += (_, _) => color.IsVisible = style.IsEnabled = visual.IsChecked == true;
        return SectionBox("背景音乐", library,
            Setting("音量", "仅调整启动器内的音乐音量。", VolumeSlider(page)),
            Setting("播放顺序", "单曲循环时也可以手动切歌。", mode),
            Setting("随启动器自动播放", "打开启动器时开始播放。", Toggle("随启动器自动播放", Data.MusicAuto, v => Data.MusicAuto = v)),
            Setting("游戏启动与退出", "游戏运行期间背景音乐的行为。",
                Choice(["保持播放状态", "启动后播放，退出后暂停", "启动后暂停，退出后播放"], (int)Data.MusicPolicy, i => Data.MusicPolicy = (MusicGamePolicy)i)),
            Setting("音频可视化", visual.IsEnabled ? "播放时在主页显示随音乐跳动的波形。" : "性能模式已开启，音频可视化不可用。", visual),
            Setting("可视化样式", "选择波形的绘制方式。", style), color);
    }

    private Control MusicColorSettings()
    {
        var scene = Wallpaper.Scene(vm);
        var palette = new WrapPanel();
        var editor = Edit("#RRGGBB");
        editor.MaxLength = 7;
        editor.Width = 108;
        AutomationProperties.SetName(editor, "可视化自定义颜色");
        var sample = new Border { Width = 28, Height = 28, CornerRadius = new(7) };
        bool custom = WallpaperPalette.Parse(Data.MusicVisualizerColor, out var initial);
        var draft = custom ? initial : scene?.Palette.Colors.FirstOrDefault() is { A: > 0 } seed ? seed : Color.Parse("#4586CC");
        var mode = Combo(["跟随壁纸", "主题原色", "指定颜色"]);
        mode.SelectedIndex = custom ? 2 : Data.MusicVisualizerColor == "default" ? 1 : 0;
        void Apply()
        {
            Data.MusicVisualizerColor = mode.SelectedIndex switch
            {
                1 => "default", 2 => WallpaperPalette.Hex(draft), _ => "wallpaper"
            };
            vm.Save();
            updatePlayer?.Invoke();
        }
        var save = Btn("应用颜色", () =>
        {
            if (WallpaperPalette.Parse(editor.Text, out draft)) Apply();
        });
        void Pick(Color color)
        {
            draft = color;
            editor.Text = WallpaperPalette.Hex(color);
            sample.Background = new SolidColorBrush(color);
            save.IsEnabled = true;
        }
        Pick(draft);
        editor.TextChanged += (_, _) =>
        {
            save.IsEnabled = WallpaperPalette.Parse(editor.Text, out var value);
            if (save.IsEnabled) sample.Background = new SolidColorBrush(value);
        };
        void Rebuild()
        {
            palette.Children.Clear();
            string[] presets = ["#EE6472", "#F39056", "#EDBE4D", "#56AD78", "#21AAA1", "#4586CC", "#756BE3", "#C369C2"];
            var colors = (scene?.Palette.Colors ?? []).Select(WallpaperPalette.Hex)
                .Concat(Data.SidebarCustomColors ?? []).Concat(presets).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var hex in colors.Take(32))
            {
                if (!WallpaperPalette.Parse(hex, out var color)) continue;
                var button = Btn(hex, () => { Pick(color); Apply(); });
                button.Background = new SolidColorBrush(color);
                button.Content = null;
                button.Width = button.Height = 26;
                button.Padding = default;
                button.Margin = new(0, 0, 6, 5);
                ToolTip.SetTip(button, hex);
                AutomationProperties.SetName(button, "波形颜色 " + hex);
                palette.Children.Add(button);
            }
        }
        var picker = Stack(palette, Row(sample, editor, save));
        picker.Margin = new(0, 0, 0, 12);
        picker.IsVisible = custom;
        mode.SelectionChanged += (_, _) => { picker.IsVisible = mode.SelectedIndex == 2; Apply(); };
        picker.AttachedToVisualTree += (_, _) =>
        {
            if (scene != null) scene.PaletteChanged += Rebuild;
            Rebuild();
        };
        picker.DetachedFromVisualTree += (_, _) => { if (scene != null) scene.PaletteChanged -= Rebuild; };
        return Stack(Setting("可视化颜色", "跟随壁纸取色，使用主题原色，或指定波形颜色。", mode), picker);
    }
}
