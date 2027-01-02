// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class App : Application
{
    private readonly DesktopHostServices services;

    public App() : this(new DesktopHostServices()) { }
    private readonly DesktopSession? session;
    private readonly Action<MainWindow, Workbench>? setup;
    public App(DesktopHostServices services, DesktopSession? session = null, Action<MainWindow, Workbench>? setup = null)
    {
        this.services = services;
        this.session = session;
        this.setup = setup;
    }

    internal static Avalonia.Input.KeyModifiers CommandModifier =>
        Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? Avalonia.Input.KeyModifiers.Control;

    // The avares URI is first so a partial system installation cannot mask the
    // bundled faces. System families remain available for missing glyphs.
    internal static Avalonia.Media.FontFamily InterfaceFont { get; } = new(
        "avares://PCLLF.Avalonia.Modern/Assets/Fonts#HarmonyOS Sans SC, Microsoft YaHei UI, Segoe UI, PingFang SC, Noto Sans CJK SC, Noto Sans, Droid Sans Fallback");

    public override void Initialize()
    {
        InputComposition.Initialize();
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
                if (!vm.Lifetime.IsCancellationRequested && session != null)
                    session.Attach((request, pack) => Avalonia.Threading.Dispatcher.UIThread.Post(() => window.HandleRequest(vm, request, pack)));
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
            if (session != null) vm.RestartLauncher = session.Restart;
            window.Closed += (_, _) => { vm.RestartLauncher = null; vm.Shutdown(); };
            desktop.MainWindow = window;
            setup?.Invoke(window, vm);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
