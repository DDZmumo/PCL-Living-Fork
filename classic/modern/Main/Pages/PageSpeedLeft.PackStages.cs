using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLCS.Applications;

namespace PCL;

public partial class PageSpeedLeft {
    private sealed record StageRows(TaskStageKind Kind, IReadOnlyList<TaskStage> Stages, string Error);

    private static void RefreshStages(Grid rows, TaskManagerItem item) {
        if (rows.Tag is StageRows current && current.Kind == item.Kind && current.Error == item.Error &&
            current.Stages.SequenceEqual(item.Stages)) return;
        rows.Tag = new StageRows(item.Kind, item.Stages, item.Error);
        rows.Children.Clear();
        rows.RowDefinitions.Clear();
        foreach (var stage in item.Stages) {
            int index = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 26 });
            var marker = CreateStageMarker(stage);
            Grid.SetRow(marker, index);
            rows.Children.Add(marker);
            var label = CreateStageLabel(stage, item.Kind);
            Grid.SetColumn(label, 1);
            Grid.SetRow(label, index);
            rows.Children.Add(label);
        }
        if (item.Error != null) {
            int index = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (item.Kind == TaskStageKind.Loader) {
                var marker = CreateStageMarker(new TaskStage(item.Task.Name, TaskStageState.Failed, null));
                Grid.SetRow(marker, index);
                rows.Children.Add(marker);
            }
            var message = new TextBlock {
                Text = item.Error, TextWrapping = TextWrapping.Wrap, ToolTip = LauncherText.Get("单击复制错误详情"),
                Margin = new Thickness(0, 4, 0, 5),
                Tag = item.Kind switch {
                    TaskStageKind.MmcImport => "mmc-import-error",
                    TaskStageKind.PackUpdate => "pack-update-error",
                    _ => "task-error"
                }
            };
            message.MouseLeftButtonDown += (_, _) => {
                ModBase.ClipboardSet(message.Text, false);
                ModMain.Hint(LauncherText.Get("已复制错误详情！"), ModMain.HintType.Green);
            };
            Grid.SetColumn(message, 1);
            Grid.SetRow(message, index);
            rows.Children.Add(message);
        }
    }

    private static FrameworkElement CreateStageMarker(TaskStage stage) {
        string state = stage.State switch {
            TaskStageState.Running when stage.Progress.HasValue => Math.Floor(Math.Clamp(stage.Progress.Value, 0, 1) * 100) + "%",
            TaskStageState.Running => "进行中", TaskStageState.AwaitingConfirmation => "待确认",
            TaskStageState.Cancelling => "取消中", TaskStageState.Canceled => "已取消",
            TaskStageState.NotRun => "未执行", TaskStageState.Skipped => "跳过", _ => null
        };
        FrameworkElement marker;
        if (state != null) {
            marker = new TextBlock { Text = LauncherText.Get(state), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            marker.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush3");
        } else {
            bool done = stage.State == TaskStageState.Succeeded;
            bool failed = stage.State == TaskStageState.Failed;
            marker = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(done ? "F1 M23.7501,33.25 L34.8334,44.3333 52.2499,22.1668 56.9999,26.9168 34.8334,53.8333 19.0001,38 Z"
                    : failed ? "F1 M2.5,0 L0,2.5 7.5,10 0,17.5 2.5,20 10,12.5 17.5,20 20,17.5 12.5,10 20,2.5 17.5,0 10,7.5 Z"
                    : "F1 M5,0 a5,5 360 1 0 0,0.0001 m15,0 a5,5 360 1 0 0,0.0001 m15,0 a5,5 360 1 0 0,0.0001 Z"),
                Stretch = Stretch.Uniform, Width = done || failed ? 15 : 18, Height = done ? 16 : failed ? 15 : 6,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, done ? 3 : failed ? 1 : 7, 0, 0)
            };
            marker.SetResourceReference(System.Windows.Shapes.Path.FillProperty, "ColorBrush3");
        }
        marker.Tag = stage.State;
        marker.ToolTip = stage.Detail ?? stage.State switch {
            TaskStageState.Succeeded => LauncherText.Get("已完成"), TaskStageState.Waiting => LauncherText.Get("等待执行"),
            TaskStageState.Failed => LauncherText.Get("失败"), _ => LauncherText.Get(state)
        };
        return marker;
    }
}
