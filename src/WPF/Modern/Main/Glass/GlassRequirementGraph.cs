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
using V = PCLCS.ModDependencyVisuals;
using Kind = PCLCS.ModDependencyKind;
using Match = PCLCS.ModDependencyMatchState;
using Tone = PCLCS.ModDependencyTone;

namespace PCL;

/// <summary>Fan in the declarations of each provider to the inspected mod. No solver or file I/O.</summary>
internal sealed class GlassRequirementGraph : Grid
{
    private sealed record Rule(string Id, string Name, string Label, string Range, string Raw, Tone Tone, bool Dashed);
    private readonly List<(FrameworkElement Anchor, Border Source, Rule Rule)> _edges = new();
    private readonly Border _target;
    private Border? _highlight;
    private const int PageSize = 8;

    internal static FrameworkElement Create(ModCandidateGroup group, string name, string version, Func<string, string, Image> icon)
    {
        var rules = group.VersionRules.Select(Describe).Concat(group.ArchiveRules.Select(requirement =>
            new Rule(requirement.OwnerId, requirement.OwnerName, "需要", GlassModCandidateList.DescribeRange(requirement.Range),
                requirement.Declaration, Tone.Accent, false)));
        var sources = rules.GroupBy(rule => rule.Id, StringComparer.Ordinal)
            .OrderByDescending(source => source.Any(rule => rule.Tone == Tone.Danger))
            .ThenBy(source => source.First().Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var host = new StackPanel();
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false };
        host.Children.Add(content);
        var target = group.Candidates.FirstOrDefault(c => c.Status == ModCandidateStatus.Selected);
        int page = 0;
        GlassRequirementGraph Draw() => new(sources.Skip(page * PageSize).Take(PageSize), target?.ModId ?? group.Id, name, version, icon);
        content.Content = Draw();
        if (sources.Length > PageSize)
        {
            var count = V.Text("", 12, false, "GlassPresentationSecondary");
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(10, 0, 10, 0);
            var previous = GlassControls.Command("上一组", size: GlassControls.Size.Inline);
            var next = GlassControls.Command("下一组", size: GlassControls.Size.Inline);
            void Refresh()
            {
                previous.IsEnabled = page > 0;
                next.IsEnabled = (page + 1) * PageSize < sources.Length;
                count.Text = $"{page + 1} / {(sources.Length + PageSize - 1) / PageSize}";
            }
            previous.Click += (_, _) => { page--; content.Content = Draw(); Refresh(); };
            next.Click += (_, _) => { page++; content.Content = Draw(); Refresh(); };
            Refresh();
            host.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0), Children = { previous, count, next } });
        }
        return host;
    }

    private static Rule Describe(ModVersionRequirement rule)
    {
        string label = rule.Kind switch {
            Kind.Required => "需要", Kind.Optional => rule.EnforceWhenPresent ? "若安装" : "可选",
            Kind.Recommended => "推荐", Kind.Suggested => "建议", Kind.Incompatible => "不兼容", _ => "不建议"
        };
        bool optional = rule.Kind is Kind.Recommended or Kind.Suggested or Kind.Conflict or Kind.Optional;
        bool negative = rule.Kind is Kind.Incompatible or Kind.Conflict;
        bool violated = negative ? rule.Match == Match.Satisfied : rule.Match == Match.Unsatisfied;
        string range = rule.Composite ? rule.Declaration : DescribeRange(rule.Range, rule.Syntax);
        if (rule.Bypassed) label = "已豁免";
        else if (rule.Composite) label = "组合条件";
        Tone tone = rule.Bypassed ? Tone.Neutral : rule.Match == Match.Unknown ? Tone.Caution :
            violated && !optional ? Tone.Danger : negative || optional ? Tone.Neutral : Tone.Accent;
        return new(rule.OwnerId, rule.OwnerName, label, range, rule.Declaration, tone, optional || negative || rule.Bypassed);
    }

    internal static string DescribeRange(string value, string syntax)
    {
        value = value.Trim();
        if (value is "" or "*") return "任意版本";
        if (syntax == "maven") return GlassModCandidateList.DescribeRange(value);
        if (value.Contains("||", StringComparison.Ordinal))
            return string.Join(" 或 ", value.Split("||").Select(part => DescribeRange(part, syntax)));
        // Combined Fabric predicates, wildcards and Quilt expressions retain their semantics.
        if (value.Contains(' ')) return value;
        return value switch {
            ['>', '=', .. var min] => "至少 " + min,
            ['<', '=', .. var max] => "不高于 " + max,
            ['>', .. var min] => "高于 " + min,
            ['<', .. var max] => "低于 " + max,
            ['=', .. var exact] => "仅限 " + exact,
            _ => value
        };
    }

    private GlassRequirementGraph(IEnumerable<IGrouping<string, Rule>> sources, string id, string name, string version,
        Func<string, string, Image> icon)
    {
        AutomationProperties.SetAutomationId(this, "Candidates.Network");
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26, GridUnitType.Star) });
        var stack = new StackPanel();
        Children.Add(stack);
        foreach (var group in sources)
        {
            var first = group.First();
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var origin = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            var image = icon(first.Id, first.Name);
            image.Width = image.Height = 24;
            image.Clip = new RectangleGeometry(new Rect(0, 0, 24, 24), 5, 5);
            origin.Children.Add(image);
            var title = V.Text(first.Name, 13, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextWrapping = TextWrapping.Wrap;
            title.MaxHeight = 40;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.ToolTip = first.Name + "\n" + first.Id;
            origin.Children.Add(title);
            line.Children.Add(origin);
            var limits = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            SetColumn(limits, 1);
            line.Children.Add(limits);
            var card = Box(line, false);
            card.MouseEnter += (_, _) => Highlight(card);
            card.MouseLeave += (_, _) => Highlight(null);
            stack.Children.Add(card);
            foreach (var rule in group)
            {
                var limit = new DockPanel { Margin = new Thickness(0, 2, 0, 2), ToolTip = rule.Raw };
                var badge = V.Chip(rule.Label, rule.Tone);
                badge.Margin = new Thickness(0, 0, 7, 0);
                if (rule.Tone == Tone.Neutral) badge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationTrack");
                limit.Children.Add(badge);
                var range = V.Text(rule.Range, 12.5, rule.Tone == Tone.Danger,
                    rule.Tone == Tone.Danger ? "GlassPresentationDangerText" : "GlassPresentationText");
                range.VerticalAlignment = VerticalAlignment.Center;
                limit.Children.Add(range);
                AutomationProperties.SetName(limit, first.Name + " " + rule.Label + " " + rule.Range);
                limits.Children.Add(limit);
                _edges.Add((limit, card, rule));
            }
        }
        var logo = icon(id, name);
        logo.HorizontalAlignment = HorizontalAlignment.Center;
        logo.Margin = new Thickness(0, 2, 0, 6);
        var heading = V.Text(name, 14, true);
        var selected = V.Text(version, 12, false, "GlassPresentationSecondary");
        heading.TextAlignment = selected.TextAlignment = TextAlignment.Center;
        selected.Margin = new Thickness(0, 3, 0, 2);
        _target = Box(new StackPanel { Children = { logo, heading, selected } }, true);
        _target.VerticalAlignment = VerticalAlignment.Center;
        _target.ToolTip = id;
        SetColumn(_target, 2);
        Children.Add(_target);
    }

    private static Border Box(UIElement content, bool target)
    {
        var box = new Border { Child = content, BorderThickness = new Thickness(target ? 1.4 : .8),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(9, target ? 7 : 3, 9, target ? 7 : 3), Margin = new Thickness(0, 2, 0, 2) };
        box.SetResourceReference(Border.BackgroundProperty, target ? "GlassPresentationSelected" : "GlassPresentationField");
        box.SetResourceReference(Border.BorderBrushProperty, target ? "GlassPresentationFocusEdge" : "GlassPresentationControlStroke");
        return box;
    }

    private void Highlight(Border? source)
    {
        _highlight?.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        _highlight = source;
        _highlight?.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover");
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_target.ActualWidth <= 0) return;
        Point target = _target.TranslatePoint(new Point(), this);
        for (int i = 0; i < _edges.Count; i++)
        {
            var (anchor, source, rule) = _edges[i];
            double y = anchor.TranslatePoint(new Point(0, anchor.ActualHeight / 2), this).Y;
            var start = new Point(source.ActualWidth, y);
            var end = new Point(target.X, target.Y + _target.ActualHeight * (.15 + .7 * (i + .5) / _edges.Count));
            double bend = (end.X - start.X) * .48;
            var ink = TryFindResource(V.BarKey(rule.Tone)) as Brush ?? SystemColors.ControlTextBrush;
            var pen = new Pen(ink, _highlight == source ? 2.3 : 1.4);
            if (rule.Dashed) pen.DashStyle = DashStyles.Dash;
            var curve = new StreamGeometry();
            using (var path = curve.Open())
            {
                path.BeginFigure(start, false, false);
                path.BezierTo(new Point(start.X + bend, y), new Point(end.X - bend, end.Y), new Point(end.X - 5, end.Y), true, false);
            }
            dc.PushOpacity(_highlight == null ? .82 : _highlight == source ? 1 : .16);
            dc.DrawGeometry(null, pen, curve);
            var arrow = new StreamGeometry();
            using (var path = arrow.Open())
            {
                path.BeginFigure(end, true, true);
                path.LineTo(new Point(end.X - 6, end.Y - 3), true, false);
                path.LineTo(new Point(end.X - 6, end.Y + 3), true, false);
            }
            dc.DrawGeometry(ink, null, arrow);
            dc.Pop();
        }
    }
}
