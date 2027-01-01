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
        await ImportWpfAsync(null, true, Lifetime.Token);
        if (Lifetime.IsCancellationRequested) return;
        progress?.Invoke(true, false, false);
        await RefreshAsync();
        if (Lifetime.IsCancellationRequested) return;
        progress?.Invoke(true, true, false);
        await DetectAsync();
        if (!Lifetime.IsCancellationRequested) progress?.Invoke(true, true, true);
    }

    partial void OnSelectedJavaChanged(JavaRuntime? value)
    {
        if (value == null) return;
        JavaPath = value.Path;
    }

    internal void RefreshInstanceIcon() => OnPropertyChanged(nameof(Selected));

    private void CatalogChanged()
    {
        OnPropertyChanged(nameof(Root));
        OnPropertyChanged(nameof(Versions));
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(CanConfigure));
        OnPropertyChanged(nameof(GameName));
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(LaunchLabel));
        var value = Selected;
        if (value != null && Runtimes.Count > 0)
            ResolveJava(value.Java);
        ApplyGamePreferences();
        UpdateRecent();
        if (Page == Route.Instances && !Scanning && !Running && value != null)
            Report(value.Problem ?? $"已选择 {value.Id}。", value.Problem != null);
    }
    public void ApplyGamePreferences()
    {
        var options = Selected == null ? null : Data.For(Selected);
        BackgroundPath = File.Exists(options?.Wallpaper) ? options.Wallpaper : File.Exists(Data.Wallpaper) ? Data.Wallpaper : null;
        ApplyIdentity(options);
    }

    public async Task ChangeFolderAsync(string path)
    {
        if (!runtime.ChangeRoot(path)) { Notify("请先等待当前实例操作结束。"); return; }
        CatalogChanged();
        await RefreshAsync();
    }

    [RelayCommand]
    public async Task BrowseAsync()
    {
        try
        {
            if (await desktop.PickFolderAsync() is not { } path) return;
            await ChangeFolderAsync(path);
        }
        catch (Exception e) { Report("请手动输入目录 · " + e.Message); }
    }

    [RelayCommand]
    void OpenFolder()
    {
        try { desktop.OpenFolder(Root); }
        catch (Exception e) { Report(e.Message); }
    }

    private CancellationTokenSource? scanningRoot;
    [RelayCommand]
    public Task RefreshAsync() => RefreshCatalogAsync();

    private async Task<bool> RefreshCatalogAsync(string? preferred = null, Func<bool>? stillSelecting = null)
    {
        var previous = Selected;
        scanningRoot?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        scanningRoot = scan;
        Scanning = true;
        try
        {
            if (!await runtime.RefreshAsync(scan.Token, preferred, stillSelecting)) return false;
            CatalogChanged();
            Report(Selected?.Problem ?? (Selected == null ? "未找到实例，请检查游戏目录。" : "已识别游戏实例。"), Selected?.Problem != null);
            Save();
            return true;
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { return false; }
        catch (Exception e)
        {
            if (scanningRoot != scan) return false;
            CatalogChanged();
            Report(e.Message);
            return false;
        }
        finally
        {
            if (scanningRoot == scan)
            {
                scanningRoot = null;
                Scanning = false;
                // An unrelated background install must not destroy an open editor and its draft.
                bool editor = Page is >= Route.Overview and <= Route.Clone or Route.Detail;
                if (!Lifetime.IsCancellationRequested &&
                    (Page == Route.Instances || editor && !ReferenceEquals(previous, Selected)))
                    PageUpdated?.Invoke();
            }
        }
    }

    private long javaRevision;
    private CancellationTokenSource? javaScan;
    private static readonly StringComparer JavaPaths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public bool PrioritizeJava(IReadOnlyList<JavaRuntime> ordered)
    {
        javaRevision++;
        javaScan?.Cancel();
        var before = (Runtimes, Data.JavaPriority, SelectedJava, JavaPath);
        Runtimes = ordered.DistinctBy(j => j.Path, JavaPaths).ToArray();
        Data.JavaPriority = Runtimes.Select(j => j.Path).ToList();
        ResolveJava(Selected?.Java ?? 17, preservePath: false);
        if (TrySave()) return true;
        (Runtimes, Data.JavaPriority, SelectedJava, JavaPath) = before;
        return false;
    }

    private void ResolveJava(int major, bool preservePath = true)
    {
        SelectedJava = Selected is { } game
            ? JavaDiscovery.SelectForGame(Runtimes, preservePath ? JavaPath : null, game)
            : JavaDiscovery.SelectCompatible(Runtimes, preservePath ? JavaPath : null, major);
        JavaPath = SelectedJava?.Path ?? "";
    }

    [RelayCommand]
    public Task DetectAsync() => ScanJavaAsync(null);

    private async Task ScanJavaAsync(CancellationToken? start)
    {
        var revision = ++javaRevision;
        javaScan?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token, start ?? default);
        javaScan = scan;
        JavaScanning = true;
        try
        {
            var found = await runtime.DiscoverJavaAsync(scan.Token, JavaPath);
            if (revision != javaRevision || scan.IsCancellationRequested)
            {
                if (start.HasValue) throw new OperationCanceledException(scan.Token);
                return;
            }
            Runtimes = found;
            ResolveJava(Selected?.Java ?? 17);
            if (start.HasValue) return;
            if (JavaPath.Length == 0 && Selected is { Problem: null } game &&
                Data.For(game).EffectiveJavaMode is 0 or 1 && AutomaticJavaRuntime.Supported)
                Report(PCLCS.LauncherText.Format("需要 Java {0}，启动时将自动检查并安装。", game.Java), false);
            else if (JavaPath.Length == 0) Report($"需要 Java {Selected?.Java ?? 17} {DesktopTarget.Current.JavaArch}，请在 Java 设置中指定。");
            else if (Selected is { Problem: null } && SelectedJava != null) Report("就绪 · " + AccountMethod, false);
        }
        catch (Exception) when (!start.HasValue && (revision != javaRevision || scan.IsCancellationRequested)) { }
        catch (Exception e) when (!start.HasValue) { Report(e.Message); }
        finally
        {
            if (javaScan == scan)
            {
                javaScan = null;
                JavaScanning = false;
                OnPropertyChanged(nameof(UnconfirmedJavaPaths));
            }
        }
    }

    [RelayCommand]
    public async Task BrowseJavaAsync()
    {
        try
        {
            if (await desktop.PickExecutableAsync() is not { } path) return;
            JavaPath = path;
            await CheckJavaAsync();
        }
        catch (Exception e) { Report("请手动输入 Java 路径 · " + e.Message); }
    }

    [RelayCommand]
    public async Task CheckJavaAsync()
    {
        var revision = ++javaRevision;
        javaScan?.Cancel();
        var path = JavaPath;
        try
        {
            var java = await runtime.ProbeJavaAsync(JavaDiscovery.NormalizeExecutable(path), Lifetime.Token);
            if (revision != javaRevision || path != JavaPath || Lifetime.IsCancellationRequested) return;
            JavaPath = SelectedJava?.Path ?? "";
            if (!java.Supports(java.Major)) { Report($"检测到 Java {java.Major} {java.Arch}，需要 {DesktopTarget.Current.JavaArch}。"); return; }
            if (!PrioritizeJava(Runtimes.Prepend(java).ToArray())) return;
            Report(java.Supports(Selected?.Java ?? 17) ? $"Java {java.Major} {DesktopTarget.Current.JavaArch} 验证通过。" :
                $"已添加 Java {java.Major}，当前实例需要 Java {Selected?.Java ?? 17}。", false);
        }
        catch (Exception) when (revision != javaRevision || path != JavaPath || Lifetime.IsCancellationRequested) { }
        catch (Exception e)
        {
            JavaPath = SelectedJava?.Path ?? "";
            Report(e.Message);
        }
    }

    [RelayCommand] Task PlayAsync() => StartAsync();

    private bool awaitingAccess;
    private bool requestedExitWithGame;
    private CancellationTokenRegistration stopOnShutdown;
    internal bool MayExitWithGame => requestedExitWithGame && Running && ProcessActive && !Launching && !Working &&
        !LogVisible && !ShowLog && launch is { IsCancellationRequested: false } && runtime.CanExitForGame;

    public async Task StartAsync(string? world = null, string? server = null)
    {
        if (awaitingAccess) return;
        if (Running || Working) { Notify("请等待当前任务结束。"); return; }
        if (Scanning) return;
        if (Selected == null) { Go(Route.Install); return; }
        if (Selected.Problem != null) { Instances(); return; }
        if (!Data.For(Selected).AllowsLogin(Account, External) || Account?.Expires <= DateTimeOffset.UtcNow ||
            External?.Expires <= DateTimeOffset.UtcNow)
        {
            Notify("请先登录或选择与此实例匹配的角色。");
            Go(Route.Accounts);
            return;
        }
        var game = Selected;
        var javaMode = Data.For(game).EffectiveJavaMode;
        if (string.IsNullOrWhiteSpace(runtime.JavaPath(JavaPath, Runtimes)) &&
            (javaMode is not (0 or 1) || !AutomaticJavaRuntime.Supported))
        {
            Go(javaMode == 0 ? Route.Java : Route.GameJava);
            return;
        }
        var access = PCLCS.LaunchAccess.Proceed;
        if (NeedsDemoChoice)
        {
            var sameTarget = runtime.CaptureSelection();
            var profile = Player;
            var external = External;
            awaitingAccess = true;
            try
            {
                if (!await ConfirmDemo() || Lifetime.IsCancellationRequested || !sameTarget() ||
                    Player != profile || Account != null || External != external || Running || Working || Scanning) return;
            }
            finally { awaitingAccess = false; }
            access = PCLCS.LaunchAccess.Demo;
            Notify("游戏将以试玩模式启动！");
        }
        var visibility = Data.Visibility ?? (Data.Minimize ? 3 : 4);
        if (visibility is < 0 or > 4 || visibility == 0 && !Services.Capabilities.CanExitForGame) visibility = 4;
        requestedExitWithGame = false;
        Living = false;
        Home();
        LaunchStep = 0;
        LaunchLevel = 0;
        Running = Launching = true;
        // Old pipe readers can drain after cancellation. Never let a late
        // callback from the previous process pollute the next launch.
        GameLogRetired?.Invoke();
        lines = new();
        LaunchInstanceName = game.Id;
        StartedGame = false;
        RunningSince = null;
        if (ShowLog) GameLogRequested?.Invoke(false);
        using var stop = new CancellationTokenSource();
        using var onShutdown = Lifetime.Token.Register(static state => ((CancellationTokenSource)state!).Cancel(), stop);
        stopOnShutdown = onShutdown;
        launch = stop;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        bool hiddenForGame = false, openMods = false, failed = false;
        Report("准备启动…");
        void Ready()
        {
            if (!Launching || launch != stop || stop.IsCancellationRequested) return;
            LaunchStep = 5;
            RunningSince = DateTimeOffset.UtcNow;
            Launching = false;
            Status = PCLCS.LauncherText.Get("游戏运行中");
            if (visibility != 4)
            {
                if (visibility == 0)
                {
                    requestedExitWithGame = true;
                    if (!MayExitWithGame)
                    {
                        requestedExitWithGame = false;
                        Notify("当前会话需要启动器继续管理，游戏退出后将自动关闭。");
                        visibility = 1;
                    }
                }
                hiddenForGame = visibility is 1 or 2;
                VisibilityRequested?.Invoke(true, visibility);
            }
        }
        using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        async Task AwaitUnrecognizedClient()
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), readyTimeout.Token); }
            catch (OperationCanceledException) { return; }
            if (Launching && launch == stop && !readyTimeout.IsCancellationRequested)
                Status = PCLCS.LauncherText.Get("游戏进程已启动，尚未确认就绪。");
        }
        Save();
        try
        {
            bool automatic = javaMode is 0 or 1;
            var sameSelection = runtime.CaptureSelection();
            var identity = (Player, Account, External, Data.For(game).JavaRange);
            void CheckSelection()
            {
                stop.Token.ThrowIfCancellationRequested();
                if (!sameSelection() || !ReferenceEquals(game, Selected) ||
                    identity != (Player, Account, External, Data.For(game).JavaRange) ||
                    javaMode != Data.For(game).EffectiveJavaMode)
                    throw new IOException(PCLCS.LauncherText.Get("实例、账号或 Java 设置已更改，请重新启动。"));
            }
            var current = runtime.JavaPath(JavaPath, Runtimes);
            bool rediscovered = automatic && (string.IsNullOrWhiteSpace(current) || !File.Exists(current));
            if (rediscovered) await PrepareJavaAsync(game, javaMode, stop, CheckSelection);
            var stages = new Progress<LaunchProgress>(update => {
                if (launch != stop || !Launching || stop.IsCancellationRequested) return;
                if (update.Level < LaunchLevel) return;
                LaunchLevel = update.Level;
                switch (update.Phase)
                {
                    case LaunchPhase.Backups: Status = PCLCS.LauncherText.Get("正在创建启动前备份…"); break;
                    case LaunchPhase.Arguments: Status = PCLCS.LauncherText.Get("获取启动参数…"); break;
                    case LaunchPhase.Natives: Status = PCLCS.LauncherText.Get("正在解压原生库…"); break;
                    case LaunchPhase.Preparing: Status = PCLCS.LauncherText.Get("预启动处理…"); break;
                    case LaunchPhase.Starting: Status = PCLCS.LauncherText.Get("启动进程…"); break;
                    case LaunchPhase.Files when LaunchStep <= 1 && update.Transfer is { } files:
                        Status = files.Total > 0 ? $"{PCLCS.LauncherText.Get(files.Stage ?? files.Label)} · {files.Done}/{files.Total}" : PCLCS.LauncherText.Get(files.Label);
                        break;
                    case LaunchPhase.Dependencies when LaunchStep <= 1:
                        Status = update.Transfer is { } p ? $"补全依赖 · {p.Done}/{p.Total}" : "检查模组依赖…";
                        break;
                    case LaunchPhase.Checking:
                        LaunchStep = 1;
                        Status = PCLCS.LauncherText.Get("检查 Java 和游戏文件…");
                        break;
                    case LaunchPhase.Created:
                        if (Data.Timing) Append($"创建游戏进程用时 {timer.Elapsed.TotalSeconds:F2} 秒");
                        ProcessActive = true;
                        LaunchStep = 2;
                        Status = PCLCS.LauncherText.Get("正在启动游戏…");
                        _ = AwaitUnrecognizedClient();
                        break;
                    case LaunchPhase.Window when LaunchStep < 3:
                        LaunchStep = 3;
                        Status = PCLCS.LauncherText.Get("正在初始化游戏窗口…");
                        break;
                    case LaunchPhase.Resources:
                        LaunchStep = 4;
                        Status = PCLCS.LauncherText.Get("正在加载游戏资源…");
                        break;
                    case LaunchPhase.Ready:
                        readyTimeout.Cancel();
                        Ready();
                        break;
                }
            });
            Task<int> Launch() => runtime.LaunchAsync(JavaPath, Player, Account, world, server, LauncherSize(),
                lines, stages, stop.Token, access, External, javaCandidates: Runtimes, reviewMods: ReviewLaunchMods,
                reviewManaged: ReviewManagedLaunch);
            int code;
            try { code = await Launch(); }
            catch (JavaReselectionRequiredException stale) when (automatic && !rediscovered)
            {
                CheckSelection();
                Append(stale.Message);
                await PrepareJavaAsync(game, javaMode, stop, CheckSelection);
                code = await Launch();
            }
            Report(code == 0 ? "游戏已退出。" : $"游戏异常退出（{code}），请查看日志。", code != 0);
            failed = code != 0;
        }
        catch (OpenModManagementException e)
        {
            Report(e.Message, false);
            openMods = true;
        }
        catch (OperationCanceledException) { Report("已停止游戏。", false); Notify(Launching ? "已取消启动。" : "已停止游戏。"); }
        catch (Exception e) { Report(e.Message); failed = true; }
        finally
        {
            readyTimeout.Cancel();
            requestedExitWithGame = false;
            stopOnShutdown = default;
            StartedGame = ProcessActive || RunningSince != null;
            Running = Launching = ProcessActive = false; launch = null; UpdateRecent();
            if (hiddenForGame || failed && visibility == 3)
                VisibilityRequested?.Invoke(false, failed || LogVisible ? 2 : visibility);
            if (failed && !Lifetime.IsCancellationRequested) GameLogRequested?.Invoke(true);
            if (openMods && !Lifetime.IsCancellationRequested && ReferenceEquals(game, Selected))
                Go(game.ManagedId == null ? Route.Mods : Route.Overview);
        }
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        var active = launch;
        if (active == null || active.IsCancellationRequested) return;
        // A client can enter a world without ever printing the known readiness markers.
        if (Data.ConfirmStop && ProcessActive && !await Confirm("停止游戏", "强制结束游戏可能丢失未保存的进度。建议使用游戏内菜单退出。")) return;
        if (active == launch) active.Cancel();
    }
}
