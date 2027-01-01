using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench : ObservableObject
{
    // Only the opt-in Windows comparison host supplies legacy workbenches.
    public Action<PCLCS.Applications.ShellKind>? OpenWindowsShell { get; set; }
    internal bool CanLeaveWorkbench => !Running && !Working && !Scanning && !runtime.HasActiveWork &&
        CancelDeviceLogin == null && JobQueue.Current == null &&
        runtime.Multiplayer.ReadSnapshot().CanChangeComponent && !Lifetime.IsCancellationRequested;
    public Func<(int Width, int Height)> LauncherSize { get; set; } = () => (1080, 660);
    public event Action<bool, int>? VisibilityRequested;
    public event Action? GameLogRequested;
    private readonly DesktopRuntime runtime;
    internal PCLCS.ILogExportBackend? Diagnostics => runtime.Logs?.Export;
    private readonly IDesktopService desktop;
    private readonly Queue<string> lines = new();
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
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LaunchLevel), nameof(LaunchPercent))]
    private int launchStep;
    public double LaunchLevel => LaunchStep / 5d;
    public string LaunchPercent => LaunchLevel.ToString("0.00%", System.Globalization.CultureInfo.InvariantCulture);
    [ObservableProperty] private string status = "正在检查本机环境…";
    [ObservableProperty] private string log = "";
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
        Status = message;
        ShowMessage = showOnHome;
        Append(message);
    }

    void Append(string message)
    {
        lines.Enqueue(message.Length > 1500 ? message[..1500] : message);
        while (lines.Count > 180) lines.Dequeue();
        Log = string.Join(Environment.NewLine, lines);
    }

    public async Task InitializeAsync()
    {
        await ImportWpfAsync(null, true, Lifetime.Token);
        if (Lifetime.IsCancellationRequested) return;
        await RefreshAsync();
        if (Lifetime.IsCancellationRequested) return;
        await DetectAsync();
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
        SelectedJava = JavaDiscovery.SelectCompatible(Runtimes, preservePath ? JavaPath : null, major);
        JavaPath = SelectedJava?.Path ?? "";
    }

    [RelayCommand]
    public async Task DetectAsync()
    {
        var revision = ++javaRevision;
        javaScan?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        javaScan = scan;
        JavaScanning = true;
        try
        {
            var found = await runtime.DiscoverJavaAsync(scan.Token, JavaPath);
            if (revision != javaRevision || scan.IsCancellationRequested) return;
            Runtimes = found;
            ResolveJava(Selected?.Java ?? 17);
            if (JavaPath.Length == 0) Report($"需要 Java {Selected?.Java ?? 17} {DesktopTarget.Current.JavaArch}，请在 Java 设置中指定。");
            else if (Selected is { Problem: null } && SelectedJava != null) Report("就绪 · " + AccountMethod, false);
        }
        catch (Exception) when (revision != javaRevision || scan.IsCancellationRequested) { }
        catch (Exception e) { Report(e.Message); }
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
        if (string.IsNullOrWhiteSpace(runtime.JavaPath(JavaPath, Runtimes)))
        {
            Go(Data.For(Selected).EffectiveJavaMode == 0 ? Route.Java : Route.GameJava);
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
        Living = false;
        Home();
        LaunchStep = 0;
        Running = Launching = true;
        if (ShowLog) GameLogRequested?.Invoke();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        launch = stop;
        lines.Clear();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        bool hiddenForGame = false;
        Report("准备启动…");
        void Ready()
        {
            if (!Launching || launch != stop || stop.IsCancellationRequested) return;
            LaunchStep = 5;
            Launching = false;
            Status = "游戏运行中";
            if (!ShowLog && !LogVisible && visibility != 4)
            {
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
                Status = "游戏进程已启动，尚未确认就绪。";
        }
        Save();
        try
        {
            var stages = new Progress<LaunchProgress>(update => {
                if (launch != stop || !Launching || stop.IsCancellationRequested) return;
                switch (update.Phase)
                {
                    case LaunchPhase.Dependencies when LaunchStep <= 1:
                        Status = update.Transfer is { } p ? $"补全依赖 · {p.Done}/{p.Total}" : "检查模组依赖…";
                        break;
                    case LaunchPhase.Checking:
                        LaunchStep = 1;
                        Status = "检查 Java 和游戏文件…";
                        break;
                    case LaunchPhase.Created:
                        if (Data.Timing) Append($"创建游戏进程用时 {timer.Elapsed.TotalSeconds:F2} 秒");
                        ProcessActive = true;
                        LaunchStep = 2;
                        Status = "正在启动游戏…";
                        _ = AwaitUnrecognizedClient();
                        break;
                    case LaunchPhase.Window when LaunchStep < 3:
                        LaunchStep = 3;
                        Status = "正在初始化游戏窗口…";
                        break;
                    case LaunchPhase.Resources:
                        LaunchStep = 4;
                        Status = "正在加载游戏资源…";
                        break;
                    case LaunchPhase.Ready:
                        readyTimeout.Cancel();
                        Ready();
                        break;
                }
            });
            var progress = new Progress<string>(line => {
                if (launch != stop) return;
                if (!line.Contains("<log4j:Event") && !line.Contains("</log4j:Event>"))
                    Append(line.Trim().Replace("<log4j:Message><![CDATA[", "").Replace("]]></log4j:Message>", ""));
            });
            var code = await runtime.LaunchAsync(JavaPath, Player, Account, world, server, LauncherSize(),
                progress, stages, stop.Token, access, External, javaCandidates: Runtimes);
            Report(code == 0 ? "游戏已退出。" : $"游戏异常退出（{code}），请查看日志。", code != 0);
            if (code != 0) LogVisible = true;
        }
        catch (OperationCanceledException) { Report("已停止游戏。", false); Notify(Launching ? "已取消启动。" : "已停止游戏。"); }
        catch (Exception e) { Report(e.Message); LogVisible = true; }
        finally
        {
            readyTimeout.Cancel();
            Running = Launching = ProcessActive = false; launch = null; UpdateRecent();
            if (hiddenForGame) VisibilityRequested?.Invoke(false, LogVisible ? 2 : visibility);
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
