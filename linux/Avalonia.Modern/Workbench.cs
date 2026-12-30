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
    public event Action? GameLogRequested;
    private readonly PCLCS.Applications.LauncherSession session;
    private readonly IInstanceService instances;
    private readonly IJavaDiscoveryService discovery;
    private readonly IGameLaunchService launcher;
    private readonly IDesktopService desktop;
    private readonly Queue<string> lines = new();
    private CancellationTokenSource? launch;

    [ObservableProperty] private string root;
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
    public string LaunchPercent => LaunchLevel.ToString("0%");
    [ObservableProperty] private string status = "正在检查本机环境…";
    [ObservableProperty] private string log = "";
    [ObservableProperty] private IReadOnlyList<Instance> versions = [];
    [ObservableProperty] private IReadOnlyList<JavaRuntime> runtimes = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConfigure), nameof(GameName), nameof(GameDetail), nameof(LaunchLabel))]
    private Instance? selected;
    [ObservableProperty] private JavaRuntime? selectedJava;

    public Workbench(PCLCS.Applications.LauncherSession session, IInstanceService instances, IJavaDiscoveryService discovery, IGameLaunchService launcher,
        IDesktopService desktop, Preferences settings, WorkspaceData data)
    {
        Data = data;
        this.session = session;
        this.instances = instances;
        this.discovery = discovery;
        this.launcher = launcher;
        this.desktop = desktop;
        root = settings.GameRoot;
        javaPath = settings.JavaPath;
        dark = settings.Dark;
        if (!string.IsNullOrWhiteSpace(settings.Player)) Player = settings.Player;
        checkMods = Data.CheckMods;
        autoFill = Data.AutoFill;
        showLog = Data.ShowLog;
        expanded = Data.Expanded;
        panelOpacity = Math.Clamp(Data.Opacity, 0.35, 1);
        backgroundPath = File.Exists(Data.Wallpaper) ? Data.Wallpaper : null;
        if (Data.Profiles.Count == 0) Data.Profiles.Add(new(Player));
        Player = Data.Profiles.FirstOrDefault(p => p.Name == Data.ProfileName)?.Name ?? Data.Profiles[0].Name;
        LoadAvatar(Data.Profiles.FirstOrDefault(p => p.Name == Player)?.Skin);
        ApplyTheme();
    }

    void ApplyTheme() => Application.Current!.RequestedThemeVariant = Dark ? ThemeVariant.Dark : ThemeVariant.Light;
    public void Save()
    {
        try
        {
            Data.ProfileName ??= Player;
            Data.Expanded = Expanded;
            if (Selected is { } current) Data.Selections[current.Root] = current.Id;
            Data.Save();
            new Preferences(Root, JavaPath, Dark, Data.ProfileName ?? "Steve").Save();
        }
        catch (Exception e) { Report("设置未保存 · " + e.Message); }
    }

    void Report(string message, bool showOnHome = true)
    {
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
        await RefreshAsync();
        await DetectAsync();
    }

    partial void OnSelectedJavaChanged(JavaRuntime? value)
    {
        if (value == null) return;
        JavaPath = value.Path;
    }

    partial void OnSelectedChanged(Instance? value)
    {
        if (value != null && Data.JavaPriority is { Count: > 0 } && Runtimes.FirstOrDefault(j => j.Supports(value.Java)) is { } preferred)
            SelectedJava = preferred;
        ApplyGamePreferences();
        UpdateRecent();
        if (Page == Route.Instances && !Scanning && !Running && value != null)
            Report(value.Problem ?? $"已选择 {value.Id}。", value.Problem != null);
    }
    public void ApplyGamePreferences()
    {
        var options = Selected == null ? null : Data.For(Selected);
        BackgroundPath = File.Exists(options?.Wallpaper) ? options.Wallpaper : File.Exists(Data.Wallpaper) ? Data.Wallpaper : null;
        if (Account != null) return;
        var profile = Data.Profiles.FirstOrDefault(p => p.Name == options?.Profile) ??
                      Data.Profiles.FirstOrDefault(p => p.Name == Data.ProfileName) ?? Data.Profiles[0];
        Player = profile.Name;
        LoadAvatar(profile.Skin);
    }

    partial void OnRootChanged(string value)
    {
        Selected = null;
        Versions = [];
    }

    [RelayCommand]
    public async Task BrowseAsync()
    {
        try
        {
            if (await desktop.PickFolderAsync() is not { } path) return;
            Root = path;
            await RefreshAsync();
        }
        catch (Exception e) { Report("请手动输入目录 · " + e.Message); }
    }

    [RelayCommand]
    void OpenFolder()
    {
        try { desktop.OpenFolder(Root); }
        catch (Exception e) { Report(e.Message); }
    }

    private int scanRevision;
    private CancellationTokenSource? scanningRoot;
    [RelayCommand]
    public async Task RefreshAsync()
    {
        var folder = Root;
        var request = ++scanRevision;
        scanningRoot?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        scanningRoot = scan;
        Scanning = true;
        try
        {
            var result = await Task.Run(() => instances.Scan(folder, scan.Token), scan.Token);
            scan.Token.ThrowIfCancellationRequested();
            if (Root != folder || request != scanRevision) return;
            var last = Selected?.Id ?? Data.Selections.GetValueOrDefault(folder);
            Versions = result;
            if (!Data.Folders.Contains(folder)) Data.Folders.Add(folder);
            Selected = InstanceService.InitialSelection(result, last);
            Report(Selected?.Problem ?? (Selected == null ? "未找到实例，请检查游戏目录。" : "已识别游戏实例。"), Selected?.Problem != null);
            Save();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (request != scanRevision || Root != folder) return;
            Versions = [];
            Selected = null;
            Report(e.Message);
        }
        finally
        {
            if (request == scanRevision)
            {
                scanningRoot = null;
                Scanning = false;
                if (!Lifetime.IsCancellationRequested && Page == Route.Instances) Redraw();
            }
        }
    }

    public void PrioritizeJava(IReadOnlyList<JavaRuntime> ordered)
    {
        Runtimes = ordered.ToArray();
        Data.JavaPriority = Runtimes.Select(j => j.Path).ToList();
        SelectedJava = Runtimes.FirstOrDefault(j => j.Supports(Selected?.Java ?? 17));
        if (SelectedJava == null) JavaPath = "";
        Save();
    }

    [RelayCommand]
    public async Task DetectAsync()
    {
        try
        {
            var detected = await Task.Run(() => discovery.DiscoverAsync(Lifetime.Token));
            Data.JavaPriority ??= [];
            Runtimes = detected.OrderBy(j => Data.JavaPriority.IndexOf(j.Path) is var rank && rank >= 0 ? rank : int.MaxValue).ToArray();
            SelectedJava = Runtimes.FirstOrDefault(j => j.Path == JavaPath) ??
                (JavaPath.Length == 0 ? Runtimes.FirstOrDefault(j => j.Supports(Selected?.Java ?? 17)) : null);
            if (JavaPath.Length == 0) Report($"需要 Java {Selected?.Java ?? 17} {DesktopTarget.Current.JavaArch}，请在 Java 设置中指定。");
            else if (SelectedJava?.Supports(Selected?.Java ?? 17) == false) Report($"当前 Java 不兼容，请选择 Java {Selected?.Java ?? 17} {DesktopTarget.Current.JavaArch}。");
            else if (Selected is { Problem: null } && SelectedJava != null) Report("就绪 · 仅限单人试玩", false);
        }
        catch (Exception e) { Report(e.Message); }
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
        try
        {
            var path = JavaPath;
            var java = await discovery.ProbeAsync(path, CancellationToken.None);
            if (path != JavaPath) return;
            if (!java.Supports(Selected?.Java ?? 17)) { Report($"检测到 Java {java.Major} {java.Arch}，需要 Java {Selected?.Java ?? 17} {DesktopTarget.Current.JavaArch}。"); return; }
            Report($"Java {java.Major} {DesktopTarget.Current.JavaArch} 验证通过。", false);
            Save();
        }
        catch (Exception e) { Report(e.Message); }
    }

    [RelayCommand] Task PlayAsync() => StartAsync();

    public async Task StartAsync(string? world = null, string? server = null)
    {
        if (Running || Working) { Notify("请等待当前任务结束。"); return; }
        if (Scanning) return;
        if (Selected == null) { Go(Route.Install); return; }
        if (Selected is not { Problem: null } game) { Instances(); return; }
        var local = Data.For(game);
        var path = string.IsNullOrWhiteSpace(local.Java) ? JavaPath : local.Java;
        if (string.IsNullOrWhiteSpace(path)) { Go(Route.Java); return; }
        var playerName = Player;
        var (width, height) = Data.WindowMode switch
        {
            2 => LauncherSize(), 3 => (Data.WindowWidth, Data.WindowHeight), _ => (0, 0)
        };
        int memory = local.Memory != 0 ? local.Memory : !Data.AutomaticMemory ? Data.Memory :
            (int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (2 * 1024 * 1024), 768, 8192);
        var visibility = Data.Visibility ?? (Data.Minimize ? 3 : 4);
        var options = new LaunchOptions(memory, local.Fullscreen ?? Data.Fullscreen, Account, world, server,
            Data.Information, Data.WindowTitle, Data.Priority, width, height,
            Data.Profiles.FirstOrDefault(p => p.Name == playerName)?.Uuid, CheckMods, AutoFill);
        Living = false;
        Home();
        LaunchStep = 0;
        Running = Launching = true;
        if (ShowLog) GameLogRequested?.Invoke();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        launch = stop;
        lines.Clear();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Report("准备启动…");
        void Ready()
        {
            if (!Launching || launch != stop || stop.IsCancellationRequested) return;
            LaunchStep = 5;
            Launching = false;
            Status = "游戏运行中";
            if (!ShowLog && !LogVisible && visibility != 4) VisibilityRequested?.Invoke(true, visibility);
        }
        async Task AwaitUnrecognizedClient()
        {
            // Clients with custom logging may never emit an atlas line.
            await Task.Delay(TimeSpan.FromSeconds(60));
            Ready();
        }
        Save();
        try
        {
            Directory.CreateDirectory(DesktopPaths.Logs);
            using var writer = new StreamWriter(Path.Combine(DesktopPaths.Logs, "latest.log"), false) { AutoFlush = true };
            var stages = new Progress<LaunchProgress>(update => {
                if (launch != stop || !Launching || stop.IsCancellationRequested) return;
                switch (update.Phase)
                {
                    case LaunchPhase.Dependencies when LaunchStep == 0:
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
                        Ready();
                        break;
                }
            });
            var progress = new Progress<string>(line => {
                if (launch != stop) return;
                if (!line.Contains("<log4j:Event") && !line.Contains("</log4j:Event>"))
                    Append(line.Trim().Replace("<log4j:Message><![CDATA[", "").Replace("]]></log4j:Message>", ""));
                try { writer.WriteLine(line); }
                catch (IOException e) { Status = e.Message; }
            });
            var code = await launcher.RunAsync(game, path, playerName, progress, stop.Token, options, stages);
            Report(code == 0 ? "游戏已退出。" : $"游戏异常退出（{code}），请查看日志。", code != 0);
            if (code != 0) LogVisible = true;
        }
        catch (OperationCanceledException) { Report("已停止游戏。", false); Notify(Launching ? "已取消启动。" : "已停止游戏。"); }
        catch (Exception e) { Report(e.Message); LogVisible = true; }
        finally
        {
            bool restore = ProcessActive && visibility is 1 or 2;
            Running = Launching = ProcessActive = false; launch = null; UpdateRecent();
            if (restore) VisibilityRequested?.Invoke(false, LogVisible ? 2 : visibility);
        }
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        var active = launch;
        if (active == null) return;
        if (Data.ConfirmStop && !Launching && ProcessActive && !await Confirm("停止游戏", "强制结束游戏可能丢失未保存的进度。建议使用游戏内菜单退出。")) return;
        if (active == launch) active.Cancel();
    }
}
