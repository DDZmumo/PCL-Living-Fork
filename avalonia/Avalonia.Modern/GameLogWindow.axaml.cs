// SPDX-License-Identifier: MPL-2.0
// Windows Glass log layout adapted from MinecraftLaunchLogWindow.Modern.
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCL;
using PCLCS;
using PCLLF.Desktop.Backend;
using LogIcon = Avalonia.Controls.Shapes.Path;

namespace PCLLF.Modern;

public sealed partial class GameLogWindow : Window, IMinecraftLaunchLogWindow
{
    internal Grid WallpaperStage => Stage;
    internal static Func<Func<IReadOnlyList<int>?>, Action<double?, double?, long?, double?>, IDisposable>? SampleResources;
    private Workbench model = null!;
    private GameLogBuffer source = null!;
    private MinecraftLaunchLog? log;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(LaunchLogDisplay.UpdateMilliseconds) };
    private IDisposable? monitor;
    private int sampleGeneration;
    private bool released, armed, loading;
    private int armGeneration;
    private Motion? transition;
    private bool closing, finishing;
    private int closeGeneration, restoreGeneration;
    private bool Animate => model.Data.Motion && !model.Data.SkipWindowAnimations && model.Data.VisualMode != 2;
    private string actionLabel = "";
    private readonly Meter cpu = new("CPU"), gpu = new("GPU"), memory = new("内存");
    private static string Tr(string text) => LauncherText.Get(text);

    public GameLogWindow()
    {
        InitializeComponent();
        MinimizeButton.Click += (_, _) => { restoreGeneration++; WindowState = WindowState.Minimized; };
        MaximizeButton.Click += (_, _) => Maximize();
        CloseButton.Click += (_, _) => Close();
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
                MainWindow.ResizeEdge(this, e.GetPosition(this)) is { } edge)
            {
                e.Handled = true;
                BeginResizeDrag(edge, e);
            }
        }, RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (armed) Disarm();
                else Close();
                e.Handled = true;
            }
            if (e.Key == Key.C && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && !e.Handled)
            {
                _ = Copy(true);
                e.Handled = true;
            }
        };
    }

    private void DragHeader(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            e.Source is Visual target && target.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
        if (e.ClickCount == 2) Maximize();
        else BeginMoveDrag(e);
    }

    private void Maximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    internal void Prepare(MainWindow launcher, Workbench vm)
    {
        model = vm;
        source = model.GameLog;
        log = source.OpenDisplay();
        GameName.Text = model.LaunchInstanceName;
        Title = Tr("Minecraft 启动日志") + " · " + GameName.Text;
        if (Screens.ScreenFromWindow(launcher) is { } screen)
        {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            MinWidth = Math.Min(MinWidth, area.Width / scale);
            MinHeight = Math.Min(MinHeight, area.Height / scale);
            Width = Math.Min(Width, area.Width / scale);
            Height = Math.Min(Height, area.Height / scale);
            Position = new PixelPoint(area.X + Math.Max(0, (int)((area.Width - Width * scale) / 2)),
                area.Y + Math.Max(0, (int)((area.Height - Height * scale) / 2)));
        }
        Meters.Children.AddRange([cpu.Card, gpu.Card, memory.Card]);
        ActionLabel(ExportButton, "M12,3 V15 M7,10 L12,15 17,10 M4,16 V21 H20 V16", "导出运行栈", "导出本次运行的日志和可用的线程快照");
        ActionLabel(CopyButton, "M8,8 H21 V21 H8 Z M16,5 V3 H3 V16 H5", "复制", "复制全部保留的日志，包含已筛掉的内容。按 Ctrl+C 复制选中文字。");
        ActionLabel(LauncherButton, "M3,4 H21 V18 H3 Z M8,21 H16 M3,8 H21", "显示启动器", "将启动器窗口调至前台");
        ActionLabel(StopButton, "M5,5 H19 V19 H5 Z", "结束游戏", "强制结束正在运行的游戏，未保存的进度会丢失");
        void FitHeader(double width)
        {
            // Keep numbers at their designed size. Drop the trend first, then
            // use the same window actions as icon buttons on compact displays.
            bool compact = width < 925;
            bool icons = width < 780 || width < 900 && Tr("导出运行栈").Length > 6;
            cpu.IsVisible = gpu.IsVisible = memory.IsVisible = !compact;
            foreach (var button in new[] { ExportButton, CopyButton, LauncherButton, StopButton })
            {
                var panel = (StackPanel)button.Content!;
                panel.Children[1].IsVisible = !icons || button == StopButton;
                button.Padding = new Thickness(icons ? 9 : 11, 0);
            }
        }
        SizeChanged += (_, args) => FitHeader(args.NewSize.Width);
        FitHeader(Width);
        LauncherButton.Click += (_, _) => launcher.ShowFromHost();
        CopyButton.Click += async (_, _) => await Copy(false);
        ExportButton.Click += async (_, _) => await Export();
        StopButton.Click += (_, _) => ArmOrStop();
        ConfigureOutput();
        model.PropertyChanged += Changed;
        timer.Tick += Tick;
        var pose = new Pose(LogFrame);
        transition = new Motion(this, 0, .38, .92, t =>
        {
            pose.Apply(Motion.Smooth(t / .8), 12 * (1 - t), .97 + .03 * t);
            if (closing && t <= .02)
            {
                int generation = closeGeneration;
                Dispatcher.UIThread.Post(() => FinishClose(generation));
            }
        });
        transition.To(0, true);
        Opened += (_, _) =>
        {
            Resume();
            transition.To(1, !Animate);
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty || released) return;
            if (WindowState == WindowState.Minimized) { PauseMeters(); timer.Stop(); }
            else if (IsVisible) Resume();
        };
    }

    private static void ActionLabel(Button button, string icon, string text, string tip)
    {
        var glyph = new LogIcon { Data = Geometry.Parse(icon), Width = 15, Height = 15, Stretch = Stretch.Uniform,
            StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(LogIcon.StrokeProperty, button.GetObservable(ForegroundProperty));
        var label = new TextBlock { Text = Tr(text), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        button.Content = new StackPanel { Spacing = 7, Orientation = Orientation.Horizontal, Children = { glyph, label } };
        ToolTip.SetTip(button, Tr(tip));
        Avalonia.Automation.AutomationProperties.SetName(button, Tr(text));
    }

    private static void Label(Button button, string text)
    {
        if (button.Content is StackPanel panel && panel.Children.LastOrDefault() is TextBlock label) label.Text = Tr(text);
        Avalonia.Automation.AutomationProperties.SetName(button, Tr(text));
    }

    private async Task Export()
    {
        if (log == null || released || !ExportButton.IsEnabled) return;
        ExportButton.IsEnabled = false;
        try
        {
            var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr("导出运行栈"), SuggestedFileName = $"PCLLF-运行栈-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExtension = "zip", FileTypeChoices = [new("ZIP") { Patterns = ["*.zip"] }],
                ShowOverwritePrompt = true
            });
            if (released || destination?.TryGetLocalPath() is not { } path) return;
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Tr("请使用 .zip 扩展名。"));
            Label(ExportButton, "正在导出…");
            var result = await log.ExportStackAsync(path, model.Lifetime.Token);
            if (released) return;
            ToolTip.SetTip(ExportButton, result.Message);
            Label(ExportButton, result.Success ? "导出成功" : "导出失败");
            await Task.Delay(1800);
        }
        catch (Exception e)
        {
            if (released) return;
            ToolTip.SetTip(ExportButton, e.Message);
            Label(ExportButton, "导出失败");
            await Task.Delay(1800);
        }
        finally
        {
            if (!released) { Label(ExportButton, "导出运行栈"); ExportButton.IsEnabled = true; }
        }
    }

    private void ArmOrStop()
    {
        if (released || !model.ProcessActive || model.GameLog != source) return;
        if (armed)
        {
            Disarm();
            model.ConfirmedStopFromLog(source);
            return;
        }
        armed = true;
        Label(StopButton, "确认结束");
        int id = ++armGeneration;
        DispatcherTimer.RunOnce(() => { if (!released && armGeneration == id) Disarm(); }, TimeSpan.FromSeconds(3));
    }

    private void Disarm()
    {
        armGeneration++;
        armed = false;
        Label(StopButton, "结束游戏");
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Workbench.ProcessActive) or nameof(Workbench.Running) or nameof(Workbench.Launching))
        {
            if (!model.ProcessActive && armed) Disarm();
            if (WindowState != WindowState.Minimized && IsVisible) Resume();
        }
    }

    private void Resume()
    {
        if (released) return;
        UpdateState();
        if (model.Running && monitor == null && SampleResources != null)
        {
            int generation = ++sampleGeneration;
            var pinned = log!;
            monitor = SampleResources(() => pinned.GameProcessIds, (c, g, m, share) =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (generation != sampleGeneration || released || !model.Running) return;
                    cpu.Set(c == null ? "—" : $"{c:0.#}%", c);
                    gpu.Set(g == null ? "—" : $"{g:0.#}%", g);
                    memory.Set(m == null ? "—" : m >= 1024L * 1024 * 1024 ? $"{m / 1073741824d:0.0} GB" : $"{m / 1048576d:0} MB", share);
                }, DispatcherPriority.Background));
        }
        timer.Start();
        Tick(null, EventArgs.Empty);
    }

    private void UpdateState()
    {
        StopButton.IsEnabled = model.ProcessActive && source == model.GameLog;
        long seconds = model.RunningSince is { } since ? Math.Max(0, (long)(DateTimeOffset.UtcNow - since).TotalSeconds) : 0;
        string state = !model.Running ? Tr(model.StartedGame ? "游戏已退出" : "未启动") :
            model.Launching ? Tr("正在启动") : Tr("运行中");
        if (model.Running && !model.Launching)
            state += " · " + (seconds >= 3600 ? $"{seconds / 3600}:" : "") + $"{seconds / 60 % 60:00}:{seconds % 60:00}";
        if (state == actionLabel) return;
        actionLabel = GameState.Text = state;
        StateDot.Fill = new SolidColorBrush(Color.Parse(!model.Running ? "#9A9AA0" : model.Launching ? "#F2B23C" : "#3FC26B"));
        if (!model.Running) PauseMeters();
    }

    private void PauseMeters()
    {
        sampleGeneration++;
        monitor?.Dispose();
        monitor = null;
    }

    internal void BringForward(bool activate)
    {
        if (released || finishing) return;
        if (closing)
        {
            closeGeneration++;
            closing = false;
            IsHitTestVisible = true;
            transition?.To(1, !Animate);
        }
        if (!activate) return;
        int request = ++restoreGeneration;
        MainWindow.RestoreForActivation(this, () => !released && !closing && request == restoreGeneration);
    }

    internal void Retire()
    {
        if (released) return;
        finishing = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
        {
            closing = finishing = false;
            IsHitTestVisible = true;
            closeGeneration++;
            transition?.To(1, true);
            return;
        }
        if (finishing || released || transition == null || !Animate || !IsVisible ||
            WindowState == WindowState.Minimized || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown)
            return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        int generation = ++closeGeneration;
        IsHitTestVisible = false;
        transition.To(0);
        // No frame callbacks are guaranteed after minimize or occlusion.
        DispatcherTimer.RunOnce(() => FinishClose(generation), TimeSpan.FromMilliseconds(480));
    }

    private void FinishClose(int generation)
    {
        if (released || !closing || finishing || generation != closeGeneration) return;
        Retire();
    }

    internal void ReleaseLog()
    {
        if (released) return;
        released = true;
        timer.Stop();
        timer.Tick -= Tick;
        PauseMeters();
        if (model != null) model.PropertyChanged -= Changed;
        if (log != null) source.CloseDisplay(log);
        log = null;
    }

    protected override void OnClosed(EventArgs e)
    {
        ReleaseLog();
        base.OnClosed(e);
    }
}
