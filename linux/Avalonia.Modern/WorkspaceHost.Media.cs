// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private readonly MusicQueue music = new();
    private MediaMusic? audio;
    private Action? updatePlayer, openPlayer;
    private int musicRevision;
    private bool mediaClosed;
    private event Action? MusicChanged;
    private static readonly string[] MusicModes = ["顺序播放", "随机播放", "单曲循环"];
    private const string PlayGlyph = "F1 M6,3 L21,12 6,21 Z";
    private const string PauseGlyph = "F1 M5,3 H10 V21 H5 Z M15,3 H20 V21 H15 Z";
    private const string NoteGlyph = "M8,17 V5 L20,2 V14 M8,17 A3,3 0 1 1 2,17 A3,3 0 0 1 8,17 M20,14 A3,3 0 1 1 14,14 A3,3 0 0 1 20,14";

    internal void AttachMedia(MainWindow window, Workbench model)
    {
        var player = audio = new MediaMusic(action => Dispatcher.UIThread.Post(action),
            () => PlayTrack(music.Next(automatic: true)), error => { model.Notify(error); updatePlayer?.Invoke(); });
        player.Volume = model.Data.MusicVolume;
        model.Data.MusicFiles ??= [];
        if (!Enum.IsDefined(model.Data.MusicMode)) model.Data.MusicMode = MusicOrder.Sequential;
        if (!Enum.IsDefined(model.Data.MusicPolicy)) model.Data.MusicPolicy = MusicGamePolicy.Keep;
        var spectrum = new MediaVisualizer(player) { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, Height = 118 };
        window.WallpaperStage.Children.Insert(1, spectrum);
        var title = SingleLine("", 14, true);
        var time = SingleLine("", 11);
        var position = new Slider { Minimum = 0, Maximum = 1, Height = 20, MinHeight = 0, SmallChange = .01 };
        position.Classes.Add("compact");
        AutomationProperties.SetName(position, "播放进度");
        bool syncing = false, expanded = false, listing = false, seeking = false;
        position.AddHandler(PointerPressedEvent, (_, _) => seeking = true, RoutingStrategies.Tunnel, true);
        position.AddHandler(PointerReleasedEvent, (_, _) => seeking = false, RoutingStrategies.Tunnel, true);
        position.PointerCaptureLost += (_, _) => seeking = false;
        position.ValueChanged += (_, _) => { if (!syncing) player.Seek(position.Value); };
        var tracks = new ListBox
        {
            MaxHeight = 178, Background = Brushes.Transparent, BorderThickness = default,
            ItemTemplate = new FuncDataTemplate<string>((path, _) =>
            {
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
        var list = Stack(Pair(Text("播放列表", 15, true), AsyncBtn("添加音乐", AddMusic)), tracks);
        var playlist = new GlassPanel { Child = list, Padding = new Thickness(12), CornerRadius = new(15), IsVisible = false };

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
        var toggleList = Symbol("M3,5 H21 M3,12 H21 M3,19 H21", "播放列表", () =>
        {
            listing = !listing;
            updatePlayer?.Invoke();
            if (listing && music.Current != null) tracks.ScrollIntoView(music.Current);
        });
        var collapse = Symbol("M3,6 L12,15 21,6", "收起播放器", () =>
        {
            expanded = listing = false;
            updatePlayer?.Invoke();
        });
        var mode = Btn("", () => ChangeOrder((MusicOrder)(((int)music.Order + 1) % 3)));
        mode.FontSize = 12;
        mode.Padding = new(7, 2);
        var volume = VolumeSlider();
        volume.Width = 78;
        volume.Classes.Add("compact");
        var actions = Row(previous, play, next, mode, volume);
        actions.Spacing = 3;
        foreach (var button in new[] { play, previous, next, toggleList, collapse }) button.Width = button.Height = 30;
        var controls = Stack(Pair(Stack(title, time), Row(toggleList, collapse)), position, actions);
        controls.Spacing = 3;
        var bar = new GlassPanel { Child = controls, Padding = new(14, 10), CornerRadius = new(17) };
        var panel = Stack(playlist, bar);
        panel.Width = 320;
        var launch = Symbol(NoteGlyph, "展开播放器", () => openPlayer?.Invoke());
        launch.Width = launch.Height = 44;
        launch.CornerRadius = new(22);
        var progress = new ProgressBar { Minimum = 0, Maximum = 1, Width = 24, Height = 2, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new(0, 0, 0, 5), IsHitTestVisible = false };
        var compact = new GlassPanel { CornerRadius = new(22), Child = new Grid { Children = { launch, progress } } };
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            IsVisible = false, Children = { panel, compact } };
        window.WallpaperStage.Children.Add(host);
        var pose = new Pose(host);
        var motion = new Motion(host, 0, .35, .8, t => pose.Apply(t, (1 - t) * 9, .94 + t * .06));
        bool? wasPlaying = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        timer.Tick += (_, _) => UpdateProgress();
        player.PositionChanged += UpdateProgress;

        void UpdateProgress()
        {
            if (mediaClosed || !host.IsVisible || !window.IsVisible || window.WindowState == WindowState.Minimized) return;
            var duration = player.Duration;
            var elapsed = player.Position;
            syncing = true;
            try
            {
                progress.Value = duration.Ticks <= 0 ? 0 : Math.Clamp((double)elapsed.Ticks / duration.Ticks, 0, 1);
                if (!expanded) return;
                position.IsEnabled = duration.Ticks > 0;
                if (!seeking) position.Value = progress.Value;
                static string Format(TimeSpan value) => $"{(int)value.TotalMinutes}:{value.Seconds:00}";
                time.Text = $"{Format(elapsed)} / {Format(duration)}";
            }
            finally { syncing = false; }
        }

        void Update()
        {
            if (mediaClosed) return;
            bool visible = window.IsVisible && window.WindowState != WindowState.Minimized;
            bool animate = !host.IsVisible || panel.IsVisible != expanded;
            host.IsVisible = MediaMusic.Available && music.Tracks.Count != 0 && !model.LogVisible;
            host.Margin = new(0, 0, 16, model.ShowTaskButton ? 102 : 66);
            panel.IsVisible = expanded;
            compact.IsVisible = !expanded;
            playlist.IsVisible = listing;
            if (animate && host.IsVisible)
            {
                motion.To(0, true);
                motion.To(1, !visible || !model.Data.Motion);
            }
            if (visible && host.IsVisible && player.Playing) timer.Start();
            else timer.Stop();
            spectrum.Update(model, visible && player.Playing && model.IsHome && !model.Living && !model.LogVisible);
            if (!host.IsVisible) return;
            if (wasPlaying != player.Playing)
            {
                var icon = Glyph(player.Playing ? PauseGlyph : PlayGlyph);
                icon.Margin = default;
                play.Content = icon;
                string hint = player.Playing ? "暂停" : "播放";
                ToolTip.SetTip(play, hint);
                AutomationProperties.SetName(play, hint);
                wasPlaying = player.Playing;
            }
            title.Text = Path.GetFileNameWithoutExtension(music.Current ?? music.Tracks[0]);
            ToolTip.SetTip(title, music.Current);
            mode.Content = MusicModes[(int)music.Order];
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
        openPlayer = () => { expanded = true; Update(); };
        window.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!expanded || e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Contains(host)) return;
            listing = false;
            if (!model.IsHome || model.Living) expanded = false;
            Update();
        }, RoutingStrategies.Tunnel, true);
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!expanded || e.Key != Key.Escape || !host.IsVisible || (!listing && model.IsHome)) return;
            if (listing) listing = false;
            else expanded = false;
            e.Handled = true;
            Update();
        }, RoutingStrategies.Tunnel);
        model.PropertyChanged += (_, e) =>
        {
            if (mediaClosed) return;
            switch (e.PropertyName)
            {
                case nameof(model.Page):
                case nameof(model.Living):
                    expanded = model.IsHome && !model.Living;
                    listing = false;
                    break;
                case nameof(model.ProcessActive):
                    if (MediaMusic.Available && model.Data.MusicPolicy != MusicGamePolicy.Keep)
                    {
                        bool playNow = model.ProcessActive == (model.Data.MusicPolicy == MusicGamePolicy.PlayInGame);
                        if (playNow && !player.Loaded) PlayTrack(music.Current ?? music.Next());
                        else player.Pause(!playNow);
                    }
                    break;
                case nameof(model.ShowTaskButton):
                case nameof(model.LogVisible): break;
                default: return;
            }
            Update();
        };
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty) Update();
        };
        model.PageUpdated += () =>
        {
            player.Volume = model.Data.MusicVolume;
            if (music.Order != model.Data.MusicMode) music.SetOrder(model.Data.MusicMode);
            MusicChanged?.Invoke();
            Update();
        };
        window.Opened += InitialScan;
        void InitialScan(object? sender, EventArgs e)
        {
            window.Opened -= InitialScan;
            expanded = model.IsHome && !model.Living;
            _ = Guard(() => ScanMusic(true));
        }
        window.Closed += (_, _) =>
        {
            mediaClosed = true;
            timer.Stop();
            player.PositionChanged -= UpdateProgress;
            spectrum.Stop();
            player.Dispose();
        };
    }

    private void PlayTrack(string? path)
    {
        if (path == null || mediaClosed || audio == null) return;
        if (MediaMusic.Available) audio.Play(path);
        else MediaMusic.OpenExternal(path);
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
        if (first && Data.MusicAuto && MediaMusic.Available &&
            !(vm.ProcessActive && Data.MusicPolicy == MusicGamePolicy.PauseInGame)) PlayTrack(music.Next());
        MusicChanged?.Invoke();
        updatePlayer?.Invoke();
    }

    private async Task AddMusic()
    {
        var picked = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "添加本地音乐", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("音频文件")
                { Patterns = MusicLibrary.Extensions.Select(ext => "*" + ext).ToArray() }]
        });
        if (mediaClosed || picked.Count == 0) return;
        var files = picked.Select(file => file.TryGetLocalPath()).OfType<string>().Where(MusicLibrary.IsTrack).ToArray();
        if (files.Length == 0) { vm.Notify("请选择受支持的本地音频文件。"); return; }
        Data.MusicFiles = Data.MusicFiles.Concat(files).Distinct(MusicLibrary.Paths).ToList();
        vm.Save();
        await ScanMusic();
        if (MediaMusic.Available) openPlayer?.Invoke();
    }

    private Slider VolumeSlider()
    {
        var volume = new Slider { Minimum = 0, Maximum = 1000, Value = Data.MusicVolume, SmallChange = 10, LargeChange = 50 };
        AutomationProperties.SetName(volume, "音乐音量");
        void ShowVolume() => ToolTip.SetTip(volume, $"音量 {volume.Value / 10:0.#}%");
        void Sync() => volume.Value = Data.MusicVolume;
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

    private Control MusicSettings()
    {
        var count = Hint("");
        var open = Btn("展开播放器", () => openPlayer?.Invoke());
        var clear = AsyncBtn("清空列表", async () =>
        {
            if (!await vm.Confirm("清空音乐列表", "将停止播放并移除列表记录，原始文件会保留。刷新后可重新读取音乐文件夹。")) return;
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
                MediaMusic.OpenExternal(music.Tracks[system.SelectedIndex]);
        }));
        void RefreshControls()
        {
            int n = music.Tracks.Count;
            count.Text = $"共 {n} 首 · 可直接添加本地音乐，也可将文件放入音乐文件夹。";
            open.IsVisible = n > 0 && MediaMusic.Available;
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
        if (!MediaMusic.Available)
            return SectionBox("背景音乐", Hint("当前平台可管理本地曲目并交给系统播放器打开。内置播放和音频可视化目前仅支持 Windows。"), library);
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
            Setting("音量", "仅调整启动器内的音乐音量。", VolumeSlider()),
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
