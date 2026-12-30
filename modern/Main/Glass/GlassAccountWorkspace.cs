// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// Full account page opened from the rail avatar. The side card shows the game account (login method switch, avatar,
/// name, method) with skin and sign-out actions; the scene shows the signed-in account and a swipeable stack of saved
/// accounts ending with an "add account" card. The account session owns login input and saved accounts.
/// </summary>
internal sealed partial class GlassAccountWorkspace : IDisposable
{
    private const string GridGlyph = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z";
    private const string ExitGlyph = "M14,4 H19 A1,1 0 0 1 20,5 V19 A1,1 0 0 1 19,20 H14 M10,8 L6,12 10,16 M6,12 H15";
    private const string EditGlyph = "M4,20 H8 L19,9 15,5 4,16 Z M13,7 L17,11";
    private const string PlusGlyph = "M12,5 V19 M5,12 H19";
    private const string ChevronLeft = "M14,6 L8,12 14,18";
    private const string ChevronRight = "M10,6 L16,12 10,18";

    private readonly PCLLF.Wpf.Glass.GlassLauncherView _view;
    private readonly StackPanel _types = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _typesScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false, Focusable = false };
    private SpringMotion _typesScrollMotion = null!;
    // The side card's middle is a stage: the account in use, the skin-site sign-in form, or the site's characters.
    // Changing what it shows swaps the whole panel in depth (see SwapStage).
    private readonly Grid _stage = new() { ClipToBounds = false };
    private FrameworkElement? _stageCurrent;
    private LayeredHead _sideAvatar = null!;
    private TextBlock _sideName = null!;
    private TextBlock _sideMethod = null!;

    private enum SideMode { Identity, Servers, Form, Characters }
    private SideMode _sideMode = SideMode.Identity;
    private SpringMotion _actionsMotion = null!;
    private readonly Button _skin, _edit, _exit, _libraryButton;
    private const string WardrobeGlyph = "M9,4 L12,6 L15,4 L20,7 L18,11 L16,10 V20 H8 V10 L6,11 L4,7 Z";

    private string _typeSignature = string.Empty, _deckSignature = string.Empty;
    private InstanceLogin.AccountChoice? _selection;
    private bool _fromLauncher;

    private bool _disposed;

    internal FrameworkElement Side { get; }
    private readonly FrameworkElement _accountSide, _accountScene;
    private readonly GlassPageResources _sidePalette, _scenePalette;
    private readonly GlassSkinLibrary _library;
    private bool _libraryOpen;
    private bool _libraryMounted;

    // Account ↔ skin library: the outgoing page recedes into the card while the incoming one settles from in front of
    // it (going back mirrors this), on the same springs as the side card's own depth swaps.
    private void ShowLibrary(bool open, bool instant = false)
    {
        if (_disposed || _libraryOpen == open && !instant) return;
        if (_libraryOpen && !open && Settings.Get<ModLaunch.McLoginType>("LoginType") == ModLaunch.McLoginType.Legacy)
        {
            _offlineHeads.Clear();
            _deckSignature = string.Empty;
            _rebuildInstantly = true;
        }
        _libraryOpen = open;
        if (open) {
            _libraryMounted = true;
            _library.Open();
        }
        DepthSwap(open ? _accountSide : _library.Side, open ? _library.Side : _accountSide, open, instant);
        DepthSwap(open ? _accountScene : _library.Scene, open ? _library.Scene : _accountScene, open, instant);
        if (!open) {
            CloseHiddenLibrary();
            _offlineRequest = default;
            Refresh();
        }
    }

    private void OnWorkspaceClosed()
    {
        _libraryOpen = false;
        EndSelection();
        _settle?.Stop();
        CloseHiddenLibrary();
    }

    private void CloseHiddenLibrary()
    {
        if (_disposed || !_libraryMounted || _libraryOpen || _library.Scene.IsVisible) return;
        _libraryMounted = false;
        _library.Close();
    }

    private void DepthSwap(FrameworkElement from, FrameworkElement to, bool forward, bool instant)
    {
        instant |= !MotionPreferences.AllowsAnimation || !from.IsLoaded;
        to.Visibility = Visibility.Visible; to.IsHitTestVisible = true;
        from.IsHitTestVisible = false;
        if (instant) { from.Visibility = Visibility.Collapsed; from.Opacity = to.Opacity = 1; from.RenderTransform = to.RenderTransform = null; return; }
        var outScale = new ScaleTransform(1, 1); from.RenderTransformOrigin = new Point(.5, .5); from.RenderTransform = outScale;
        var inScale = new ScaleTransform(1, 1); to.RenderTransformOrigin = new Point(.5, .5); to.RenderTransform = inScale; to.Opacity = 0;
        SpringMotion? leave = null, enter = null;
        leave = new SpringMotion(from, 0, value =>
        {
            if (_disposed || !ReferenceEquals(from.RenderTransform, outScale)) { leave?.Dispose(); return; }
            double p = Math.Clamp(value, 0, 1);
            outScale.ScaleX = outScale.ScaleY = 1 + (forward ? -.08 : .06) * p;
            from.Opacity = 1 - p;
            if (value >= .995) { from.Visibility = Visibility.Collapsed; from.Opacity = 1; from.RenderTransform = null; leave?.Dispose(); }
        }, new SpringParameters(.32, 1));
        enter = new SpringMotion(to, 0, value =>
        {
            if (_disposed || !ReferenceEquals(to.RenderTransform, inScale)) { enter?.Dispose(); return; }
            inScale.ScaleX = inScale.ScaleY = (forward ? 1.06 : .93) + (forward ? -.06 : .07) * value;
            to.Opacity = Math.Clamp(value * 1.3 - .2, 0, 1);
            if (Math.Abs(value - 1) < .002 && enter is { IsRunning: false }) { to.RenderTransform = null; enter.Dispose(); }
        }, new SpringParameters(.46, .84));
        leave.Retarget(1);
        var delay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        delay.Tick += (_, _) => {
            delay.Stop();
            if (!_disposed && ReferenceEquals(to.RenderTransform, inScale)) enter.Retarget(1);
            else enter.Dispose();
        };
        delay.Start();
    }

    private GlassTideProgress _loginTide = null!;
    internal FrameworkElement Scene { get; }

    internal GlassAccountWorkspace(PCLLF.Wpf.Glass.GlassLauncherView view)
    {
        _view = view;
        _skin = IconButton(GridGlyph, LauncherText.Get("皮肤与披风"), OpenSkinMenu);
        // The skin library has its own button beside the account's skin menu (which keeps all its original options).
        _libraryButton = IconButton(WardrobeGlyph, LauncherText.Get("皮肤库"), () => ShowLibrary(true));
        _edit = IconButton(EditGlyph, LauncherText.Get("修改信息"), OpenEditMenu);
        _exit = IconButton(ExitGlyph, LauncherText.Get("切换账号"), SignOut);
        // The workspace has two pages: the account (default) and the skin library; each swaps side card and scene together.
        _accountSide = BuildSide();
        _accountScene = BuildScene();
        _library = new GlassSkinLibrary(() => DarkText, () => ShowLibrary(false));
        _library.Side.Visibility = _library.Scene.Visibility = Visibility.Collapsed;
        // Both depth navigation and closing the workspace hide the scene after their outgoing animation.
        // WPF may still be walking the visual tree during IsVisibleChanged. Release gallery children afterwards.
        _library.Scene.IsVisibleChanged += (_, args) => {
            if (!(bool)args.NewValue && !_libraryOpen && !_disposed)
                _library.Scene.Dispatcher.InvokeAsync(CloseHiddenLibrary);
        };
        Side = new Grid { Children = { _accountSide, _library.Side } };
        Scene = new Grid { Children = { _accountScene, _library.Scene } };
        // The sign-in form and offline account card live in separate visual trees.
        _sidePalette = new GlassPageResources(Side, view);
        _scenePalette = new GlassPageResources(Scene, view);
        _deckMotion = new SpringMotion(_deck, 0, value => { _deckPosition = value; LayoutDeck(); }, new SpringParameters(.42, .82));
        AccountCardPictures.Changed += OnAccountPictureChanged;
        view.AccountWorkspaceClosed += OnWorkspaceClosed;
    }

    // ---------- Layout ----------

    private FrameworkElement BuildSide()
    {
        var root = new Grid { Margin = new Thickness(16, 18, 16, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel();
        header.Children.Add(Text(LauncherText.Get("游戏账号"), 20, FontWeights.SemiBold));
        header.Children.Add(BuildTypeStrip());
        root.Children.Add(header);

        _stageCurrent = BuildIdentityPanel();
        _stage.Children.Add(_stageCurrent);
        Grid.SetRow(_stage, 1); root.Children.Add(_stage);
        // Login progress: the shared tide over the whole card (see GlassTideProgress).
        _loginTide = new GlassTideProgress(11) { Margin = new Thickness(-16, -18, -16, -14), Covers = _stage };
        Grid.SetRowSpan(_loginTide, 3); root.Children.Insert(0, _loginTide);

        var actions = new Grid();
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.Children.Add(_skin);
        var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _libraryButton.Margin = new Thickness(0, 0, 10, 0);
        middle.Children.Add(_libraryButton);
        middle.Children.Add(_edit);
        Grid.SetColumn(middle, 1); actions.Children.Add(middle);
        Grid.SetColumn(_exit, 2); actions.Children.Add(_exit);
        Grid.SetRow(actions, 2); root.Children.Add(actions);
        // The account actions step aside (sink and fade) while the form or the character list is on stage.
        var sink = new TranslateTransform();
        actions.RenderTransform = sink;
        _actionsMotion = new SpringMotion(actions, 1, value =>
        {
            actions.Opacity = Math.Clamp(value, 0, 1);
            sink.Y = 16 * (1 - value);
            actions.IsHitTestVisible = value > .5;
        }, new SpringParameters(.36, 1));
        return root;
    }

    // The three provider pills normally fit. Keep the wheel for narrow or translated labels.
    private FrameworkElement BuildTypeStrip()
    {
        _typesScroll.Margin = new Thickness(4, 14, 10, 0);
        _typesScroll.Content = _types;
        _typesScroll.PreviewMouseWheel += (_, args) => { ScrollTypes(args.Delta > 0 ? -1 : 1); args.Handled = true; };
        _typesScrollMotion = new SpringMotion(_typesScroll, 0, value => _typesScroll.ScrollToHorizontalOffset(value), new SpringParameters(.42, 1));
        return _typesScroll;
    }

    private void ScrollTypes(int direction)
    {
        double max = Math.Max(0, _typesScroll.ExtentWidth - _typesScroll.ViewportWidth);
        double target = Math.Clamp(_typesScrollMotion.Target + direction * Math.Max(80, _typesScroll.ViewportWidth * .6), 0, max);
        _typesScrollMotion.Retarget(target, !MotionPreferences.AllowsAnimation);
    }

    // The account in use: head, name and sign-in method, centred.
    private FrameworkElement BuildIdentityPanel()
    {
        _sideAvatar = new LayeredHead(84);
        _sideName = Text(string.Empty, 19, FontWeights.SemiBold);
        _sideMethod = Text(string.Empty, 12.5, FontWeights.Normal, secondary: true);
        var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        identity.Children.Add(_sideAvatar);
        _sideName.HorizontalAlignment = HorizontalAlignment.Center; _sideName.Margin = new Thickness(0, 14, 0, 0); _sideName.TextTrimming = TextTrimming.CharacterEllipsis;
        _sideMethod.HorizontalAlignment = HorizontalAlignment.Center; _sideMethod.Margin = new Thickness(0, 4, 0, 0);
        identity.Children.Add(_sideName); identity.Children.Add(_sideMethod);
        return identity;
    }

    // Depth swap: going forward the old panel recedes (shrinks and fades) while the new one arrives from in front of
    // the card (slightly larger, settling to size); going back the motion is mirrored. Both ride iOS-like springs.
    private void SwapStage(FrameworkElement next, bool forward)
    {
        FrameworkElement? previous = _stageCurrent;
        _stageCurrent = next;
        _stage.Children.Add(next);
        bool animate = MotionPreferences.AllowsAnimation && _stage.IsLoaded;
        if (previous is not null)
        {
            previous.IsHitTestVisible = false;
            if (!animate) _stage.Children.Remove(previous);
            else
            {
                var outScale = new ScaleTransform(1, 1);
                previous.RenderTransformOrigin = new Point(.5, .5); previous.RenderTransform = outScale;
                SpringMotion? leave = null;
                leave = new SpringMotion(previous, 0, value =>
                {
                    double p = Math.Clamp(value, 0, 1);
                    outScale.ScaleX = outScale.ScaleY = 1 + (forward ? -.14 : .12) * p;
                    previous.Opacity = 1 - p;
                    if (value >= .995)
                    {
                        leave?.Dispose();
                        // Hiding the account workspace can snap this spring during WPF's visibility walk.
                        _stage.Dispatcher.InvokeAsync(() => _stage.Children.Remove(previous));
                    }
                }, new SpringParameters(.34, 1));
                leave.Retarget(1);
            }
        }
        if (!animate) return;
        var inScale = new ScaleTransform(1, 1);
        next.RenderTransformOrigin = new Point(.5, .5); next.RenderTransform = inScale;
        next.Opacity = 0;
        SpringMotion? enter = null;
        enter = new SpringMotion(next, 0, value =>
        {
            inScale.ScaleX = inScale.ScaleY = (forward ? 1.1 : .88) + ((forward ? -.1 : .12) * value);
            next.Opacity = Math.Clamp(value * 1.3 - .15, 0, 1);
            if (Math.Abs(value - 1) < .002 && enter is { IsRunning: false }) { next.RenderTransform = null; enter.Dispose(); }
        }, new SpringParameters(.46, .84));
        // The new panel starts as the old one is half gone, so the two never read as one blurred layer.
        var delay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(previous is null ? 0 : 90) };
        delay.Tick += (_, _) => { delay.Stop(); if (!_disposed) enter.Retarget(1); };
        delay.Start();
    }

    private void SetSideMode(SideMode mode, FrameworkElement panel, bool forward)
    {
        _sideMode = mode;
        if (mode != SideMode.Characters) CancelChoosingHeads();
        if (mode == SideMode.Identity) _identityKey = _pendingIdentity = null;
        SwapStage(panel, forward);
        _actionsMotion.Retarget(mode == SideMode.Identity ? 1 : 0, !MotionPreferences.AllowsAnimation);
        _typeSignature = string.Empty;
        RefreshTypes(LauncherAccountSession.Current, InstanceLogin.Active, SiteMode);
    }

    // ---------- State ----------

    internal void RefreshPalette()
    {
        _sidePalette.ApplyPalette();
        _scenePalette.ApplyPalette();
    }

    /// <summary>Rebuild and bring the account in use to the front.</summary>
    internal void Open()
    {
        RefreshPalette();
        _offlineHeads.Clear();
        _nextNamesCheck = 0;
        _deckSignature = string.Empty;
        _front = -1;
        _rebuildInstantly = true;
        ShowLibrary(false, instant: true);
    }

    internal bool OpenFromLauncher()
    {
        var active = InstanceLogin.Active;
        if (active.Method is not { } method) { Open(); return true; }
        // A dropped server can start a role choice outside the instance picker. Resume
        // that choice instead of trying to start a second picker while launch is blocked.
        if (_selection == null && _choosing is { } pending && GlassSkinSites.OwnsRoleSelection(this)) {
            if (active.Allows(ModLaunch.McLoginType.Auth, pending.Site.Server)) { Open(); return true; }
            CloseSideFlow();
        }
        if (InstanceLogin.AccountChoice.Begin(active) == null) {
            ModMain.Hint(LauncherText.Get("当前无法更改登录方式，请等待任务结束后重试。"), ModMain.HintType.Red);
            return false;
        }
        return ShowInstanceSelection(method, fromLauncher: true);
    }

    internal bool ShowInstanceSelection(ModLaunch.McLoginType method, bool fromLauncher = false)
    {
        var request = InstanceLogin.Picking;
        if (request == null || request.Method != method) return false;
        if (_disposed || _siteBusy || !request.Current) { request.Cancel(); return false; }
        _selection = request;
        _fromLauncher = fromLauncher;
        try {
            _typeSignature = string.Empty;
            if (_sideMode != SideMode.Identity) CloseSideFlow();
            Open();
            if (method == ModLaunch.McLoginType.Auth) {
                if (request.ChooseServer) OpenServers();
                else if (GlassSkinSites.CurrentForLaunch() == null) {
                    var site = GlassSkinSites.Load().FirstOrDefault(item => InstanceLogin.Active.Allows(method, item.Server));
                    if (site == null) {
                        ModMain.Hint(LauncherText.Get("找不到已固定的验证服务器，请在实例的「登录方式」中重新选择。"), ModMain.HintType.Red);
                        EndSelection();
                        return false;
                    }
                    BeginChoosing(site, null);
                }
            }
            return true;
        }
        catch { EndSelection(); throw; }
    }

    private void EndSelection()
    {
        if (_selection == null) return;
        var request = _selection;
        _selection = null;
        _fromLauncher = false;
        LauncherAccountSession.CancelExternalCharacterSwitch(this);
        request.Cancel();
        if (!_disposed) {
            if (_siteBusy) SetSiteBusy(false);
            CloseSideFlow();
        }
        _deckSignature = _typeSignature = string.Empty;
    }

    private void CompleteSelection(InstanceLogin.AccountChoice? request)
    {
        if (request == null || !ReferenceEquals(_selection, request) || _disposed || !_view.IsAccountWorkspaceOpen ||
            !request.Current || !request.Accept()) return;
        _view.SetAccountWorkspaceOpen(false);
    }

    private bool DarkText => (_view.TryFindResource("GlassTextBrush") as SolidColorBrush)?.Color is { } color && color.R + color.G + color.B < 300;

    // ---------- Building blocks ----------

    private static Border AvatarPlaceholder(double size, string glyph = "?") {
        var slot = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.5), HorizontalAlignment = HorizontalAlignment.Center };
        slot.SetResourceReference(Border.BackgroundProperty, "GlassSelectedBrush");
        slot.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        var mark = Text(glyph, 30, FontWeights.SemiBold, secondary: true);
        mark.HorizontalAlignment = HorizontalAlignment.Center; mark.VerticalAlignment = VerticalAlignment.Center;
        slot.Child = mark;
        return slot;
    }

    /// <summary>Skin head tile: the shared 2D head with its raised outer layer (<see cref="GlassSkinHead"/>).</summary>
    private sealed class LayeredHead : Grid
    {
        private readonly Image _head = new() { Stretch = Stretch.Uniform };
        private readonly Border _placeholder;

        internal LayeredHead(double size)
        {
            Width = Height = size;
            HorizontalAlignment = HorizontalAlignment.Center;
            _placeholder = AvatarPlaceholder(size);
            Children.Add(_placeholder);
            RenderOptions.SetBitmapScalingMode(_head, BitmapScalingMode.NearestNeighbor);
            Children.Add(_head);
            _head.Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Direction = 270, Opacity = .28, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
        }

        internal void Show(ImageSource? head)
        {
            if (!ReferenceEquals(_head.Source, head)) _head.Source = head;
            _placeholder.Visibility = head is null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    internal static Border Card(Thickness padding)
    {
        var card = new GlassSurface { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Padding = padding, BlurRadius = 36, TintOpacity = .72, HighlightOpacity = 0 };
        card.SetResourceReference(Border.BackgroundProperty, "GlassCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        return card;
    }

    internal static TextBlock Text(string value, double size, FontWeight weight, bool secondary = false)
    {
        var text = new TextBlock { Text = value, FontSize = size, FontWeight = weight, FontFamily = GlassControls.DisplayFont };
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "GlassSecondaryTextBrush" : "GlassTextBrush");
        return text;
    }

    internal static Path Glyph(string data, double size)
    {
        var path = new Path { Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Shape.StrokeProperty, "GlassTextBrush");
        return path;
    }

    internal enum PillKind { Plain, Selected, Primary }

    internal static Button Pill(string text, PillKind kind, Action click)
    {
        var label = Text(text, 13.5, kind == PillKind.Primary ? FontWeights.SemiBold : FontWeights.Normal);
        if (kind == PillKind.Primary) label.SetResourceReference(TextBlock.ForegroundProperty, "GlassAccentTextBrush");
        var button = ChromeButton(label, new CornerRadius(17), new Thickness(16, 0, 16, 0), 34,
            kind switch { PillKind.Primary => "GlassAccentBrush", PillKind.Selected => "GlassListSelectedBrush", _ => "GlassSelectedBrush" });
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, text);
        return button;
    }

    internal static Button IconButton(string glyph, string tip, Action click, double size = 38)
    {
        var button = ChromeButton(Glyph(glyph, size * .45), new CornerRadius(size / 2), new Thickness(), size, "GlassSelectedBrush");
        button.Width = size; button.ToolTip = tip;
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, tip);
        return button;
    }

    // Plain glass button: tinted fill, light hover lift and a small press scale.
    internal static Button ChromeButton(UIElement content, CornerRadius radius, Thickness padding, double height, string fillKey)
    {
        var chrome = new FrameworkElementFactory(typeof(Border), "Chrome");
        chrome.SetValue(Border.CornerRadiusProperty, radius);
        chrome.SetResourceReference(Border.BackgroundProperty, fillKey);
        chrome.SetValue(Border.PaddingProperty, padding);
        chrome.SetValue(UIElement.RenderTransformOriginProperty, new Point(.5, .5));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chrome.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = chrome };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, .86, "Chrome"));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .7, "Chrome"));
        template.Triggers.Add(hover); template.Triggers.Add(disabled);
        var button = new Button { Template = template, Content = content, Height = height, Cursor = Cursors.Hand, Focusable = true };
        GlassControls.ApplyButtonFeedback(button);
        return button;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AccountCardPictures.Changed -= OnAccountPictureChanged;
        _view.AccountWorkspaceClosed -= OnWorkspaceClosed;
        EndSelection();
        LauncherAccountSession.CancelExternalCharacterSwitch(this);
        CancelChoosingHeads();
        GlassSkinSites.EndRoleSelection(this);
        foreach (Presence state in _presence.Values) state.Dispose();
        _presence.Clear();
        _deckMotion.Dispose();
        _library.Dispose();
        _actionsMotion.Dispose();
        _typesScrollMotion.Dispose();
        _settle?.Stop();
    }
}
