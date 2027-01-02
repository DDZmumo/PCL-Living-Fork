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
using System.Windows.Threading;
using System.Windows.Media;
#if PCLLF_CLASSIC
using OptionCheck = PCL.MyCheckBox;
#else
using OptionCheck = System.Windows.Controls.CheckBox;
#endif

namespace PCL;

internal sealed class GlassExportGroups
{
    private readonly FrameworkElement[] _options;
    private readonly List<Action> _refresh = new();
    private readonly List<GlassExportResources> _resources = new();
    private bool _queued;

    internal void Reload(string root, IReadOnlyList<string> entries)
    {
        foreach (var resource in _resources) resource.Reload(root, entries);
        Refresh();
    }

    internal GlassExportGroups(StackPanel list)
    {
        _options = list.Children.Cast<FrameworkElement>().ToArray();
        list.Children.Clear();
        var game = ExportVisuals.Rows();
        var personal = ExportVisuals.Rows();
        var privateOptions = new List<OptionCheck>();
        list.Children.Add(Section(LauncherText.Get("游戏与资源"), game));
        var privacy = Section(LauncherText.Get("个人内容"), personal);
        privacy.Margin = new Thickness(0, 15, 0, 0);
        list.Children.Add(privacy);
        for (int i = 0; i < _options.Length; i++) {
            var head = (OptionCheck)_options[i];
            int first = i + 1;
            while (i + 1 < _options.Length && _options[i + 1].Margin.Left > 0) i++;
            var children = _options[first..(i + 1)];
            bool isPersonal = head.Name is "CheckOptionsSaves" or "CheckOptionsServers" or "CheckOptionsScreenshots"
                or "CheckOptionsReplays" or "CheckOptionsSchematics";
            if (isPersonal) privateOptions.Add(head);
            (isPersonal ? personal : game).Children.Add(Group(head, children));
        }
        _refresh.Add(() => privacy.Visibility = privateOptions.Any(check => check.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed);
        void Queue(object sender, RoutedEventArgs args) {
            if (_queued) return;
            _queued = true;
            list.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => { _queued = false; Refresh(); }));
        }
        list.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(Queue));
        list.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(Queue));
#if PCLLF_CLASSIC
        foreach (var check in ReadOptions(true)) check.Change += (_, _) => Queue(list, new RoutedEventArgs());
#endif
        list.Loaded += Queue;
        Refresh();
    }

    // Selection follows each declared option's Visibility, independently of whether its expander is open.
    internal IEnumerable<OptionCheck> ReadOptions(bool includeHidden) => Checkboxes(_options, includeHidden);

    private static IEnumerable<OptionCheck> Checkboxes(IEnumerable<FrameworkElement> options, bool includeHidden)
    {
        foreach (var item in options) {
            if (!includeHidden && item.Visibility != Visibility.Visible) continue;
            if (item is OptionCheck check) yield return check;
            else if (item is Panel panel)
                foreach (var sub in panel.Children.OfType<OptionCheck>())
                    if (includeHidden || sub.Visibility == Visibility.Visible) yield return sub;
        }
    }

    internal void Refresh() { foreach (var update in _refresh) update(); }

    private static StackPanel Section(string title, Panel rows)
    {
        var label = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        return new StackPanel { Children = { label, rows } };
    }

    private FrameworkElement Group(OptionCheck head, FrameworkElement[] children)
    {
        var option = (ExportOption)head.Tag;
        bool required = head.Name == "CheckOptionsBasic";
        var files = children.OfType<Panel>().FirstOrDefault(panel =>
            panel.Name is "PanOptionsResourcePacks" or "PanOptionsSaves" or "PanOptionsShaderPacks");
        var icon = new System.Windows.Shapes.Path { Data = Geometry.Parse(ExportVisuals.Icon(head.Name)), Stretch = Stretch.Uniform,
            Width = 17, Height = 17, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "GlassPresentationText");
        var title = new TextBlock { Text = head.Name == "CheckOptionsMod" ? LauncherText.Get("模组") : option.Title,
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var detail = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        var pill = ExportVisuals.Chip("");
        pill.Margin = new Thickness(8, 0, 0, 0);
        var count = (TextBlock)pill.Child;
        DockPanel.SetDock(pill, Dock.Right);
        var art = new Grid { MinWidth = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        ExportVisuals.PreserveRowSize(art);
        art.Children.Add(icon);
        var header = new DockPanel { VerticalAlignment = VerticalAlignment.Center,
            Children = { art, pill, new StackPanel { Children = { title, detail } } } };
        var body = new StackPanel { Margin = new Thickness(29, 0, 0, 4) };
        var expander = new Expander { Content = body, Style = ExportVisuals.Style("GlassPresentationExpander") };
        GlassExportResources? resources = null;
        if (files != null || head.Name == "CheckOptionsMod") {
            var disabled = Checkboxes(children, true).FirstOrDefault(check => check.Name == "CheckOptionsDisabledMods");
            bool stackIcons = head.Name is "CheckOptionsMod" or "CheckOptionsResourcePacks" or "CheckOptionsShaderPacks";
            resources = new GlassExportResources(expander, art, files, disabled, stackIcons);
            if (stackIcons) header.SizeChanged += (_, e) => {
                if (e.WidthChanged) resources.FitCovers(e.NewSize.Width);
            };
            if (files == null) resources.CoverLoaded += () => {
                detail.Text = resources.Summary;
                detail.ToolTip = detail.Text;
            };
            _resources.Add(resources);
            if (files != null) body.Children.Add(resources);
        }
        UniformGrid? row = null;
        foreach (var child in children) {
            if (child == files) {
                // The controller reads the original checkboxes, including every off-page selection.
                body.Children.Add(new Border { Child = child, Visibility = Visibility.Collapsed });
            } else if (child is UniformGrid block) {
                row = null;
                block.Margin = new Thickness();
                body.Children.Add(block);
            } else {
                if (row is null) { row = new UniformGrid { Columns = 2 }; body.Children.Add(row); }
                child.Margin = new Thickness(0, 0, 12, 0);
                row.Children.Add(child);
            }
        }
        // Keep mod options above the filter and pager without changing the controller's rule order.
        if (resources != null && files == null) body.Children.Add(resources);
        body.SizeChanged += (_, args) => {
            if (!args.WidthChanged) return;
            int columns = args.NewSize.Width < 500 ? 1 : 2;
            foreach (var block in body.Children.OfType<UniformGrid>())
                if (block.Columns != columns) block.Columns = columns;
        };
        var host = new DockPanel { MinHeight = 36, Margin = new Thickness(0, 6, 0, 6) };
        host.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(UIElement.Visibility)) { Source = head });
        var selector = ExportVisuals.Switch(head);
        head.Margin = new Thickness();
        var toggle = new Grid { MinWidth = 44, Height = 36, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        ExportVisuals.PreserveRowSize(toggle);
        head.VerticalAlignment = VerticalAlignment.Center;
        if (required) {
            toggle.Children.Add(new Border { Child = head, Visibility = Visibility.Collapsed });
            var badge = ExportVisuals.Chip(LauncherText.Get("必选"));
            badge.Margin = new Thickness();
            badge.Padding = new Thickness(5, 2, 5, 2);
            toggle.Children.Add(badge);
        } else {
            if (!ReferenceEquals(head, selector))
                toggle.Children.Add(new Border { Child = head, Visibility = Visibility.Collapsed });
            toggle.Children.Add(selector);
        }
        DockPanel.SetDock(toggle, Dock.Right);
        host.Children.Add(toggle);
        var left = new Grid();
        ExportVisuals.PreserveRowSize(left);
        left.Children.Add(expander);
        host.Children.Add(left);
        // A newly included world should be visible for review before sharing.
        if (head.Name == "CheckOptionsSaves")
            selector.Click += (_, _) => expander.IsExpanded = selector.IsChecked == true;

        if (head.Name == "CheckOptionsJava") {
            // Java discovery can finish after the rest of the option list.
            title.Text = LauncherText.Get("运行环境");
            detail.SetBinding(TextBlock.TextProperty, ExportVisuals.Caption(head));
            detail.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = detail });
            pill.Visibility = Visibility.Collapsed;
            left.Children.Remove(expander);
            left.Children.Add(header);
            return host;
        }
        _refresh.Add(() => {
            if (head.Visibility != Visibility.Visible) return;
            bool on = ExportVisuals.Selected(head);
            int total = 0, chosen = 0;
            var names = new List<string>(2);
            if (on) {
                foreach (var box in Checkboxes(files is null ? children : [files], false)) {
                    total++;
                    if (!ExportVisuals.Selected(box)) continue;
                    chosen++;
                    if (files != null && names.Count < 2 && box.Tag is ExportOption { Title: { } name }) names.Add(name);
                }
            }
            resources?.Update(on);
            bool expandable = on && (total > 0 || resources?.Count > 0 || Checkboxes(children, false).Any());
            if (expandable && expander.Header == null) {
                left.Children.Remove(header);
                expander.Header = header;
            } else if (!expandable && header.Parent != left) {
                expander.Header = null;
                left.Children.Add(header);
            }
            expander.Visibility = expandable ? Visibility.Visible : Visibility.Collapsed;
            string? preview = head.Name switch {
                "CheckOptionsMod" => LauncherText.Get("启用的模组"),
                "CheckOptionsServers" => LauncherText.Get("包含已保存的服务器地址"),
                _ => option.Description
            };
            if (files != null) preview = !on ? null : chosen == 0 ? LauncherText.Get("未选择文件")
                : string.Join("、", names) + (chosen > names.Count ? "…" : "");
            detail.Text = preview ?? "";
            detail.ToolTip = preview;
            detail.Visibility = string.IsNullOrWhiteSpace(preview) ? Visibility.Collapsed : Visibility.Visible;
            header.Opacity = on ? 1 : 0.72;
            bool mods = files == null && resources?.Count > 0 && on;
            if (mods) {
                detail.Text = resources!.Summary;
                detail.ToolTip = detail.Text;
            }
            pill.Visibility = total > 0 || mods ? Visibility.Visible : Visibility.Collapsed;
            count.Text = mods ? LauncherText.Format("{0} 个模组", resources!.Count)
                : files == null ? LauncherText.Format("设置 {0} / {1}", chosen, total) : LauncherText.Format("已选 {0} / {1}", chosen, total);
            AutomationProperties.SetName(expander, title.Text + " · " + count.Text);
        });
        return host;
    }
}
