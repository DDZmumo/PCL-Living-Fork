// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    private void ConfigureNavigation(Workbench vm)
    {
        var rows = NavigationRows.Children.OfType<Button>().ToArray();
        var marker = new Motion(this, 0, .3, .82, y => ((TranslateTransform)RailIndicator.RenderTransform!).Y = y);
        var fade = new Motion(this, 1, .3, 1, p => RailIndicator.Opacity = Motion.Unit(p));
        int selected = 0;
        foreach (var row in rows)
        {
            if (row.Content is not StackPanel content) continue;
            var shift = new TranslateTransform();
            content.RenderTransform = shift;
            var hover = new Motion(this, 0, .25, .86, p => shift.X = 1.5 * p);
            row.PointerEntered += (_, _) => hover.To(selected >= 0 && rows[selected] == row ? .45 : 1, !vm.Data.Motion);
            row.PointerExited += (_, _) => hover.To(0, !vm.Data.Motion);
        }
        void RefreshRail(bool snap)
        {
            SetAgentAvailable(vm.Data.AgentEnabled);
            SelectInstanceButton.IsVisible = InstanceSettingsButton.IsVisible = !vm.IsFeatureHidden("UiHiddenFunctionSelect");
            for (int i = 0; i < rows.Length; i++) rows[i].IsVisible = !vm.IsRailHidden(i);
            // Budget for the fully expanded account card even when folded. This keeps the
            // selection at the same height throughout the rail spring, on fractional DPI too.
            int count = rows.Count(row => row.IsVisible);
            double available = Math.Max(0, Rail.Bounds.Height - 116 - 12 - 2 - 62 - 12 - 52 - 2);
            double step = Math.Clamp(Math.Floor(available / Math.Max(1, count)), 36, 52);
            double height = RailIndicator.Height = Math.Min(42, step);
            NavigationRows.Spacing = step - height;
            foreach (var row in rows) row.Height = height;
            int index = ShellNavigation.IsAccount(vm.Page) ? -1 : vm.IsHome ? 0 : vm.CurrentGroup.Row;
            if (index >= rows.Length || index >= 0 && !rows[index].IsVisible) index = -1;
            // The separate account card owns its selection. On return, fade the marker in
            // at the destination instead of sliding it across unrelated sections.
            if (index >= 0)
                marker.To(rows.Take(index).Count(row => row.IsVisible) * step, selected < 0 || snap || !vm.Data.Motion);
            fade.To(index < 0 ? 0 : 1, snap || !vm.Data.Motion);
            selected = index;
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].FontWeight = selected == i ? FontWeight.Medium : FontWeight.Normal;
                AutomationProperties.SetItemStatus(rows[i], selected == i ? LauncherText.Get("当前页面") : "");
            }
        }
        void ArrangeHome()
        {
            // Stage can be arranged before the window has Bounds. Use the same client
            // width and expanded-rail allowance as WorkspaceHost, including on first show.
            double viewport = WorkspaceViewportWidth;
            double width = Motion.Unit((viewport - 900) / 60);
            HomeCard.Width = 260 + width * 20;
            HomeIdentity.MaxWidth = HomeCard.Width - (vm.Launching ? 30 : 74);
            LaunchButton.Width = width < 1 ? 180 : 190;
            double left = 25 + HomeCard.Width + 16 + 8 * width;
            // Preserve room for the two chat actions even at the preview's 760 DIP minimum.
            double right = Math.Clamp(Stage.Bounds.Width - left - 262, 8, 68);
            HomeRight.Margin = new Thickness(left, 61, right, 25);
        }
        Stage.SizeChanged += (_, _) => ArrangeHome();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Launching)) ArrangeHome();
        };
        vm.PageUpdated += () => RefreshRail(false);
        Rail.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Height != e.NewSize.Height) RefreshRail(true);
        };
        void RefreshLayout() { RefreshRail(true); ArrangeHome(); }
        DisplayLayoutChanged += RefreshLayout;
        Opened += (_, _) => RefreshLayout();
        RefreshRail(true);
    }

    private readonly ScaleTransform avatarScale = new();
    private readonly TranslateTransform detailsShift = new();

    private void ApplyAccountCard(double value, bool expanded)
    {
        double p = 1 - Math.Pow(1 - Motion.Unit(expanded ? (value - .15) / .75 : (value - .3) / .7), 3);
        AccountCardSurface.Height = 64 + 52 * p;
        avatarScale.ScaleX = avatarScale.ScaleY = (32 + 14 * p) / 46;
        AccountDetails.Opacity = AccountMethodLock.Opacity = Motion.Smooth((p - .32) / .68);
        detailsShift.Y = -13 * (1 - p);
        AccountUuidText.Opacity = .78 * Motion.Smooth((p - .65) / .35);
        AccountCardBackdrop.Opacity = p;
        AccountCardBackdrop.IsVisible = p > .001 && AccountCardImage.Source != null;
    }

    private void ConfigureAccountCard(Workbench vm)
    {
        AccountAvatarHost.RenderTransform = avatarScale;
        AccountDetails.RenderTransform = detailsShift;
        var account = new Pose(AccountCardSurface);
        RenderTargetBitmap? previous = null;
        void ReleasePrevious()
        {
            if (previous == null) return;
            PreviousAccount.Source = null;
            previous.Dispose();
            previous = null;
        }
        var shuffle = new Motion(this, 1, .62, 1, p =>
        {
            if (p < .45 && previous != null)
            {
                double leave = Motion.Smooth(p / .45);
                account.Apply(1 - leave, -AccountCardSurface.Height * .3 * leave, 1 - .12 * leave);
                return;
            }
            ReleasePrevious();
            double enter = 1 - Math.Pow(1 - Motion.Unit((p - .45) / .55), 3);
            account.Apply(enter, 14 * (1 - enter), .88 + .12 * enter);
        });
        vm.PropertyChanging += (_, e) =>
        {
            if (e.PropertyName is not (nameof(vm.Player) or nameof(vm.Account)) ||
                !IsVisible || !vm.Data.Motion || previous != null || vm.Scanning ||
                AccountCardSurface.Bounds.Width < 1 || AccountCardSurface.Bounds.Height < 1) return;
            try
            {
                // Capture before bindings switch. Keep the previous image until the card has lifted away.
                previous = new RenderTargetBitmap(PixelSize.FromSize(AccountCardSurface.Bounds.Size, RenderScaling),
                    new Vector(96 * RenderScaling, 96 * RenderScaling));
                previous.Render(AccountCardSurface);
                PreviousAccount.Source = previous;
                shuffle.To(0, true);
                shuffle.To(1);
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or ArgumentException)
            { ReleasePrevious(); }
        };
        var backdrop = new Motion(this, 0, .3, 1, p =>
        {
            HomeIdentityBackdrop.IsVisible = p > .001 && HomeIdentityImage.Background != null;
            HomeIdentityBackdrop.Opacity = Motion.Unit(p);
            bool white = HomeIdentityBackdrop.IsVisible && p > .45;
            Tone(HomePlayer, white);
            Tone(HomeMethod, white);
            Tone(HomeCaption, white);
        });
        void ShowPicture() => backdrop.To(HomeIdentityImage.Background != null && (vm.Launching || HomeIdentity.IsPointerOver) ? 1 : 0,
            !vm.Data.Motion || !IsVisible);
        static void Tone(TextBlock label, bool white)
        {
            if (white) label.Foreground = Brushes.White;
            else label.ClearValue(TextBlock.ForegroundProperty);
        }
        string? key = null, path = null;
        int revision = 0;
        Bitmap? picture = null;
        async Task ChangePicture(string? nextPath, int request)
        {
            Bitmap? next = null;
            if (nextPath != null)
            {
                try { next = await Task.Run(() => WorkspaceHost.LoadCardPicture(nextPath)); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    if (request == revision && !vm.Lifetime.IsCancellationRequested)
                        vm.Notify(LauncherText.Get("卡片图片读取失败") + " · " + e.Message);
                }
            }
            if (revision != request || vm.Lifetime.IsCancellationRequested) { next?.Dispose(); return; }
            picture = next;
            AccountCardImage.Source = picture;
            // The picture must not take part in measuring the header. A full-size Image
            // with UniformToFill can otherwise cover the launch progress and stop button.
            HomeIdentityImage.Background = picture == null ? null : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            AccountCardBackdrop.IsVisible = picture != null && AccountCardBackdrop.Opacity > .001;
            Tone(AccountNameText, picture != null);
            Tone(AccountMethodText, picture != null);
            Tone(AccountUuidText, picture != null);
            ShowPicture();
        }
        void RefreshIdentity()
        {
            var (nextKey, id) = Host.ActiveIdentity();
            AccountUuidText.Text = id.Length > 8 ? id[..4] + "...." + id[^4..] : id;
            string description = vm.Player + "，" + vm.AccountMethod;
            AutomationProperties.SetName(AccountSwitch, LauncherText.Get("当前账户：") + description);
            AutomationProperties.SetName(HomeIdentity, LauncherText.Get(vm.Launching ? "本次游戏使用：" : "当前账户：") + description);
            var nextPath = nextKey == null ? null : vm.Data.AccountPictures.GetValueOrDefault(nextKey);
            if (key == nextKey && path == nextPath) return;
            key = nextKey;
            path = nextPath;
            HomeIdentityImage.Background = null;
            AccountCardImage.Source = null;
            AccountCardBackdrop.IsVisible = false;
            picture?.Dispose();
            picture = null;
            _ = ChangePicture(path, ++revision);
        }
        HomeIdentity.PointerEntered += (_, _) => ShowPicture();
        HomeIdentity.PointerExited += (_, _) => ShowPicture();
        AccountSwitch.RightTapped += (_, e) =>
        {
            if (!vm.Expanded || key == null || vm.Launching) return;
            e.Handled = true;
            Host.ChooseCardPicture(key);
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(vm.AccountMethodLocked) or nameof(vm.Player) or nameof(vm.Launching))
                RefreshIdentity();
            if (e.PropertyName == nameof(vm.Launching))
            {
                HomeBadgeContent.Margin = vm.Launching ? new Thickness(12, 10, 22, 10) : new Thickness(6, 5, 10, 5);
                HomeBadgeFrame.CornerRadius = HomeIdentity.CornerRadius = new CornerRadius(vm.Launching ? 16 : 12);
                ShowPicture();
            }
        };
        vm.PageUpdated += RefreshIdentity;
        Opened += (_, _) => { shuffle.To(1, true); ShowPicture(); };
        Closed += (_, _) => { ++revision; ReleasePrevious(); picture?.Dispose(); };
        RefreshIdentity();
    }

    private void ConfigureWorldCard(Workbench vm)
    {
        Bitmap? icon = null;
        var zoom = new ScaleTransform();
        var grow = new ScaleTransform();
        RecentWorldImage.RenderTransform = zoom;
        RecentWorldPlay.RenderTransform = grow;
        var pan = new Motion(this, 0, .6, 1, t => zoom.ScaleX = zoom.ScaleY = 1 + .06 * t);
        var lift = new Motion(this, 0, .23, 1, t =>
        {
            RecentWorldScrim.Opacity = 1 - .18 * t;
            grow.ScaleX = grow.ScaleY = 1 + .05 * t;
        });
        void Hover(bool active)
        {
            double target = active && RecentWorldButton.IsEnabled ? 1 : 0;
            pan.To(target, !vm.Data.Motion);
            lift.To(target, !vm.Data.Motion);
        }
        void LoadIcon()
        {
            RecentWorldImage.Source = null;
            icon?.Dispose();
            icon = null;
            if (vm.RecentIcon is { } bytes)
            {
                try
                {
                    using var stream = new MemoryStream(bytes, false);
                    RecentWorldImage.Source = icon = new Bitmap(stream);
                }
                catch (Exception e) when (e is not OutOfMemoryException) { /* Corrupt artwork uses the globe. */ }
            }
            WorldFallbackGlyph.IsVisible = icon == null;
        }
        RecentWorldButton.PointerEntered += (_, _) => Hover(true);
        RecentWorldButton.PointerExited += (_, _) => Hover(false);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.RecentIcon)) LoadIcon(); };
        Closed += (_, _) => icon?.Dispose();
        LoadIcon();
    }
}

// Resolve through the deck's own identity and decoder so both account surfaces use identical keys and limits.
public sealed partial class WorkspaceHost
{
    internal (string? Key, string Uuid) ActiveIdentity()
    {
        if (vm.External is { } site) return (ExternalKey(site.Server, site.Id), site.Id.Replace("-", ""));
        var local = vm.EffectiveMethod == LoginMethod.Offline ? Data.Profiles.Find(p => p.Name == vm.Player) : null;
        if (local == null && vm.Account == null) return (null, "");
        var identity = new Identity(local, vm.Account);
        return (identity.Key, identity.Id.Replace("-", ""));
    }

    internal static Bitmap LoadCardPicture(string path) => AccountBackground(path);

    internal void ChooseCardPicture(string key) => _ = Guard(async () =>
    {
        if (await Pick("选择卡片背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } file) return;
        using var test = await Task.Run(() => AccountBackground(file));
        if (vm.Lifetime.IsCancellationRequested || ActiveIdentity().Key != key) return;
        Data.AccountPictures[key] = file;
        vm.Save();
        vm.Redraw();
    });
}
