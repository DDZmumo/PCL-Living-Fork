// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>A recycled row in the community song catalogue. Matched local files
/// win; unmatched rows stream from the approved online source when available.</summary>
internal sealed class NeuroCatalogRow : Grid
{
    private const string Prefix = "Neuro.Music.Catalog.";
    private static readonly Geometry Heart = Icon("M10,18 C6,15 1,11 1,6.5 A4.5,4.5 0 0 1 10,6 A4.5,4.5 0 0 1 19,6.5 Q19,11 10,18 Z");
    private static readonly Geometry Beats = Icon("M1,8 V12 M5,5 V15 M9,1 V19 M13,6 V14 M17,8 V12");
    private static readonly Geometry Play = Icon("M4,2.6 Q4,1 5.5,1.9 L17.8,9 Q19.3,10 17.8,11 L5.5,18.1 Q4,19 4,17.4 Z");
    private static readonly Geometry Pause = Icon("M3,2 H8 V18 H3 Z M12,2 H17 V18 H12 Z");
    private static readonly Geometry Download = Icon("M10,1 V13 M5,8 L10,13 L15,8 M2,13 V17 Q2,18 3,18 H17 Q18,18 18,17 V13");
    private static readonly Geometry OnDisk = Icon("M3,9 L8,14 L17,4 M2,16 V18 H18 V16");
    private static readonly Geometry External = Icon("M3,17 L17,3 M5,3 H17 V15");
    private static readonly Brush Mint = Ink(new SolidColorBrush(Color.FromRgb(153, 225, 232)));
    private static readonly Brush Rose = Ink(new SolidColorBrush(Color.FromRgb(255, 169, 194)));
    private static readonly Brush Twins = Ink(new LinearGradientBrush(Color.FromRgb(146, 229, 237), Color.FromRgb(255, 157, 193), 28));
    private static readonly Brush Violet = Ink(new SolidColorBrush(Color.FromRgb(212, 189, 247)));
    private static readonly Brush DarkInk = Ink(new SolidColorBrush(Color.FromRgb(56, 43, 71)));

    private readonly TextBlock number = Label(12), title = Label(14, true), credits = Label(11.5);
    private readonly TextBlock duration = Label(12, true), plays = Label(11);
    private readonly Ellipse disc = new();
    private readonly ShapePath heart = new() {
        Data = Heart, Stretch = Stretch.Uniform, StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round,
        Width = 17, Height = 17, IsHitTestVisible = false
    };
    private readonly Button action, download, favorite;
    private readonly ShapePath transport = new() { Width = 14, Height = 15, IsHitTestVisible = false,
        Stretch = Stretch.Uniform, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly ShapePath save = new() { Width = 17, Height = 17, IsHitTestVisible = false,
        Stretch = Stretch.Uniform, StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private NeuroCatalogItem? entry;

    public NeuroCatalogRow()
    {
        Height = 58;
        Margin = new Thickness(1);
        Background = Brushes.Transparent;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        for (int i = 0; i < 3; ++i) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        GlassControls.AddHoverBand(this);

        number.TextAlignment = TextAlignment.Center;
        Children.Add(number);
        var sound = new ShapePath {
            Data = Beats, Width = 18, Height = 19, Stretch = Stretch.Uniform, Stroke = DarkInk,
            StrokeThickness = 2.1, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new Grid {
            Width = 32, Height = 32, Margin = new Thickness(0, 0, 8, 0), IsHitTestVisible = false,
            Children = { disc, sound }
        };
        SetColumn(badge, 1);
        Children.Add(badge);
        credits.Margin = new Thickness(0, 3, 0, 0);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, credits } };
        SetColumn(details, 2);
        Children.Add(details);

        duration.TextAlignment = plays.TextAlignment = TextAlignment.Right;
        plays.Margin = new Thickness(0, 3, 0, 0);
        var counts = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 10, 0), Children = { duration, plays } };
        SetColumn(counts, 3);
        Children.Add(counts);

        Button ActionButton(int column, string id, ShapePath glyph)
        {
            var button = new Button { Content = glyph, Width = 34, Height = 34,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            button.SetResourceReference(StyleProperty, "GlassPresentationIconButton");
            button.PreviewMouseLeftButtonDown += (_, e) => { if (e.ClickCount > 1) e.Handled = true; };
            AutomationProperties.SetAutomationId(button, Prefix + id);
            SetColumn(button, column);
            Children.Add(button);
            return button;
        }
        action = ActionButton(4, "Play", transport);
        action.Click += (_, _) => {
            if (entry is { } item) item.Page.ToggleCatalogPlayback(item);
        };
        download = ActionButton(5, "Download", save);
        download.Click += (_, _) => {
            if (entry is { } item) item.Page.OpenCatalogDownload(item);
        };
        favorite = ActionButton(6, "Favorite", heart);
        favorite.Click += (_, _) => {
            if (entry is not { } item) return;
            item.Page.ToggleCatalogFavorite(item.Song);
            if (ReferenceEquals(item, entry)) MarkFavorite(item);
        };
        MouseLeftButtonDown += (_, args) => {
            if (args.ClickCount != 2 || entry is not { } item || !NeuroCatalogPlayback.IsPlayable(item)) return;
            if (args.OriginalSource is DependencyObject target &&
                (action.IsAncestorOf(target) || download.IsAncestorOf(target) || favorite.IsAncestorOf(target))) return;
            args.Handled = true;
            item.Page.ToggleCatalogPlayback(item, playOnly: true);
        };
        MouseRightButtonUp += (_, args) => {
            if (entry is not { } item) return;
            args.Handled = true;
            item.Page.OpenCatalogSong(item.Song);
        };
        Loaded += (_, _) => Bind();
        DataContextChanged += (_, _) => Bind();
        Unloaded += (_, _) => Detach();
    }

    private void Detach()
    {
        if (entry != null) entry.Page.PlayingChanged -= MarkPlaying;
        entry = null;
    }

    private void Bind()
    {
        if (!IsLoaded || ReferenceEquals(entry, DataContext)) return;
        Detach();
        if (DataContext is not NeuroCatalogItem item) return;
        entry = item;
        var song = item.Song;
        bool playable = NeuroCatalogPlayback.IsPlayable(item);
        bool local = item.IsLocal;
        string performer = !string.IsNullOrWhiteSpace(song.Performer) ? song.Performer :
            song.Singer == NeuroSinger.Local ? "" : NeuroMusicLibrary.Name(song.Singer);
        disc.Fill = song.Singer switch {
            NeuroSinger.Neuro => Mint, NeuroSinger.Evil => Rose, NeuroSinger.Duet => Twins, _ => Violet
        };
        title.Text = song.Title;
        string by = string.IsNullOrWhiteSpace(song.Artist) ? "" : "原唱 " + song.Artist;
        if (song.Original) performer = performer.Length == 0 ? "原创" : performer + " · 原创";
        credits.Text = performer.Length == 0 ? by : by.Length == 0 ? performer : performer + "  ·  " + by;
        credits.Visibility = credits.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        duration.Text = song.Duration <= 0 ? "—" : TimeSpan.FromSeconds(song.Duration)
            .ToString(song.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
        plays.Visibility = song.Plays > 0 ? Visibility.Visible : Visibility.Collapsed;
        plays.Text = song.Plays >= 10000 ? $"{song.Plays / 10000d:0.#} 万次" : $"{song.Plays:N0} 次";
        plays.ToolTip = song.Plays > 0 ? $"播放 {song.Plays:N0} 次" : null;
        title.ToolTip = song.Title;
        credits.ToolTip = credits.Text;
        AutomationProperties.SetAutomationId(action, Prefix + (playable ? "Play" : "Open"));
        download.Visibility = playable ? Visibility.Visible : Visibility.Collapsed;
        save.Data = local ? OnDisk : Download;
        save.SetResourceReference(ShapePath.StrokeProperty, local ? "GlassPresentationAccent" : "GlassPresentationSecondary");
        download.ToolTip = local ? "已有本地文件，点击定位" : "前往 NeuroKaraoke 曲目页下载";
        AutomationProperties.SetName(download, (local ? "定位本地文件 " : "前往原站下载 ") + song.Title);
        AutomationProperties.SetItemStatus(download, local ? "已有本地文件" : "");
        AutomationProperties.SetName(this, song.Title + " " + credits.Text);
        MarkFavorite(item);
        if (playable) item.Page.PlayingChanged += MarkPlaying;
        MarkPlaying();
    }

    private void MarkFavorite(NeuroCatalogItem item)
    {
        bool saved = item.Page.IsCatalogFavorite(item.Song);
        heart.SetResourceReference(ShapePath.StrokeProperty, saved ? "GlassPresentationAccent" : "GlassPresentationSecondary");
        if (saved) heart.SetResourceReference(ShapePath.FillProperty, "GlassPresentationAccent");
        else heart.ClearValue(ShapePath.FillProperty);
        favorite.ToolTip = saved ? "取消收藏" : "收藏";
        AutomationProperties.SetName(favorite, favorite.ToolTip + " " + item.Song.Title);
        AutomationProperties.SetItemStatus(favorite, saved ? "已收藏" : "");
    }

    private void MarkPlaying()
    {
        if (entry is not { } item) return;
        bool current = NeuroCatalogPlayback.IsCurrent(item);
        bool active = current && ModMusic.MusicState == ModMusic.MusicStates.Play;
        bool playable = NeuroCatalogPlayback.IsPlayable(item);
        string ink = current ? "GlassPresentationAccent" : "GlassPresentationText";
        transport.Data = !playable ? External : active ? Pause : Play;
        transport.StrokeThickness = playable ? 0 : 1.7;
        transport.SetResourceReference(ShapePath.StrokeProperty, ink);
        if (playable) transport.SetResourceReference(ShapePath.FillProperty, ink);
        else transport.ClearValue(ShapePath.FillProperty);
        string verb = !playable ? "在原站查看" : active ? "暂停" :
            current && ModMusic.MusicState == ModMusic.MusicStates.Pause ? "继续播放" :
            item.IsLocal ? "本地播放" : "在线播放";
        action.ToolTip = verb;
        AutomationProperties.SetName(action, verb + " " + item.Song.Title);
        number.Text = active ? "▶" : item.Index.ToString("00");
        number.SetResourceReference(TextBlock.ForegroundProperty, current ? "GlassPresentationAccent" : "GlassPresentationSecondary");
        title.SetResourceReference(TextBlock.ForegroundProperty, current ? "GlassPresentationAccent" : "GlassPresentationText");
    }

    private static TextBlock Label(double size, bool strong = false)
    {
        var text = new TextBlock { FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
        text.SetResourceReference(TextBlock.ForegroundProperty, strong ? "GlassPresentationText" : "GlassPresentationSecondary");
        return text;
    }

    private static Geometry Icon(string data) { var icon = Geometry.Parse(data); icon.Freeze(); return icon; }
    private static Brush Ink(Brush value) { value.Freeze(); return value; }
}
