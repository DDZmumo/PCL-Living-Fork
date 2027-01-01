// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static Border Surface(Control content, string shade = "Field", int radius = 8, bool edge = true) =>
        UI.Shared.ControlParts.Surface(content, shade, radius, edge);

    private static Border Divider() => Surface(new Border { Height = 1 }, "GlassSeparator", 0, false);

    private static GlassPanel Badge(string title) => new()
    {
        Backdrop = GlassBackdrop.Section, Edge = true, CornerRadius = new(8),
        Padding = new Thickness(10, 0), Height = 27, HorizontalAlignment = HorizontalAlignment.Left,
        Child = Text(title, 15, true)
    };

    private static StackPanel SectionBox(string name, params Control[] rows)
    {
        var stack = Stack();
        stack.Spacing = 0;
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
            {
                // Draw on the boundary like GlassSettingRowStack, never add a
                // pixel to every row (which drifts farther on longer pages).
                var line = Divider();
                line.Margin = new Thickness(0, 0, 0, -1);
                line.IsHitTestVisible = false;
                stack.Children.Add(line);
            }
            stack.Children.Add(row);
        }
        var section = Stack(Badge(name), new GlassPanel { Child = stack, Padding = new Thickness(16, 2.8) });
        // At 125% per-child rounding turns 58 + 11 + 11 into 80.8. Keep
        // fractional edge insets inside each card instead of accumulating drift.
        section.UseLayoutRounding = false;
        section.Spacing = 8;
        return section;
    }

    private static Grid Setting(string text, string tip, Control control, double controlWidth = 220)
    {
        var description = Hint(tip);
        description.FontSize = 12;
        description.IsVisible = !string.IsNullOrWhiteSpace(tip);
        var labels = Stack(Text(text, 14), description);
        labels.Spacing = 3;
        var row = Pair(labels, control);
        row.MinHeight = 58;
        row.Margin = new Thickness(0, 11);
        row.RowDefinitions = new("Auto,Auto");
        row.ColumnDefinitions[1].Width = GridLength.Auto;
        row.ColumnSpacing = 20;
        if (control is ComboBox or TextBox or Slider or Grid)
        {
            control.Width = controlWidth;
            row.SizeChanged += (_, e) =>
            {
                // Keep the WPF right edge fixed. Only shrink the editor when a narrow
                // viewport would leave too little space for the explanation.
                control.Width = Math.Clamp(e.NewSize.Width - 166, 116, controlWidth);
            };
        }
        if (control is TextBox { AcceptsReturn: false } entry)
            entry.MinHeight = text == "游戏窗口标题" || entry.PlaceholderText == PCLCS.LauncherText.Get("跟随全局设置") ? 38 : 34;
        Avalonia.Automation.AutomationProperties.SetName(control, PCLCS.LauncherText.Get(text));
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        return row;
    }

    private ToggleButton Toggle(string label, bool value, Action<bool> changed)
    {
        var toggle = new ToggleButton { IsChecked = value, Classes = { "switch" } };
        Avalonia.Automation.AutomationProperties.SetName(toggle, label);
        toggle.IsCheckedChanged += (_, _) => { changed(toggle.IsChecked == true); vm.Save(); };
        return toggle;
    }

    private ComboBox Choice(string[] values, int index, Action<int> changed)
    {
        var combo = Combo(values, values[Math.Clamp(index, 0, values.Length - 1)]);
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { changed(combo.SelectedIndex); vm.Save(); } };
        return combo;
    }

    private TextBox SettingField(string placeholder, string value, Action<string> save)
    {
        var field = Edit(placeholder, value);
        field.MaxLength = 100;
        field.TextChanged += (_, _) =>
        {
            if ((field.Text ?? "") == value) return;
            save(value = field.Text ?? "");
            vm.Save();
        };
        return field;
    }

    private static Control Banner(Route icon, string name, string? description = null, Control? extra = null)
    {
        var glyph = Glyph(Icon(icon));
        glyph.Width = glyph.Height = 24;
        glyph.Margin = default;
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        var circle = Surface(glyph, "Picked", 26);
        circle.Width = circle.Height = 52;
        var caption = Stack(Text(name, 20, true));
        if (description != null) caption.Children.Add(Hint(description));
        if (extra != null) { caption.Spacing = 4; caption.Children.Add(extra); }
        var grid = new Grid { ColumnDefinitions = new("52,*"), ColumnSpacing = 16 };
        Grid.SetColumn(caption, 1);
        grid.Children.Add(circle);
        grid.Children.Add(caption);
        return new GlassPanel { Child = grid, CornerRadius = new(16), Padding = new Thickness(23, 20), Margin = new Thickness(0, 0, 0, 8) };
    }

    private Control SearchBar(TextBox field, Func<Task> submit, Control? extra = null, bool live = false)
    {
        var glass = Glyph("M15,9 A6,6 0 1 1 3,9 A6,6 0 1 1 15,9 M13,13 L21,21");
        glass.Margin = new Thickness(9,0,0,0);
        glass.Width = glass.Height = 12;
        glass.StrokeThickness = 1.45;
        Enter(field, submit);
        field.Classes.Add("search");
        field.Background = Brushes.Transparent;
        field.BorderThickness = new Thickness(0);
        field.Height = 30;
        field.MinHeight = 0;
        field.Padding = new Thickness(8, 2);
        var placeholder = SingleLine(field.PlaceholderText ?? "", 13);
        placeholder.Classes.Add("muted");
        placeholder.IsHitTestVisible = false;
        placeholder.Margin = new Thickness(8, 0);
        placeholder.IsVisible = string.IsNullOrEmpty(field.Text);
        Avalonia.Automation.AutomationProperties.SetName(field, placeholder.Text);
        field.PlaceholderText = null;
        var search = AsyncBtn("搜索", submit);
        search.Classes.Clear();
        search.Classes.Add("segment");
        search.Width = 54;
        search.IsVisible = !live;
        var clear = Symbol("M4,4 L20,20 M4,20 L20,4", "清空搜索", () =>
        {
            field.Text = "";
            field.Focus();
            if (!live) _ = Guard(submit);
        });
        clear.Width = clear.Height = 26;
        if (clear.Content is Control cross) cross.Width = cross.Height = 11;
        clear.IsVisible = !string.IsNullOrEmpty(field.Text);
        field.TextChanged += (_, _) =>
        {
            clear.IsVisible = !string.IsNullOrEmpty(field.Text);
            placeholder.IsVisible = !clear.IsVisible;
        };
        var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto") };
        Grid.SetColumn(field, 1);
        Grid.SetColumn(placeholder, 1);
        Grid.SetColumn(clear, 2);
        Grid.SetColumn(search, 3);
        grid.Children.Add(clear);
        grid.Children.Add(glass);
        grid.Children.Add(field);
        grid.Children.Add(placeholder);
        grid.Children.Add(search);
        var bar = Surface(grid, vm.Page is Route.Java or Route.GameJava ? "Field" : "Sheet");
        bar.Classes.Add("searchFrame");
        if (extra == null) return bar;
        var row = Pair(bar, extra);
        row.ColumnSpacing = 12;
        return row;
    }

    private Control FoldSection(string name, int count, Control content, bool expanded, double headerHeight = 50)
    {
        var arrow = Glyph("M7,4 L15,12 7,20");
        arrow.Width = arrow.Height = 9;
        arrow.Margin = default;
        var rotation = new RotateTransform();
        arrow.RenderTransform = rotation;
        var circle = Surface(arrow, "Picked", 13, false);
        circle.Width = circle.Height = 26;
        var clip = new Border { Child = content, ClipToBounds = true };
        var slide = new Motion(clip, expanded ? 1 : 0, .22, 1, v => rotation.Angle = 90 * v);
        var header = Btn(name, () =>
        {
            expanded = !expanded;
            Reveal(clip, expanded);
            slide.To(expanded ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
            if (expanded && content is Panel rows) Cascade(rows.Children);
        });
        header.Classes.Clear();
        header.Classes.Add("row");
        header.Height = headerHeight;
        header.Padding = new Thickness(18, 0);
        header.Content = Pair(count < 0 ? Text(name, 15, true) : Row(Text(name, 15, true), Chip(count.ToString())), circle);
        Avalonia.Automation.AutomationProperties.SetName(header, count < 0 ? name : $"{name} ({count})");
        var group = Stack(header, clip);
        group.Spacing = 0;
        Reveal(clip, expanded, true);
        slide.To(expanded ? 1 : 0, true);
        return new GlassPanel { Child = group, Padding = default };
    }

    private async Task ResetPage(Route page)
    {
        var label = Group.For(page).Pages.First(p => p.Page == page).Label;
        var token = Token;
        var selected = vm.Selected;
        if (!await vm.Confirm("初始化本页设置", $"将「{label}」中的设置恢复为默认值？")) return;
        if (token.IsCancellationRequested || page == Route.GameOptions && !ReferenceEquals(selected, vm.Selected)) return;
        var defaults = new WorkspaceData();
        switch (page)
        {
            case Route.GameOptions when vm.Selected != null:
                var instance = Data.For(vm.Selected);
                instance.Memory = 0; instance.Fullscreen = null; instance.Wallpaper = null;
                instance.AutomaticMemory = false; instance.GarbageCollector = null;
                instance.PersonalIndependent = false;
                instance.AutoServer = "";
                instance.DisableModUpdates = false;
                instance.CompactBeforeLaunch = null;
                instance.Information = instance.WindowTitle = instance.JvmArguments = instance.GameArguments = "";
                vm.ApplyGamePreferences();
                break;
            case Route.Launch:
                Data.CompactBeforeLaunch = false;
                Data.Isolation = defaults.Isolation; Data.Priority = defaults.Priority;
                Data.WindowTitle = ""; Data.Information = defaults.Information;
                Data.Visibility = null; Data.Minimize = false; Data.Memory = defaults.Memory;
                Data.Fullscreen = false; Data.WindowMode = 1; Data.AutomaticMemory = false;
                Data.WindowWidth = defaults.WindowWidth; Data.WindowHeight = defaults.WindowHeight;
                Data.JvmArguments = Data.GameArguments = ""; Data.GarbageCollector = defaults.GarbageCollector;
                vm.AutoFill = vm.ShowLog = false; vm.CheckMods = Data.ConfirmStop = true;
                break;
            case Route.Appearance:
                vm.Expanded = false; Data.Motion = true; Data.VisualMode = 1;
                Data.Wallpaper = ""; vm.PanelOpacity = Data.Opacity = defaults.Opacity;
                Data.HiddenFeatures = []; vm.RevealHidden = false;
                Data.RecentWorlds = defaults.RecentWorlds; vm.UpdateRecent();
                ResetAppearance();
                vm.ApplyGamePreferences();
                break;
            case Route.DownloadSettings:
                Data.Parallelism = defaults.Parallelism;
                Data.DownloadLimitKiB = defaults.DownloadLimitKiB;
                DownloadBandwidth.Shared.SetLimit(Data.DownloadLimitKiB);
                break;
            case Route.System:
                Data.DebugDetails = defaults.DebugDetails;
                Data.ShowModUpdateBanner = defaults.ShowModUpdateBanner;
                Data.DefaultChinese = defaults.DefaultChinese;
                Data.AnnouncementPreference = defaults.AnnouncementPreference;
                Data.CacheFolder = defaults.CacheFolder;
                break;
            case Route.Experiments: Data.Timing = Data.FastPrepare = false; break;
            default: return;
        }
        if (!vm.TrySave()) return;
        vm.Redraw();
        vm.Notify("已初始化" + label + "设置！");
    }
}
