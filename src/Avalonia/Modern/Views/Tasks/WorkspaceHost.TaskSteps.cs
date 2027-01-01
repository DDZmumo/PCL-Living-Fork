// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.MultiplayerPages;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed class TaskSteps
    {
        internal readonly StackPanel View = Lines(0);
        private readonly List<StepRow> rows = [];

        internal void Update(DesktopJobItem item, bool animate)
        {
            var stages = item.Stages;
            // An older producer may provide a changing status only. Reuse one
            // row for that report instead of treating every file as a new phase.
            if (stages.Count == 0)
            {
                if (item.State == DesktopJobState.Waiting)
                    stages = [new(LauncherText.Get("等待前序任务完成"), TaskStageState.Waiting, null)];
                else if (item.State == DesktopJobState.Running && item.Latest is { } latest)
                    stages = [new(latest.Label, item.Cancelling ? TaskStageState.Cancelling : TaskStageState.Running,
                        item.Fraction, latest.CountsFiles && latest.Total > 0 ? $"{latest.Done} / {latest.Total}" : null)];
            }
            View.IsVisible = stages.Count > 0;
            while (rows.Count > stages.Count)
            {
                View.Children.RemoveAt(rows.Count - 1);
                rows.RemoveAt(rows.Count - 1);
            }
            for (int i = 0; i < stages.Count; i++)
            {
                if (i == rows.Count)
                {
                    var row = new StepRow();
                    rows.Add(row);
                    View.Children.Add(row.View);
                }
                rows[i].Update(stages[i], animate);
            }
        }

        private sealed class StepRow
        {
            private readonly TextBlock name = SingleLine("", 13);
            private readonly TextBlock detail = Text("", 11.5);
            private readonly TextBlock text = SingleLine("", 12, true);
            private readonly Grid dots = new() { Width = 18, Height = 4 };
            private readonly Avalonia.Controls.Shapes.Path mark = new()
            {
                Width = 11, Height = 10, StrokeThickness = 1.7, Stretch = Stretch.Uniform,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round
            };
            internal readonly Grid View = new() { MinHeight = 26, ColumnDefinitions = new("56,*") };
            private readonly StatusEntrance entrance;
            private TaskStage? last;

            internal StepRow()
            {
                for (int i = 0; i < 3; i++)
                {
                    var dot = new Ellipse { Width = 4, Height = 4, HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(i * 7, 0, 0, 0) };
                    dot.Bind(Shape.FillProperty, new DynamicResourceExtension("Muted"));
                    dots.Children.Add(dot);
                }
                var badge = new Viewbox { Child = text, StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                detail.Classes.Add("muted");
                var labels = Lines(2, name, detail);
                labels.Margin = new Thickness(0, 2);
                Grid.SetColumn(labels, 1);
                View.Children.AddRange([mark, dots, badge, labels]);
                AutomationProperties.SetAutomationId(View, "Tasks.Step");
                entrance = new StatusEntrance(View);
            }

            internal void Update(TaskStage stage, bool animate)
            {
                if (stage == last) return;
                if (stage.Name != last?.Name)
                {
                    name.Text = stage.Name;
                    ToolTip.SetTip(name, stage.Name);
                    AutomationProperties.SetName(View, stage.Name);
                }
                detail.Text = stage.Detail?.Trim() ?? "";
                detail.IsVisible = detail.Text.Length > 0;
                text.Text = stage.State switch
                {
                    TaskStageState.Running when stage.Progress is double p => $"{Math.Floor(Motion.Unit(p) * 100)}%",
                    TaskStageState.Running => LauncherText.Get("进行中"),
                    TaskStageState.AwaitingConfirmation => LauncherText.Get("待确认"),
                    TaskStageState.Cancelling => LauncherText.Get("取消中"),
                    TaskStageState.Canceled => LauncherText.Get("已取消"),
                    TaskStageState.Skipped => LauncherText.Get("跳过"),
                    TaskStageState.NotRun => LauncherText.Get("未执行"),
                    _ => ""
                };
                if (stage.State != last?.State)
                {
                    bool active = stage.State is TaskStageState.Running or TaskStageState.Cancelling;
                    name.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
                    name.Classes.Set("muted", !active);
                    dots.IsVisible = stage.State == TaskStageState.Waiting;
                    mark.IsVisible = stage.State is TaskStageState.Succeeded or TaskStageState.Failed;
                    if (mark.IsVisible)
                    {
                        bool done = stage.State == TaskStageState.Succeeded;
                        mark.Data = Geometry.Parse(done ? "M1,5 L4,8 10,1" : "M1,1 L9,9 M9,1 L1,9");
                        mark.Bind(Shape.StrokeProperty, new DynamicResourceExtension(done ? "Ink" : "DangerInk"));
                    }
                    entrance.Play(animate, View);
                }
                last = stage;
            }
        }
    }
}
