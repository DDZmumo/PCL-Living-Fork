// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// The navigation rail's colour as one set of tiles, each applied with a single click:
/// "自动" follows the wallpaper, "原色" keeps the theme's own tone, then the wallpaper's colours, twelve presets,
/// recently picked colours and "自定义", which opens a picker below. On top, a small rail drawn with the rail's own
/// brush shows the result, next to the name and value of the choice and an undo link.
/// A custom colour is a draft (shown on the sample and the custom tile) until "保存并应用".
/// The same editor colours the audio spectrum (<see cref="Use.Visualizer"/>): its summary then shows a few spectrum bars
/// in the colour in use, and its words speak of the spectrum. Both editors share the saved custom colours.
/// </summary>
internal sealed class GlassSidebarColorEditor : StackPanel
{
    /// <summary>What the editor colours.</summary>
    internal enum Use { Sidebar, Visualizer }
    private const string Manual = "manual";
    private const string SparkGlyph = "M8,0 L9.7,6.3 L16,8 L9.7,9.7 L8,16 L6.3,9.7 L0,8 L6.3,6.3 Z";
    private static readonly (Color Color, string Name)[] Presets = [
        (Color.FromRgb(227, 89, 108), "珊瑚红"), (Color.FromRgb(232, 129, 74), "落日橙"), (Color.FromRgb(207, 135, 53), "琥珀"),
        (Color.FromRgb(91, 155, 82), "草绿"), (Color.FromRgb(47, 163, 122), "青翠"), (Color.FromRgb(36, 147, 151), "湖青"),
        (Color.FromRgb(58, 154, 217), "天蓝"), (Color.FromRgb(73, 125, 220), "钴蓝"), (Color.FromRgb(110, 106, 216), "靛紫"),
        (Color.FromRgb(151, 97, 218), "紫罗兰"), (Color.FromRgb(210, 96, 158), "玫粉"), (Color.FromRgb(107, 114, 128), "石墨")
    ];
    private static readonly Color DefaultDraft = Presets[7].Color;
    // Custom colours the player made, newest first, kept in the LF registry key (HKCU\Software\PCL Living Fork).
    private const string SavedColorsValue = "UiGlassSidebarCustomColors", SavedColorsKey = @"Software\PCL Living Fork";
    private const int SavedColorsLimit = 12;
    private readonly List<Color> _saved = LoadSaved();

    private readonly GlassPageResources _resources;
    private readonly Use _use;
    private readonly string _target;
    private readonly List<Border> _spectrumBars = new();
    private bool? _previewDark;
    private readonly Action<string> _choose;
    private readonly Action<string>? _preview;
    private readonly string _group = Guid.NewGuid().ToString("N");
    private readonly TextBlock _title, _detail, _status;
    private readonly Button _undo;
    private readonly RadioButton _autoTile, _plainTile, _customTile;
    private readonly LinearGradientBrush _autoFill = new() { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
    private readonly SolidColorBrush _customColor = new(DefaultDraft);
    private readonly Ellipse _customDisc;
    private readonly WrapPanel _suggestions = new(), _colors = new(), _recent = new();
    // The custom row: saved custom colours, then the "+" tile.
    private readonly Border _panel;
    private readonly TranslateTransform _panelShift = new();
    private readonly Grid _body = new();
    private readonly StackPanel _pickerArea = new(), _tools = new();
    private readonly GlassVisualColorPicker _picker;
    private readonly TextBox _hex;
    private readonly SolidColorBrush _draftFill = new(DefaultDraft);
    private readonly Button _apply;
    private IReadOnlyList<Color>? _wallpaperColors;
    private string? _selection, _undoValue;
    private Color? _draft, _custom;
    private bool _syncing, _syncingText;

    internal GlassSidebarColorEditor(GlassPageResources resources, Action<string> choose, Action<string>? preview = null, Use use = Use.Sidebar)
    {
        _resources = resources;
        _use = use;
        _target = use == Use.Visualizer ? "音频可视化" : "导航栏";
        _choose = choose;
        _preview = preview;
        // A colour being picked stays a draft until "保存并应用"; leaving the page drops it.
        Unloaded += (_, _) => Discard();

        // ---------- Summary: a small rail in the rail's own brush (or a few spectrum bars), what is chosen, and undo ----------
        FrameworkElement rail = use == Use.Visualizer ? SpectrumPreview() : RailPreview();
        _title = resources.Text("");
        _title.FontSize = 15;
        _title.FontWeight = FontWeights.SemiBold;
        _detail = resources.Note("", 12);
        _detail.Margin = new Thickness(0, 4, 0, 0);
        _detail.TextWrapping = TextWrapping.Wrap;
        _undo = new Button { Content = "撤销", Style = resources.Style("GlassPresentationButton"), Padding = new Thickness(14, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, ToolTip = "回到这次调整之前的配色" };
        AutomationProperties.SetName(_undo, "撤销更改");
        _undo.Click += (_, _) => Undo();
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.ColumnDefinitions.Add(new ColumnDefinition());
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _detail } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_undo, 2);
        summary.Children.Add(rail);
        summary.Children.Add(words);
        summary.Children.Add(_undo);
        Children.Add(summary);

        // ---------- Follow: automatic, the theme tone, and the wallpaper's colours ----------
        var spark = new Path { Data = Geometry.Parse(SparkGlyph), Width = 14, Height = 14, Stretch = Stretch.Uniform, Fill = Brushes.White, Opacity = .95 };
        _autoTile = Tile(GlassSidebarPalette.FollowWallpaper, "自动", "跟随壁纸自动取色", Disc(_autoFill), spark);
        var slash = new Path { Data = Geometry.Parse("M3,13 L13,3"), Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.6, StrokeEndLineCap = PenLineCap.Round, StrokeStartLineCap = PenLineCap.Round };
        slash.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        var plainDisc = Disc(null);
        plainDisc.SetResourceReference(Shape.FillProperty, "GlassPresentationField");
        _plainTile = Tile(GlassSidebarPalette.Default, "原色", "使用主题原本的颜色", plainDisc, slash);
        Children.Add(Label("壁纸与主题"));
        var divider = new Border { Width = 1, Height = 28, Margin = new Thickness(6, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        divider.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        Children.Add(new WrapPanel { Children = { _autoTile, _plainTile, divider, _suggestions } });

        // ---------- Colours: presets; then the custom row (saved colours and the "+" tile) ----------
        Children.Add(Label("常用色"));
        foreach (var (color, name) in Presets) _colors.Children.Add(Swatch(color, name));
        var plus = new Path { Data = Geometry.Parse("M8,2 V14 M2,8 H14"), Width = 12, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 2,
            Stroke = Brushes.White, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _customDisc = Disc(Rainbow);
        _customTile = Tile(Manual, "自定义", "自己调一个颜色", _customDisc, plus);
        // The first click chooses the custom colour and opens the picker; further clicks fold it away and back.
        _customTile.Click += (_, _) =>
        {
            if (_syncing) return;
            if (ReferenceEquals(_openedBy, _customTile)) { _openedBy = null; return; }
            bool open = _panel.Visibility != Visibility.Visible;
            if (!open) Discard();
            ShowPanel(open);
        };
        Children.Add(_colors);
        Children.Add(Label("自定义"));
        Children.Add(_recent);
        _recent.Children.Add(_customTile);

        // ---------- The custom picker, unfolding below ----------
        _picker = new GlassVisualColorPicker(resources);
        _picker.ColorChanged += color => Draft(color);
        _pickerArea.Children.Add(_picker);
        _hex = GlassDialogControls.TextBox();
        _hex.Width = 116;
        _hex.MaxLength = 7;
        _hex.FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI");
        var input = GlassDialogControls.WithPlaceholder(_hex, "#RRGGBB");
        AutomationProperties.SetName(_hex, "自定义颜色色值");
        _hex.ToolTip = "输入六位十六进制色值，回车保存并应用。";
        _hex.TextChanged += (_, _) =>
        {
            if (_syncingText || !GlassSidebarPalette.TryParse(_hex.Text, out Color color)) return;
            _picker.SetColor(color);
            Draft(color, typed: true);
        };
        _hex.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        var sample = new Border { Height = 64, Background = _draftFill, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 10) };
        sample.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        _status = resources.Note("拖动色板或输入色值调出颜色，点「保存并应用」后生效。", 11.5);
        _status.Margin = new Thickness(2, 8, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        _apply = GlassPageResources.Pill("保存并应用", primary: true, readableWhenDisabled: true);
        _apply.MinWidth = 0;
        _apply.Height = 36;
        _apply.FontSize = 13.5;
        _apply.HorizontalAlignment = HorizontalAlignment.Left;
        _apply.Margin = new Thickness(0, 12, 0, 0);
        _apply.IsEnabled = false;
        _apply.Click += (_, _) => Commit();
        // The pill has no padding of its own: give its label room inside the round ends.
        _apply.Content = new TextBlock { Text = "保存并应用", Margin = new Thickness(22, 0, 22, 0) };
        _tools.Children.Add(sample);
        _tools.Children.Add(input);
        _tools.Children.Add(_apply);
        _tools.Children.Add(_status);
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        GlassPageLayout.PreserveRowSize(_body);
        _body.Children.Add(_pickerArea);
        _body.Children.Add(_tools);
        _body.SizeChanged += (_, e) => { if (e.WidthChanged) ArrangeTools(); };
        _panel = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(12, 12, 16, 14),
            Margin = new Thickness(0, 12, 0, 0), Child = _body, Visibility = Visibility.Collapsed, RenderTransform = _panelShift };
        _panel.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        _panel.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        Children.Add(_panel);
        RefreshRecent();
    }

    private RadioButton? _openedBy;

    // A small rail drawn with the rail's own brush (it shows the live tint).
    private static FrameworkElement RailPreview()
    {
        var rail = new Border { Width = 30, Height = 92, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(2, 0, 16, 0) };
        rail.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
        rail.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        var icons = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        for (int index = 0; index < 5; index++)
        {
            var icon = new Border { Width = index == 0 ? 12 : 10, Height = index == 0 ? 12 : 4, CornerRadius = new CornerRadius(index == 0 ? 6 : 2),
                Margin = new Thickness(0, index == 0 ? 0 : index == 1 ? 12 : 8, 0, 0), Opacity = index == 0 ? .9 : .55 };
            icon.SetResourceReference(Border.BackgroundProperty, "GlassPresentationText");
            icons.Children.Add(icon);
        }
        rail.Child = icons;
        return rail;
    }

    // A few spectrum bars standing on the bottom of a small field, painted in the colour the spectrum will use.
    private FrameworkElement SpectrumPreview()
    {
        var field = new Border { Width = 62, Height = 92, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(2, 0, 16, 0),
            Padding = new Thickness(7, 0, 7, 9), ClipToBounds = true };
        field.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        field.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        var bars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (double height in new[] { 22d, 40, 60, 46, 70, 32, 50 })
        {
            var bar = new Border { Width = 4, Height = height, CornerRadius = new CornerRadius(2), Margin = new Thickness(1.5, 0, 1.5, 0), VerticalAlignment = VerticalAlignment.Bottom };
            _spectrumBars.Add(bar);
            bars.Children.Add(bar);
        }
        field.Child = bars;
        PaintSpectrum(null);
        return field;
    }

    private void PaintSpectrum(Color? color)
    {
        foreach (Border bar in _spectrumBars)
        {
            if (color is Color fill) bar.Background = new SolidColorBrush(fill);
            else bar.SetResourceReference(Border.BackgroundProperty, "GlassPresentationText");
        }
    }

    private static readonly Brush Rainbow = BuildRainbow();
    private static Brush BuildRainbow()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (offset, color) in new[] { (0d, "#FF5E5B"), (.25, "#FFC24B"), (.5, "#4BD18A"), (.75, "#4B9BFF"), (1d, "#B35BFF") })
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(color), offset));
        brush.Freeze();
        return brush;
    }

    // Side by side when there is room: the picker on the left, the sample and value on the right.
    private void ArrangeTools()
    {
        bool wide = _body.ActualWidth >= 480;
        _body.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
        _body.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(_tools, wide ? 1 : 0);
        Grid.SetRow(_tools, wide ? 0 : 1);
        _tools.Margin = wide ? new Thickness(18, 8, 0, 0) : new Thickness(8, 12, 8, 0);
    }

    internal void Refresh(string value, IReadOnlyList<Color> colors)
    {
        string selection = GlassSidebarPalette.TryParse(value, out Color parsed) ? GlassSidebarPalette.Hex(parsed) :
            string.Equals(value, GlassSidebarPalette.Default, StringComparison.OrdinalIgnoreCase)
                ? GlassSidebarPalette.Default : GlassSidebarPalette.FollowWallpaper;
        // The other editor may have saved or removed a custom colour: keep the custom row in step.
        List<Color> saved = LoadSaved();
        if (!saved.SequenceEqual(_saved)) { _saved.Clear(); _saved.AddRange(saved); RefreshRecent(); }
        // The spectrum preview's tone depends on light or dark as well.
        bool dark = ModTheme.IsDarkTheme;
        if (ReferenceEquals(colors, _wallpaperColors) && _selection == selection && (_use != Use.Visualizer || _previewDark == dark)) return;
        _previewDark = dark;
        _syncing = true;
        try
        {
            if (!ReferenceEquals(colors, _wallpaperColors))
            {
                _wallpaperColors = colors;
                _suggestions.Children.Clear();
                for (int index = 0; index < colors.Count; index++) _suggestions.Children.Add(Swatch(colors[index], index == 0 ? "壁纸主色" : "壁纸配色"));
                _autoFill.GradientStops.Clear();
                IEnumerable<Color> stops = colors.Count > 0 ? colors.Take(3) : new[] { Color.FromRgb(150, 150, 160), Color.FromRgb(90, 90, 100) };
                List<Color> list = stops.ToList();
                if (list.Count == 1) list.Add(list[0]);
                for (int index = 0; index < list.Count; index++) _autoFill.GradientStops.Add(new GradientStop(list[index], index / (double)(list.Count - 1)));
            }
            // The tile that stands for the setting: automatic, the theme tone, a swatch with that colour, or custom.
            RadioButton? match = selection == GlassSidebarPalette.FollowWallpaper ? _autoTile : selection == GlassSidebarPalette.Default ? _plainTile
                : Swatches().FirstOrDefault(swatch => Equals(swatch.Tag, selection));
            bool custom = match is null;
            if (custom && GlassSidebarPalette.TryParse(selection, out Color own)) { _custom = own; ShowCustom(own); }
            foreach (RadioButton tile in Tiles()) tile.IsChecked = ReferenceEquals(tile, match ?? _customTile);
            Color? chosen = GlassSidebarPalette.Resolve(selection, colors);
            // A draft still being picked stays in the picker.
            if (_draft is null)
            {
                _draft = null;
                _picker.SetColor(_custom ?? chosen ?? DefaultDraft);
                ShowText(_picker.SelectedColor);
            }
            _selection = selection;
            Describe(selection, match, chosen, colors.Count > 0);
        }
        finally { _syncing = false; }
    }

    private void Describe(string selection, RadioButton? match, Color? chosen, bool wallpaper)
    {
        string name = selection == GlassSidebarPalette.FollowWallpaper ? "跟随壁纸"
            : selection == GlassSidebarPalette.Default ? "主题原色"
            : match?.ToolTip is string tip ? tip.Split(' ')[0] : "自定义颜色";
        _title.Text = name;
        if (_use == Use.Visualizer)
        {
            // The spectrum takes a colour with or without a wallpaper; following the wallpaper tones its main colour.
            Color? shown = GlassVisualizerPalette.Resolve(selection, _wallpaperColors ?? [], ModTheme.IsDarkTheme);
            PaintSpectrum(shown);
            string tone = shown is Color spectrum ? GlassSidebarPalette.Hex(spectrum) : "";
            _detail.Text = selection == GlassSidebarPalette.FollowWallpaper
                    ? wallpaper ? $"取壁纸主色并调成醒目的明暗 {tone}，更换壁纸时随之变化。" : "还没有背景图片，暂时使用主题原色。"
                : selection == GlassSidebarPalette.Default ? "音频可视化使用当前浅色或深色主题的文字颜色。"
                : tone;
            return;
        }
        string value = chosen is Color color ? GlassSidebarPalette.Hex(color) : "";
        _detail.Text = !wallpaper && selection != GlassSidebarPalette.Default ? "设置背景图片后，导航栏才会显示这个配色。"
            : selection == GlassSidebarPalette.FollowWallpaper ? $"自动取壁纸主色 {value}，更换壁纸时随之变化。"
            : selection == GlassSidebarPalette.Default ? "导航栏使用当前浅色或深色主题本来的颜色。"
            : value;
    }

    private IEnumerable<RadioButton> Swatches() =>
        _suggestions.Children.OfType<RadioButton>().Concat(_colors.Children.OfType<RadioButton>()).Concat(_recent.Children.OfType<RadioButton>().Where(tile => !ReferenceEquals(tile, _customTile)));
    private IEnumerable<RadioButton> Tiles() => new[] { _autoTile, _plainTile, _customTile }.Concat(Swatches());

    // ---------- Choosing ----------

    private void Choose(string value)
    {
        _draft = null;
        if (value == _selection) return;
        _undoValue ??= _selection;
        _choose(value);
        _undo.Visibility = _undoValue is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Undo()
    {
        if (_undoValue is not { } previous) return;
        _draft = null;
        _undoValue = null;
        _undo.Visibility = Visibility.Collapsed;
        _choose(previous);
    }

    // The picker or the value box changed: a draft, shown on the sample and the custom tile only, until it is saved.
    private void Draft(Color color, bool typed = false)
    {
        if (_syncing) return;
        _draft = color;
        if (!typed) ShowText(color);
        _draftFill.Color = color;
        ShowCustom(color);
        bool changed = GlassSidebarPalette.Hex(color) != _selection;
        _apply.IsEnabled = changed;
        _status.Text = changed ? $"还没有保存，点「保存并应用」后{_target}才会换成这个颜色。" : "这就是现在的颜色。";
    }

    // "保存并应用": the draft becomes the rail's colour and joins the custom row.
    private void Commit()
    {
        if (_draft is not Color color || GlassSidebarPalette.Hex(color) == _selection) return;
        _draft = null;
        _custom = color;
        Remember(color);
        Choose(GlassSidebarPalette.Hex(color));
        _apply.IsEnabled = false;
        _status.Text = "已保存并应用。";
    }

    // An unsaved draft is dropped: the picker and the custom tile go back to the colour in use.
    private void Discard()
    {
        if (_draft is null) return;
        _draft = null;
        _apply.IsEnabled = false;
        Color back = GlassSidebarPalette.TryParse(_selection, out Color saved) ? saved : _custom ?? DefaultDraft;
        bool syncing = _syncing;
        _syncing = true;
        try { _picker.SetColor(back); ShowText(back); ShowCustom(_custom ?? back); }
        finally { _syncing = syncing; }
        _status.Text = "拖动色板或输入色值调出颜色，点「保存并应用」后生效。";
    }
    private void ShowText(Color color)
    {
        _syncingText = true;
        try
        {
            string hex = GlassSidebarPalette.Hex(color);
            if (_hex.Text != hex) _hex.Text = hex;
            _draftFill.Color = color;
        }
        finally { _syncingText = false; }
    }

    private void ShowCustom(Color color) => _customDisc.Fill = new SolidColorBrush(color);

    private void ShowPanel(bool open)
    {
        if (open == (_panel.Visibility == Visibility.Visible)) return;
        if (!open) { _panel.Visibility = Visibility.Collapsed; return; }
        _panel.Visibility = Visibility.Visible;
        ArrangeTools();
        if (!MotionPreferences.AllowsAnimation) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        _panelShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    // A colour made in the picker joins the custom row (unless it is already a preset or a wallpaper colour).
    private void Remember(Color color)
    {
        if (Presets.Any(preset => preset.Color == color) || _wallpaperColors?.Contains(color) == true) return;
        _saved.Remove(color);
        _saved.Insert(0, color);
        if (_saved.Count > SavedColorsLimit) _saved.RemoveAt(_saved.Count - 1);
        StoreSaved(_saved);
        RefreshRecent();
    }

    private void Forget(Color color)
    {
        if (!_saved.Remove(color)) return;
        StoreSaved(_saved);
        RefreshRecent();
    }

    // The custom row: the saved colours (each with a small cross on hover to delete it), then the "+" tile.
    private void RefreshRecent()
    {
        bool syncing = _syncing;
        _syncing = true;
        try
        {
            _recent.Children.Clear();
            foreach (Color color in _saved) _recent.Children.Add(SavedSwatch(color));
            _recent.Children.Add(_customTile);
            if (_selection is null) return;
            RadioButton? match = Swatches().FirstOrDefault(swatch => Equals(swatch.Tag, _selection));
            if (match is not null) match.IsChecked = true;
            else if (_selection.StartsWith('#')) _customTile.IsChecked = true;
        }
        finally { _syncing = syncing; }
    }

    private RadioButton SavedSwatch(Color color)
    {
        RadioButton swatch = Swatch(color, "自定义");
        var cross = new Button { Width = 18, Height = 18, Padding = new Thickness(0), Cursor = Cursors.Hand, Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -3, 0),
            Opacity = 0, IsHitTestVisible = false, ToolTip = "删除这个颜色", Template = CrossTemplate };
        AutomationProperties.SetName(cross, "删除颜色 " + GlassSidebarPalette.Hex(color));
        cross.Click += (_, e) => { e.Handled = true; Forget(color); };
        if (swatch.Content is StackPanel content && content.Children.Count > 0 && content.Children[0] is Grid face) face.Children.Add(cross);
        void Show(bool on) { cross.IsHitTestVisible = on; cross.BeginAnimation(OpacityProperty, MotionPreferences.AllowsAnimation ? new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(120)) : null); if (!MotionPreferences.AllowsAnimation) cross.Opacity = on ? 1 : 0; }
        swatch.MouseEnter += (_, _) => Show(true);
        swatch.MouseLeave += (_, _) => Show(false);
        return swatch;
    }

    private static readonly ControlTemplate CrossTemplate = BuildCrossTemplate();
    private static ControlTemplate BuildCrossTemplate()
    {
        // A drawn circle (an ellipse stays round at any pixel position) with the cross stretched into its middle.
        var root = new FrameworkElementFactory(typeof(Grid));
        var disc = new FrameworkElementFactory(typeof(Ellipse), "Chrome");
        disc.SetValue(Shape.StrokeThicknessProperty, 1.0);
        disc.SetResourceReference(Shape.FillProperty, "GlassPresentationField");
        disc.SetResourceReference(Shape.StrokeProperty, "GlassPresentationControlStroke");
        var glyph = new FrameworkElementFactory(typeof(Path), "Glyph");
        glyph.SetValue(Path.DataProperty, Geometry.Parse("M0,0 L6,6 M6,0 L0,6"));
        glyph.SetValue(Path.StretchProperty, Stretch.Uniform);
        glyph.SetValue(WidthProperty, 7.0);
        glyph.SetValue(HeightProperty, 7.0);
        glyph.SetValue(Path.StrokeThicknessProperty, 1.6);
        glyph.SetValue(Path.StrokeStartLineCapProperty, PenLineCap.Round);
        glyph.SetValue(Path.StrokeEndLineCapProperty, PenLineCap.Round);
        glyph.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetResourceReference(Path.StrokeProperty, "GlassPresentationText");
        root.AppendChild(disc);
        root.AppendChild(glyph);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Shape.FillProperty, new DynamicResourceExtension("GlassPresentationDanger"), "Chrome"));
        hover.Setters.Add(new Setter(Shape.StrokeProperty, Brushes.White, "Glyph"));
        template.Triggers.Add(hover);
        return template;
    }
    private static List<Color> LoadSaved()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SavedColorsKey);
            string text = key?.GetValue(SavedColorsValue) as string ?? "";
            return text.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => GlassSidebarPalette.TryParse(value, out Color color) ? color : (Color?)null)
                .OfType<Color>().Distinct().Take(SavedColorsLimit).ToList();
        }
        catch (Exception error) { Logger.Warn(error, "读取自定义导航栏颜色失败"); return new(); }
    }

    private static void StoreSaved(List<Color> colors)
    {
        try
        {
            using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SavedColorsKey);
            key.SetValue(SavedColorsValue, string.Join(",", colors.Select(GlassSidebarPalette.Hex)), Microsoft.Win32.RegistryValueKind.String);
        }
        catch (Exception error) { Logger.Warn(error, "保存自定义导航栏颜色失败"); }
    }
    // ---------- Building blocks ----------

    private TextBlock Label(string text)
    {
        var label = _resources.Note(text, 12);
        label.FontWeight = FontWeights.SemiBold;
        label.Margin = new Thickness(2, 16, 0, 6);
        return label;
    }

    private static Ellipse Disc(Brush? fill)
    {
        var disc = new Ellipse { Width = 30, Height = 30, StrokeThickness = 1, Fill = fill };
        disc.SetResourceReference(Shape.StrokeProperty, "GlassPresentationControlStroke");
        return disc;
    }

    private static readonly ControlTemplate PlainTemplate = BuildPlainTemplate();
    private static ControlTemplate BuildPlainTemplate()
    {
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        chrome.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Top);
        chrome.AppendChild(presenter);
        return new ControlTemplate(typeof(RadioButton)) { VisualTree = chrome };
    }

    // A round tile: a ring shows it is chosen; it swells a little under the pointer. Named tiles carry a caption.
    private RadioButton Tile(string tag, string? caption, string tip, Ellipse disc, UIElement? mark)
    {
        var ring = new Ellipse { Width = 40, Height = 40, StrokeThickness = 2, Opacity = 0 };
        ring.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var grow = new ScaleTransform(1, 1);
        var face = new Grid { Width = 40, Height = 40, RenderTransformOrigin = new Point(.5, .5), RenderTransform = grow, Children = { ring, disc } };
        if (mark is not null) face.Children.Add(mark);
        var content = new StackPanel { Children = { face } };
        TextBlock? label = null;
        if (caption is not null)
        {
            label = _resources.Note(caption, 11);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 3, 0, 0);
            content.Children.Add(label);
        }
        var button = new RadioButton { GroupName = _group, Tag = tag, Content = content, Template = PlainTemplate,
            Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = tip, MinWidth = 40 };
        button.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        AutomationProperties.SetName(button, caption ?? tip);
        void Paint()
        {
            bool on = button.IsChecked == true;
            ring.Opacity = on ? 1 : 0;
            label?.SetResourceReference(TextBlock.ForegroundProperty, on ? "GlassPresentationText" : "GlassPresentationSecondary");
        }
        void Swell(double to)
        {
            if (!MotionPreferences.AllowsAnimation) { grow.ScaleX = grow.ScaleY = to; return; }
            var motion = new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
        }
        button.MouseEnter += (_, _) => Swell(1.08);
        button.MouseLeave += (_, _) => Swell(1);
        button.Checked += (_, _) =>
        {
            Paint();
            if (_syncing) return;
            if (tag == Manual)
            {
                _openedBy = button;
                ShowPanel(true);
                Choose(GlassSidebarPalette.Hex(_custom ?? _picker.SelectedColor));
                return;
            }
            Discard();
            ShowPanel(false);
            Choose(tag);
        };
        button.Unchecked += (_, _) => Paint();
        Paint();
        return button;
    }

    // A colour swatch: chosen, it shows a tick inside its ring.
    private RadioButton Swatch(Color color, string name)
    {
        string hex = GlassSidebarPalette.Hex(color);
        var check = new Path {
            Data = Geometry.Parse("M2,8 L6,12 L14,3"), Width = 12, Height = 9, StrokeThickness = 2, Stretch = Stretch.Uniform,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Stroke = .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB > .18 ? Brushes.Black : Brushes.White
        };
        RadioButton swatch = Tile(hex, null, $"{name} {hex}", Disc(new SolidColorBrush(color)), check);
        check.SetBinding(VisibilityProperty, new Binding(nameof(RadioButton.IsChecked)) { Source = swatch, Converter = new BooleanToVisibilityConverter() });
        AutomationProperties.SetName(swatch, $"选择颜色 {hex}");
        return swatch;
    }
}
