// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    internal async Task ReviewMacSettings(string? source, CancellationToken token)
    {
        if (Services.LegacyMacProfile == null || importingSettings) return;
        bool Busy() => Working || Running || Scanning || JavaScanning || runtime.HasActiveWork;
        if (Busy()) { Notify("请等待当前任务完成后再迁移设置。"); return; }
        bool rollback = source == null;
        var preview = rollback ? MacSettingsImport.Rollback(Data) : MacSettingsImport.Preview(Data, source!);
        if (!rollback && preview.Names.Count == 0)
        {
            Notify("没有可导入的设置。已保留当前偏好。");
            return;
        }
        string details = rollback ? "回退后会移除本次导入记录。此后手动修改的设置会保留。" :
            $"{source}\n{preview.Format}\n只填入仍为默认值的偏好，并保存回退记录。不会接管游戏目录、读取钥匙串或导入账号和命令。";
        details += $"\n\n将修改 {preview.Names.Count} 项，保留 {preview.Preserved} 项已调整的偏好。";
        if (preview.Names.Count > 0) details += "\n" + string.Join("、", preview.Names);
        if (!await Confirm(rollback ? "回退 Mac 设置" : "从 Mac 实验版导入设置", details) || token.IsCancellationRequested) return;
        if (Busy() || importingSettings) { Notify("任务状态已变化，请重新预览。"); return; }
        importingSettings = true;
        try
        {
            preview.Commit(Data);
            CheckMods = Data.CheckMods;
            Expanded = Data.Expanded;
            ShowLog = Data.ShowLog;
            PanelOpacity = Data.Opacity;
            UpdateRecent();
            Wallpaper.Scene(this)?.Refresh();
            Redraw();
            Notify(rollback ? "已回退 Mac 设置。语言将在重启后生效。" : "已导入 Mac 设置。语言将在重启后生效。");
        }
        finally { importingSettings = false; }
    }
}
