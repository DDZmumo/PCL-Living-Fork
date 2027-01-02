// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    private void SystemSettings()
    {
        var token = Token;
        if (vm.Services.Bundle is { } bundle) BundleSettings(bundle);
        async Task Export()
        {
            var target = await TopLevel.GetTopLevel(deck)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "导出设置", SuggestedFileName = "PCLLF-Settings.json", DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
            });
            token.ThrowIfCancellationRequested();
            if (target?.TryGetLocalPath() is not { } path) return;
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用 .json 扩展名。");
            var snapshot = PortableSettings.Capture(Data);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, snapshot, new JsonSerializerOptions { WriteIndented = true });
            vm.Notify("已导出设置。");
            await vm.Services.Files.RevealFileAsync(path);
        }
        async Task Import()
        {
            if (await Pick("导入设置", "*.json") is not { } path) return;
            PortableSettings settings;
            using (var input = File.OpenRead(path)) settings = PortableSettings.Read(input);
            if (!await vm.Confirm("导入设置", "将替换内存、窗口、进程优先级、版本隔离、下载线程数、最近存档、语言与日志偏好。账号、路径和实例独立设置将保留。")) return;
            token.ThrowIfCancellationRequested();
            var previous = PortableSettings.Capture(Data);
            settings.Apply(Data);
            if (!vm.TrySave()) { previous.Apply(Data); return; }
            vm.ShowLog = Data.ShowLog;
            vm.UpdateRecent();
            vm.Redraw();
            vm.Notify("设置已导入。界面语言将在重启后生效。");
        }

        // Keep the WPF launcher page's two groups. Platform-specific import
        // methods are alternatives for the same command, not another panel.
        var import = AsyncBtn("导入设置", Import);
        if (vm.Services.WpfSettings != null && vm.Services.Bundle == null)
        {
            var files = new ContextMenu
            {
                Classes = { "folderMenu" },
                Placement = PlacementMode.Bottom,
                Items = {
                    Menu("从 JSON 文件导入", Icon(Route.Backups), Import),
                    new Separator(),
                    Menu("从本机 PCL-LF 导入", ReloadIcon, async () => await vm.ImportWpfAsync(null, false, token)),
                    Menu("选择原启动器或 Setup.ini", Icon(Route.Instances), async () =>
                    {
                        if (await Pick("选择 PCL/Setup.ini 或 WPF 启动器", "Setup.ini", "*.exe") is { } path)
                            await vm.ImportWpfAsync(path, false, token);
                    })
                }
            };
            import = Btn("导入设置", () => files.Open(import));
            import.ContextMenu = files;
        }
        else if (vm.Services.LegacyMacProfile is { } profile)
        {
            var files = new ContextMenu
            {
                Classes = { "folderMenu" }, Placement = PlacementMode.Bottom,
                Items = { Menu("从 JSON 文件导入", Icon(Route.Backups), Import), new Separator() }
            };
            if (Data.HasMacImport)
                files.Items.Add(Menu("回退 Mac 实验版设置", ReloadIcon, () => vm.ReviewMacSettings(null, token)));
            else
            {
                files.Items.Add(Menu("从本机 Mac 实验版导入", ReloadIcon, () => vm.ReviewMacSettings(profile, token)));
                files.Items.Add(Menu("选择 Mac 实验版设置", Icon(Route.Instances), async () =>
                {
                    if (await Pick("选择 workbench-v1.json 或 Mac 设置导出文件", "*.json") is { } path)
                        await vm.ReviewMacSettings(path, token);
                }));
            }
            import = Btn("导入设置", () => files.Open(import));
            import.ContextMenu = files;
        }
        Avalonia.Automation.AutomationProperties.SetAutomationId(import, "System.Import");

        var chinese = Toggle("游戏语言自动设为中文", Data.DefaultChinese, v => Data.DefaultChinese = v);
        var reminders = Toggle("模组更新提醒", Data.ShowModUpdateBanner, v => Data.ShowModUpdateBanner = v);
        var activity = Choice(["显示所有公告", "仅在有重要通知时显示公告", "关闭所有公告"],
            Data.AnnouncementPreference, v => Data.AnnouncementPreference = v);
        var cache = Edit("默认", Data.CacheFolder);
        cache.MaxLength = 512;
        Avalonia.Automation.AutomationProperties.SetName(cache, PCLCS.LauncherText.Get("缓存文件夹"));
        ToolTip.SetTip(cache, DesktopPaths.Cache);
        void StoreCache()
        {
            var path = (cache.Text ?? "").Trim();
            if (path == Data.CacheFolder || token.IsCancellationRequested) return;
            if (!DesktopPaths.ValidCacheParent(path))
            {
                cache.Text = Data.CacheFolder;
                vm.Notify("缓存文件夹不可用");
                return;
            }
            string old = Data.CacheFolder;
            Data.CacheFolder = path;
            if (vm.TrySave()) vm.Notify("缓存文件夹将在重启启动器后生效。");
            else cache.Text = Data.CacheFolder = old;
        }
        cache.LostFocus += (_, _) => StoreCache();
        Enter(cache, () => { StoreCache(); return Task.CompletedTask; });
        var actions = Row(AsyncBtn("导出设置", Export), import);
        actions.Spacing = 8;
        Add(SectionBox("辅助功能",
                Setting("游戏语言自动设为中文", "首次启动游戏时把语言设置为简体中文。", chinese),
                Setting("模组更新提醒", "在实例管理的模组页显示可用更新的提醒。", reminders)),
            SectionBox("启动器",
                Setting("启动器公告", "预留的公告显示偏好，当前版本暂未接入联网公告。", activity),
                Setting("缓存文件夹", "留空则使用默认位置，重启启动器后生效。", cache),
                Setting("设置文件", "导出当前设置以便备份或迁移，或从文件导入。", actions)));
        if (vm.Services.Notifications is { } notifications)
        {
            var enabled = Toggle("后台任务通知", Data.BackgroundNotifications, v => Data.BackgroundNotifications = v);
            var test = AsyncBtn("测试通知", async () =>
            {
                bool sent = await notifications.TryShowAsync(DesktopNotice.Test, Data.Language == PCLCS.LauncherText.English, token);
                if (!token.IsCancellationRequested) vm.Notify(sent ? "已请求系统显示通知，请检查通知权限和免打扰设置。" :
                    "系统通知不可用，任务结果仍可在任务页查看。");
            });
            Add(SectionBox("桌面通知", Setting("后台任务通知", "窗口最小化或隐藏时，在任务队列结束后通知。只显示结果状态。", Row(test, enabled))));
        }
        string os = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
        var platform = SingleLine(os);
        platform.MaxWidth = 220;
        ToolTip.SetTip(platform, os);
        var session = Setting("桌面会话", vm.Services.Capabilities.Session, platform);
        session.SizeChanged += (_, e) => platform.MaxWidth = Math.Clamp(e.NewSize.Width - 166, 116, 220);
        var diagnostics = Stack(
            Setting("调试模式", "在操作失败的提示中显示异常类型。", Toggle("调试模式", Data.DebugDetails, value => Data.DebugDetails = value)),
            Divider(),
            session,
            Divider(),
            Setting("启动器目录", "打开配置、数据或缓存文件夹。", Row(Btn("配置", () => Open(DesktopPaths.Config)),
                Btn("数据", () => Open(DesktopPaths.Data)), Btn("缓存", () => Open(DesktopPaths.Cache)))),
            Divider(),
            Setting("应用日志", DesktopPaths.Logs, vm.IsPageHidden(Route.Logs)
                ? Btn("打开文件夹", () => Open(DesktopPaths.Logs)) : Nav("查看日志", Route.Logs)));
        diagnostics.Margin = new Thickness(16, 2, 16, 8);
        diagnostics.Spacing = 0;
        Add(Pages.Launch.SettingsFold("调试选项", diagnostics));
    }
}
