// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using Path = System.Windows.Shapes.Path;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MeloongCore;
using Loader = PCL.ModLoader.LoaderBase;
using State = PCL.ModBase.LoadState;

namespace PCL;

// Both launchers sample only the bundled installer, never unrelated taskbar entries.
internal sealed class StartupPackTimeline : Grid
{
    private readonly Brush _ink, _paper;
    private readonly TextBlock _title, _status, _percent, _summary;
    private readonly ScaleTransform _fill = new(0, 1);
    private readonly StackPanel _steps = new();
    private readonly List<Step> _rows = new();
    private readonly FrameworkElement _cancel;
    private Loader? _installer;
    private bool _cancelling;

    internal StartupPackTimeline(Brush ink, Brush paper, Func<Action, FrameworkElement> cancel)
    {
        _ink = ink;
        _paper = paper;
        Margin = new Thickness(12, 12, 18, 12);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _title = Label(20, true);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _status = Label(12);
        _status.Opacity = .75;
        _status.Margin = new Thickness(10, 0, 12, 0);
        _percent = Label(25, true);
        DockPanel.SetDock(_percent, Dock.Right);
        DockPanel.SetDock(_status, Dock.Right);
        var heading = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { _status, _title } };
        Children.Add(new DockPanel { Children = { _percent, heading } });
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 12, 0, 16), Children = {
            new Border { Background = ink, Opacity = .17, CornerRadius = new CornerRadius(2) },
            new Border { Background = ink, CornerRadius = new CornerRadius(2), RenderTransform = _fill }
        } };
        SetRow(bar, 1); Children.Add(bar);
        var scroll = new ScrollViewer { Content = _steps, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        SetRow(scroll, 2); Children.Add(scroll);
        _summary = Label(12);
        _summary.Opacity = .75;
        _summary.TextWrapping = TextWrapping.Wrap;
        _cancel = cancel(Cancel);
        DockPanel.SetDock(_cancel, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0), Children = { _cancel, _summary } };
        SetRow(footer, 3); Children.Add(footer);
    }

    private TextBlock Label(double size, bool bold = false) => new() {
        FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = _ink, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap
    };

    private async void Cancel()
    {
        if (_installer is not { } installer || _cancelling || !_cancel.IsEnabled) return;
        _cancelling = true;
        _cancel.IsEnabled = false;
        try { await Task.Run(() => installer.Cancel()); }
        catch (Exception error) {
            if (ReferenceEquals(installer, _installer)) _cancelling = false;
            Logger.Warn(error, "取消整合包安装失败");
        }
    }

    internal double Refresh(Loader installer)
    {
        if (!ReferenceEquals(_installer, installer)) {
            _installer = installer;
            _cancelling = false;
        }
        double progress = Math.Clamp(installer.Progress, 0, 1);
        _title.Text = installer.Name;
        _title.ToolTip = installer.Name;
        _percent.Text = Percent(progress);
        _fill.ScaleX = progress;
        _cancel.IsEnabled = !_cancelling && installer.State is State.Waiting or State.Loading;
        _status.Text = _cancelling ? LauncherText.Get("取消中") : Status(installer.State);
        var children = new List<Loader>();
        ModLoader.LoaderCombo<object>.GetLoaderList(installer, ref children);
        int done = 0;
        for (int index = 0; index < children.Count; index++) {
            if (index == _rows.Count) {
                var step = new Step(this);
                _rows.Add(step);
                _steps.Children.Add(step);
            }
            var child = children[index];
            if (child.State == State.Finished) done++;
            _rows[index].Update(child, index == 0, index == children.Count - 1);
        }
        if (_rows.Count > children.Count) {
            _steps.Children.RemoveRange(children.Count, _rows.Count - children.Count);
            _rows.RemoveRange(children.Count, _rows.Count - children.Count);
        }
        string summary = children.Count > 0 ? LauncherText.Format("已完成 {0} / {1} 步", done, children.Count) : "";
        long speed = ModNet.NetManager.Speed;
        if (speed > 0) summary += "    ·    " + StringUtils.FormatByteSize(speed) + "/s";
        _summary.Text = summary;
        return progress;
    }

    private static string Percent(double value) => Math.Floor(Math.Clamp(value, 0, 1) * 100) + "%";
    private static string Status(State state) => state switch {
        State.Waiting => LauncherText.Get("等待中"), State.Loading => LauncherText.Get("进行中"),
        State.Finished => LauncherText.Get("已完成"), State.Failed => LauncherText.Get("失败"), _ => LauncherText.Get("已取消")
    };

    private sealed class Step : Grid
    {
        private readonly TextBlock _name, _value;
        private readonly Border _before, _after;
        private readonly Ellipse _node, _dot;
        private readonly Path _tick;
        private readonly Brush _ink;
        internal Step(StartupPackTimeline owner)
        {
            _ink = owner._ink;
            MinHeight = 40;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var line = new Grid { MinHeight = 40 };
            line.RowDefinitions.Add(new RowDefinition());
            line.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            line.RowDefinitions.Add(new RowDefinition());
            _before = new Border { Width = 1.5, Background = _ink, Opacity = .22 };
            _after = new Border { Width = 1.5, Background = _ink, Opacity = .22 };
            SetRow(_after, 2);
            line.Children.Add(_before); line.Children.Add(_after);
            Children.Add(line);
            _node = new Ellipse { Stroke = _ink, StrokeThickness = 1.5 };
            _dot = new Ellipse { Width = 8, Height = 8, Fill = _ink };
            _tick = new Path { Stroke = owner._paper, StrokeThickness = 1.8, Data = Geometry.Parse("M1,5 L4,8 10,1"),
                Width = 11, Height = 10, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round };
            Children.Add(_node); Children.Add(_dot); Children.Add(_tick);
            _name = owner.Label(14); _name.TextWrapping = TextWrapping.Wrap;
            _name.Margin = new Thickness(12, 4, 12, 4);
            _value = owner.Label(13);
            SetColumn(_name, 1); SetColumn(_value, 2);
            Children.Add(_name); Children.Add(_value);
        }
        internal void Update(Loader child, bool first, bool last)
        {
            State state = child.State;
            bool done = state == State.Finished, active = state == State.Loading;
            _name.Text = child.Name;
            _name.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            _name.Opacity = active ? 1 : state == State.Waiting ? .55 : .8;
            _value.Text = active ? Percent(child.Progress) : done || state == State.Waiting ? "" : Status(state);
            _before.Visibility = first ? Visibility.Hidden : Visibility.Visible;
            _after.Visibility = last ? Visibility.Hidden : Visibility.Visible;
            _node.Width = _node.Height = done || active ? 18 : 9;
            _node.Opacity = done || active ? 1 : .25;
            _node.Fill = done ? _ink : null;
            _dot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            _tick.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
