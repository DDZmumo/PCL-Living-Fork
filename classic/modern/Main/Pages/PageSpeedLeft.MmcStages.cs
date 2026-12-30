using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS.Applications;

namespace PCL;

public partial class PageSpeedLeft {
    private static StackPanel CreateStageLabel(TaskStage stage, TaskStageKind kind) {
        var label = new StackPanel { Tag = stage.Key, Margin = new Thickness(0, 0, 0, 5), ToolTip = stage.Detail };
        string suffix = kind == TaskStageKind.PackUpdate && stage.State == TaskStageState.Skipped ? "（无需更新）" : "";
        var title = new TextBlock { Text = stage.Name + suffix, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.ForegroundProperty,
            stage.State is TaskStageState.Running or TaskStageState.Cancelling ? "ColorBrush3" : "ColorBrush1");
        label.Children.Add(title);

        // The producer has already combined stage text, file counts and byte
        // totals. Ordinary pack updates keep this detail in the tooltip.
        if (kind == TaskStageKind.MmcImport && !string.IsNullOrWhiteSpace(stage.Detail)) {
            var detail = new TextBlock {
                Text = stage.Detail.Trim(), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 1), Tag = "mmc-import-detail"
            };
            detail.SetResourceReference(TextBlock.ForegroundProperty,
                stage.State == TaskStageState.Cancelling ? "ColorBrush3" : "ColorBrushGray2");
            label.Children.Add(detail);
        }
        return label;
    }
}
