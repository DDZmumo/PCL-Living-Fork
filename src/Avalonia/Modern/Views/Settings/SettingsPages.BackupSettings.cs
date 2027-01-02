// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    private void BackupSettingsPage()
    {
        Control Count(string label, string unit, string note, int maximum, int current, Action<int> save)
        {
            var count = Edit(label, current.ToString());
            count.Width = 72;
            count.MaxLength = maximum.ToString().Length;
            Avalonia.Automation.AutomationProperties.SetName(count, label);
            void Commit()
            {
                if (count.Text == current.ToString()) return;
                if (!int.TryParse(count.Text, out int next) || next < 1 || next > maximum)
                    vm.Notify($"{label}必须是 1 到 {maximum} 的整数。");
                else if (current != next)
                {
                    save(next);
                    if (vm.TrySave()) current = next;
                    else save(current);
                }
                count.Text = current.ToString();
            }
            count.LostFocus += (_, _) => Commit();
            Enter(count, () => { Commit(); return Task.CompletedTask; });
            var value = Row(count, Hint(unit));
            value.Spacing = 10;
            return Setting(label, note, value);
        }
        var worlds = Count("保留份数", "份", "每个世界保留的自动备份数量，范围 1 到 50。", 50,
            Data.WorldBackupRetention, n => Data.WorldBackupRetention = n);
        worlds.IsVisible = !Data.KeepAllWorlds;
        var points = Count("保留个数", "个", "每个实例保留的自动还原点数量，范围 1 到 100。", 100,
            Data.HistoryRetention, n => Data.HistoryRetention = n);
        points.IsVisible = Data.PruneHistory;
        string[] modes = ["全部保留", "保留最近若干份"];
        var path = Edit("", DesktopPaths.Data);
        path.IsReadOnly = true;
        path.HorizontalAlignment = HorizontalAlignment.Stretch;
        ToolTip.SetTip(path, DesktopPaths.Data);
        Avalonia.Automation.AutomationProperties.SetName(path, "备份存储位置");
        var locations = Row(Btn("存档备份", () => Open(Path.Combine(DesktopPaths.Data, "backups"))),
            Btn("还原点", () => Open(Path.Combine(DesktopPaths.Data, "environment-history"))));
        locations.Spacing = 8;
        Add(SectionBox("世界备份与环境还原点",
            Setting("自动备份存档", "启动前分别备份当前游戏目录下的世界。实例可以单独设置。备份可能占用较多时间与空间。",
                Toggle("自动备份存档", Data.BackupWorlds, enabled => Data.BackupWorlds = enabled)),
            Setting("存档备份保留策略", "成功备份后才清理同一世界的旧自动备份，手动备份不计入。",
                Choice(modes, Data.KeepAllWorlds ? 0 : 1, i => { Data.KeepAllWorlds = i == 0; Reveal(worlds, i == 1); })),
            worlds,
            Setting("自动创建还原点", "在游戏启动前保存模组、资源和配置。实例可以单独设置。",
                Toggle("自动创建还原点", Data.CaptureHistory, enabled => Data.CaptureHistory = enabled)),
            Setting("还原点保留策略", "只限制自动还原点的数量，手动还原点不计入。",
                Choice(modes, Data.PruneHistory ? 1 : 0, i => { Data.PruneHistory = i == 1; Reveal(points, Data.PruneHistory); })),
            points,
            WithSettingDetail(Setting("存储位置", "世界备份和环境还原点实际存放的文件夹。",
                Btn("打开文件夹", () => Open(DesktopPaths.Data))), Pair(path, locations))));
        if (vm.Selected is { HasDataDirectory: true } selected)
            Add(Card(Caption(selected.Id, "自动备份失败时会在启动日志中记录原因并继续启动。还原存档时会保留原存档。"),
                Row(Nav("实例设置", Route.GameOptions), Nav("管理存档", Route.Saves), Nav("还原点", Route.Backups))));
        else Add(Nav("选择游戏实例", Route.Instances));
        Add(Card(Caption("启动器配置", DesktopPaths.Config),
            Row(AsyncBtn("备份设置", () => vm.Job("备份设置", (_, ct) =>
                LibraryFiles.Backup(DesktopPaths.Config, Path.Combine(DesktopPaths.Data, "exports"), ct))),
                Btn("打开备份目录", () => Open(Path.Combine(DesktopPaths.Data, "exports"))))));
    }

    private void DownloadSettingsPage()
    {
        var workers = new Slider { Minimum = 1, Maximum = 12, TickFrequency = 1, IsSnapToTickEnabled = true, Value = Data.Parallelism };
        var count = Text(Data.Parallelism.ToString());
        Pages.Launch.SettingDragHint(workers, () => $"{workers.Value:0}");
        Avalonia.Automation.AutomationProperties.SetName(workers, "最大线程数");
        workers.ValueChanged += (_, _) => { Data.Parallelism = (int)workers.Value; count.Text = Data.Parallelism.ToString(); };
        workers.PointerCaptureLost += (_, _) => vm.Save();
        workers.LostFocus += (_, _) => vm.Save();
        int[] limits = [0, 256, 512, 1024, 2048, 4096, 8192, 10240, 16384, 20480, 32768, 51200, 102400];
        var limit = Choice(limits.Select(i => i switch
        {
            0 => "不限速", < 1024 => i + " KiB/s", _ => i / 1024 + " MiB/s"
        }).ToArray(), Array.IndexOf(limits, Data.DownloadLimitKiB), index =>
        {
            Data.DownloadLimitKiB = limits[index];
            DownloadBandwidth.Shared.SetLimit(Data.DownloadLimitKiB);
        });
        Avalonia.Automation.AutomationProperties.SetName(limit, "速度限制");
        Control Source(GameDownloadSource current, Action<GameDownloadSource> update) =>
            Choice(["仅使用官方源", "优先官方源", "优先 BMCLAPI"], Enum.IsDefined(current) ? (int)current : 0,
                index => { update((GameDownloadSource)index); Data.ApplyDownloadSettings(); });
        Add(SectionBox("下载",
            Setting("文件下载源", "仅对有校验值的游戏文件使用镜像。选择优先来源后，下载失败会尝试另一来源。",
                Source(Data.GameFilesSource, value => Data.GameFilesSource = value)),
            Setting("版本列表源", "下次加载列表时生效。使用镜像浏览后，安装或另存前仍会向官方核对版本。",
                Source(Data.GameListSource, value => Data.GameListSource = value)),
            Setting("最大线程数", "游戏文件和资源并行下载时的最大线程数。下次开始下载时生效。", Pair(workers, count)),
            Setting("速度限制", "游戏文件和社区资源共享带宽上限。调整后立即生效，不含元数据和系统安装器。", limit),
            Setting("下载目标文件夹", vm.Root, Nav("文件夹列表", Route.Instances))),
            SectionBox("社区资源", Setting("资源来源", Catalog.CurseForgeAvailable ?
                "搜索支持两个平台。本地检查更新时可单独选择 Modrinth 或 CurseForge。" :
                "默认使用 Modrinth。使用 CurseForge 需设置 PCL_CURSEFORGE_API_KEY 并重启。", Nav("浏览资源", Route.Mod)),
                Setting("任务管理", "查看下载进度和历史记录。", Nav("任务管理", Route.Tasks))));
    }
}
