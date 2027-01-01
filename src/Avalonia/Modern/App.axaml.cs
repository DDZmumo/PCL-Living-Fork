// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class App : Application
{
    private readonly DesktopServices services;

    public App() : this(new DesktopServices()) { }
    public App(DesktopServices services) => this.services = services;

    // The avares URI is first so a partial system installation cannot mask the
    // bundled faces. System families remain available for missing glyphs.
    internal static Avalonia.Media.FontFamily InterfaceFont { get; } = new(
        "avares://PCLLF.Avalonia.Modern/Assets/Fonts#HarmonyOS Sans SC, Microsoft YaHei UI, Segoe UI, PingFang SC, Noto Sans CJK SC, Noto Sans, Droid Sans Fallback");

    public override void Initialize()
    {
        GlassToolTips.Initialize();
        AvaloniaXamlLoader.Load(this);
        Resources["LauncherUIFont"] = InterfaceFont;
        Resources["ContentControlThemeFontFamily"] = InterfaceFont;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var runtime = DesktopRuntime.Load(services);
            var window = new MainWindow(services);
            var vm = new Workbench(runtime, new Desktop(window, services.Files));
            window.Bind(vm);
            // Show after a game can raise Opened again. Keep the same session and selection.
            window.Opened += InitializeWindow;
            async void InitializeWindow(object? sender, EventArgs e)
            {
                window.Opened -= InitializeWindow;
                await window.OpenWorkspaceAsync(vm);
            }
            window.Closing += (_, e) => {
                if (!vm.MayExitWithGame && (vm.Running || vm.Working || runtime.HasActiveWork))
                {
                    e.Cancel = true;
                    if (!window.IsVisible) { window.Show(); window.Activate(); }
                    vm.Go(vm.Running ? Route.Home : Route.Tasks);
                    vm.Notify(vm.Running ? "请先退出游戏或点击停止。" : "请先等待当前任务完成，或取消任务。");
                }
            };
            window.Closed += (_, _) => vm.Shutdown();
            desktop.MainWindow = window;
            MainWindow.HostReady?.Invoke(window, vm);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
