// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench
{
    public WorkspaceData Data { get; }
    private readonly ShellNavigation navigation = new();
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHome), nameof(RailOffset), nameof(ShowTaskButton))]
    private Route page;
    [ObservableProperty] private bool optionsOpen;
    [ObservableProperty] private string toast = "";
    [ObservableProperty] private bool toastVisible;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowTaskButton))] private bool working;
    public bool ShowTaskButton => Working && Page != Route.Tasks;
    [ObservableProperty] private string jobTitle = "";
    [ObservableProperty] private string jobDetail = "";
    [ObservableProperty] private double percent;
    [ObservableProperty] private bool indeterminate = true;
    [ObservableProperty] private bool processActive;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConfigure), nameof(GameDetail))]
    private bool launching;
    public bool CanConfigure => !Launching && Selected is { HasDataDirectory: true };
    [ObservableProperty] private bool living;
    [ObservableProperty] private bool revealHidden;
    [ObservableProperty] private bool logVisible;
    [ObservableProperty] private bool checkMods;
    [ObservableProperty] private bool autoFill;
    [ObservableProperty] private bool showLog;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AccountMethod), nameof(CanResume))]
    private MicrosoftSession? account;
    [ObservableProperty] private CroppedBitmap? avatar;
    [ObservableProperty] private bool hasAvatar;
    [ObservableProperty] private string? backgroundPath;
    [ObservableProperty] private double panelOpacity;
    public string BuildLabel { get; } = $"构建于 {File.GetLastWriteTime(typeof(Workbench).Assembly.Location):yyyy.MM.dd HH:mm:ss}";
    public bool IsHome => Page == Route.Home;
    public Route DetailOrigin { get; private set; }
    public Favorite? Detail { get; private set; }
    public Group CurrentGroup => Group.For(Page == Route.Detail ? DetailOrigin : Page);
    public double RailOffset => Page == Route.Home ? 0 : CurrentGroup.Row * 52;
    public string AccountMethod => PCLCS.LauncherText.Get(Account == null ? "离线登录" : "正版登录");
    public bool NeedsDemoChoice => Account == null && PCLCS.Applications.OfflineLoginPolicy.RequiresDemoDecision(Data.HintBuy);
    public Func<Task<bool>> ConfirmDemo { get; set; } = () => Task.FromResult(false);
    public string GameName => Selected == null ? "选择游戏实例" :
        Selected.Id == Selected.Version ? "Minecraft " + Selected.Version : Selected.Id;
    public string GameDetail => Selected?.Problem ?? (Selected == null ? "从已有的游戏目录开始" :
        $"{Selected.Loader} · Java {Selected.Java}");
    public string LaunchLabel => PCLCS.LauncherText.Get(Scanning ? "正在加载" : Selected == null ? "下载游戏" : Selected.Problem == null ? "启动游戏" : "选择实例");
    public event Action? PageUpdated;
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);
    public TerracottaConnection? Connection { get; set; }
    public CancellationTokenSource Lifetime { get; } = new();
    public DevicePrompt? Prompt { get; set; }
    public List<string> Jobs { get; } = [];
    private DesktopJob? job;
    private DesktopJob? lastFailure;
    private Func<Task>? retry;
    private int toastId;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanResume), nameof(RecentLabel))]
    private string? recentWorld;
    public bool CanResume => !Running && RecentWorld != null && Account != null;
    public string RecentLabel => $"继续 · {RecentWorld}";
    [RelayCommand] Task ResumeAsync() => CanResume ? StartAsync(RecentWorld) : Task.CompletedTask;

    public void UpdateRecent()
    {
        RecentWorld = null;
        if (Selected is not {Problem: null} game || game.Version.StartsWith("1.19")) return;
        try
        {
            var last = LibraryFiles.Items(LibraryFiles.DataFolder(game, "saves"))
                .Where(p => File.Exists(Path.Combine(p, "level.dat")))
                .MaxBy(p => File.GetLastWriteTimeUtc(Path.Combine(p, "level.dat")));
            if (last != null) RecentWorld = Path.GetFileName(last);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Go(Route target)
    {
        LogVisible = false;
        if (target == Page) return;
        Page = navigation.Visit(target);
        PageUpdated?.Invoke();
    }

    public void Redraw() => PageUpdated?.Invoke();
    public void PickGame(Instance game, bool settings)
    {
        if (!runtime.Select(game)) { Notify("实例正忙或已失效，请稍后重新选择。"); return; }
        CatalogChanged();
        Save();
        if (settings) Go(Route.Overview);
        else if (navigation.Previous is Route.Detail or Route.Install or Route.Link or Route.Join) Back();
        else Home();
    }

    public void OpenDetail(Favorite project)
    {
        DetailOrigin = Page;
        Detail = project;
        Go(Route.Detail);
    }

    public void OpenGroup(int row) => Go(navigation.ForRail(row));

    [RelayCommand] public void Home() => Go(Route.Home);
    [RelayCommand] void Download() => OpenGroup(1);
    [RelayCommand] void Favorites() => OpenGroup(2);
    [RelayCommand] void Link() => OpenGroup(3);
    [RelayCommand] void Settings() => OpenGroup(4);
    [RelayCommand] void More() => OpenGroup(5);
    [RelayCommand] void Instances() => Go(Route.Instances);
    [RelayCommand] void GameSettings() { if (CanConfigure) Go(Route.Overview); }
    [RelayCommand] void Accounts()
    {
        if (!IsHome && CurrentGroup.Pages[0].Page == Route.Accounts) Back();
        else Go(Route.Accounts);
    }
    [RelayCommand] void Options() => OptionsOpen = !OptionsOpen;
    [RelayCommand] void Logs() => GameLogRequested?.Invoke();
    [RelayCommand] void Tasks() => Go(Route.Tasks);
    [RelayCommand] void Expand() { Expanded = !Expanded; Save(); }
    [RelayCommand] void Theme() { Dark = !Dark; ApplyTheme(); Save(); }
    [RelayCommand] public void Back()
    {
        if (LogVisible) LogVisible = false;
        else if (!IsHome) Go(navigation.Previous);
    }
    [RelayCommand] void HideLog() => LogVisible = false;
    [RelayCommand] void CancelTask() => job?.Cancel();
    public Task Retry() => retry?.Invoke() ?? Task.CompletedTask;

    partial void OnCheckModsChanged(bool value) { Data.CheckMods = value; Save(); }
    partial void OnAutoFillChanged(bool value) { Data.AutoFill = value; Save(); }
    partial void OnShowLogChanged(bool value) { Data.ShowLog = value; Save(); }

    public async void Notify(string text)
    {
        int id = ++toastId;
        Toast = text;
        ToastVisible = true;
        await Task.Delay(4200);
        if (id == toastId) ToastVisible = false;
    }

    public void UseProfile(Profile profile, bool stay = false)
    {
        if (Running) { Notify("游戏运行期间不能切换账号。"); return; }
        Account = null;
        if (Selected != null) Data.For(Selected).Profile = null;
        Data.ProfileName = Player = profile.Name;
        LoadAvatar(profile.Skin);
        Save();
        if (stay) Redraw(); else Home();
    }

    public Func<Task> AfterInstall(string root, string id)
    {
        var unchanged = runtime.CaptureSelection();
        var origin = Page;
        bool InFlow() => Page == origin || Page == Route.Tasks;
        return async () =>
        {
            if (Root != root) return;
            bool select = false;
            await RefreshCatalogAsync(id, () => select = unchanged() && InFlow());
            if (select && InFlow() && Root == root && Selected?.Id == id) Home();
        };
    }

    private Bitmap? skin;
    public void LoadAvatar(string? path)
    {
        HasAvatar = false;
        Avatar = null;
        skin?.Dispose();
        skin = null;
        if (path == null)
        {
            using var stream = Account?.OpenSkin();
            if (stream != null)
            {
                try
                {
                    skin = new Bitmap(stream);
                    Avatar = new CroppedBitmap(skin, new PixelRect(8, 8, 8, 8));
                    HasAvatar = true;
                }
                catch (Exception e) { Notify("头像读取失败 · " + e.Message); }
            }
            if (Account == null && Application.Current?.Resources["Face"] is CroppedBitmap fallback)
            {
                Avatar = fallback;
                HasAvatar = true;
            }
            return;
        }
        try
        {
            var bitmap = new Bitmap(path);
            var unit = bitmap.PixelSize.Width / 8;
            skin = bitmap;
            Avatar = new CroppedBitmap(bitmap, new PixelRect(unit, unit, unit, unit));
            HasAvatar = true;
        }
        catch (Exception e) { Notify("头像读取失败 · " + e.Message); }
    }

    public async Task Job(string title, Func<IProgress<Transfer>, CancellationToken, Task> work,
        Func<Task>? complete = null, bool retryable = true, JobAccess? access = null)
    {
        if (Working) { Notify("请先等待当前任务结束。"); return; }
        lastFailure?.DismissFailure();
        lastFailure = null;
        var current = job = runtime.CreateJob(title);
        JobTitle = title;
        JobDetail = "准备中…";
        Indeterminate = true;
        Percent = 0;
        Working = true;
        retry = null;
        if (Page == Route.Tasks) Redraw();
        var progress = new Progress<Transfer>(p => {
            if (job != current) return;
            Indeterminate = p.Total == 0;
            Percent = p.Total == 0 ? 0 : 100d * p.Done / p.Total;
            JobDetail = p.Total == 0 ? p.Label : $"{p.Done} / {p.Total}   {p.Label}";
        });
        try
        {
            await current.RunAsync(work, progress, Lifetime.Token, access);
            if (complete != null) await complete();
            JobDetail = "已完成";
            Percent = 100;
        }
        catch (OperationCanceledException) when (current.CancellationRequested) { JobDetail = "已取消"; }
        catch (Exception e)
        {
            JobDetail = "失败 · " + e.GetBaseException().Message;
            lastFailure = current;
            if (retryable) retry = () => Running ? Task.FromException(new IOException("请先退出游戏。")) : Job(title, work, complete, access: access);
        }
        finally
        {
            job = null;
            Working = false;
            Indeterminate = false;
            var result = title + " · " + JobDetail;
            Jobs.Insert(0, $"{DateTime.Now:HH:mm}  {result}");
            if (Jobs.Count > 40) Jobs.RemoveAt(Jobs.Count - 1);
            Append(result);
            Notify(result);
            if (Page is Route.Tasks or Route.Login or Route.Component) Redraw();
        }
    }

    public bool CanRetry => retry != null;
    public void Shutdown()
    {
        Lifetime.Cancel();
        if (Connection is { } active) _ = active.StopAsync();
        skin?.Dispose();
    }
}
