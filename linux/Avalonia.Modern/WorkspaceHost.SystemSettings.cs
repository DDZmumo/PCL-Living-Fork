// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void SystemSettings()
    {
        var token = Token;
        async Task Export()
        {
            var target = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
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
            await DesktopPaths.RevealFileAsync(path);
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

        Add(SectionBox("启动器",
            Setting("缓存文件夹", DesktopPaths.Cache, Btn("打开文件夹", () => Open(DesktopPaths.Cache))),
            Setting("设置文件", "导出通用偏好或从 JSON 导入。不包含账号、路径或密钥。",
                Row(AsyncBtn("导出设置", Export), AsyncBtn("导入设置", Import))),
            Setting("启动器目录", DesktopPaths.Data, Row(Btn("配置", () => Open(DesktopPaths.Config)),
                Btn("数据", () => Open(DesktopPaths.Data))))));
        if (OperatingSystem.IsWindows())
        {
            var read = AsyncBtn("读取本机", async () => { await vm.ImportWpfAsync(null, false, token); });
            var browse = AsyncBtn("选择文件", async () =>
            {
                if (await Pick("选择 PCL/Setup.ini 或 WPF 启动器", "Setup.ini", "*.exe") is { } path)
                    await vm.ImportWpfAsync(path, false, token);
            });
            Add(SectionBox("WPF 设置", Setting("从 PCL-LF 导入",
                "读取本机注册表和同目录设置。原启动器在其他目录时，可选择它的程序或 PCL/Setup.ini。", Row(read, browse))));
        }
        string os = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
        var platform = SingleLine(os);
        platform.MaxWidth = 220;
        ToolTip.SetTip(platform, os);
        var session = Setting("桌面会话", DesktopTarget.Current.Session, platform);
        session.SizeChanged += (_, e) => platform.MaxWidth = Math.Clamp(e.NewSize.Width - 166, 116, 220);
        var diagnostics = Stack(
            Setting("调试模式", "在操作失败的提示中显示异常类型。", Toggle("调试模式", Data.DebugDetails, value => Data.DebugDetails = value)),
            Divider(),
            session,
            Divider(),
            Setting("应用日志", DesktopPaths.Logs, vm.IsPageHidden(Route.Logs)
                ? Btn("打开文件夹", () => Open(DesktopPaths.Logs)) : Nav("查看日志", Route.Logs)));
        diagnostics.Margin = new Thickness(16, 2, 16, 8);
        diagnostics.Spacing = 0;
        Add(SettingsFold("调试选项", diagnostics));
    }
}
