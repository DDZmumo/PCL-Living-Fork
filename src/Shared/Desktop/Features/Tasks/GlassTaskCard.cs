// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLLF.Wpf.Motion;
using PCLCS.Applications;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>One live task: title, state, aggregate progress, cancel and a row per sub-task.</summary>
internal sealed class GlassTaskCard
{
    private static readonly Geometry TaskDoneGlyph = TaskGlyph("M1,5 L4,8 10,1");
    private static readonly Geometry TaskFailedGlyph = TaskGlyph("M1,1 L9,9 M9,1 L1,9");
    private static Geometry TaskGlyph(string data) { Geometry geometry = Geometry.Parse(data); geometry.Freeze(); return geometry; }

    private readonly Func<string, TextBlock> _text;
    // Local loader numbers can coincide across modules. Keep the number
    // for diagnostics only. Commands always target the session operation.
    private readonly int _taskId;
    private readonly Guid _operationId;
    private readonly TextBlock _title, _state, _percent, _error;
    private readonly Button _cancel;
    private readonly SlimBar _progress;
    private readonly StackPanel _rows = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly List<TaskRow> _stages = new();
    internal FrameworkElement View { get; }

    internal GlassTaskCard(TaskManagerItem item, Func<string, TextBlock> text, Button cancel,
        Func<UIElement, Thickness, FrameworkElement> plate, string errorBrush, Action<Button, Guid> command)
    {
        _text = text;
        var task = item.Task;
        _operationId = item.OperationId;
        _taskId = task.Id;
        _title = text(task.Name); _title.FontSize = 15; _title.FontWeight = FontWeights.SemiBold; _title.TextTrimming = TextTrimming.CharacterEllipsis; _title.VerticalAlignment = VerticalAlignment.Center;
        _title.TextWrapping = TextWrapping.NoWrap;
        _title.ToolTip = task.Name;
        _state = text(string.Empty); _state.FontSize = 12; _state.Margin = new Thickness(10, 0, 0, 0); _state.VerticalAlignment = VerticalAlignment.Center; _state.TextWrapping = TextWrapping.NoWrap;
        _state.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        _percent = text(string.Empty); _percent.FontSize = 13; _percent.FontWeight = FontWeights.SemiBold; _percent.VerticalAlignment = VerticalAlignment.Center; _percent.Margin = new Thickness(12, 0, 8, 0);
        _cancel = cancel;
        ToolTipService.SetShowOnDisabled(_cancel, true);
        _cancel.Click += (_, _) => command(_cancel, _operationId);

        var heading = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(_state, Dock.Right);
        heading.Children.Add(_state);
        heading.Children.Add(_title);

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(heading);
        Grid.SetColumn(_percent, 1); header.Children.Add(_percent);
        Grid.SetColumn(_cancel, 2); header.Children.Add(_cancel);

        _progress = new SlimBar { Margin = new Thickness(0, 12, 0, 0) };

        _error = text(string.Empty); _error.TextWrapping = TextWrapping.Wrap; _error.Margin = new Thickness(0, 12, 0, 0); _error.Cursor = System.Windows.Input.Cursors.Hand;
        _error.ToolTip = LauncherText.Get("单击复制错误详情");
        _error.SetResourceReference(TextBlock.ForegroundProperty, errorBrush);
        _error.MouseLeftButtonDown += (_, _) => { ModBase.ClipboardSet(_error.Text, false); ModMain.Hint(LauncherText.Get("已复制错误详情！"), ModMain.HintType.Green); };

        var stack = new StackPanel();
        stack.Children.Add(header); stack.Children.Add(_progress); stack.Children.Add(_error); stack.Children.Add(_rows);
        View = plate(stack, new Thickness(0, 0, 0, 12));
        AutomationProperties.SetName(View, task.Name ?? string.Empty);
    }

    internal void Update(TaskManagerItem item)
    {
        ApplicationTaskSnapshot task = item.Task;
        if (_title.Text != task.Name)
        {
            _title.Text = task.Name;
            _title.ToolTip = task.Name;
            AutomationProperties.SetName(View, task.Name);
        }
        double progress = Math.Clamp(task.Progress, 0, 1);
        _progress.Value = progress;
        bool failed = task.State == ApplicationTaskState.Failed;
        _percent.Text = failed ? string.Empty : Math.Floor(progress * 100) + "%";
        _state.Text = item.Cancelling ? LauncherText.Get("取消中") : item.Finishing ? LauncherText.Get("收尾中") : task.State switch
        {
            ApplicationTaskState.Waiting => LauncherText.Get("等待中"),
            ApplicationTaskState.Running => LauncherText.Get("进行中"),
            ApplicationTaskState.Failed => LauncherText.Get("失败"),
            ApplicationTaskState.Succeeded => LauncherText.Get("已完成"),
            _ => LauncherText.Get("已取消")
        };
        _progress.Visibility = failed ? Visibility.Collapsed : Visibility.Visible;
        _error.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        _error.Text = item.Error ?? string.Empty;
        _cancel.Content = failed ? LauncherText.Get("关闭") : LauncherText.Get("取消");
        AutomationProperties.SetName(_cancel, failed ? LauncherText.Format("关闭任务：{0}", task.Name) :
            LauncherText.Format("取消任务：{0}", task.Name));
        _cancel.IsEnabled = item.CanClose;
        _cancel.ToolTip = item.ActionHint;

        while (_stages.Count > item.Stages.Count)
        {
            _stages.RemoveAt(_stages.Count - 1);
            _rows.Children.RemoveAt(_rows.Children.Count - 1);
        }
        for (int index = 0; index < item.Stages.Count; index++)
        {
            if (index == _stages.Count)
            {
                var stage = new TaskRow(_text);
                _stages.Add(stage);
                _rows.Children.Add(stage.View);
            }
            _stages[index].Update(item.Stages[index]);
        }
        _rows.Visibility = _stages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Sub-task row: a state mark (check, percentage, waiting dots or cross) and the step name.</summary>
    private sealed class TaskRow
    {
        private readonly Path _glyph;
        private readonly TextBlock _percent, _name, _detail;
        private readonly Grid _waiting;
        internal FrameworkElement View { get; }

        private TaskStage? _current;

        internal TaskRow(Func<string, TextBlock> text)
        {
            var grid = new Grid { MinHeight = 26 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            _glyph = new Path { Width = 11, Height = 10, Stretch = Stretch.Uniform, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _percent = text(string.Empty); _percent.FontSize = 12; _percent.FontWeight = FontWeights.SemiBold; _percent.HorizontalAlignment = HorizontalAlignment.Center; _percent.VerticalAlignment = VerticalAlignment.Center; _percent.TextWrapping = TextWrapping.NoWrap;
            _waiting = new Grid { Width = 18, Height = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int dot = 0; dot < 3; dot++)
            {
                var ellipse = new Ellipse { Width = 4, Height = 4, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(dot * 7, 0, 0, 0) };
                ellipse.SetResourceReference(Shape.FillProperty, "GlassPresentationSecondary");
                _waiting.Children.Add(ellipse);
            }
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
            _name = text(string.Empty); _name.FontSize = 13; _name.VerticalAlignment = VerticalAlignment.Center; _name.TextTrimming = TextTrimming.CharacterEllipsis;
            _detail = text(string.Empty); _detail.FontSize = 11.5; _detail.Margin = new Thickness(0, 2, 0, 0); _detail.Visibility = Visibility.Collapsed;
            _detail.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            content.Children.Add(_name); content.Children.Add(_detail);
            grid.Children.Add(_glyph); grid.Children.Add(_percent); grid.Children.Add(_waiting);
            Grid.SetColumn(content, 1); grid.Children.Add(content);
            View = grid;
        }

        internal void Update(TaskStage stage)
        {
            if (stage == _current) return;
            _current = stage;
            _name.Text = stage.Name;
            bool active = stage.State is TaskStageState.Running or TaskStageState.Cancelling;
            _name.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            _name.SetResourceReference(TextBlock.ForegroundProperty, active ? "GlassPresentationText" : "GlassPresentationSecondary");
            string? badge = stage.State switch
            {
                TaskStageState.Running when stage.Progress is double progress => Math.Floor(Math.Clamp(progress, 0, 1) * 100) + "%",
                TaskStageState.Running => LauncherText.Get("进行中"),
                TaskStageState.AwaitingConfirmation => LauncherText.Get("待确认"),
                TaskStageState.Cancelling => LauncherText.Get("取消中"),
                TaskStageState.Canceled => LauncherText.Get("已取消"),
                TaskStageState.Skipped => LauncherText.Get("跳过"),
                TaskStageState.NotRun => LauncherText.Get("未执行"),
                _ => null
            };
            bool done = stage.State == TaskStageState.Succeeded;
            bool failed = stage.State == TaskStageState.Failed;
            _glyph.Visibility = done || failed ? Visibility.Visible : Visibility.Collapsed;
            if (done || failed)
            {
                _glyph.Data = done ? TaskDoneGlyph : TaskFailedGlyph;
                _glyph.SetResourceReference(Shape.StrokeProperty, done ? "GlassPresentationText" : "GlassPresentationDanger");
            }
            _percent.Text = badge ?? string.Empty;
            _percent.Visibility = badge is null ? Visibility.Collapsed : Visibility.Visible;
            _waiting.Visibility = stage.State == TaskStageState.Waiting ? Visibility.Visible : Visibility.Collapsed;
            _detail.Text = stage.Detail?.Trim() ?? string.Empty;
            _detail.Visibility = _detail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Rounded 4 px progress line: neutral track, accent fill that glides to each new value.</summary>
    private sealed class SlimBar : Grid
    {
        private readonly ScaleTransform _fill = new(0, 1);
        private readonly SpringMotion? _motion;
        private double _value;

        internal SlimBar()
        {
            Height = 4;
            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(Border.BackgroundProperty, "GlassPresentationTrack");
            var fill = new Border { CornerRadius = new CornerRadius(2), RenderTransform = _fill, RenderTransformOrigin = new Point(0, .5) };
            fill.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
            Children.Add(track); Children.Add(fill);
            _motion = new SpringMotion(this, 0, value => _fill.ScaleX = Math.Clamp(value, 0, 1), new SpringParameters(.4, 1));
        }

        internal double Value
        {
            get => _value;
            set { if (Math.Abs(_value - value) < .0005) return; _value = value; _motion?.Retarget(value); }
        }
    }
}
