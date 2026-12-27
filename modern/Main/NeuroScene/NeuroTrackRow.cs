// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace PCL;

internal sealed record NeuroSong(NeuroMusicPage Page, string File, int Index);

// Only realized rows own images. A recycled container never displays the previous
// song's artwork, even if a slow disk completes the earlier request last.
internal sealed class NeuroTrackRow : Grid
{
    private readonly TextBlock title, artist, index;
    private readonly Image art;
    private readonly ShapePath heart;
    private readonly Button play, favorite, options;
    private int revision;
    private NeuroSong? entry;

    public NeuroTrackRow()
    {
        Height = 58;
        Margin = new Thickness(1, 1, 1, 1);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

        Button Action(string id, string name)
        {
            var button = new Button { Padding = new Thickness(3), HorizontalContentAlignment = HorizontalAlignment.Center };
            button.SetResourceReference(StyleProperty, "GlassPresentationRowButton");
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAutomationId(button, "Neuro.Music.Row." + id);
            button.ToolTip = name;
            return button;
        }
        static TextBlock Label(double size, bool strong = false)
        {
            var text = new TextBlock { FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, strong ? "GlassPresentationText" : "GlassPresentationSecondary");
            return text;
        }
        play = Action("Play", "播放");
        play.PreviewMouseLeftButtonDown += (_, e) => { if (e.ClickCount > 1) e.Handled = true; };
        play.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var content = new DockPanel { LastChildFill = true, Margin = new Thickness(4,0,0,0) };
        index = Label(12);
        index.Width = 32;
        index.TextAlignment = TextAlignment.Center;
        index.Margin = new Thickness(0, 0, 5, 0);
        content.Children.Add(index);
        var sleeve = new Grid { Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0),
            Clip = new RectangleGeometry(new Rect(0, 0, 40, 40), 8, 8) };
        sleeve.SetResourceReference(BackgroundProperty, "GlassPresentationSelected");
        var note = new ShapePath { Data = Geometry.Parse("M6,15 V4 L18,1 V13 M6,7 L18,4 M6,15 A3,2.5 0 1 0 0,15 A3,2.5 0 1 0 6,15 M18,13 A3,2.5 0 1 0 12,13 A3,2.5 0 1 0 18,13"),
            StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform,
            Width = 19, Height = 19, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        note.SetResourceReference(ShapePath.StrokeProperty, "GlassPresentationAccent");
        sleeve.Children.Add(note);
        art = new Image { Width = 40, Height = 40, Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        sleeve.Children.Add(art);
        content.Children.Add(sleeve);
        title = Label(14, true);
        artist = Label(11.5);
        artist.Margin = new Thickness(0, 3, 0, 0);
        content.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, artist } });
        play.Content = content;
        Children.Add(play);
        favorite = Action("Favorite", "收藏");
        heart = new ShapePath {
            Data = Geometry.Parse("M10,18 C6,15 1,11 1,6.5 A4.5,4.5 0 0 1 10,6 A4.5,4.5 0 0 1 19,6.5 Q19,11 10,18 Z"),
            StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round, Width = 17, Height = 17, Stretch = Stretch.Uniform
        };
        favorite.Content = heart;
        SetColumn(favorite, 1);
        Children.Add(favorite);
        options = Action("Options", "分类与歌单");
        var more = Label(18, true);
        more.Text = "⋯";
        options.Content = more;
        SetColumn(options, 2);
        Children.Add(options);
        play.Click += (_, _) => { if (entry is { } e) e.Page.Play(e.File); };
        favorite.Click += (_, _) => { if (entry is { } e) e.Page.Library.ToggleFavorite(e.File); };
        options.Click += (_, _) => { if (entry is { } e) e.Page.SongMenu(options, e.File); };
        MouseRightButtonUp += (_, e) => { if (entry is { } row) { e.Handled = true; row.Page.SongMenu(options, row.File); } };
        DataContextChanged += (_, _) => Bind();
        Loaded += (_, _) => Bind();
        Unloaded += (_, _) => { revision++; if (entry != null) entry.Page.PlayingChanged -= MarkPlaying; entry = null; art.Source = null; };
    }

    internal void MarkPlaying()
    {
        if (entry == null) return;
        bool current = NeuroMusicLibrary.PathsEqual.Equals(entry.File, ModMusic.MusicCurrentPath);
        index.Text = current ? "▶" : entry.Index.ToString("00");
        title.SetResourceReference(TextBlock.ForegroundProperty, current ? "GlassPresentationAccent" : "GlassPresentationText");
        index.SetResourceReference(TextBlock.ForegroundProperty, current ? "GlassPresentationAccent" : "GlassPresentationSecondary");
    }

    private async void Bind()
    {
        if (!IsLoaded || ReferenceEquals(entry, DataContext)) return;
        int ticket = ++revision;
        if (entry != null) entry.Page.PlayingChanged -= MarkPlaying;
        entry = DataContext as NeuroSong;
        art.Source = null;
        if (entry is not { } song) return;
        song.Page.PlayingChanged += MarkPlaying;
        string path = song.File;
        var library = song.Page.Library;
        bool saved = library.Favorite(path);
        title.Text = Path.GetFileNameWithoutExtension(path);
        string by = NeuroMusicLibrary.Name(library.Singer(path)) + (library.Original(path) ? "  ·  原创" : "");
        artist.Text = by;
        AutomationProperties.SetName(play, "播放 " + title.Text);
        play.ToolTip = path;
        heart.SetResourceReference(ShapePath.StrokeProperty, saved ? "GlassPresentationAccent" : "GlassPresentationSecondary");
        if (saved) heart.SetResourceReference(ShapePath.FillProperty, "GlassPresentationAccent");
        else heart.ClearValue(ShapePath.FillProperty);
        favorite.ToolTip = saved ? "取消收藏" : "收藏";
        AutomationProperties.SetName(favorite, favorite.ToolTip + " " + title.Text);
        AutomationProperties.SetItemStatus(favorite, saved ? "已收藏" : "");
        MarkPlaying();
        var cover = await NeuroMusicMedia.CoverAsync(path);
        if (ticket != revision || !IsLoaded) return;
        art.Source = cover;
        var tags = await NeuroMusicMedia.TagsAsync(path);
        if (ticket != revision || !IsLoaded) return;
        if (!string.IsNullOrWhiteSpace(tags.Title)) title.Text = tags.Title;
        if (!string.IsNullOrWhiteSpace(tags.Artist)) artist.Text = tags.Artist + "  ·  " + by;
        AutomationProperties.SetName(play, "播放 " + title.Text);
    }
}
