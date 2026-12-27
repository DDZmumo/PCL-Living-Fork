// Behavior source: LF Pages/PageSetup and Pages/PageOther; repository LICENCE.
// LF lineage f4aa0fae62c3ee8af24c81e61844c8fdd13c8983; upstream PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8.
// Existing LF policies are preserved; no new native/performance/MMC behavior.
using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualBasic.CompilerServices;
using PCLLF.Presentation.Controls;
using MeloongCore;

namespace PCLCS;
public sealed class LegacyAuxiliaryNavigationController
{
    private readonly LegacyAuxiliaryNavigationHost host;
    private readonly LegacyAuxiliaryNavigationView view;
    private readonly bool setup;
    private bool loaded, syncing;
    private LegacySetupPageHost Common => host.Common;

    private bool Read(string key) => Conversions.ToBoolean(Common.Read(key));
    public LegacyAuxiliaryNavigationController(LegacyAuxiliaryNavigationHost host, LegacyAuxiliaryNavigationView view, bool setup)
    {
        this.host = host;
        this.view = view;
        this.setup = setup;
    }

    // The schematic item is a command. Even when visible it cannot host a right-hand page.
    internal static int ResolveRoute(bool setup, int id, bool pack, bool force, Func<string, bool> read)
    {
        var options = setup ? LauncherVisibility.Setup : LauncherVisibility.More;
        if (setup && pack) {
            if (id == 3) return id;
            if (id is 4 or 7 or 8 or 9 || id == 2 && PackGuard.Locked(PackFeature.Personalization)) return 3;
        }
        if ((!setup && id == 3) || (!force && LauncherVisibility.Hidden(options, id, read)))
            return setup && pack ? 3 : LauncherVisibility.FirstVisible(options, key => !force && read(key), classic: true);
        return id;
    }

    public void InitializePageId() => host.SetPageId(Math.Max(0, Normalize(0)));

    public void RefreshSections(Panel menu)
    {
        bool force = host.HiddenForceShow(), pack = setup && host.ModpackEnabled();
        TextBlock? heading = null;
        bool any = false;
        MyListItemView? first = null, current = null;
        foreach (UIElement element in menu.Children)
        {
            if (element is TextBlock label) {
                heading = label;
                heading.Visibility = Visibility.Collapsed;
                continue;
            }
            if (element is not MyListItemView item) continue;
            if (item.Tag is not null) {
                int route = host.ParseTag(item.Tag);
                bool show = !setup && route == 3
                    ? force || !LauncherVisibility.Hidden(LauncherVisibility.More, route, Read)
                    : (!setup || route != 1 || host.LegacyLink()) && ResolveRoute(setup, route, pack, force, Read) == route;
                item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            if (item.Visibility != Visibility.Visible) continue;
            if (heading is not null) {
                heading.Margin = new Thickness(13, any ? 16 : 2, 5, 4);
                heading.Visibility = Visibility.Visible;
                heading = null;
            }
            any = true;
            if (item.Tag is null || item.Type != MyListItemView.CheckType.RadioBox) continue;
            first ??= item;
            if (host.ParseTag(item.Tag) == host.PageId()) current = item;
        }
        menu.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (first is null) return;
        // Let the user finish editing visibility in Personalization. Normalize again on re-entry.
        if (loaded && current is null && setup && host.PageId() == 2 &&
            (!pack || !PackGuard.Locked(PackFeature.Personalization))) return;
        var target = current ?? (pack ? view.System() : first);
        int id = host.ParseTag(target.Tag);
        if (loaded && current is null) PageChange(id);
        else host.SetPageId(id);
        if (target.Checked) return;
        syncing = true;
        try { target.SetChecked(true, false, false); }
        finally { syncing = false; }
    }

    // Select the page before the replacement HWND is shown. Its parent will mount both
    // panels at once, so the check event must not queue a second sub-page animation.
    public void SelectInitialPersonalization()
    {
        if (!setup || Normalize(2) != 2) throw new InvalidOperationException("Personalization is not available.");
        host.SetPageId(2);
        view.UI().SetChecked(true, false, false);
    }

    public void Loaded()
    {
        host.HiddenRefresh();
        loaded = true;
    }

    public void Unloaded() => loaded = false;
    public void PageCheck(FrameworkElement sender)
    {
        if (syncing || sender.Tag is null) return;
        int route = host.ParseTag(sender.Tag);
        if (loaded) PageChange(route);
        else {
            int id = Normalize(route);
            if (id >= 0) host.SetPageId(id);
        }
    }

    private int Normalize(int id)
    {
        if (setup)
        {
            id = host.NormalizeSetup(id);
            if (!host.LegacyLink() && id == 1)
                id = 0;
        }
        else
            id = LegacyAuxiliaryNavigationHost.NormalizeOther(id);
        return ResolveRoute(setup, id, setup && host.ModpackEnabled(), host.HiddenForceShow(), Read);
    }

    public MyPageRightView PageGet(int id = -1)
    {
        if (id == -1)
            id = host.PageId();
        id = Normalize(id);
        if (setup)
        {
            switch (id)
            {
                case 0:
                    return host.Launch.Get();
                case 2:
                    return host.UI.Get();
                case 1:
                    if (host.LegacyLink())
                        return host.Link.Get();
                    break;
                case 3:
                case 7:
                case 8:
                case 9:
                case 10:
                    return host.SystemSection?.Invoke(id) ?? host.LauncherSettingsPage();
                case 4:
                    return host.Update.Get();
                case 5:
                    return host.Personal.Get();
                case 6:
                    return host.JavaSettingsPage();
            }

            throw new Exception("未知的设置子页面种类：" + host.FormatNumber(id));
        }

        switch (id)
        {
            case 0:
                return host.Help.Get();
            case 1:
                return host.About.Get();
            case 2:
                return host.Test.Get();
            case 4 or 5 or 6 or 7:
                return host.OtherSection?.Invoke(id) ?? host.About.Get();
        }

        throw new Exception("未知的更多子页面种类：" + host.FormatNumber(id));
    }

    public void PageChange(int id, bool force = false)
    {
        id = Normalize(id);
        if (id < 0 || host.PageId() == id && (!setup || !force))
            return;
        Common.AddAnimationSuppression(1);
        try
        {
            PageChangeRun(PageGet(id));
            host.SetPageId(id);
        }
        catch (Exception error)
        {
            Logger.Error(error, $"切换分页面失败（ID {host.FormatEnum(id)}）");
        }
        finally
        {
            Common.AddAnimationSuppression(-1);
        }
    }

    public void PageChangeRun(MyPageRightView target) => PageChangeRun(host, target);
    public static void PageChangeRun(LegacyAuxiliaryNavigationHost host, MyPageRightView target)
    {
        ControlAnimations animations = ControlServices.Current.Animations;
        animations.Stop("FrmMain PageChangeRight");
        if (target.Parent is not null)
            target.SetValue(ContentPresenter.ContentProperty, null);
        host.SetTarget(target);
        ((MyPageRightView)host.MainRight().Child).PageOnExit();
        animations.Start(new[] { animations.Code(() =>
        {
            ((MyPageRightView)host.MainRight().Child).PageOnForceExit();
            host.MainRight().Child = host.Target();
            host.Target().Opacity = 0;
        }, 130), animations.Code(() =>
        {
            host.Target().Opacity = 1;
            host.Target().PageOnEnter();
        }, 30, true) }, "PageLeft PageChange");
    }

    private int Tag(object sender) => host.ParseTag(NewLateBinding.LateGet(sender, null, "Tag", Array.Empty<object>(), null, null, null)!);
    public void Reset(object sender)
    {
        int id = Tag(sender);
        switch (id)
        {
            case 0:
                if (Common.Message("是否要初始化 启动选项 页面的所有设置？该操作不可撤销。", "初始化确认", button2: "取消", warning: true) == 1)
                {
                    host.Launch.Reset(host.Launch.Get());
                    view.Launch().Checked = true;
                }

                break;
            case 2:
                if (Common.Message("是否要初始化 个性化 页面的所有设置？该操作不可撤销。\r\n（背景图片与音乐、主页等外部文件不会被删除）", "初始化确认", button2: "取消", warning: true) == 1)
                {
                    host.UI.Reset(host.UI.Get());
                    view.UI().Checked = true;
                }

                break;
            case 3:
            case 7:
            case 8:
            case 9:
                string section = id switch { 7 => "下载与资源", 8 => "备份与还原", 9 => "实验功能", _ => "通用" };
                if (Common.Message($"是否要初始化 {section} 页面的所有设置？该操作不可撤销。", "初始化确认", button2: "取消", warning: true) == 1)
                {
                    if (host.ResetSystemSection is { } reset) reset(id);
                    else host.System.Reset(host.System.Get());
                    if (id == 3) view.System().Checked = true;
                }

                break;
            case 1:
                if (host.LegacyLink() && Common.Message("是否要初始化 联机 页面的所有设置？该操作不可撤销。", "初始化确认", button2: "取消", warning: true) == 1)
                {
                    host.Link.Reset(host.Link.Get());
                    view.Link().Checked = true;
                }

                break;
        }
    }

    public void Refresh(object sender)
    {
        if (Tag(sender) == 0)
        {
            host.RefreshHelp();
            view.Help().Checked = true;
        }

        Common.Hint("正在刷新……", LegacySetupHint.Blue, false);
    }
}
