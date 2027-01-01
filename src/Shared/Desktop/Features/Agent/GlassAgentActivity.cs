// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>Each batch follows the assistant's preceding text. History is materialized on demand.</summary>
internal sealed class GlassAgentActivity : StackPanel
{
    private const string Secondary = "GlassPresentationSecondary";
    private const string TextBrush = "GlassPresentationText";
    private readonly AgentChatMessageRecord _message;
    private readonly GlassPageResources _resources;
    private readonly Func<string, FrameworkElement> _markdown;
    private readonly Button _toggle;
    private readonly TextBlock _caption = Label(12.5, Secondary);
    private readonly RotateTransform _arrow = new();
    private readonly StackPanel _timeline = new();
    private readonly Grid _process = new();
    private readonly Border _guide = new() {
        Width = 1.5, HorizontalAlignment = HorizontalAlignment.Left, Opacity = .48,
        Margin = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(1), IsHitTestVisible = false
    };
    private readonly IReadOnlyList<AgentActionRecord> _steps;
    private readonly List<Batch> _batches = new();
    private int _rendered;

    internal GlassAgentActivity(AgentChatMessageRecord message, GlassPageResources resources,
        Func<string, FrameworkElement> markdown)
    {
        _message = message;
        _resources = resources;
        _markdown = markdown;
        _steps = message.Actions.Count == 0 && message.ToolSummaries.Count != 0
            ? message.ToolSummaries.Select(name => new AgentActionRecord { Tool = name }).ToArray()
            : message.Actions;
        _toggle = Disclosure(_caption, _arrow, resources);
        _toggle.Click += (_, _) => ShowTimeline(_timeline.Visibility != Visibility.Visible, false, 0);
        Children.Add(_toggle);
        _guide.SetResourceReference(Border.BackgroundProperty, Secondary);
        _process.Children.Add(_guide);
        _process.Children.Add(_timeline);
        Children.Add(_process);
        Refresh(false, 0);
    }

    private static Button Disclosure(TextBlock caption, RotateTransform rotation, GlassPageResources resources,
        UIElement? icon = null)
    {
        var arrow = new WpfPath {
            Data = Geometry.Parse("M1,1 L5,5 L1,9"), StrokeThickness = 1.5, Width = 7, Height = 11,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = rotation,
            Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center
        };
        arrow.SetResourceReference(WpfPath.StrokeProperty, Secondary);
        DockPanel.SetDock(arrow, Dock.Right);
        var content = new DockPanel { Children = { arrow } };
        if (icon != null) content.Children.Add(icon);
        content.Children.Add(caption);
        return new Button {
            Style = resources.Style("GlassPresentationRowButton"), HorizontalAlignment = HorizontalAlignment.Left,
            MinHeight = 26, Margin = new Thickness(-4, 0, 0, 0), Padding = new Thickness(4, 2, 6, 2),
            Content = content
        };
    }

    private static string Duration(long ms)
    {
        if (ms < 1000) return "<1 秒";
        long seconds = ms / 1000;
        if (seconds < 60) return $"{seconds} 秒";
        if (seconds < 3600) return $"{seconds / 60} 分 {seconds % 60} 秒";
        return $"{seconds / 3600} 小时 {seconds / 60 % 60} 分";
    }

    private static string Issues(IReadOnlyList<AgentActionRecord> steps, bool live)
    {
        int failed = steps.Count(s => s.State == AgentActionState.Failed);
        int stopped = steps.Count(s => s.State is AgentActionState.Interrupted or AgentActionState.Denied || !live && s.Pending);
        return (failed > 0 ? $"  ·  {failed} 项失败" : "") + (stopped > 0 ? $"  ·  {stopped} 项未完成" : "");
    }

    internal void Refresh(bool live, long now)
    {
        Visibility = _steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_steps.Count == 0) return;
        _toggle.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        if (!live) {
            var elapsed = _message.ElapsedMs is long ms ? $"用时 {Duration(ms)}  ·  " : "";
            _caption.Text = elapsed + $"{_steps.Count} 项操作" + Issues(_steps, false);
            // Release rich text and any live spinners, including when stopped during approval.
            _timeline.Children.Clear();
            _batches.Clear();
            _rendered = 0;
        }
        ShowTimeline(live, live, now);
    }

    private void ShowTimeline(bool visible, bool live, long now)
    {
        _process.Visibility = _timeline.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _guide.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        _timeline.Margin = live ? default : new Thickness(18, 0, 0, 0);
        _process.Margin = live ? default : new Thickness(0, 5, 0, 6);
        _arrow.Angle = visible ? 90 : 0;
        if (!live) {
            _toggle.ToolTip = visible ? LauncherText.Get("收起执行过程") : LauncherText.Get("展开执行过程");
            AutomationProperties.SetName(_toggle, _caption.Text + "，" + _toggle.ToolTip);
        }
        Margin = new Thickness(0, -2, 0, visible ? 10 : 6);
        if (!visible) return;
        while (_rendered < _steps.Count) {
            var step = _steps[_rendered++];
            if (step.Progress.Length > 0) {
                FrameworkElement progress;
                try { progress = _markdown(step.Progress); }
                catch (Exception) {
                    var plain = Label(14, TextBrush);
                    plain.TextWrapping = TextWrapping.Wrap;
                    plain.Text = step.Progress;
                    progress = plain;
                }
                progress.Margin = new Thickness(0, _timeline.Children.Count == 0 ? 0 : 10, 0, 5);
                _timeline.Children.Add(progress);
                if (live) GlassAgentMarkdown.Reveal(progress);
            }
            if (_batches.Count == 0 || step.Progress.Length > 0) {
                var batch = new Batch(_resources);
                _batches.Add(batch);
                _timeline.Children.Add(batch);
            }
            _batches[^1].Steps.Add(step);
        }
        foreach (var batch in _batches) batch.Update(live, now);
    }

    private sealed class Batch : StackPanel
    {
        internal readonly List<AgentActionRecord> Steps = new();
        private readonly TextBlock _label = Label(13, Secondary);
        private readonly RotateTransform _arrow = new();
        private readonly StackPanel _rows = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(12, 1, 0, 3) };
        private readonly BlockCurveLoader _spinner = new() { Width = 16, Height = 16, IsActive = false };
        private readonly WpfPath _icon = new() {
            Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.45,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        private readonly Button _button;
        private bool _live, _settled;
        private long _now;
        private int _count;

        internal Batch(GlassPageResources resources)
        {
            _icon.SetResourceReference(WpfPath.StrokeProperty, Secondary);
            _spinner.SetResourceReference(BlockCurveLoader.ForegroundProperty, TextBrush);
            _button = Disclosure(_label, _arrow, resources, new Grid {
                Width = 17, Margin = new Thickness(0, 0, 7, 0), Children = { _icon, _spinner } });
            _button.Click += (_, _) => {
                _rows.Visibility = _rows.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                _arrow.Angle = _rows.Visibility == Visibility.Visible ? 90 : 0;
                _settled = false;
                Update(_live, _now);
            };
            Children.Add(_button);
            Children.Add(_rows);
        }

        internal void Update(bool live, long now)
        {
            if (_settled && _count == Steps.Count) return;
            _live = live;
            _now = now;
            _count = Steps.Count;
            var pending = live ? Steps.FirstOrDefault(s => s.State == AgentActionState.Approval)
                ?? Steps.LastOrDefault(s => s.Pending) : null;
            _settled = pending == null && !(live && Steps.Any(s => s.State == AgentActionState.Denied));
            bool running = pending?.State == AgentActionState.Running;
            _spinner.IsActive = running;
            _spinner.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            _icon.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            if (!running) _icon.Data = Geometry.Parse(Steps[0].Tool switch {
                "fs_read" or "fs_list" => "M3,1 H10 L14,5 V15 H3 Z M9,1 V6 H14 M6,9 H11 M6,12 H10",
                "fs_edit" or "fs_write" or "settings_patch" => "M2,14 L3,10 L12,1 L15,4 L6,13 Z M10,3 L13,6",
                "shell_exec" => "M2,3 L7,8 L2,13 M8,13 H15",
                _ => "M12,7 A5,5 0 1 0 2,7 A5,5 0 1 0 12,7 M11,11 L15,15"
            });
            string description = pending != null
                ? (running ? "正在" : "等待确认 · ") + pending.Title + (pending.Target.Length > 0 ? "  " + pending.Target : "")
                : string.Join("、", Steps.GroupBy(s => s.Title).Select(group =>
                    group.Count() == 1 ? group.Key : $"{group.Key} × {group.Count()}"));
            if (pending == null && _count == 1 && Steps[0].Target.Length > 0) description += "  " + Steps[0].Target;
            _label.Text = (Steps.All(s => s.State == AgentActionState.Completed) ? "已" : "") + description + Issues(Steps, live);
            bool expanded = _rows.Visibility == Visibility.Visible;
            _button.ToolTip = expanded ? LauncherText.Get("收起操作详情") : LauncherText.Get("查看操作详情");
            AutomationProperties.SetName(_button, _label.Text + "，" + _button.ToolTip);
            if (!expanded) return;
            for (int i = 0; i < _count; i++) {
                if (_rows.Children.Count <= i) _rows.Children.Add(new Row(Steps[i]));
                ((Row)_rows.Children[i]).Update(Steps[i], live, now);
            }
        }
    }

    private static TextBlock Label(double size, string brush)
    {
        var label = new TextBlock { FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }

    private sealed class Row : Grid
    {
        private readonly TextBlock _state = Label(12, Secondary);
        private readonly TextBlock _time = Label(11.5, Secondary);
        private readonly WpfPath _glyph = new() { Width = 13, Height = 13, Stretch = Stretch.Uniform, StrokeThickness = 1.45,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        private AgentActionState? _last;
        private readonly BlockCurveLoader _spinner = new() { Width = 16, Height = 16, IsActive = false };
        internal Row(AgentActionRecord step)
        {
            Height = 28;
            ColumnDefinitions.Add(new() { Width = new GridLength(22) });
            ColumnDefinitions.Add(new());
            ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            ColumnDefinitions.Add(new() { Width = new GridLength(62) });
            _spinner.SetResourceReference(BlockCurveLoader.ForegroundProperty, TextBrush);
            Children.Add(_glyph);
            Children.Add(_spinner);
            var text = Label(13, TextBrush);
            text.Text = step.Title + (step.Target.Length > 0 ? "  " + step.Target : "");
            text.ToolTip = text.Text;
            text.Margin = new Thickness(7, 0, 10, 0);
            _time.TextAlignment = TextAlignment.Right;
            SetColumn(text, 1); SetColumn(_state, 2); SetColumn(_time, 3);
            Children.Add(text); Children.Add(_state); Children.Add(_time);
        }

        internal void Update(AgentActionRecord step, bool live, long now)
        {
            var state = !live && step.Pending ? AgentActionState.Interrupted : step.State;
            long ms = live && step.Pending ? Math.Max(0, now - step.Started) : step.DurationMs;
            _time.Text = state == AgentActionState.Unknown ? "" : ms < 100 ? "<0.1 秒" : $"{ms / 1000d:0.#} 秒";
            if (_last == state) return;
            _last = state;
            var (symbol, label, brush) = state switch {
                AgentActionState.Running => ("", "进行中", Secondary),
                AgentActionState.Approval => ("M8,1 A7,7 0 1 0 8.01,1 M8,4 V8 L11,10", "待确认", "GlassPresentationCautionText"),
                AgentActionState.Completed => ("M2,8 L6,12 L14,4", step.Summary.Length > 0 ? step.Summary : "已完成", Secondary),
                AgentActionState.Failed => ("M8,1 A7,7 0 1 0 8.01,1 M8,4 V9 M8,12 V12.1", "失败", "GlassPresentationDangerText"),
                AgentActionState.Denied => ("M8,1 A7,7 0 1 0 8.01,1 M3,3 L13,13", "已拒绝", Secondary),
                AgentActionState.Interrupted => ("M3,3 H13 V13 H3 Z", "已中断", Secondary),
                _ => ("M2,8 H14", "已记录", Secondary)
            };
            _state.Text = label;
            _state.SetResourceReference(TextBlock.ForegroundProperty, brush);
            _spinner.IsActive = state == AgentActionState.Running;
            _spinner.Visibility = _spinner.IsActive ? Visibility.Visible : Visibility.Collapsed;
            _glyph.Visibility = _spinner.IsActive ? Visibility.Collapsed : Visibility.Visible;
            if (symbol.Length > 0) _glyph.Data = Geometry.Parse(symbol);
            _glyph.SetResourceReference(WpfPath.StrokeProperty, brush);
        }
    }
}
