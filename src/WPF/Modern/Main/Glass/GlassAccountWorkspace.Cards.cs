// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using OfflinePlayerUuid = PCLCS.OfflinePlayerUuid;

namespace PCL;

internal sealed partial class GlassAccountWorkspace
{
    private readonly Dictionary<string, Task<BitmapSource?>> _offlineHeads = new(StringComparer.Ordinal);

    // ---------- Cards ----------

    private FrameworkElement AccountCard(string key, string name, string method, bool current, ImageSource? avatar, Action use, Action delete, bool microsoft, Func<System.Threading.Tasks.Task<System.Windows.Media.Imaging.BitmapSource?>>? head = null, bool deletable = true, string? pictureKey = null, string? uuid = null)
    {
        // The picture bound to this account (also shown on the rail's account card when it is the account in use).
        ImageSource? picture = null;
        bool known = pictureKey is not null && AccountCardPictures.TryGetCached(pictureKey, out picture);
        LayeredHead? inUseHead;
        Action? choosePicture = pictureKey is null ? null : () => _ = AccountCardPictures.ChooseAsync(pictureKey, name);
        Action? clearPicture = pictureKey is null ? null : () => AccountCardPictures.Clear(pictureKey);
        FrameworkElement card = DeckCard(AccountBody(key, name, method, current, use, delete, microsoft, head, deletable, picture, choosePicture, clearPicture, uuid, out inUseHead), name);
        inUseHead?.Show(avatar);
        ImageSource? shownAvatar = avatar;
        void Rebuild()
        {
            FrameworkElement body = AccountBody(key, name, method, current, use, delete, microsoft, head, deletable, picture, choosePicture, clearPicture, uuid, out inUseHead);
            var layer = (Grid)card.Tag;
            layer.Children.Clear(); layer.Children.Add(body);
            inUseHead?.Show(shownAvatar);
            LayoutDeck();
        }
        int uuidRevision = microsoft ? 0 : OfflinePlayerUuid.Revision;
        _inUse[card] = (key, (isCurrent, currentAvatar) =>
        {
            shownAvatar = currentAvatar;
            bool rebuild = current != isCurrent || !microsoft && head != null && !_offlineHeads.ContainsKey(name);
            if (!microsoft && uuidRevision != OfflinePlayerUuid.Revision)
            {
                uuidRevision = OfflinePlayerUuid.Revision;
                string? updated = AccountCardPictures.OfflineUuid(name);
                rebuild |= updated != uuid;
                uuid = updated;
            }
            if (rebuild) { current = isCurrent; Rebuild(); }
            else inUseHead?.Show(currentAvatar);
        });
        if (pictureKey is not null)
        {
            _pictureCards[card] = (pictureKey, updated => { picture = updated; Rebuild(); });
            if (!known) _ = LoadPicture();
            // Right-click works too: pick or clear the picture of that account, not only the one in use.
            if (_selection == null) card.MouseRightButtonUp += (_, args) => { args.Handled = true; choosePicture!(); };
        }
        return card;

        async System.Threading.Tasks.Task LoadPicture()
        {
            ImageSource? loaded = await AccountCardPictures.LoadAsync(pictureKey!);
            if (loaded is null || _disposed || !_cards.Contains(card)) return;
            picture = loaded;
            Rebuild();
        }
    }

    private readonly Dictionary<FrameworkElement, (string Key, Action<ImageSource?> Apply)> _pictureCards = new(ReferenceEqualityComparer.Instance);

    private void OnAccountPictureChanged(string key)
    {
        if (_disposed) return;
        // Only the cards of that account change; the deck keeps its place.
        foreach (FrameworkElement gone in _pictureCards.Keys.Where(card => !_cards.Contains(card)).ToList()) _pictureCards.Remove(gone);
        AccountCardPictures.TryGetCached(key, out ImageSource? picture);
        foreach (var (card, entry) in _pictureCards.ToList())
            if (entry.Key == key) entry.Apply(picture);
    }

    /// <summary>A picture covering the whole card, shaded towards the words; it extends over the card's padding.</summary>
    private static FrameworkElement CardPicture(ImageSource picture)
    {
        // Centred: a filled picture larger than its slot would otherwise be anchored at the top left and cropped there.
        var image = new Image { Source = picture, Stretch = Stretch.UniformToFill, Margin = new Thickness(-28),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new BlurEffect { Radius = 14, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
            CacheMode = new BitmapCache() };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var shade = new Border { Background = new LinearGradientBrush(new GradientStopCollection {
            new GradientStop(Color.FromArgb(0x26, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0x4D, 0, 0, 0), .45), new GradientStop(Color.FromArgb(0xBF, 0, 0, 0), 1) },
            new Point(0, 0), new Point(0, 1)) };
        // Match the deck card padding and its 18px corners inside a 1px edge.
        // A faint light veil gives the frosted glass its milkiness over the blurred picture.
        var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255)) };
        var layer = new Grid { Margin = new Thickness(-22, -25, -22, -25), IsHitTestVisible = false, Children = { image, veil, shade } };
        var clip = new RectangleGeometry { RadiusX = 17, RadiusY = 17 };
        layer.Clip = clip;
        layer.SizeChanged += (_, args) => clip.Rect = new Rect(args.NewSize);
        return layer;
    }

    private Task<BitmapSource?> OfflineHead(string player)
    {
        if (!_offlineHeads.TryGetValue(player, out var head))
            _offlineHeads[player] = head = LauncherApplicationServices.SkinLibrary.ReadOfflineAvatarAsync(player);
        return head;
    }

    private readonly Dictionary<FrameworkElement, (string Key, Action<bool, ImageSource?> Update)> _inUse = new(ReferenceEqualityComparer.Instance);

    private const double DeckAvatarSize = PCLLF.AccountCarousel.AvatarSize;
    private const double CardSidePadding = 22, UuidInset = PCLLF.AccountCarousel.UuidInset;

    // Account and role cards: portrait, name and kind, then the action, centred together.
    private sealed class DeckProfile : StackPanel
    {
        internal DeckProfile() => VerticalAlignment = VerticalAlignment.Center;
    }

    // The UUID footer across the bottom of an account card. Side runs from 0 (bottom
    // left, its place on the front card) to 1 (bottom right), so a card on the right of
    // the deck, whose left part lies under the front card, shows it on its exposed edge.
    private sealed class DeckFooter : Decorator
    {
        private double _side;

        internal double Side
        {
            get => _side;
            set { if (_side == value) return; _side = value; InvalidateArrange(); }
        }

        protected override Size ArrangeOverride(Size size)
        {
            if (Child is not { } child) return size;
            double width = Math.Min(child.DesiredSize.Width, size.Width);
            child.Arrange(new Rect(_side * (size.Width - width), 0, width, size.Height));
            return size;
        }
    }

    private FrameworkElement AccountBody(string key, string name, string method, bool current, Action use, Action delete, bool microsoft, Func<System.Threading.Tasks.Task<System.Windows.Media.Imaging.BitmapSource?>>? head, bool deletable, ImageSource? picture, Action? choosePicture, Action? clearPicture, string? uuid, out LayeredHead? inUseHead)
    {
        var body = new DeckProfile();
        inUseHead = null;
        if (current && microsoft)
        {
            inUseHead = new LayeredHead(DeckAvatarSize);
            body.Children.Add(inUseHead);
        }
        else
        {
            var initial = AvatarPlaceholder(DeckAvatarSize, name.Length > 0 ? name[..1].ToUpperInvariant() : "?");
            body.Children.Add(initial);
            // Local players and skin-site characters resolve the head for this card's own identity.
            if (head is not null) _ = ShowFetchedHead(initial, head);
        }
        var title = Text(name, 19, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 16, 0, 0); title.TextTrimming = TextTrimming.CharacterEllipsis;
        var subtitle = Text(method, 12.5, FontWeights.Normal, secondary: true); subtitle.HorizontalAlignment = HorizontalAlignment.Center; subtitle.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(title); body.Children.Add(subtitle);
        if (picture is not null)
        {
            // Over the account's picture the words turn white, with a soft shadow.
            title.Foreground = Brushes.White;
            subtitle.Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255));
            title.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = .55, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
            subtitle.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = .5, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
        }
        var request = _selection;
        string actionText = current && request == null ? "正在使用" :
            request?.Method is ModLaunch.McLoginType.Auth or ModLaunch.McLoginType.Legacy ? "使用此角色" : "使用此账号";
        var action = Pill(LauncherText.Get(actionText), current && request == null ? PillKind.Selected : PillKind.Primary, () => {
            if (!ReferenceEquals(request, _selection) || request is { Current: false }) return;
            if (current) {
                if (request == null || _siteBusy || !LauncherAccountSession.CanChangeAccount()) return;
                // Display names are not unique across skin-site accounts.
                bool matches = request.Method switch {
                    ModLaunch.McLoginType.Auth => GlassSkinSites.CurrentForLaunch()?.Key == key,
                    ModLaunch.McLoginType.Ms => MicrosoftSignedIn && Settings.Get<string>("CacheMsV2Name") == key,
                    _ => LauncherAccountSession.OfflineName == key
                };
                if (matches) CompleteSelection(request);
                else Refresh();
                return;
            }
            use();
            Refresh();
        });
        AutomationProperties.SetAutomationId(action, "Account.Use");
        action.HorizontalAlignment = HorizontalAlignment.Center; action.Margin = new Thickness(0, 22, 0, 0);
        action.IsEnabled = !current || request != null;
        body.Children.Add(action);
        var layered = new Grid { Tag = body };
        if (picture is not null) layered.Children.Add(CardPicture(picture));
        layered.Children.Add(body);
        if (!string.IsNullOrWhiteSpace(uuid))
        {
            var actions = UuidActions(uuid, picture != null, text => ModBase.ClipboardSet(text),
                microsoft ? null : () => EditOfflineUuid(name));
            actions.SizeChanged += OnUuidActionsSizeChanged;
            const double margin = UuidInset - CardSidePadding - 1; // account for the card border
            layered.Children.Add(new DeckFooter { Child = actions, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(margin, 0, margin, -16) });
        }
        if (request == null && choosePicture is not null)
        {
            // Top left, mirroring the delete button at the top right.
            var pictureButton = IconButton(PictureGlyph, LauncherText.Get("自定义卡片背景"), choosePicture, 32);
            pictureButton.HorizontalAlignment = HorizontalAlignment.Left;
            pictureButton.VerticalAlignment = VerticalAlignment.Top;
            pictureButton.Margin = new Thickness(-8, -10, 0, 0);
            layered.Children.Add(pictureButton);
            // With a picture bound, a second button beside it takes the picture away again.
            if (picture is not null && clearPicture is not null)
            {
                var clearButton = IconButton(ClearPictureGlyph, LauncherText.Get("去掉自定义背景"), clearPicture, 32);
                clearButton.HorizontalAlignment = HorizontalAlignment.Left;
                clearButton.VerticalAlignment = VerticalAlignment.Top;
                clearButton.Margin = new Thickness(30, -10, 0, 0);
                layered.Children.Add(clearButton);
            }
        }
        if (request == null && deletable && !(current && microsoft)) layered.Children.Add(DeleteButton(delete));
        return layered;
    }

    internal static StackPanel UuidActions(string uuid, bool picture, Action<string> copy, Action? edit)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        string label = LauncherText.Get("复制完整 UUID");
        var text = new TextBlock { Text = "UUID  " + AccountCardPictures.ShortUuid(uuid), FontSize = 11, FontFamily = GlassControls.MonoFont };
        if (picture) text.Foreground = Brushes.White;
        else text.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        var copyButton = GlassControls.Icon(text, label, double.NaN, 24, () => copy(uuid));
        copyButton.Padding = new Thickness(4, 0, 4, 0);
        copyButton.ToolTip = label + Environment.NewLine + uuid;
        AutomationProperties.SetAutomationId(copyButton, "Account.CopyUuid");
        row.Children.Add(copyButton);
        if (edit != null)
        {
            var pencil = Glyph(EditGlyph, 13);
            if (picture) pencil.Stroke = Brushes.White;
            else pencil.SetResourceReference(Shape.StrokeProperty, "GlassSecondaryTextBrush");
            var editButton = GlassControls.Icon(pencil, LauncherText.Get("编辑离线 UUID"), 24, edit);
            AutomationProperties.SetAutomationId(editButton, "Account.EditUuid");
            row.Children.Add(editButton);
        }
        return row;
    }

    private static async System.Threading.Tasks.Task ShowFetchedHead(Border slot, Func<System.Threading.Tasks.Task<System.Windows.Media.Imaging.BitmapSource?>> load, CancellationToken cancellationToken = default)
    {
        System.Windows.Media.Imaging.BitmapSource? image = await load();
        if (image is null || cancellationToken.IsCancellationRequested) return;
        var picture = new Image { Source = image, Stretch = Stretch.Uniform, Opacity = 0 };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
        slot.Background = Brushes.Transparent;
        slot.BorderThickness = default;
        slot.Child = picture;
        if (!MotionPreferences.AllowsAnimation) { picture.Opacity = 1; return; }
        _ = new SpringMotion(picture, 0, value => picture.Opacity = Math.Clamp(value, 0, 1), new SpringParameters(.3, 1)) is var fade ? fade : null;
        fade.Retarget(1);
    }

    // The picture frame crossed out.
    private const string ClearPictureGlyph = "M4,6 H20 V18 H4 Z M4,15 L9,10 L13,14 M3,3 L21,21";
    private const string PictureGlyph = "M4,6 H20 V18 H4 Z M4,15 L9,10 L13,14 L16,11 L20,15 M15.5,8.2 A1.3,1.3 0 1 1 15.49,8.2";
    private const string TrashGlyph = "M5,7 H19 M10,7 V5 H14 V7 M7,7 L8,20 H16 L17,7 M10.5,11 V16 M13.5,11 V16";

    private FrameworkElement DeleteButton(Action delete)
    {
        var icon = IconButton(TrashGlyph, LauncherText.Get("删除账号"), () => { }, 32);
        var confirm = Pill(LauncherText.Get("确认删除"), PillKind.Plain, () => { });
        ((TextBlock)confirm.Content).SetResourceReference(TextBlock.ForegroundProperty, "GlassDangerTextBrush");
        confirm.Height = 30; confirm.Opacity = 0;
        confirm.IsEnabled = confirm.IsTabStop = confirm.IsHitTestVisible = false;
        var stretch = new ScaleTransform(.3, 1);
        confirm.RenderTransformOrigin = new Point(1, .5); confirm.RenderTransform = stretch;
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -10, -8, 0) };
        icon.HorizontalAlignment = HorizontalAlignment.Right; confirm.HorizontalAlignment = HorizontalAlignment.Right;
        host.Children.Add(confirm); host.Children.Add(icon);
        // 0 = trash icon, 1 = expanded confirmation pill growing leftwards from the icon.
        var motion = new SpringMotion(host, 0, value =>
        {
            double p = Math.Clamp(value, 0, 1.1);
            stretch.ScaleX = .3 + .7 * p;
            confirm.Opacity = Math.Clamp(value * 1.6 - .2, 0, 1);
            icon.Opacity = Math.Clamp(1 - value * 2, 0, 1);
        }, new SpringParameters(.32, .78));
        var reset = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        void SetConfirming(bool active)
        {
            // Opacity and hit testing alone leave the hidden button reachable by Tab and Enter.
            var (show, hide) = active ? (confirm, icon) : (icon, confirm);
            show.IsEnabled = show.IsTabStop = show.IsHitTestVisible = true;
            if (hide.IsKeyboardFocused) show.Focus();
            hide.IsEnabled = hide.IsTabStop = hide.IsHitTestVisible = false;
            motion.Retarget(active ? 1 : 0, !MotionPreferences.AllowsAnimation);
            if (active) reset.Start(); else reset.Stop();
        }
        reset.Tick += (_, _) => SetConfirming(false);
        icon.Click += (_, _) => { if (icon.IsEnabled) SetConfirming(true); };
        confirm.PreviewKeyDown += (_, e) => { if (e.Key == Key.Return && e.IsRepeat) e.Handled = true; };
        confirm.Click += (_, _) => {
            if (!confirm.IsEnabled) return;
            SetConfirming(false);
            delete();
        };
        return host;
    }

    private FrameworkElement AddMicrosoftCard()
    {
        var body = AddCardHead(LauncherText.Get("添加正版账号"), LauncherText.Get("使用 Microsoft 账号登录，登录完成后会出现在这里。"));
        var login = Pill(LauncherText.Get("登录 Microsoft"), PillKind.Primary, () => { AddMicrosoft(); Refresh(); });
        login.HorizontalAlignment = HorizontalAlignment.Center; login.Margin = new Thickness(0, 22, 0, 0);
        body.Children.Add(login);
        var diagnosis = Pill(LauncherText.Get("登录网络诊断"), PillKind.Plain, MicrosoftLoginDialog.Open);
        diagnosis.HorizontalAlignment = HorizontalAlignment.Center;
        diagnosis.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetAutomationId(diagnosis, "Account.NetworkDiagnostics");
        body.Children.Add(diagnosis);
        return DeckCard(body, LauncherText.Get("添加账号"));
    }

    private FrameworkElement AddOfflineCard()
    {
        var body = AddCardHead(LauncherText.Get("添加离线账号"), LauncherText.Get("输入游戏用户名，建议只使用英文、数字和下划线。"));
        var input = GlassDialogControls.TextBox();
        input.MaxLength = 16;
        input.Margin = new Thickness(0, 18, 0, 0);
        AutomationProperties.SetName(input, LauncherText.Get("离线用户名"));
        body.Children.Add(input);
        var login = Pill("登录", PillKind.Primary, () => { if (input.Text.Trim().Length == 0) return; UseOffline(input.Text.Trim()); input.Clear(); Refresh(); });
        login.HorizontalAlignment = HorizontalAlignment.Center; login.Margin = new Thickness(0, 16, 0, 0);
        input.KeyDown += (_, args) => { if (args.Key == Key.Enter) login.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, login)); };
        body.Children.Add(login);
        return DeckCard(body, LauncherText.Get("添加账号"));
    }

    private static StackPanel AddCardHead(string title, string hint)
    {
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var plus = new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(36), BorderThickness = new Thickness(1.4), HorizontalAlignment = HorizontalAlignment.Center };
        plus.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        var glyph = Glyph(PlusGlyph, 24); glyph.HorizontalAlignment = HorizontalAlignment.Center; glyph.VerticalAlignment = VerticalAlignment.Center;
        plus.Child = glyph;
        body.Children.Add(plus);
        var heading = Text(title, 18, FontWeights.SemiBold); heading.HorizontalAlignment = HorizontalAlignment.Center; heading.Margin = new Thickness(0, 16, 0, 0);
        var note = Text(hint, 12.5, FontWeights.Normal, secondary: true); note.HorizontalAlignment = HorizontalAlignment.Center; note.TextAlignment = TextAlignment.Center; note.TextWrapping = TextWrapping.Wrap; note.Margin = new Thickness(8, 6, 8, 0);
        body.Children.Add(heading); body.Children.Add(note);
        return body;
    }

    private FrameworkElement DeckCard(FrameworkElement body, string name)
    {
        var card = (GlassSurface)Card(new Thickness(CardSidePadding, 25, CardSidePadding, 25));
        // Rounding the border and its padding separately can move the centre
        // by half a device pixel at fractional DPI. Keep the full card symmetric.
        card.UseLayoutRounding = false;
        card.Style = (Style)_view.FindResource("GlassAccountDeckCard");
        card.SetValue(GlassLauncherView.PreventWindowDragProperty, true);
        var content = new Grid { Children = { body } };
        // Depth shade over the whole face, inside the 1px edge like a card picture; LayoutDeck sets its strength.
        var shade = new Border { Background = Brushes.Black, Margin = new Thickness(-22, -25, -22, -25), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        var shadeClip = new RectangleGeometry { RadiusX = 17, RadiusY = 17 };
        shade.Clip = shadeClip;
        shade.SizeChanged += (_, args) => shadeClip.Rect = new Rect(args.NewSize);
        card.Child = new Grid { Children = { content, shade } };
        card.Tag = content;
        card.HorizontalAlignment = HorizontalAlignment.Left;
        card.VerticalAlignment = VerticalAlignment.Stretch;
        card.MaxHeight = DeckMaxHeight;
        // Depth scale, position along the deck, then the enter/leave lift.
        card.RenderTransformOrigin = new Point(.5, .5);
        card.RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), new TranslateTransform(), new TranslateTransform() } };
        // The card silhouette is independent of its live avatar and controls.
        card.MaterialEffect = DeckShadow;
        AutomationProperties.SetName(card, name);
        return card;
    }
}
