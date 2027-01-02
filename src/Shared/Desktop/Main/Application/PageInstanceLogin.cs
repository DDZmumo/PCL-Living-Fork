// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MeloongCore;
using PCLCS;
using PCLLF.Presentation.Launch;
using Instance = PCL.ModMinecraft.McInstance;
using Provider = PCL.ModLaunch.McLoginType;
#if PCLLF_CLASSIC
using Accounts = PCL.LaunchPageRuntime;
#else
using Accounts = PCL.LauncherSkinSessions;
#endif

namespace PCL;

/// <summary>Shared behavior with the native controls and palette of each shell.</summary>
public sealed partial class PageInstanceLogin :
#if PCLLF_CLASSIC
    MyPageRight
#else
    GlassWorkspacePage
#endif
{
    public const string Icon = "F1 M12,2 A5,5 0 1 1 12,12 A5,5 0 1 1 12,2 Z M12,4 A3,3 0 1 0 12,10 A3,3 0 1 0 12,4 Z M3,22 V20 Q3,14 12,14 Q21,14 21,20 V22 H19 V20 Q19,16 12,16 Q5,16 5,20 V22 Z";
    internal const string LockGlyph = "M7,10 V7 A5,5 0 0 1 17,7 V10 M6,10 H18 Q20,10 20,12 V20 Q20,22 18,22 H6 Q4,22 4,20 V12 Q4,10 6,10 Z M12,15 V17";
    private static readonly (Provider? Method, string Title, string Info)[] Methods = [
        (null, "保持默认", "跟随启动器的登录方式。"),
        (Provider.Ms, "正版登录", "选择或登录 Microsoft 账号。"),
        (Provider.Legacy, "离线登录", "使用最近选择的离线角色。"),
        (Provider.Auth, "外置登录", "选择皮肤站和游戏角色。")
    ];
    private readonly List<Action<bool>> _select = new();
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
#if PCLLF_CLASSIC
    private readonly MyListItem _switchAccount;
#endif
    private InstanceLogin _saved = InstanceLogin.Follow, _draft = InstanceLogin.Follow;
    internal Action<Provider> OpenAccounts { get; set; } = Navigate;
    private Instance? _owner;
    private (string Kind, LegacySkinRequest Skin)? _previewSkin;
    private object? _stamp;
    private bool _syncing;

    private static Instance? Editing =>
#if PCLLF_CLASSIC
        PageInstanceLeft.Instance;
#else
        LauncherInstanceContext.Instance;
#endif

    internal PageInstanceLogin()
    {
        var sections = new StackPanel { Margin = new Thickness(25, 16, 25, 12) };
        string heading = LauncherText.Get("登录方式");
#if PCLLF_CLASSIC
        var scroll = new MyScrollViewer { Content = sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Child = scroll;
        PanScroll = "PanInstanceLogin";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, scroll);
        var (card, rows) = ClassicAccountsPage.Card(heading, list: true);
        sections.Children.Add(card);
        _switchAccount = ClassicAccountsPage.Row("", "", () => ApplyChoice(shortcut: true));
        _switchAccount.Height = 54;
        _switchAccount.LogoScale = .78;
        AutomationProperties.SetAutomationId(_switchAccount, "Instance.Login.Account");
        rows.Children.Add(_switchAccount);
        var confirm = ClassicAccountsPage.Button(LauncherText.Get("确定"), Confirm, primary: true);
        _note.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2");
        PageEntering += Refresh;
        var choices = new StackPanel();
        rows.Children.Add(choices);
#else
        var scroll = GlassDialogControls.Scroll();
        scroll.Content = sections;
        Child = scroll;
        AttachScroll(scroll);
        var choices = BuildChoiceGrid(sections, heading);
        var rows = new StackPanel();
        var details = GlassSettingRows.Card(collapsible: false);
        details.Child = rows;
        sections.Children.Add(details);
        var confirm = GlassControls.Command(LauncherText.Get("确定"), Confirm, GlassControls.Tone.Primary);
        _note.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        string group = "InstanceLogin" + Guid.NewGuid().ToString("N");
#endif
        foreach (var mode in Methods) {
            string title = LauncherText.Get(mode.Title), detail = LauncherText.Get(mode.Info);
#if PCLLF_CLASSIC
            var row = new MyListItem { Title = title, Info = detail, Type = MyListItem.CheckType.RadioBox,
                Height = 52, IsScaleAnimationEnabled = true, ToolTip = detail };
            row.Check += (_, _) => Choose(mode.Method);
            _select.Add(chosen => row.SetChecked(chosen, false, false));
#else
            var row = ChoiceTile(group, title, detail, mode.Method);
            row.Checked += (_, _) => Choose(mode.Method);
            _select.Add(chosen => row.IsChecked = chosen);
#endif
            AutomationProperties.SetAutomationId(row, "Instance.Login." + (mode.Method?.ToString() ?? "Default"));
            AutomationProperties.SetName(row, title);
            choices.Children.Add(row);
        }
        var footer = new DockPanel { Margin = new Thickness(15, 9, 15, 10) };
        confirm.MinWidth = 100;
        DockPanel.SetDock(confirm, Dock.Right);
        AutomationProperties.SetAutomationId(confirm, "Instance.Login.Confirm");
        footer.Children.Add(confirm);
        _note.Margin = new Thickness(0, 0, 12, 0);
        _note.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        footer.Children.Add(_note);
        rows.Children.Add(footer);
        Loaded += (_, _) => { GlassSkinHead.AvatarChanged += UpdateAvatar; Refresh(); };
        // Closing the account overlay re-enables the page without reloading it.
        IsEnabledChanged += (_, _) => { if (IsLoaded && IsEnabled && _draft == _saved) Refresh(); };
        Unloaded += (_, _) => {
            GlassSkinHead.AvatarChanged -= UpdateAvatar;
            _previewSkin = null;
            _owner = null;
        };
    }

    private void Choose(Provider? method)
    {
        if (_syncing) return;
        _draft = method == _saved.Method ? _saved : new InstanceLogin(method);
        ShowDraft();
    }

    private void ShowDraft()
    {
        Preview(_draft, _owner?.Name);
        _note.Text = LauncherText.Get(_draft.Method switch {
            Provider.Ms => "确定后选择正版账号，可直接使用已登录的账号。",
            Provider.Legacy => "确定后前往离线账号页，选择或创建角色。",
            Provider.Auth => "确定后选择外置登录服务器，再选择角色。",
            _ => "确定后跟随启动器的登录方式，不再单独固定。"
        });
        if (_draft.Method != null && _owner != null && !IsSelected(_owner))
            _note.Text = LauncherText.Format("将先切换到实例「{0}」。", _owner.Name) + _note.Text;
    }

    // Preview the edited instance without selecting it or starting a skin or account request.
    private void Preview(InstanceLogin choice, string? name)
    {
        Provider method = choice.EffectiveMethod;
        var external = method == Provider.Auth ? GlassSkinSites.ForMethod(GlassSkinSites.Load(), choice) : null;
        string player = method switch {
            Provider.Auth => external?.Profile.Name ?? "",
            Provider.Ms => !string.IsNullOrEmpty(Settings.Get<string>("CacheMsV2OAuthRefresh")) ? Settings.Get<string>("CacheMsV2Name") ?? "" : "",
            _ => Accounts.Skins.OfflineAccountName()
        };
        string title = LauncherText.Get(method switch {
            Provider.Ms => "正版登录", Provider.Auth => "外置登录", _ => "离线登录"
        });
        string kind = method.ToString();
        ImageSource? avatar = null;
        _previewSkin = null;
        if (!string.IsNullOrWhiteSpace(player)) {
            var skin = external != null ? Accounts.SkinSiteRequest(external) : Accounts.Skins.Input(kind);
            // Offline requests encode the skin source in Name and a file or player in Id.
            if (method == Provider.Legacy || skin.Name == player) {
                _previewSkin = (kind, skin);
                avatar = Accounts.Avatar(kind, skin);
            }
        }
        else player = LauncherText.Get("未登录");
        string action = LauncherText.Get(method == Provider.Ms ? "选择账号" : "选择角色");
        string caption = string.IsNullOrWhiteSpace(external?.Site.Name) ? action : external.Site.Name;
        _switchAccount.ToolTip = player + "\n" + action;
        AutomationProperties.SetName(_switchAccount, action + " · " + player);
#if PCLLF_CLASSIC
        _switchAccount.Title = player;
        _switchAccount.Info = title + " · " + caption;
        _switchAccount.LogoImage = avatar;
        if (avatar == null) _switchAccount.Logo = Icon;
#else
        _scope.Text = LauncherText.Get(choice != _saved ? "待确定" : choice.Method == null ? "跟随默认" : "实例固定");
        _previewTitle.Text = title;
        _account.Show(player, caption, avatar);
        _profile.Text = name ?? "";
        _profile.ToolTip = _profile.Text;
#endif
        AutomationProperties.SetName(this, title + " · " + name + " · " + player);
    }

    private void UpdateAvatar(string kind, LegacySkinRequest skin, ImageSource image)
    {
        if (!Dispatcher.CheckAccess()) {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(() => UpdateAvatar(kind, skin, image));
            return;
        }
        if (!IsLoaded || _previewSkin != (kind, skin)) return;
#if PCLLF_CLASSIC
        _switchAccount.LogoImage = image;
#else
        _account.Show(_account.Player.Text, _account.Method.Text, image);
#endif
    }

    private static bool IsSelected(Instance owner) => ModMinecraft.McInstanceSelected is { } current &&
        PathUtils.IsSame(current.PathVersion, owner.PathVersion) && Equals(current.Config.ContextStamp, owner.Config.ContextStamp);

    private static void Navigate(Provider method)
    {
        if (ModMain.FrmMain == null) { InstanceLogin.Picking?.Cancel(); return; }
#if PCLLF_CLASSIC
        ClassicAccountsPage.OpenForInstance(ModMain.FrmMain, method);
#else
        ModMain.FrmMain.OpenInstanceAccounts(method);
#endif
    }

    private void Confirm() => ApplyChoice(shortcut: false);
    private void ApplyChoice(bool shortcut)
    {
        var choice = _draft;
        var instance = _owner;
        if (InstanceLogin.Picking != null) return;
        if (instance == null || !IsLoaded || !ReferenceEquals(instance, Editing) ||
            !Equals(_stamp, instance.Config.ContextStamp) || ModMinecraft.McInstanceLock.IsLocked(instance) ||
            LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive() ||
            GlassSkinSites.RoleSelectionPending || PackGuard.ProtectsSetting(InstanceLogin.Setting)) {
            Refresh();
            _note.Text = LauncherText.Get("当前无法更改登录方式，请等待任务结束后重试。");
            return;
        }
        try {
            // Account pickers act on the launch instance. Never open them for a different owner.
            if ((choice.Method != null || shortcut) && !IsSelected(instance) &&
                (!LauncherApplicationServices.Instances.Select(instance) || !IsSelected(instance))) {
                _note.Text = LauncherText.Get("暂时无法切换到此实例，请稍后再试。");
                return;
            }
            if (!ReferenceEquals(instance, Editing) || !Equals(_stamp, instance.Config.ContextStamp))
                throw new InvalidOperationException();
            if (choice.Method != null || shortcut) {
                var request = InstanceLogin.AccountChoice.Begin(choice, chooseServer: !shortcut);
                if (request == null) {
                    _note.Text = LauncherText.Get("当前无法更改登录方式，请等待任务结束后重试。");
                    return;
                }
                _draft = _saved;
                try { OpenAccounts(request.Method); }
                catch { request.Cancel(); throw; }
                if (!request.Current && IsLoaded) Refresh();
                return;
            }
            Settings.Set(InstanceLogin.Setting, choice.Value, instance);
            if (InstanceLogin.Read(instance) != choice) throw new InvalidOperationException();
            if (IsSelected(instance)) InstanceLogin.Selected(ModMinecraft.McInstanceSelected);
            Refresh();
        } catch (Exception error) {
            Logger.Warn(error, "无法保存实例登录方式", LogBehavior.None);
            Refresh();
            _note.Text = LauncherText.Get("登录方式未能保存，请重新打开实例设置。");
            return;
        }
        _note.Text = LauncherText.Get("已恢复默认登录方式。");
    }

    internal void Refresh()
    {
        if (_syncing) return;
        _syncing = true;
        try {
            _owner = Editing;
            _stamp = _owner?.Config.ContextStamp;
            IsEnabled = _owner != null && !PackGuard.ProtectsSetting(InstanceLogin.Setting);
            _draft = _saved = InstanceLogin.Read(_owner);
            int selected = Array.FindIndex(Methods, item => item.Method == _draft.Method);
            _select[selected](true);
            ShowDraft();
        } catch (Exception error) {
            _owner = null;
            IsEnabled = false;
            _note.Text = LauncherText.Get("无法读取实例登录方式，请重新打开实例设置。");
            Logger.Warn(error, "无法加载实例登录方式", LogBehavior.None);
        } finally { _syncing = false; }
    }
}
