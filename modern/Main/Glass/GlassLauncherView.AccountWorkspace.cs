// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    private readonly SpringMotion _accountMotion;
    private bool _accountOpen;

    private const double SidebarFlipTravel = 56;
    private bool _workspaceOpen;
    private readonly TranslateTransform _secondaryShift = new();
    private SpringMotion _workspaceMotion;

    /// <summary>The signed-in account's display name, as shown on the rail avatar.</summary>
    public string AccountNameLabel => _state.AccountName ?? string.Empty;
    /// <summary>The signed-in account's avatar image, as shown on the rail.</summary>
    public ImageSource AccountAvatarSource => AccountAvatarImage.Source;

    /// <summary>True while the account workspace is shown over the secondary panel and main column.</summary>
    public bool IsAccountWorkspaceOpen => _workspaceOpen;
    internal event Action AccountWorkspaceClosed;

    private void ApplyAccountState(GlassLauncherViewState state, bool identityChanged, bool avatarChanged, bool launchChanged)
    {
        string accountName = string.IsNullOrWhiteSpace(state.AccountName) ? "未登录" : state.AccountName;
        string method = state.AccountMethod ?? string.Empty;
        if (identityChanged)
        {
            BeginAccountCardShuffle();
            ShowAccountLabel(accountName, method);
            RefreshAccountCardPicture(accountName, state.AccountPictureKey, state.AccountUuid);
            AccountMethodLock.Visibility = state.AccountMethodLocked ? Visibility.Visible : Visibility.Collapsed;
            AccountButton.ToolTip = accountName + (method.Length == 0 ? "" : "\n" + method) +
                (state.AccountMethodLocked ? "\n" + LauncherText.Get("登录方式已固定，可切换同一方式下的账号或角色。") : "");
            AutomationProperties.SetName(AccountButton, LauncherText.Get("当前账户：") + accountName + (method.Length == 0 ? "" : "，" + method));
        }
        if (avatarChanged)
        {
            AccountAvatarImage.Source = state.AccountAvatar;
            AccountFallbackGlyph.Visibility = state.AccountAvatar is null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (avatarChanged || launchChanged) ShowHomeIdentity(accountName, method, state.AccountAvatar, state.IsLaunching, state.AccountMethodLocked);
    }

    public void SetAccountContent(UIElement content)
    {
        if (!ReferenceEquals(AccountContent.Content, content)) AccountContent.Content = content;
        if (content is null) SetAccountOpen(false);
    }

    public void SetAccountOpen(bool isOpen)
        => SetAccountOpenCore(isOpen, ShouldSnapMotion);

    private void SetAccountOpenCore(bool isOpen, bool immediate)
    {
        _accountOpen = isOpen && AccountContent.Content != null;
        if (_accountOpen) AccountPopover.Visibility = Visibility.Visible;
        AccountPopover.IsHitTestVisible = _accountOpen;
        _accountMotion.Retarget(_accountOpen ? 1 : 0, immediate);
        AutomationProperties.SetHelpText(AccountButton, _accountOpen ? LauncherText.Get("账户面板已展开") : LauncherText.Get("打开账户面板"));
        if (_accountOpen)
            AccountPopover.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        ScheduleLayout();
    }

    private void SetAccountPopoverMargin(double allowance) =>
        AccountPopover.Margin = new Thickness(84 + allowance, 0, 0, 16);

    private void ApplyAccountPopover(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        AccountPopover.Opacity = p;
        AccountPopoverScale.ScaleX = AccountPopoverScale.ScaleY = 1;
        AccountPopoverTranslation.Y = MotionTokens.PopoverTravel * (1 - p);
        AccountPopover.Visibility = _accountOpen || p > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Collapsed;
        AccountPopover.IsHitTestVisible = _accountOpen;
    }

    private bool HasAccountWorkspace => AccountSideHost.Content is not null && AccountSceneHost.Content is not null;

    /// <summary>Supplies the account workspace: a side card (replaces the secondary panel) and a main scene.</summary>
    public void SetAccountWorkspace(FrameworkElement side, FrameworkElement scene)
    {
        AccountSideHost.Content = side;
        AccountSceneHost.Content = scene;
        if (side is null || scene is null) SetAccountWorkspaceOpen(false, immediate: true);
    }

    /// <summary>
    /// Opens or closes the account workspace. The current page recedes and fades while the account side card and
    /// scene rise into place on the sidebar spring; any navigation closes it again.
    /// </summary>
    public void SetAccountWorkspaceOpen(bool open, bool immediate = false)
    {
        open &= HasAccountWorkspace;
        if (_workspaceOpen == open && !immediate) return;
        bool closing = _workspaceOpen && !open;
        _workspaceOpen = open;
        if (closing) AccountWorkspaceClosed?.Invoke();
        if (open) { SetAccountOpen(false); AccountSideSurface.Visibility = AccountSceneHost.Visibility = Visibility.Visible; }
        _workspaceMotion ??= new SpringMotion(this, 0, ApplyAccountWorkspace, SidebarFlipSpring) { MaxFrameSeconds = TransitionFrameCap };
        _workspaceMotion.Retarget(open ? 1 : 0, immediate || ShouldSnapMotion);
        AutomationProperties.SetHelpText(AccountButton, open ? LauncherText.Get("账号页面已打开") : LauncherText.Get("打开账号页面"));
        AccountSideSurface.IsHitTestVisible = AccountSceneHost.IsHitTestVisible = open;
        // The page underneath is not just hidden but inert: no clicks, focus or keyboard activation reach it.
        MainColumn.IsHitTestVisible = !open; MainColumn.IsEnabled = !open;
        SecondaryContent.IsEnabled = !open;
        UpdateSidebarInput();
        SetSelectedNavigation(ShouldSnapMotion || immediate);
        SetSecondaryColumnWidth(SecondaryWidth(_state.IsHome || open), animate: !(ShouldSnapMotion || immediate));
    }

    // Same rhythm as switching pages: the current page leaves first (fading and receding), then the account page
    // arrives — the side card flips up from below like the sidebar, the scene rises — so the two never overlap.
    private void ApplyAccountWorkspace(double value)
    {
        double outgoing = Math.Clamp(value / .38, 0, 1);
        double incoming = Math.Clamp((value - .3) / .55, 0, 1);
        double eased = 1 - Math.Pow(1 - incoming, 2);
        double travel = Math.Clamp((value - .3) / .7, 0, 1.12); // keeps the spring's overshoot for the rise
        AccountSideSurface.Opacity = eased;
        AccountSideTranslation.Y = SidebarFlipTravel * (1 - travel);
        AccountSceneHost.Opacity = eased;
        AccountSceneTranslation.Y = PageRise * (1 - travel);
        AccountSceneScale.ScaleX = AccountSceneScale.ScaleY = .97 + .03 * Math.Min(travel, 1);
        double leave = 1 - SmoothPageFade(outgoing);
        MainColumn.Opacity = leave;
        // The whole previous sidebar card leaves (and returns) with the page, so nothing stays layered underneath.
        _secondaryWorkspaceOpacity = leave;
        ApplySecondarySurfaceOpacity();
        SecondarySurface.Visibility = leave <= MotionTokens.VisibilityThreshold ? Visibility.Hidden : Visibility.Visible;
        _secondaryShift.Y = 24 * outgoing;
        if (!_workspaceOpen && value <= MotionTokens.VisibilityThreshold)
            AccountSideSurface.Visibility = AccountSceneHost.Visibility = Visibility.Hidden;
    }
}
