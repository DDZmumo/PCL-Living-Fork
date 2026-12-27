// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using ShapePath = System.Windows.Shapes.Path;

namespace PCL;

internal sealed partial class NeuroMusicPage
{
    private readonly Grid host = new();
    private readonly GlassSurface footerGlass;
    private FrameworkElement? sortFlyout, settingsPanel;
    private GlassPersonalizationPage? settingsView;
    private const string SortPath = "M2,5 H17 M2,10 H13 M2,15 H9 M16,12 V20 M12,16 L16,20 L20,16";
    private const string OnlinePath = "M2,11 A9,9 0 1 1 20,11 A9,9 0 1 1 2,11 M2,11 H20 M11,2 C5,7 5,15 11,20 C17,15 17,7 11,2";
    private const string OfflinePath = "M3,3 L19,19 M3,8 A9,9 0 0 0 14,19 M8,3 A9,9 0 0 1 19,14";
    private const string LinkPath = "M3,15 L15,3 M5,3 H15 V13";
    private const string BackPath = "M10,3 L3,10 L10,17 M3,10 H19";
    private const string CheckPath = "M2,9 L7,14 L17,4";
    private static readonly string[] CatalogSortNames = ["热度优先", "最近演唱", "曲名升序", "曲名降序", "演唱者", "本地优先"];

    private GlassSurface ToolSurface(UIElement body, string id)
    {
        var glass = GlassPageResources.Plate(body, new Thickness());
        glass.Padding = new Thickness(6, 5, 6, 5);
        glass.BlurRadius = 28;
        glass.CornerRadius = new CornerRadius(12);
        GlassMaterial.SetMinimumBackdropOpacity(glass, .58);
        AutomationProperties.SetAutomationId(glass, "Neuro.Music." + id);
        return glass;
    }

    private Button ToolButton(string title, string id, Action action)
    {
        var button = new Button {
            Style = ui.Style("GlassPresentationRowButton"), MinHeight = 32,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(10, 1, 10, 1), VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = title
        };
        button.Click += (_, _) => action();
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, "Neuro.Music." + id);
        return button;
    }

    private FrameworkElement ToolLabel(string text, string data, bool trailing = false, bool selected = false)
    {
        var label = ui.Text(text);
        label.FontWeight = FontWeights.SemiBold;
        label.FontSize = 13;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextWrapping = TextWrapping.NoWrap;
        var glyph = new ShapePath {
            Data = Geometry.Parse(data), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = trailing ? 12 : 16, Height = 16, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center, Margin = trailing ? new Thickness(7,0,0,0) : new Thickness(0,0,7,0)
        };
        glyph.SetResourceReference(ShapePath.StrokeProperty, selected ? "GlassPresentationAccent" : "GlassPresentationText");
        if (selected) label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationAccent");
        var row = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
        row.Children.Add(trailing ? label : glyph);
        row.Children.Add(trailing ? glyph : label);
        return row;
    }

    private void UpdateTools()
    {
        var name = ShowCatalog ? CatalogSortNames[(int)catalogOrder] : SortLabel();
        if (sort.Tag is not ValueTuple<string, bool> previous || previous != (name, narrow)) {
            sort.Tag = (name, narrow);
            sort.Content = ToolLabel(narrow ? "排序" : name, SortPath);
            sort.ToolTip = "排序 · " + name;
            AutomationProperties.SetName(sort, "排序 · " + name);
        }
    }

    private void CloseSort()
    {
        if (sortFlyout == null) return;
        host.Children.Remove(sortFlyout);
        sortFlyout = null;
        sort.ClearValue(BackgroundProperty);
        if (open) sort.Focus();
    }

    private void SortMenu()
    {
        if (sortFlyout != null) { CloseSort(); return; }
        var panel = new StackPanel();
        var names = ShowCatalog ? CatalogSortNames : SortNames;
        int selected = ShowCatalog ? (int)catalogOrder : (int)Library.Sort;
        Button? current = null;
        for (int i = 0; i < names.Length; i++) {
            int choice = i;
            var button = ToolButton(names[i], "Order." + i, () => {
                CloseSort();
                if (ShowCatalog) { catalogOrder = (CatalogOrder)choice; Filter(); }
                else Library.SetSort((NeuroMusicSort)choice);
            });
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 1, 0, 1);
            var label = new DockPanel();
            if (choice == selected) {
                current = button;
                button.SetResourceReference(BackgroundProperty, "GlassPresentationSelected");
                AutomationProperties.SetItemStatus(button, "当前排序");
                var tick = ToolLabel("", CheckPath, selected: true);
                DockPanel.SetDock(tick, Dock.Right);
                label.Children.Add(tick);
            }
            var icon = names[i] switch {
                "热度优先" => "M2,17 L8,10 L11,13 L19,4 M12,4 H19 V11",
                "最近演唱" => Categories[(int)NeuroMusicSection.Recent].Glyph,
                "歌手分类" or "演唱者" => Categories[(int)NeuroMusicSection.Duet].Glyph,
                "本地优先" => Categories[(int)NeuroMusicSection.Local].Glyph,
                "曲名升序" => "M4,16 V4 M1,7 L4,4 L7,7 M10,5 H14 M10,10 H17 M10,15 H20",
                _ => SortPath
            };
            label.Children.Add(ToolLabel(names[i], icon, selected: choice == selected));
            button.Content = label;
            panel.Children.Add(button);
        }

        var hitArea = new Grid { Background = Brushes.Transparent };
        hitArea.MouseDown += (_, e) => { if (e.OriginalSource == hitArea) { e.Handled = true; CloseSort(); } };
        var scroll = new ScrollViewer {
            Content = panel, Style = ui.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var menu = ToolSurface(scroll, "SortMenu");
        menu.Width = 185;
        menu.HorizontalAlignment = HorizontalAlignment.Right;
        menu.VerticalAlignment = VerticalAlignment.Top;
        GlassMaterial.SetMinimumBackdropOpacity(menu, .92);
        var at = sort.TranslatePoint(new Point(sort.ActualWidth, sort.ActualHeight), host);
        double top = Math.Max(0, Math.Min(at.Y + 7, host.ActualHeight - (names.Length * 34 + 16)));
        menu.Margin = new Thickness(0, top, Math.Max(0, host.ActualWidth - at.X), 0);
        hitArea.Children.Add(menu);
        sort.SetResourceReference(BackgroundProperty, "GlassPresentationSelected");
        host.Children.Add(sortFlyout = hitArea);
        current?.Focus();
    }

    private void OpenSettings()
    {
        if (settingsView != null) return;
        CloseSort();
        if (debounce.IsEnabled) { debounce.Stop(); Filter(); }
        if (selecting) {
            CancelPreparation();
            selectionRevision++;
            selecting = false;
            all.IsEnabled = ShowCatalog ? localCount + onlineCount > 0 : shown.Length > 0;
        }
        lyricClock.Stop();
        _settingsSnapshot = null;
        settingsView = GlassPersonalizationPage.CreateMusicSettings(() => owner.GlassView.WallpaperColors, Rescan);
        AutomationProperties.SetAutomationId(settingsView, "Neuro.Music.Preferences");
        var frame = new DockPanel { Margin = new Thickness(0, 4, 0, ModMusic.MusicPlayerAvailable ? 106 : 0) };
        var back = ToolButton("返回曲库", "Back", ReturnToLibrary);
        back.Content = ToolLabel("返回曲库", BackPath);
        back.ToolTip = "返回曲库 (Esc)";
        var title = ui.Text("音乐设置");
        title.VerticalAlignment = VerticalAlignment.Center;
        title.FontSize = 17;
        title.FontWeight = FontWeights.SemiBold;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        var header = new DockPanel();
        DockPanel.SetDock(back, Dock.Right);
        header.Children.Add(back);
        header.Children.Add(new Image {
            Source = NeuroMotifs.Gear.Value, Width = 23, Height = 22,
            Stretch = Stretch.Uniform, Margin = new Thickness(9, 0, 8, 0), IsHitTestVisible = false
        });
        header.Children.Add(title);
        var bar = ToolSurface(header, "PreferencesHeader");
        bar.Margin = new Thickness(0,0,12,0);
        DockPanel.SetDock(bar, Dock.Top);
        frame.Children.Add(bar);
        frame.Children.Add(settingsView);
        layout.Visibility = Visibility.Collapsed;
        host.Children.Add(settingsPanel = frame);
        settingsView.Open();
        back.Loaded += (_, _) => { if (settingsPanel == frame) back.Focus(); };
    }

    private void ReturnToLibrary()
    {
        var target = section == NeuroMusicSection.Settings ? NeuroMusicSection.Discover : section;
        owner.PageChange(FormMain.PageType.Music, (FormMain.PageSubType)target);
    }

    private void CloseSettings()
    {
        if (settingsView == null) return;
        settingsView.Leave();
        settingsView.Dispose();
        settingsView = null;
        host.Children.Remove(settingsPanel!);
        settingsPanel = null;
        layout.Visibility = Visibility.Visible;
        if (open) sort.Focus();
    }
}
