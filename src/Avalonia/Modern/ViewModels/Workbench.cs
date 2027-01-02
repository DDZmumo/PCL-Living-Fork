using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench : ObservableObject
{
    public Func<(int Width, int Height)> LauncherSize { get; set; } = () => (1080, 660);
    public event Action<bool, int>? VisibilityRequested;
    internal event Action<bool>? GameLogRequested;
    internal event Action? GameLogRetired;
    internal GameLogBuffer GameLog => lines;
    internal string LaunchInstanceName { get; private set; } = "";
    internal bool LogVisible { get; set; }
    internal bool StartedGame { get; private set; }
    internal DateTimeOffset? RunningSince { get; private set; }

    internal void ConfirmedStopFromLog(GameLogBuffer source)
    {
        if (ReferenceEquals(lines, source) && ProcessActive && launch is { IsCancellationRequested: false } active)
            active.Cancel();
    }
    internal Func<PCLCS.Applications.DependencyReport, CancellationToken, Task<PCLCS.Applications.DependencyAction>>?
        ReviewLaunchMods { get; set; }
    private readonly DesktopRuntime runtime;
    internal LaunchScriptExport? LaunchScripts => runtime.LaunchScripts;
    internal DesktopTerracotta Rooms => runtime.Rooms;
    internal DesktopHostServices Services => runtime.Services;
    internal PCLCS.ILogExportBackend? Diagnostics => runtime.Logs?.Export;
    private readonly IDesktopService desktop;
    private GameLogBuffer lines = new();
    private CancellationTokenSource? launch;

    public string Root => runtime.Root;
    public Instance? Selected => runtime.Selected;
    public IReadOnlyList<Instance> Versions => runtime.Versions;
    [ObservableProperty] private string javaPath;
    [ObservableProperty] private string player = "Steve";
    [ObservableProperty] private bool expanded;
    [ObservableProperty] private bool showMessage;
    [ObservableProperty] private bool dark;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanResume))] private bool running;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LaunchLabel))] private bool scanning;
    [ObservableProperty] private int launchStep;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LaunchPercent))] private double launchLevel;
    public string LaunchPercent => LaunchProgress.Format(LaunchLevel);

    partial void OnLaunchStepChanged(int value)
    {
        if (value == 0 || value == 5 || launch == null) LaunchLevel = value / 5d;
    }
    [ObservableProperty] private string status = "正在检查本机环境…";
    public string Log => lines.Snapshot();
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UnconfirmedJavaPaths))]
    private IReadOnlyList<JavaRuntime> runtimes = [];
    [ObservableProperty] private JavaRuntime? selectedJava;
    [ObservableProperty] private bool javaScanning;
    public IReadOnlyList<string> UnconfirmedJavaPaths => JavaDiscovery.UnconfirmedPaths(Data.JavaSuggestions, Runtimes);

    public Workbench(DesktopRuntime runtime, IDesktopService desktop)
    {
        this.runtime = runtime;
        this.desktop = desktop;
        Data = runtime.Data;
        var settings = runtime.Settings;
        javaPath = settings.JavaPath;
        dark = settings.Dark;
        if (!string.IsNullOrWhiteSpace(settings.Player)) Player = settings.Player;
        checkMods = Data.CheckMods;
        autoFill = Data.AutoFill;
        showLog = Data.ShowLog;
        expanded = Data.Expanded;
        panelOpacity = Math.Clamp(Data.Opacity, 0, 1);
        backgroundPath = File.Exists(Data.Wallpaper) ? Data.Wallpaper : null;
        if (Data.Profiles.Count == 0) Data.Profiles.Add(new(Player));
        Player = Data.Profiles.FirstOrDefault(p => p.Name == Data.ProfileName)?.Name ?? Data.Profiles[0].Name;
        Data.ProfileName = Player;
        LoadAvatar(Data.Profiles.FirstOrDefault(p => p.Name == Player)?.Skin);
        ApplyTheme();
    }

    void ApplyTheme() => Application.Current!.RequestedThemeVariant = Dark ? ThemeVariant.Dark : ThemeVariant.Light;
    public void Save() => TrySave();

    public bool TrySave()
    {
        try
        {
            runtime.Save(JavaPath, Player, Dark, Expanded);
            return true;
        }
        catch (Exception e)
        {
            var message = "设置未保存 · " + e.Message;
            Report(message);
            Notify(message);
            return false;
        }
    }

    void Report(string message, bool showOnHome = true)
    {
        runtime.Logs?.Write(message);
        Status = PCLCS.LauncherText.Get(message);
        ShowMessage = showOnHome;
        Append(message);
    }

    private void Append(string message) => lines.Append($"[{DateTime.Now:HH:mm:ss}] {message}");

    public async Task InitializeAsync(Action<bool, bool, bool>? progress = null)
    {
        progress?.Invoke(false, false, false);
        if (NeedsBundle) { await PrepareBundleAsync(); return; }
        if (Services.Bundle == null) await ImportWpfAsync(null, true, Lifetime.Token);
        if (Lifetime.IsCancellationRequested) return;
        progress?.Invoke(true, false, false);
        await RefreshAsync();
        if (Lifetime.IsCancellationRequested) return;
        progress?.Invoke(true, true, false);
        await DetectAsync();
        if (!Lifetime.IsCancellationRequested) progress?.Invoke(true, true, true);
    }
}
