// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class JavaPages : WorkspacePage
{
    internal Button JavaDownloadAction(JavaRuntimePackage package, CancellationToken token)
    {
        var button = AsyncBtn("开始下载", () => ChooseJavaInstall(package, token));
        AutomationProperties.SetAutomationId(button, "Java.DownloadPackage");
        var model = vm;
        void State()
        {
            bool installed = model.Runtimes.Any(j => j.ManagedPackage?.IsSameArchive(package) == true);
            button.Content = LauncherText.Get(installed ? "已安装" : "开始下载");
            button.IsEnabled = !installed && !model.Working && !model.Running;
        }
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(Workbench.Runtimes) or nameof(Workbench.Working) or nameof(Workbench.Running)) State();
        }
        button.AttachedToVisualTree += (_, _) => { model.PropertyChanged += Changed; State(); };
        button.DetachedFromVisualTree += (_, _) => model.PropertyChanged -= Changed;
        return button;
    }

    private async Task ChooseJavaInstall(JavaRuntimePackage package, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || TopLevel.GetTopLevel(deck) is not MainWindow window) return;
        var platform = MainWindow.JavaInstaller;
        bool msi = platform != null && JavaRuntimeCatalog.SupportsInstaller(package.Distribution);
        var title = $"{JavaRuntimeCatalog.Distributions.GetValueOrDefault(package.Distribution, package.Distribution)} " +
            $"{package.Version} · {package.Architecture} · {package.PackageType.ToUpperInvariant()}";
        var targetPlatform = DesktopTarget.Current;
        bool compatible = targetPlatform.MatchesArchitecture(package.Architecture);
        string[] choices = msi ? ["安装 ZIP", "仅保存 ZIP", "官方 MSI"] :
            targetPlatform.Windows ? ["安装 ZIP", "仅保存 ZIP"] : ["安装 tar.gz", "仅保存 tar.gz"];
        var action = Combo(choices.Select(LauncherText.Get), LauncherText.Get(choices[0]));
        action.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(action, LauncherText.Get("选择 Java 安装方式"));
        AutomationProperties.SetAutomationId(action, "Java.InstallMode");
        var hint = Hint("安装到启动器的 Java 目录，校验后自动解压并加入本机列表。不会更改系统 Java。");
        action.SelectionChanged += (_, _) => hint.Text = LauncherText.Get(action.SelectedIndex switch
        {
            1 => "选择保存位置，仅下载已校验的压缩包。",
            2 => "解析发行商的官方安装包，可选择仅下载或静默安装。",
            _ => "安装到启动器的 Java 目录，校验后自动解压并加入本机列表。不会更改系统 Java。"
        });
        var content = Stack(Text(title, 15, true), action, hint);
        if (!compatible)
        {
            action.SelectedIndex = 1;
            content.Children.Add(Hint("安装包与当前游戏运行架构不同，只能保存文件。"));
        }
        if (!await window.ShowPanelAsync("选择 Java 安装方式", content, "继续", cancellation: ct)) return;
        ct.ThrowIfCancellationRequested();
        var model = vm;
        switch (action.SelectedIndex)
        {
            case 0:
                if (!compatible) { model.Notify("架构不匹配，请选择仅保存或切换架构。"); return; }
                if (model.Working || model.Running) { model.Notify("请先等待当前任务或游戏结束。"); return; }
                await model.Job(LauncherText.Format("下载并安装 Java {0}", package.Version),
                    (progress, token) => JavaSettingsDownloads.InstallAsync(package, progress, token),
                    () => RefreshInstalledJava(package, managed: true));
                break;
            case 1:
                var target = await window.StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = "下载 Java", SuggestedFileName = package.FileName, DefaultExtension = JavaSettingsDownloads.Extension
                });
                ct.ThrowIfCancellationRequested();
                if (target?.TryGetLocalPath() is not { } path) return;
                await model.Job(LauncherText.Format("下载 Java {0}", package.Version),
                    (progress, token) => JavaSettingsDownloads.Save(package, path, progress, token),
                    () => vm.Services.Files.RevealFileAsync(path));
                break;
            case 2 when msi:
                // Saving is the default. An elevated install always requires a separate, explicit decision.
                var run = new CheckBox { Content = LauncherText.Get("静默安装"), IsChecked = false, IsEnabled = compatible };
                var message = Stack(Text(title, 15, true), Hint("校验签名后将安装包保存到桌面。"),
                    run, Hint("静默安装会请求管理员权限，并可能修改系统环境变量。如只想保存安装包，请勿勾选。"));
                if (!await window.ShowPanelAsync("官方 Java 安装包", message, "确定", cancellation: ct)) return;
                ct.ThrowIfCancellationRequested();
                if (model.Working || model.Running) { model.Notify("请先等待当前任务或游戏结束。"); return; }
                bool install = compatible && run.IsChecked == true;
                JavaWindowsInstaller.Result? result = null;
                await model.Job(LauncherText.Format(install ? "安装 Java {0}" : "下载 Java 安装包 {0}", package.Version),
                    async (progress, token) => result = await JavaSettingsDownloads.OfficialInstallerAsync(
                        package, install, platform!, progress, token), async () =>
                    {
                        if (result?.Installed == true) await RefreshInstalledJava(package, managed: false, result.RestartRequired);
                        else if (result is { Installed: false }) await vm.Services.Files.RevealFileAsync(result.Path);
                    }, retryable: !install, access: install ? JobAccess.Cleanup : null);
                break;
        }
    }

    private async Task RefreshInstalledJava(JavaRuntimePackage package, bool managed, bool restart = false)
    {
        var model = vm;
        await model.DetectAsync();
        if (model.Lifetime.IsCancellationRequested) return;
        var match = model.Runtimes.FirstOrDefault(runtime => managed ?
            runtime.ManagedPackage?.IsSameArchive(package) == true :
            runtime.Supports(package.MajorVersion) && JavaGraphics.VendorOf(runtime.Vendor).Key == package.Distribution &&
            JavaUpdates.ComparisonVersion(runtime.Version) is { } version &&
            version == JavaUpdates.ComparisonVersion(package.Version));
        if (restart) model.Notify("已安装 Java，Windows 需要重启才能完成配置。重启后请刷新本机 Java 列表。");
        else if (match == null) model.Notify("安装已完成，但未识别到匹配的 Java。请刷新列表或手动添加安装目录。");
        else if (model.Selected is { } game && model.Data.For(game).EffectiveJavaMode == 3)
            model.Notify("安装完成。当前实例已固定 Java，如需切换请在实例的 Java 设置中重新选择。");
        else if (!JavaPaths.Equals(match.Path, model.JavaPath))
            model.Notify("安装完成。已保留原选择，可在 Java 设置中调整启动优先级。");
        else model.Notify("安装完成，已选中匹配的 Java。");
    }

    private async Task RemoveManagedJava(JavaRuntime java)
    {
        var model = vm;
        var ct = Token;
        if (java.ManagedPackage == null || !await model.Confirm("卸载此 Java",
            LauncherText.Format("将移除启动器管理的 Java {0}。\n{1}\n不会修改系统 Java 或其他安装。", java.Version, java.Path))) return;
        ct.ThrowIfCancellationRequested();
        if (model.Running || model.Working || model.JavaScanning) { model.Notify("请先等待游戏或当前任务结束。"); return; }
        if (model.Data.Games.Values.Any(g => g.EffectiveJavaMode == 3 && JavaPaths.Equals(g.Java, java.Path)))
        { model.Notify("有实例固定使用此 Java，请先修改该实例的 Java 设置。"); return; }
        await model.Job(LauncherText.Format("卸载 Java {0}", java.Version),
            (progress, token) => JavaSettingsDownloads.UninstallAsync(java, progress, token), async () =>
            {
                model.Data.JavaPriority.RemoveAll(path => JavaPaths.Equals(path, java.Path));
                if (JavaPaths.Equals(model.JavaPath, java.Path)) model.JavaPath = "";
                await model.DetectAsync();
                model.Save();
            }, retryable: false, access: JobAccess.Cleanup);
    }
}
