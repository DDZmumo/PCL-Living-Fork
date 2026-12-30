// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var data = WorkspaceData.Load();
            PCLCS.LauncherText.Initialize(data.Language);
            var window = new MainWindow();
            var java = new JavaDiscovery();
            var session = new PCLCS.Applications.LauncherSession();
            var vm = new Workbench(session, new InstanceService(), java, new GameLaunchService(session, java),
                new Desktop(window), Preferences.Load(), data);
            window.Bind(vm);
            window.Opened += async (_, _) => await vm.InitializeAsync();
            window.Closing += (_, e) => {
                if (vm.Running || vm.Working || session.HasRunningGames || session.Tasks.HasActiveWork || session.Tasks.HasBlockingCommit)
                {
                    e.Cancel = true;
                    vm.Go(vm.Running ? Route.Home : Route.Tasks);
                    vm.Notify(vm.Running ? "请先退出游戏或点击停止。" : "请先等待当前任务完成，或取消任务。");
                }
            };
            window.Closed += (_, _) => vm.Shutdown();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
