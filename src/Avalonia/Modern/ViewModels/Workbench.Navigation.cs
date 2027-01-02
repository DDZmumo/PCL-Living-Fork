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
    [ObservableProperty] private bool processActive;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConfigure), nameof(GameDetail))]
    private bool launching;
    public bool CanConfigure => !Launching && Selected is { HasDataDirectory: true };
    [ObservableProperty] private bool living;
    [ObservableProperty] private bool revealHidden;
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
    public string AccountMethod => PCLCS.LauncherText.Get(EffectiveMethod switch
    {
        LoginMethod.Microsoft => "正版登录", LoginMethod.External => "外置登录", _ => "离线登录"
    });
    public bool NeedsDemoChoice => Account == null && PCLCS.Applications.OfflineLoginPolicy.RequiresDemoDecision(Data.HintBuy);
    public Func<Task<bool>> ConfirmDemo { get; set; } = () => Task.FromResult(false);
    public string GameName => Selected == null ? "选择游戏实例" :
        Selected.Id == Selected.Version ? "Minecraft " + Selected.Version : Selected.Id;
    public string GameDetail => Selected?.Problem ?? (Selected == null ? "从已有的游戏目录开始" :
        $"{Selected.Loader} · Java {Selected.Java}");
    public string LaunchLabel => PCLCS.LauncherText.Get(Scanning ? "正在加载" : Selected == null && NeedsBundle ? "准备整合包" : Selected == null && PCLCS.PackGuard.Locked(PCLCS.PackFeature.Create) ? "整合包设置" : Selected == null ? "下载游戏" : Selected.Problem == null ? "启动游戏" : "选择实例");
    public event Action? PageUpdated;
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);
    public PCLCS.Applications.MultiplayerSession Multiplayer => runtime.Multiplayer;
    public CancellationTokenSource Lifetime { get; } = new();
    public DevicePrompt? Prompt { get; set; }
    internal event Action<string, GlassToastKind>? ToastRequested;
    internal GlassToastKind ToastKind { get; private set; }

    public void Go(Route target)
    {
        target = VisibleDestination(target);
        if (target == Page) return;
        if (Page == Route.Login) CancelDeviceLogin?.Invoke();
        if (!ShellNavigation.IsAccount(target)) PickingAccount = null;
        // Opening the current operation's task view preserves its completion behavior.
        // Any other navigation abandons the originating form, even on a later return.
        if (target != Route.Tasks) InvalidateInstallFlow();
        Page = navigation.Visit(target);
        PageUpdated?.Invoke();
    }

    public void Redraw()
    {
        if (Page != Route.Tasks) InvalidateInstallFlow();
        PageUpdated?.Invoke();
    }
    public void PickGame(Instance game, bool settings)
    {
        if (!runtime.Select(game))
        {
            Notify(PCLCS.PackGuard.Locked(PCLCS.PackFeature.Switch) && Selected?.Folder != game.Folder ?
                PCLCS.PackGuard.Reason(PCLCS.PackFeature.Switch) : "实例正忙或已失效，请刷新后重新选择。");
            return;
        }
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
    [RelayCommand] void Logs() => GameLogRequested?.Invoke(true);
    [RelayCommand] void Tasks() => Go(Route.Tasks);
    [RelayCommand] void Expand()
    {
        if (PCLCS.PackGuard.Locked(PCLCS.PackFeature.Custom)) { Notify("整合包个性化设置为只读。"); return; }
        Expanded = !Expanded;
        Save();
    }
    [RelayCommand] void Theme()
    {
        if (PCLCS.PackGuard.Locked(PCLCS.PackFeature.Theme)) { Notify("整合包主题为只读。"); return; }
        Dark = !Dark;
        ApplyTheme();
        Save();
    }
    [RelayCommand] public void Back()
    {
        if (!IsHome) Go(navigation.Previous);
    }

    partial void OnCheckModsChanged(bool value) { Data.CheckMods = value; if (!importingSettings) Save(); }
    partial void OnAutoFillChanged(bool value) { Data.AutoFill = value; if (!importingSettings) Save(); }
    partial void OnShowLogChanged(bool value) { Data.ShowLog = value; if (!importingSettings) Save(); }

    public void Notify(string text) => Notify(text, GlassToastKind.Info);

    public void Notify(string text, GlassToastKind kind)
    {
        if (string.IsNullOrEmpty(text) || Lifetime.IsCancellationRequested) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Notify(text, kind));
            return;
        }
        Toast = text;
        ToastKind = kind;
        ToastVisible = true;
        // Repeated messages must renew their own lifetime even if neither property changed.
        ToastRequested?.Invoke(text, kind);
    }

    public void UseProfile(Profile profile, bool stay = false)
    {
        if (Running) { Notify("游戏运行期间不能切换账号。"); return; }
        if (PickerMethod is not (LoginMethod.Follow or LoginMethod.Offline))
        {
            Notify("此实例已固定登录方式。请在实例设置的「登录方式」中更改。");
            return;
        }
        SelectIdentity(profile, null, null);
        if (!stay) Home();
    }

    private long installFlow;
    public void InvalidateInstallFlow() => installFlow++;
    public Func<bool> CaptureSelection() => runtime.CaptureSelection();

    public Func<Task> AfterInstall(string root, string id)
    {
        var unchanged = runtime.CaptureSelection();
        var origin = Page;
        var flow = ++installFlow;
        bool InFlow() => flow == installFlow && (Page == origin || Page == Route.Tasks);
        return async () =>
        {
            if (Root != root || Lifetime.IsCancellationRequested) return;
            bool select = false;
            bool published = await RefreshCatalogAsync(id, () => select = unchanged() && InFlow());
            if (published && select && InFlow() && Root == root && Selected?.Id == id) Home();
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
            using var stream = Account?.OpenSkin() ?? External?.OpenSkin();
            if (stream != null)
            {
                try
                {
                    skin = new Bitmap(stream);
                    int unit = skin.PixelSize.Width / 8;
                    Avatar = new CroppedBitmap(skin, new PixelRect(unit, unit, unit, unit));
                    HasAvatar = true;
                }
                catch (Exception e) { Notify("头像读取失败 · " + e.Message); }
            }
            if (EffectiveMethod == LoginMethod.Offline && Application.Current?.Resources["Face"] is CroppedBitmap fallback)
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

    public void Shutdown()
    {
        // Disconnect cancellation only once the window has really closed.
        // A vetoed close keeps the ordinary Stop action available.
        // Closing already checked the session. Do not start killing a ready game
        // just because another operation completed between Closing and Closed.
        if (requestedExitWithGame && ProcessActive && !Launching) stopOnShutdown.Dispose();
        Lifetime.Cancel();
        _ = Multiplayer.ShutdownAsync(Running);
        skin?.Dispose();
    }
}
