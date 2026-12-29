// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLCS;
using Inspector = PCL.ModDependencyInspector;
using V = PCLCS.ModDependencyVisuals;
using Tone = PCLCS.ModDependencyTone;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>Project a page of the solver's evidence without opening any additional files.</summary>
internal sealed class GlassModCandidateList(Inspector.InspectionReport report, Canvas graph)
{
    private ILookup<string, Inspector.ModInfo>? _sources;

    internal FrameworkElement Render(ModCandidateGroup group, IReadOnlyList<ModProviderCandidate> page, ModProviderCandidate? replacement)
    {
        _sources ??= report.Mods.Where(m => !m.IsBuiltin && !string.IsNullOrEmpty(m.RootPath))
            .ToLookup(m => System.IO.Path.GetFileName(m.RootPath), StringComparer.OrdinalIgnoreCase);
        var all = group.Candidates;
        var chosen = all.Where(c => c.Status == ModCandidateStatus.Selected).ToArray();
        int nested = all.Count(c => c.IsNested);
        int compatible = all.Count(c => c.Cause == ModCandidateReason.CompatibleAlternatives);
        int unknown = all.Count(c => c.Status == ModCandidateStatus.Unknown) - compatible;
        int excluded = all.Count - chosen.Length - unknown - compatible;
        var minimum = CommonMinimum(group.ArchiveRules);
        string name = all.FirstOrDefault(c => c.ModId == group.Id)?.Name ?? group.Id;
        string headline = chosen.Length switch {
            0 => name + (unknown > 0 ? " · 尚未确定使用哪个版本" : " · 没有选中的版本"),
            1 => name + "  ·  已选中 " + (chosen[0].ProvidedVersion ?? "未知版本"),
            _ => $"{name}  ·  已选中 {chosen.Length} 份"
        };
        bool attention = chosen.Length != 1 || chosen.Any(c => c.Cause is not
            (ModCandidateReason.Active or ModCandidateReason.SelectedJarJar or ModCandidateReason.SelectedNested));
        string? note = null;
        if (compatible > 0 && chosen.Length == 0 && unknown == 0) {
            headline = name + " · " + LauncherText.Get("满足要求");
            note = LauncherText.Get("多个内嵌版本都满足要求，具体版本由加载器选择");
            attention = false;
        }
        else if (minimum is { HasCandidate: false, BundledVersion: { } bundled } && all.Count > 0 &&
            all.All(c => c.Status == ModCandidateStatus.Excluded && c.Cause == ModCandidateReason.OutsideRange) &&
            ModDependencyVersions.MatchVersion(bundled, minimum.Range, "maven") == ModDependencyMatchState.Satisfied)
        {
            headline = $"{minimum.OwnerName} 自带 {name} {bundled}";
            note = "这份库没有单独列为模组。下方候选均未选中，实际加载版本由加载器决定。";
            attention = false;
        }
        var chips = new List<Border> { V.Chip($"候选 {all.Count} 份", Tone.Neutral) };
        if (nested > 0) chips.Add(V.Chip($"内嵌 {nested} 份", Tone.Neutral));
        if (excluded > 0) chips.Add(V.Chip($"已排除 {excluded} 份", Tone.Neutral));
        if (compatible > 0) chips.Add(V.Chip(LauncherText.Format("{0} 份满足要求", compatible), Tone.Accent));
        if (unknown > 0) chips.Add(V.Chip($"未确定 {unknown} 份", Tone.Caution));
        if (replacement != null) chips.Add(V.Chip("试算可替代 " + replacement.ProvidedVersion, Tone.Accent));
        var panel = new StackPanel();
        var lead = V.Lead(note != null ? "i" : attention ? "!" : "✓", attention ? Tone.Caution : Tone.Accent, headline, chips, note);
        lead.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(lead);
        if (group.Requirements.Count > 0) panel.Children.Add(Rules(group, minimum, name, chosen));
        if (all.Count == 0) panel.Children.Add(V.Text("当前未找到提供该 ID 的本地模组。"));
        else
        {
            var header = Columns();
            header.Margin = new Thickness(13, 3, 31, 7);
            Add(header, V.Text("来源模组", 12, true, "GlassPresentationSecondary"), 0);
            Add(header, V.Text("提供版本", 12, true, "GlassPresentationSecondary"), 2);
            Add(header, V.Text("选择结果", 12, true, "GlassPresentationSecondary"), 3);
            panel.Children.Add(header);
            foreach (var candidate in page) panel.Children.Add(Card(group.Id, candidate, ReferenceEquals(candidate, replacement), minimum));
        }
        return panel;
    }

    // Only summarize a single coordinate whose declarations are all inclusive lower bounds.
    // Delegate ordering to the same Maven matcher used for the inspection.
    internal static ModArchiveRequirement? CommonMinimum(IReadOnlyList<ModArchiveRequirement> rules)
    {
        ModArchiveRequirement? strongest = null;
        foreach (var rule in rules)
        {
            string range = rule.Range.Trim();
            if (rule.Coordinate != rules[0].Coordinate || range.Length < 4 || range[0] != '[' ||
                !range.EndsWith(",)", StringComparison.Ordinal) || range[1..^2].IndexOfAny(['[', ']', '(', ')', ',']) >= 0)
                return null;
            string value = Minimum(rule);
            if (ModDependencyVersions.MatchVersion(value, range, "maven") != ModDependencyMatchState.Satisfied) return null;
            if (strongest == null || ModDependencyVersions.MatchVersion(Minimum(strongest), range, "maven") == ModDependencyMatchState.Unsatisfied)
                strongest = rule;
        }
        return strongest;
    }

    private static string Minimum(ModArchiveRequirement rule) => rule.Range.Trim()[1..^2].Trim();

    internal static string DescribeRange(string range)
    {
        string text = range.Trim();
        if (text.Length < 3 || text[0] is not ('[' or '(') || text[^1] is not (']' or ')'))
            return "推荐版本 " + text;
        string body = text[1..^1];
        if (body.IndexOfAny(['[', ']', '(', ')']) >= 0) return "允许多个版本区间，见原始声明";
        string[] parts = body.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 1 && text[0] == '[' && text[^1] == ']') return "仅限 " + parts[0];
        if (parts.Length != 2) return "请查看原始声明";
        string lower = parts[0].Length == 0 ? "" : (text[0] == '[' ? "至少 " : "高于 ") + parts[0];
        string upper = parts[1].Length == 0 ? "" : (text[^1] == ']' ? "不高于 " : "低于 ") + parts[1];
        return lower.Length == 0 ? upper : upper.Length == 0 ? lower : lower + "，且" + upper;
    }

    private FrameworkElement Rules(ModCandidateGroup group, ModArchiveRequirement? minimum, string name, ModProviderCandidate[] chosen)
    {
        var body = new StackPanel();
        var details = new StackPanel { Margin = new Thickness(12, 0, 12, 8) };
        int sources = group.ArchiveRules.Select(rule => rule.OwnerId).Concat(group.VersionRules.Select(rule => rule.OwnerId))
            .Distinct(StringComparer.Ordinal).Count();
        string headline = minimum != null ? $"至少需要 {Minimum(minimum)}（{minimum.OwnerName} 的要求）" :
            sources > 0 ? $"{sources} 个模组 · {group.Requirements.Count} 条声明" : $"{group.Requirements.Count} 条声明";
        var caption = V.Text("版本要求", 13, true);
        caption.Margin = new Thickness(0, 0, 12, 0);
        var summary = new DockPanel { Children = { caption, V.Text(headline, 12.5, false, "GlassPresentationSecondary") } };
        var toggle = Disclosure(summary, details, "版本要求，" + headline);
        AutomationProperties.SetAutomationId(toggle, "Candidates.Rules");
        toggle.Click += (_, _) => {
            if (details.Children.Count > 0) return;
            if (sources > 0)
            {
                var target = chosen.Length == 1 ? chosen[0] : null;
                string version = target?.ProvidedVersion ?? (chosen.Length > 1 ? $"已选 {chosen.Length} 份" :
                    group.Candidates.Any(item => item.Cause == ModCandidateReason.CompatibleAlternatives) ? LauncherText.Get("满足要求") :
                    minimum != null ? "至少 " + Minimum(minimum) : "未选中版本");
                details.Children.Add(GlassRequirementGraph.Create(group, name, version, (id, title) => {
                    var mod = report.Mods.FirstOrDefault(m => m.Id == id && m.Enabled && !m.IsNested) ??
                        report.Mods.FirstOrDefault(m => m.Id == id && m.Enabled);
                    return SourceIcon(mod, title);
                }));
            }
            var raw = V.Text(string.Join("\n", group.Requirements), 12, false, "GlassPresentationSecondary");
            raw.Margin = new Thickness(12, 2, 12, 6);
            details.Children.Add(Disclosure(V.Text("原始声明", 12), raw, "原始声明"));
            details.Children.Add(raw);
        };
        body.Children.Add(toggle);
        body.Children.Add(details);
        return Surface(body, false);
    }

    private Image SourceIcon(Inspector.ModInfo? source, string owner)
    {
        var image = new Image { Width = 30, Height = 30, Margin = new Thickness(0, 0, 10, 0),
            Clip = new RectangleGeometry(new Rect(0, 0, 30, 30), 6, 6), Source = V.Monogram(owner) };
        // Follow the graph's asynchronous image when the provider already has a graph node.
        if (source != null)
            foreach (var tile in graph.Children.OfType<Border>())
                if (tile.Tag is ModDependencyGraphNodeData node && node.FileName == source.RootPath &&
                    node.IconPath == source.IconPath && !string.IsNullOrEmpty(node.IconPath) &&
                    tile.Child is Grid content && content.Children[0] is Image icon)
                {
                    image.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Source") { Source = icon, Mode = System.Windows.Data.BindingMode.OneWay });
                    break;
                }
        return image;
    }

    private Border Card(string id, ModProviderCandidate item, bool alternative, ModArchiveRequirement? minimum)
    {
        bool selected = item.Status == ModCandidateStatus.Selected;
        string status = ModCandidateBrowser.StatusLabel(item, alternative);
        string version = item.ProvidedVersion ?? "版本未知";
        var source = _sources![item.FileName].FirstOrDefault(m => m.Id == (item.IsNested ? item.ParentId : item.ModId));
        string owner = source?.Name ?? (item.IsNested ? item.ParentId : item.Name) ?? item.FileName;
        var grid = Columns();
        var origin = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        origin.Children.Add(SourceIcon(source, owner));
        origin.Children.Add(Pair(owner, item.FileName));
        Add(grid, origin, 0);
        var arrow = new Path { Data = Geometry.Parse("M0,5 H17 M12,0 L17,5 12,10"), Width = 19, Height = 12,
            StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left };
        arrow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, selected ? "GlassPresentationAccent" : "GlassPresentationSecondary");
        Add(grid, arrow, 1);
        var provider = Pair(version, (item.IsNested ? "内嵌" : "独立") + (string.IsNullOrEmpty(item.Loader) ? "" : " · " + item.Loader));
        provider.Margin = new Thickness(0, 0, 8, 0);
        Add(grid, provider, 2);
        var decision = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var badge = V.Chip(status, selected || alternative || item.Cause == ModCandidateReason.CompatibleAlternatives ? Tone.Accent :
            item.Status == ModCandidateStatus.Unknown ? Tone.Caution : Tone.Neutral);
        badge.HorizontalAlignment = HorizontalAlignment.Left;
        badge.Margin = new Thickness(0, 0, 0, 3);
        if (selected)
        {
            badge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
            ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationOnAccent");
        }
        else if (!alternative && item.Status == ModCandidateStatus.Excluded)
            badge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationTrack");
        decision.Children.Add(badge);
        string reason = alternative ? "当前未选用，试算移除后可接替。" : item.Reason;
        if (!alternative && item.Cause == ModCandidateReason.OutsideRange && minimum != null &&
            ModDependencyVersions.MatchVersion(version, minimum.Range, "maven") == ModDependencyMatchState.Unsatisfied)
            reason = $"低于最低要求 {Minimum(minimum)}";
        decision.Children.Add(V.Text(reason, 12, false, "GlassPresentationSecondary"));
        Add(grid, decision, 3);
        var details = new StackPanel { Margin = new Thickness(14, 0, 14, 11) };
        if (item.ModId != id || item.ProvidedVersion != item.Version)
            details.Children.Add(V.Text($"{item.ModId} {item.Version} 提供 {id} {version}", 12));
        if (reason != item.Reason) details.Children.Add(V.Text(item.Reason, 12));
        details.Children.Add(V.Text(item.FileName + (string.IsNullOrEmpty(item.MetadataPath) ? "" :
            "  ›  " + item.MetadataPath.Replace("!", "  ›  ")), 12, false, "GlassPresentationSecondary"));
        var toggle = Disclosure(grid, details, $"{owner} 提供 {id} {version}，{status}。{reason}");
        AutomationProperties.SetAutomationId(toggle, "Candidates.Provider");
        return Surface(new StackPanel { Children = { toggle, details } }, selected);
    }

    private static Grid Columns()
    {
        var grid = new Grid();
        foreach (int weight in new[] { 38, 0, 23, 39 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = weight == 0 ? new GridLength(32) : new GridLength(weight, GridUnitType.Star) });
        return grid;
    }

    private static void Add(Grid grid, UIElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static TextBlock Line(string value, bool strong)
    {
        var text = V.Text(value, strong ? 13.5 : 12, strong, strong ? "GlassPresentationText" : "GlassPresentationSecondary");
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.ToolTip = value;
        return text;
    }

    private static StackPanel Pair(string name, string note)
    {
        var subtitle = Line(note, false);
        subtitle.Margin = new Thickness(0, 3, 0, 0);
        return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Line(name, true), subtitle } };
    }

    private static Border Surface(UIElement child, bool selected)
    {
        var box = new Border { Child = child, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(selected ? 1.4 : .8),
            Margin = new Thickness(0, 0, 0, 7) };
        box.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationSelected" : "GlassPresentationField");
        box.SetResourceReference(Border.BorderBrushProperty, selected ? "GlassPresentationFocusEdge" : "GlassPresentationControlStroke");
        return box;
    }

    private static Button Disclosure(UIElement header, FrameworkElement details, string name)
    {
        details.Visibility = Visibility.Collapsed;
        var arrow = new Path { Data = Geometry.Parse("M1,1 L5,5 1,9"), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round,
            Width = 7, Height = 11, Margin = new Thickness(9, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(.5, .5) };
        arrow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "GlassPresentationSecondary");
        DockPanel.SetDock(arrow, Dock.Right);
        var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { arrow, header } }, Padding = new Thickness(12, 8, 12, 8) };
        button.SetResourceReference(FrameworkElement.StyleProperty, "GlassPresentationBandRow");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => {
            bool expand = details.Visibility != Visibility.Visible;
            details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            arrow.RenderTransform = new RotateTransform(expand ? 90 : 0);
        };
        return button;
    }
}
