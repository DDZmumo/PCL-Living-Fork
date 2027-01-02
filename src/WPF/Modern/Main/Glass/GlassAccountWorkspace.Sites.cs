// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAccountWorkspace
{
    // Side card: the saved servers as a vertical list (the one in use ticked), and a + bubble that opens the form.
    private void OpenServers(bool forward = true)
    {
        if (_selection is { ChooseServer: false }) return;
        bool cancelRoleSelection = _choosing is not null;
        if (cancelRoleSelection) { _choosing = null; _deckSignature = string.Empty; }
        List<SkinSite> sites = GlassSkinSites.Load();
        string activeServer = GlassSkinSites.Current(sites)?.Site.Server ?? "";
        var panel = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bool empty = sites.Count == 0;
        panel.Children.Add(FlowHeading(LauncherText.Get("外置登录"), empty ? null : LauncherText.Get("选择验证服务器")));
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (empty)
        {
            list.VerticalAlignment = VerticalAlignment.Center;
            var glyph = new GlassStatusGlyph(GlassStatusGlyph.Kind.Empty, 52,
                signBrush: "GlassTextBrush", outlineBrush: "GlassSecondaryTextBrush")
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
            var message = Text(LauncherText.Get("还没有添加验证服务器"), 12, FontWeights.Normal, secondary: true);
            message.Margin = new Thickness(0, 10, 0, 0);
            message.TextAlignment = TextAlignment.Center;
            list.Children.Add(glyph);
            list.Children.Add(message);
            Grid.SetRow(list, 1);
            panel.Children.Add(list);
        }
        else
        {
            foreach (SkinSite site in sites)
                list.Children.Add(ServerRow(site, GlassSkinSites.SameServer(site.Server, activeServer)));
            var scroller = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(scroller, 1);
            panel.Children.Add(scroller);
        }
        // + bubble with its caption, centred under the list.
        var add = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 2) };
        var plus = IconButton(PlusGlyph, LauncherText.Get("添加验证服务器"), () => { if (!_siteBusy) OpenSiteForm(null); }, 42);
        plus.HorizontalAlignment = HorizontalAlignment.Center;
        var caption = Text(LauncherText.Get("添加验证服务器"), 12, FontWeights.Normal, secondary: true); caption.HorizontalAlignment = HorizontalAlignment.Center; caption.Margin = new Thickness(0, 6, 0, 0);
        add.Children.Add(plus); add.Children.Add(caption);
        Grid.SetRow(add, 2); panel.Children.Add(add);
        SetSideMode(SideMode.Servers, panel, forward);
        if (cancelRoleSelection) {
            GlassSkinSites.EndRoleSelection(this);
            Refresh();
        }
        if (!empty) Stagger(list);
    }

    private FrameworkElement FlowHeading(string title, string? note, Action? back = null)
    {
        var heading = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        if (back is not null) {
            var backButton = IconButton(ChevronLeft, LauncherText.Get("返回外置登录服务器列表"), () => { if (!_siteBusy) back(); }, 30);
            backButton.Margin = new Thickness(0, 0, 8, 0);
            heading.Children.Add(backButton);
        }
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(title, 17, FontWeights.SemiBold));
        if (note is not null)
        {
            var line = Text(note, 12, FontWeights.Normal, secondary: true);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(line);
        }
        Grid.SetColumn(texts, 1); heading.Children.Add(texts);
        return heading;
    }

    // A server row: initial disc, name and host, a tick when in use; hovering shows a dark × disc to delete (click
    // twice: the first turns the host line into a red confirmation).
    private FrameworkElement ServerRow(SkinSite site, bool active)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var disc = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18) };
        disc.SetResourceReference(Border.BackgroundProperty, active ? "GlassAccentBrush" : "GlassListSelectedBrush");
        string name = site.Name.Length > 0 ? site.Name : "外置登录";
        var initial = Text(name[..1].ToUpperInvariant(), 15, FontWeights.SemiBold);
        if (active) initial.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccentTextBrush");
        initial.HorizontalAlignment = HorizontalAlignment.Center; initial.VerticalAlignment = VerticalAlignment.Center;
        disc.Child = initial;
        row.Children.Add(disc);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        var title = Text(name, 14.5, FontWeights.SemiBold); title.TextTrimming = TextTrimming.CharacterEllipsis;
        string hostText = Uri.TryCreate(site.Server, UriKind.Absolute, out Uri? uri) ? uri.Host : site.Server;
        int count = GlassSkinSites.Characters(site).Count();
        // The click and confirmation handlers need the server identity only. Reload on use or deletion.
        site = new SkinSite { Name = site.Name, Server = site.Server };
        var detail = Text(hostText + (count > 0 ? " · " + LauncherText.Format("{0} 个角色", count) : ""), 11.5, FontWeights.Normal, secondary: true); detail.TextTrimming = TextTrimming.CharacterEllipsis;
        texts.Children.Add(title); texts.Children.Add(detail);
        Grid.SetColumn(texts, 1); row.Children.Add(texts);
        var tail = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
        if (active) { var tick = Glyph("M5,12 L10,17 L19,7", 14); tick.HorizontalAlignment = HorizontalAlignment.Center; tick.VerticalAlignment = VerticalAlignment.Center; tail.Children.Add(tick); }
        Grid.SetColumn(tail, 2); row.Children.Add(tail);

        var button = ChromeButton(row, new CornerRadius(14), new Thickness(10, 9, 10, 9), double.NaN, "GlassSelectedBrush");
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.SizeChanged += (_, args) => row.Width = Math.Max(0, args.NewSize.Width - 20);
        button.Click += (_, _) => { if (!_siteBusy) UseSite(site); };
        AutomationProperties.SetName(button, name);

        var host = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        host.Children.Add(button);
        if (_selection != null) return host;
        // Delete badge: dark disc with a white ×, popping in at the row's right end on hover.
        var cross = Glyph("M7,7 L17,17 M17,7 L7,17", 8);
        cross.StrokeThickness = 2.4; cross.Stroke = Brushes.White;
        cross.HorizontalAlignment = HorizontalAlignment.Center; cross.VerticalAlignment = VerticalAlignment.Center;
        var badgeDisc = new Grid { Width = 22, Height = 22 };
        badgeDisc.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0xD8, 0x18, 0x18, 0x1C)), Stroke = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1 });
        badgeDisc.Children.Add(cross);
        badgeDisc.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = .35, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
        var badge = ChromeButton(badgeDisc, new CornerRadius(11), new Thickness(), 22, "GlassBadgeNoFill");
        badge.Width = 22; badge.HorizontalAlignment = HorizontalAlignment.Right; badge.VerticalAlignment = VerticalAlignment.Center; badge.Margin = new Thickness(0, 0, 10, 0);
        badge.ToolTip = LauncherText.Get("删除"); AutomationProperties.SetName(badge, LauncherText.Get("删除 ") + name);
        var pop = new ScaleTransform(.4, .4);
        badge.RenderTransformOrigin = new Point(.5, .5); badge.RenderTransform = pop; badge.Opacity = 0;
        badge.IsEnabled = badge.IsTabStop = badge.IsHitTestVisible = false;
        host.Children.Add(badge);
        var motion = new SpringMotion(badge, 0, value =>
        {
            pop.ScaleX = pop.ScaleY = .4 + .6 * Math.Clamp(value, 0, 1.2);
            badge.Opacity = Math.Clamp(value, 0, 1);
            badge.IsHitTestVisible = badge.IsEnabled && value > .5;
            tail.Opacity = 1 - Math.Clamp(value, 0, 1);
        }, new SpringParameters(.3, .7));
        bool armed = false;
        string original = detail.Text;
        var disarm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        void Disarm() { disarm.Stop(); armed = false; detail.Text = original; detail.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush"); }
        disarm.Tick += (_, _) => Disarm();
        void UpdateBadge()
        {
            bool focused = host.IsKeyboardFocusWithin;
            bool visible = !_siteBusy && (focused || host.IsMouseOver);
            if (!visible) Disarm();
            badge.IsEnabled = badge.IsTabStop = visible;
            // Reveal the action before Tab reaches it, even while the hover animation is running.
            motion.Retarget(visible ? 1 : 0, focused || !MotionPreferences.AllowsAnimation);
        }
        host.MouseEnter += (_, _) => UpdateBadge();
        host.MouseLeave += (_, _) => UpdateBadge();
        host.IsKeyboardFocusWithinChanged += (_, _) => UpdateBadge();
        badge.PreviewKeyDown += (_, e) => { if (e.Key == Key.Return && e.IsRepeat) e.Handled = true; };
        badge.Click += (_, _) =>
        {
            if (_siteBusy || !badge.IsEnabled || badge.Opacity <= .5) return;
            if (!armed)
            {
                armed = true;
                detail.Text = LauncherText.Get("再次点击 × 删除这个服务器");
                detail.SetResourceReference(TextBlock.ForegroundProperty, "GlassDangerTextBrush");
                disarm.Start();
                return;
            }
            Disarm();
            DeleteSite(site);
            OpenServers(forward: false);
        };
        return host;
    }

    private void DeleteSite(SkinSite site)
    {
        if (!LauncherAccountSession.CanChangeAccount()) return;
        List<SkinSite> sites = GlassSkinSites.Load();
        var matches = sites.Where(item => GlassSkinSites.SameServer(item.Server, site.Server)).Take(2).ToArray();
        if (matches.Length != 1) return;
        if (GlassSkinSites.RemoveSite(sites, matches[0]) && InstanceLogin.Active.Method == null)
        {
            LauncherAccountSession.ApplyExternalSelection();
            LauncherAccountSession.LoadActiveSkin();
        }
        _typeSignature = string.Empty;
        _deckSignature = string.Empty;
        Refresh();
    }

    // ---------- Skin sites ----------

    private bool _siteBusy;
    private double _siteProgress;
    private string _siteCaption = "";

    private void SetSiteBusy(bool busy, double progress = 0, string caption = "")
    {
        _siteBusy = busy; _siteProgress = progress; _siteCaption = caption;
        RefreshLoginProgress();
    }

    private void CloseSideFlow()
    {
        if (_sideMode == SideMode.Identity) return;
        GlassSkinSites.EndRoleSelection(this);
        if (_choosing is not null) { _choosing = null; _deckSignature = string.Empty; }
        SetSideMode(SideMode.Identity, BuildIdentityPanel(), forward: false);
        Refresh();
    }

    internal bool TryOpenDraggedSite(string address, HttpClient? transport = null)
    {
        if (_disposed || _siteBusy || _selection is { ChooseServer: false } || !InstanceLogin.AllowExternalServer(address)) return false;
        ShowLibrary(false, instant: true);
        if (_choosing is not null) CloseSideFlow();
        SkinSite? saved = GlassSkinSites.Load().FirstOrDefault(site => GlassSkinSites.SameServer(site.Server, address));
        ShowSiteForm(saved, address, transport);
        return true;
    }

    // Sign-in form: skin site name, Yggdrasil address, account, password and the sign-in button, laid out on the side
    // card where the head was; the fields arrive one after another.
    private void OpenSiteForm(SkinSite? site) => ShowSiteForm(site, null);

    private void ShowSiteForm(SkinSite? site, string? draggedAddress, HttpClient? transport = null)
    {
        var chooser = _selection;
        var form = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        form.Children.Add(FlowHeading(site is null ? LauncherText.Get("添加验证服务器") : LauncherText.Get("登录 ") + site.Name, LauncherText.Get("Yggdrasil 外置登录"), () => OpenServers(forward: false)));
        var nameBox = GlassDialogControls.TextBox(site?.Name ?? "");
        var serverBox = GlassDialogControls.TextBox(site?.Server ?? draggedAddress ?? "");
        var userBox = GlassDialogControls.TextBox();
        var passBox = GlassDialogControls.PasswordBox("密码");
        foreach (Grid field in new[] {
            GlassDialogControls.WithPlaceholder(nameBox, LauncherText.Get("名称（可选）")),
            GlassDialogControls.WithPlaceholder(serverBox, LauncherText.Get("Yggdrasil 地址")),
            GlassDialogControls.WithPlaceholder(userBox, LauncherText.Get("账号 / 邮箱")),
            GlassDialogControls.WithPlaceholder(passBox, LauncherText.Get("密码"), out _)
        }) {
            field.Margin = new Thickness(0, 0, 0, 8);
            form.Children.Add(field);
        }
        var remember = new CheckBox {
            Content = LauncherText.Get("记住密码"), Style = (Style)_view.FindResource("GlassCheckBox"), Margin = new Thickness(2, 0, 0, 0)
        };
        form.Children.Add(remember);
        var error = Text("", 12, FontWeights.Normal);
        error.SetResourceReference(TextBlock.ForegroundProperty, "GlassDangerTextBrush");
        error.TextWrapping = TextWrapping.Wrap; error.Margin = new Thickness(2, 2, 2, 0); error.Visibility = Visibility.Collapsed;
        form.Children.Add(error);
        var login = Pill("登录", PillKind.Primary, () => { });
        login.HorizontalAlignment = HorizontalAlignment.Stretch; login.Height = 38; login.Margin = new Thickness(0, 12, 0, 0);
        form.Children.Add(login);
        async void Submit()
        {
            if (_siteBusy || chooser != _selection || chooser is { Current: false }) return;
            error.Visibility = Visibility.Collapsed;
            string user = userBox.Text.Trim(), password = passBox.Password;
            string address = serverBox.Text.Trim(), typedName = nameBox.Text.Trim();
            if (address.Length == 0) { ShowError(error, LauncherText.Get("请填写 Yggdrasil 地址。")); return; }
            if (!InstanceLogin.AllowExternalServer(address)) return;
            if (user.Length == 0 || password.Length == 0) { ShowError(error, LauncherText.Get("请填写账号和密码。")); return; }
            // A dragged form has no AccountChoice to invalidate when the instance changes.
            var owner = ModMinecraft.McInstanceSelected;
            var stamp = owner?.Config.ContextStamp;
            bool Current() => !_disposed && ReferenceEquals(_stageCurrent, form) &&
                chooser == _selection && chooser is not { Current: false } &&
                ReferenceEquals(owner, ModMinecraft.McInstanceSelected) && Equals(stamp, owner?.Config.ContextStamp);
            login.IsEnabled = false;
            try
            {
                SetSiteBusy(true, .25, LauncherText.Get("正在连接验证服务器"));
                using var approval = new GlassSkinSites.InteractiveConsent();
                var result = await GlassSkinSites.SignIn(address, user, password, remember.IsChecked == true,
                    (original, destination) => Current() && GlassSkinSites.ConfirmCrossOriginDestination(original, destination),
                    transport);
                if (result is null || !Current()) return;
                var (server, metaName, register, account) = result.Value;
                if (!InstanceLogin.AllowExternalServer(server)) return;
                List<SkinSite> sites = GlassSkinSites.Load();
                SkinSite? saved = sites.FirstOrDefault(item => GlassSkinSites.SameServer(item.Server, server));
                if (saved is null) { saved = new SkinSite { Server = server }; sites.Add(saved); }
                saved.Name = typedName.Length > 0 ? typedName : saved.Name.Length > 0 ? saved.Name : metaName.Length > 0 ? metaName : new Uri(server).Host;
                if (register.Length > 0) saved.Register = register;
                InstanceLogin.ReplaceSiteAccount(saved, account);
                GlassSkinSites.Save(sites);
                passBox.Clear();
                BeginChoosing(saved, account);
            }
            catch (SkinSiteException failure) { ShowError(error, failure.Message); }
            catch (Exception failure) { Logger.Warn(failure, "外置登录登录失败"); ShowError(error, LauncherText.Format("登录失败：{0}", failure.Message)); }
            finally
            {
                if (!_disposed && chooser == _selection) SetSiteBusy(false);
                login.IsEnabled = true;
            }
        }
        login.Click += (_, _) => Submit();
        foreach (Control box in new Control[] { nameBox, serverBox, userBox, passBox })
            box.KeyDown += (_, args) => { if (args.Key == Key.Enter) Submit(); };
        SetSideMode(SideMode.Form, form, forward: true);
        Stagger(form);
        bool focusName = site is null && draggedAddress is null;
        userBox.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,
            new Action(() => (focusName ? nameBox : userBox).Focus()));
    }

    private static void ShowError(TextBlock error, string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
        if (!MotionPreferences.AllowsAnimation) return;
        var nudge = new TranslateTransform();
        error.RenderTransform = nudge;
        var motion = new SpringMotion(error, 0, value => { nudge.X = 8 * Math.Sin(value * Math.PI * 3) * (1 - value); error.Opacity = Math.Clamp(value * 2, 0, 1); }, new SpringParameters(.4, 1));
        motion.Retarget(1);
    }

    // Children rise and fade in one after another (40 ms apart) on a soft spring.
    private static void Stagger(Panel panel)
    {
        if (!MotionPreferences.AllowsAnimation) return;
        int index = 0;
        foreach (FrameworkElement child in panel.Children.OfType<FrameworkElement>())
        {
            var lift = new TranslateTransform(0, 12);
            child.RenderTransform = lift; child.Opacity = 0;
            FrameworkElement target = child;
            var motion = new SpringMotion(target, 0, value => { lift.Y = 12 * (1 - value); target.Opacity = Math.Clamp(value, 0, 1); }, new SpringParameters(.42, .86));
            var delay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70 + 40 * index++) };
            delay.Tick += (_, _) => { delay.Stop(); motion.Retarget(1); };
            delay.Start();
        }
    }

    private void UseSite(SkinSite site)
    {
        if (_siteBusy || _selection is { Current: false } or { ChooseServer: false } ||
            !InstanceLogin.AllowExternalServer(site.Server)) return;
        List<SkinSite> sites = GlassSkinSites.Load();
        SkinSite? saved = sites.FirstOrDefault(item => GlassSkinSites.SameServer(item.Server, site.Server));
        if (saved is null) return;
        BeginChoosing(saved, null);
    }
}
