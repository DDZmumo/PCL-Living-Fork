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
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAccountWorkspace
{
    private TextBlock _deckTitle = null!;

    private readonly Grid _deck = new() { ClipToBounds = false };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal };
    private Button _previousCard = null!, _nextCard = null!;
    private double _dragStep = 160;
    private readonly List<FrameworkElement> _cards = new();
    private readonly SpringMotion _deckMotion;

    private int _front;
    private double _deckPosition;
    private Point? _dragStart;
    private double _dragOrigin;

    private FrameworkElement BuildScene()
    {
        // Saved accounts: a stacked deck, swiped with the wheel, a drag or the arrows.
        var deckColumn = new Grid();
        deckColumn.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        deckColumn.RowDefinitions.Add(new RowDefinition());
        var deckHeader = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 6, 0, 18) };
        deckHeader.Children.Add(new GlassSurface { Style = (Style)_view.FindResource("GlassPageTitleFrost") });
        _deckTitle = Text(LauncherText.Get("切换账号"), 22, FontWeights.SemiBold);
        deckHeader.Children.Add(_deckTitle);
        deckColumn.Children.Add(deckHeader);
        _deck.Background = Brushes.Transparent; // the whole deck area takes wheel and drag input
        _deck.PreviewMouseWheel += (_, args) => { Swipe(args.Delta > 0 ? -1 : 1); args.Handled = true; };
        _deck.PreviewMouseLeftButtonDown += OnDeckPress;
        _deck.PreviewMouseMove += OnDeckDrag;
        _deck.PreviewMouseLeftButtonUp += OnDeckRelease;
        _deck.LostMouseCapture += (_, _) => { if (_dragStart is not null) { _dragStart = null; SetFront((int)Math.Round(_deckPosition)); } };
        _deck.SizeChanged += (_, _) => LayoutDeck();
        // Keep the controls outside the moving cards, even at the minimum window size.
        var stage = new Grid { MaxHeight = DeckMaxHeight + 2 * DeckInset };
        stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        stage.ColumnDefinitions.Add(new ColumnDefinition());
        stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        Grid.SetRow(stage, 1); deckColumn.Children.Add(stage);
        _deck.Margin = new Thickness(0, DeckInset, 0, DeckInset);
        Grid.SetColumn(_deck, 1); stage.Children.Add(_deck);
        // The position indicator sits in the heading row, centred over the deck (the arrow columns are symmetric).
        var indicator = Card(new Thickness(8, 6, 8, 6));
        indicator.CornerRadius = new CornerRadius(11);
        indicator.HorizontalAlignment = HorizontalAlignment.Center;
        indicator.VerticalAlignment = VerticalAlignment.Center;
        indicator.Margin = deckHeader.Margin with { Left = 0 };
        indicator.Child = _dots;
        deckColumn.Children.Add(indicator);
        _previousCard = AddArrow(0, ChevronLeft, "上一个", -1);
        _nextCard = AddArrow(2, ChevronRight, "下一个", 1);
        return deckColumn;

        Button AddArrow(int column, string glyph, string label, int direction)
        {
            var button = IconButton(glyph, label, () => Swipe(direction), 40);
            var frame = Card(new Thickness());
            frame.CornerRadius = new CornerRadius(21);
            frame.HorizontalAlignment = HorizontalAlignment.Center;
            frame.VerticalAlignment = VerticalAlignment.Center;
            frame.Child = button;
            Grid.SetColumn(frame, column); stage.Children.Add(frame);
            return button;
        }
    }

    private sealed record DeckAccount(string Key, string Name, Action Use, SkinSiteCharacter? Character = null);

    private void RefreshDeck(AccountSnapshot snapshot)
    {
        bool microsoft = snapshot.Kind == "Ms";
        string currentName = snapshot.Name;
        var avatar = snapshot.Avatar;
        SkinSite? site = snapshot.Site?.ToSite();
        bool roles = snapshot.Kind == "Auth";
        bool needsSite = roles && site == null;
        SetDeckTitle(LauncherText.Get(_selection != null ? (roles ? "选择角色" : "选择账号") : (roles ? "切换角色" : "切换账号")));
        var accounts = new List<DeckAccount>();
        if (site is not null)
        {
            foreach (SkinSiteCharacter character in GlassSkinSites.Characters(site))
            {
                accounts.Add(new(character.Key, character.Profile.Name, () => UseCharacter(character), character));
            }
        }
        else if (microsoft)
        {
            foreach (string saved in snapshot.SavedNames)
            {
                string chosen = saved;
                accounts.Add(new(saved, saved, () => UseMicrosoft(chosen)));
            }
        }
        else if (!needsSite)
        {
            foreach (string player in snapshot.SavedNames)
            {
                accounts.Add(new(player, player, () => UseOffline(player)));
            }
        }
        string current = snapshot.Site?.Key ?? currentName;
        bool currentSignedIn = current.Length > 0 && (!microsoft || snapshot.SignedIn);
        // The account in use always has its card, even before the original page has saved it to its list.
        if (currentSignedIn && !accounts.Any(account => account.Key == current))
            accounts.Insert(0, new(current, currentName, () => { }));
        string signature = (needsSite ? "choose-site" : site is not null ? "site:" + site.Server + "|" + site.Name : microsoft.ToString()) + "|" + string.Join("|", accounts.Select(account => account.Key + "=" + account.Name));
        if (signature == _deckSignature)
        {
            _pendingSignature = null;
            UpdateCurrentCards(currentSignedIn ? current : null, avatar);
            // When the account in use changes (e.g. after signing in), bring it forward once; swipes are left alone.
            if (currentSignedIn && current != _followedCurrent)
            {
                _followedCurrent = current;
                int signedIn = _cards.FindIndex(card => _inUse.TryGetValue(card, out var entry) && entry.Key == current);
                if (signedIn >= 0 && signedIn != _front) SetFront(signedIn);
            }
            return;
        }
        // Switching the login method updates the original pages in several steps (method first, then the account in
        // use). Wait until the list has been stable for a moment so the stack animates once, from the final state.
        if (!_rebuildInstantly && !_skipNextRebuildIfSame)
        {
            long now = Environment.TickCount64;
            if (_pendingSignature != signature) { _pendingSignature = signature; _pendingSince = now; ScheduleSettle(); return; }
            if (now - _pendingSince < 180) { ScheduleSettle(); return; }
        }
        _pendingSignature = null;
        _deckSignature = signature;
        _followedCurrent = currentSignedIn ? current : null;
        if (_skipNextRebuildIfSame)
        {
            _skipNextRebuildIfSame = false;
            var remaining = _cards.Take(Math.Max(0, _cards.Count - 1)).Select(card => AutomationProperties.GetName(card)).ToList();
            if (remaining.SequenceEqual(accounts.Select(account => account.Name))) {
                // Deleting the current offline player can promote another card without rebuilding the stack.
                UpdateCurrentCards(_followedCurrent, avatar);
                LayoutDeck();
                return;
            }
        }

        double delay = ClearDeck();
        foreach (DeckAccount account in accounts)
        {
            bool isCurrent = account.Key == current && currentSignedIn;
            string chosen = account.Name;
            if (site is not null && account.Character is { } character)
            {
                _cards.Add(AccountCard(account.Key, chosen, string.IsNullOrEmpty(site.Name) ? "外置登录角色" : site.Name, isCurrent, avatar, account.Use, () => { }, true,
                    () => GlassSkinSites.Head(character.Site.Server, character.Profile.Id), deletable: false,
                    pictureKey: AccountCardPictures.KeyFor("site", account.Key), uuid: character.Profile.Id));
            }
            else _cards.Add(AccountCard(account.Key, chosen, microsoft ? "正版账号" : "离线账号", isCurrent, avatar, account.Use, () => Delete(chosen, microsoft), microsoft,
                microsoft ? null : () => OfflineHead(chosen), pictureKey: AccountCardPictures.KeyFor(microsoft ? "ms" : "offline", account.Key),
                uuid: microsoft
                    ? snapshot.SignedIn && string.Equals(chosen, currentName, StringComparison.OrdinalIgnoreCase) ? snapshot.Skin.Id : null
                    : AccountCardPictures.OfflineUuid(chosen)));
        }
        if (needsSite) {
            var choose = AddCardHead(LauncherText.Get("外置登录"), LauncherText.Get("此实例需要外置登录，请先选择皮肤站角色。"));
            var select = Pill(LauncherText.Get("选择角色"), PillKind.Primary, () => OpenServers());
            select.HorizontalAlignment = HorizontalAlignment.Center;
            select.Margin = new Thickness(0, 16, 0, 0);
            choose.Children.Add(select);
            _cards.Add(DeckCard(choose, LauncherText.Get("选择角色")));
        }
        else if (site is null) _cards.Add(microsoft ? AddMicrosoftCard() : AddOfflineCard());
        int inUse = accounts.FindIndex(account => account.Key == current && currentSignedIn);
        ShowDeck(inUse >= 0 ? inUse : _front, delay);
    }

    private void UpdateCurrentCards(string? current, ImageSource? avatar)
    {
        foreach (FrameworkElement card in _cards)
            if (_inUse.TryGetValue(card, out var entry))
                entry.Update(entry.Key == current, avatar);
    }

    // Account and character decks share the same departure and arrival choreography.
    private double ClearDeck()
    {
        bool animate = MotionPreferences.AllowsAnimation && !_rebuildInstantly && _deck.IsLoaded;
        _rebuildInstantly = false;
        // Cards still leaving from an earlier switch go at once, so two stacks never overlap.
        foreach (FrameworkElement leaving in _presence.Where(pair => pair.Value.Leaving).Select(pair => pair.Key).ToList())
            RemoveCard(leaving);
        bool hadCards = _cards.Count > 0;
        foreach (FrameworkElement old in _cards)
        {
            if (animate) Leave(old, below: true);
            else RemoveCard(old);
        }
        _cards.Clear();
        _dots.Children.Clear();
        return animate && hadCards ? .16 : 0;
    }

    private bool _arrangingCards;

    private void ShowDeck(int front, double start)
    {
        foreach (FrameworkElement card in _cards) {
            _deck.Children.Add(card);
            var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(3, 0, 3, 0) };
            dot.SetResourceReference(Shape.FillProperty, "GlassTextBrush");
            _dots.Children.Add(dot);
        }
        _front = Math.Clamp(front, 0, Math.Max(0, _cards.Count - 1));
        // Creating and snapping a spring applies its initial value synchronously. Lay out the group once.
        _arrangingCards = true;
        try {
            _deckMotion.Snap(_front);
            // Front first, then the neighbours in increasing distance, left before right at equal distance.
            int order = 0;
            for (int distance = 0; distance < _cards.Count; distance++) {
                if (_front >= distance) Enter(_cards[_front - distance], start + order++ * .05);
                if (distance > 0 && _front + distance < _cards.Count) Enter(_cards[_front + distance], start + order++ * .05);
            }
        } finally { _arrangingCards = false; }
        LayoutDeck();
    }

    // ---------- Card presence (enter from below, leave below, delete upwards) ----------

    private sealed class Presence : IDisposable
    {
        internal SpringMotion Motion = null!;
        internal System.Windows.Threading.DispatcherTimer? Delay;
        internal double Value;
        internal double Direction = 1;   // +1: offset below, −1: offset above
        internal double BaseOpacity = 1; // for leaving cards, which no longer take part in the layout
        internal bool Leaving;

        public void Dispose()
        {
            Delay?.Stop();
            Delay = null;
            Motion.Dispose();
        }
    }

    private readonly Dictionary<FrameworkElement, Presence> _presence = new(ReferenceEqualityComparer.Instance);
    private bool _rebuildInstantly;

    private Presence StateOf(FrameworkElement card)
    {
        if (_presence.TryGetValue(card, out Presence? state)) return state;
        state = new Presence();
        Presence captured = state;
        state.Motion = new SpringMotion(_deck, 0, value => { captured.Value = value; ApplyPresence(card, captured); }, new SpringParameters(.48, .82)) { MaxFrameSeconds = 1 / 40d };
        _presence[card] = state;
        return state;
    }

    private void Enter(FrameworkElement card, double delaySeconds)
    {
        Presence state = StateOf(card);
        state.Direction = 1; state.Leaving = false;
        if (!MotionPreferences.AllowsAnimation) { state.Motion.Snap(1); return; }
        state.Motion.Snap(0);
        if (delaySeconds <= 0) { state.Motion.Retarget(1); return; }
        var timer = state.Delay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(delaySeconds) };
        timer.Tick += (_, _) => {
            timer.Stop();
            state.Delay = null;
            if (!_disposed && !state.Leaving && _presence.ContainsKey(card)) state.Motion.Retarget(1);
        };
        timer.Start();
    }

    private void Leave(FrameworkElement card, bool below)
    {
        Presence state = StateOf(card);
        state.Delay?.Stop();
        state.Delay = null;
        state.Leaving = true; state.Direction = below ? 1 : -1;
        state.BaseOpacity = card.Opacity;
        card.IsHitTestVisible = false;
        if (!MotionPreferences.AllowsAnimation) { state.Motion.Snap(0); return; }
        state.Motion.Retarget(0);
    }

    private void ApplyPresence(FrameworkElement card, Presence state)
    {
        double p = state.Value;
        var lift = (TranslateTransform)((TransformGroup)card.RenderTransform).Children[2];
        lift.Y = state.Direction * (state.Direction > 0 ? 120 : 150) * (1 - p);
        if (state.Leaving)
        {
            card.Opacity = state.BaseOpacity * Math.Clamp(p, 0, 1);
            if (p <= MotionTokens.VisibilityThreshold)
            {
                state.Dispose();
                _deck.Dispatcher.InvokeAsync(() => RemoveCard(card));
            }
        }
        else LayoutDeck();
    }

    private void RemoveCard(FrameworkElement card)
    {
        _inUse.Remove(card);
        if (_presence.Remove(card, out Presence? state)) { state.Leaving = true; state.Dispose(); }
        _pictureCards.Remove(card);
        _deck.Children.Remove(card);
    }

    private double PresenceOf(FrameworkElement card) => _presence.TryGetValue(card, out Presence? state) ? Math.Clamp(state.Value, 0, 1) : 1;

    // ---------- Deck ----------

    private void Swipe(int direction) => SetFront(_front + direction);

    private void SetFront(int index)
    {
        if (_cards.Count == 0) return;
        _front = Math.Clamp(index, 0, _cards.Count - 1);
        _deckMotion.Retarget(_front, !MotionPreferences.AllowsAnimation);
    }

    // The deck curves away on both sides like a shallow arc seen from its centre.
    // Every step back shrinks a card, by less each time, and the strip it shows beyond
    // its inner neighbour narrows by StripRatio: the two nearest accounts lie almost
    // side by side, while the outer layers stack up ever more tightly.
    private const double DeckDepth = 4, StripRatio = .4, FarScale = .6, ScaleRatio = .65;
    private static readonly DropShadowEffect DeckShadow = CreateDeckShadow();

    private static DropShadowEffect CreateDeckShadow()
    {
        var shadow = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270,
            Opacity = .22, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
        shadow.Freeze();
        return shadow;
    }
    // The front card takes about two fifths of the deck, up to 380 × 540.
    private const double DeckMaxWidth = 380, DeckMaxHeight = 540, DeckInset = 12;

    // Measure the actual copy button, its padding and the optional offline edit button. Reserve
    // the same space on both sides so swiping between account types never moves the arc.
    private double _widestUuidActions;

    private void OnUuidActionsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_disposed || !args.WidthChanged || args.NewSize.Width <= _widestUuidActions) return;
        _widestUuidActions = args.NewSize.Width;
        LayoutDeck();
    }

    private static double DepthScale(double depth) => FarScale + (1 - FarScale) * Math.Pow(ScaleRatio, depth);

    /// <summary>
    /// Distance from the deck centre to the centre of a card at <paramref name="depth"/>. <paramref name="first"/>
    /// is the strip the nearest layer shows beyond the front card; the outermost layer reaches <paramref name="spread"/>.
    /// </summary>
    private static double DepthShift(double depth, double width, double first, double spread)
    {
        double edge = depth <= 1
            ? first * (1 - Math.Pow(StripRatio, depth)) / (1 - StripRatio)
            : first + (spread - first) * (1 - Math.Pow(StripRatio, depth - 1)) / (1 - Math.Pow(StripRatio, DeckDepth - 1));
        return width / 2 + edge - DepthScale(depth) * width / 2;
    }

    private void LayoutDeck()
    {
        if (_arrangingCards) return;
        double available = _deck.ActualWidth;
        if (available < 1 || _deck.ActualHeight < 1) return;
        // The viewport alone determines the size, including during account changes.
        double width = Math.Min(available, Math.Clamp((available - 12) / 2.5, 192, DeckMaxWidth));
        double height = Math.Min(_deck.ActualHeight, Math.Clamp(width * 1.45, 388, DeckMaxHeight));
        double centre = (available - width) / 2;
        double spread = Math.Clamp(available / 2 - width / 2 - 6, 0, width * 1.2);
        // Preserve both the centred portrait and the edge-aligned UUID commands on the nearest
        // layer. Their natural widths scale with the card, the gap from the front card does not.
        double near = DepthScale(1);
        double portraitStrip = near * (width + DeckAvatarSize) / 2 + 8;
        double footerStrip = near * (UuidInset + _widestUuidActions) + 4;
        double taper = spread * (1 - StripRatio) / (1 - Math.Pow(StripRatio, DeckDepth));
        double nearStrip = Math.Min(spread, Math.Max(taper, Math.Max(portraitStrip, footerStrip)));
        double neighbour = DepthShift(1, width, nearStrip, spread);
        _dragStep = Math.Clamp(neighbour, 92, 266);
        int foregroundIndex = (int)Math.Clamp(Math.Round(_deckPosition, MidpointRounding.AwayFromZero), 0, Math.Max(0, _cards.Count - 1));
        for (int index = 0; index < _cards.Count; index++)
        {
            FrameworkElement card = _cards[index];
            if (card.Width != width) card.Width = width;
            if (card.Height != height) card.Height = height;
            double rank = index - _deckPosition, distance = Math.Abs(rank);
            double presence = distance < DeckDepth + 1 ? PresenceOf(card) : 0;
            // Cards past the last layer wait exactly behind it and fade on the way.
            double opacity = Math.Clamp(DeckDepth + 1 - distance, 0, 1) * presence;
            if (opacity <= .01)
            {
                if (card.Visibility != Visibility.Hidden) card.Visibility = Visibility.Hidden;
                continue;
            }

            // All cards share one layout size. The render scale about the card centre
            // gives the receding layers their perspective, top and bottom alike.
            double depth = Math.Min(distance, DeckDepth);
            var transforms = ((TransformGroup)card.RenderTransform).Children;
            var scale = (ScaleTransform)transforms[0];
            scale.ScaleX = scale.ScaleY = DepthScale(depth);
            var shift = (TranslateTransform)transforms[1];
            shift.X = centre + Math.Sign(rank) * DepthShift(depth, width, nearStrip, spread);
            ((TranslateTransform)transforms[2]).Y = 120 * (1 - presence);
            if (card.Visibility != Visibility.Visible) card.Visibility = Visibility.Visible;
            if (card.Opacity != opacity) card.Opacity = opacity;
            // Only relative ordering matters. Re-sort when the front changes,
            // not on every hundredth of a fractional swipe.
            int z = 1001 - Math.Abs(index - foregroundIndex);
            if (Panel.GetZIndex(card) != z) Panel.SetZIndex(card, z);
            bool reachable = distance < DeckDepth + .5;
            if (card.IsHitTestVisible != reachable) card.IsHitTestVisible = reachable;
            // Rear layers sink into a faint shade so overlapping glass edges stay apart.
            if (card is Border { Child: Grid { Children.Count: 2 } frame } && frame.Children[1] is UIElement shade)
            {
                double shadow = .06 * Math.Min(depth, 3);
                shade.Opacity = shadow;
                shade.Visibility = shadow > .005 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (card.Tag is Grid body)
            {
                body.IsHitTestVisible = index == foregroundIndex;
                UpdatePreviewOpacity(body, rank, neighbour - width / 2);
            }
        }
        _previousCard.IsEnabled = _front > 0;
        _nextCard.IsEnabled = _front + 1 < _cards.Count;
        _previousCard.Opacity = _previousCard.IsEnabled ? 1 : .36;
        _nextCard.Opacity = _nextCard.IsEnabled ? 1 : .36;
        int first = Math.Clamp(_front - 5, 0, Math.Max(0, _dots.Children.Count - 11));
        for (int index = 0; index < _dots.Children.Count; index++)
        {
            var dot = _dots.Children[index];
            var visible = index >= first && index < first + 11 ? Visibility.Visible : Visibility.Collapsed;
            if (dot.Visibility != visible) dot.Visibility = visible;
            double strength = index == _front ? 1 : .36;
            if (dot.Opacity != strength) dot.Opacity = strength;
        }
    }

    // Never move an identity relative to its own card. Fade it out when the
    // foreground card would cover most of the portrait in a narrow window.
    // Rank is the signed distance from the front (negative on the left).
    private static void UpdatePreviewOpacity(Grid content, double rank, double clearance)
    {
        if (content.Children.Count == 0) return;
        FrameworkElement root = (FrameworkElement)content.Children[0];
        var profile = root as StackPanel ?? root.Tag as StackPanel;
        if (profile is null) return;
        double distance = Math.Abs(rank);
        double side = Math.Min(1, distance);
        double focus = Math.Clamp(1 - distance * 2, 0, 1);
        double room = Math.Clamp(clearance / (DeckAvatarSize / 2), 0, 1);
        if (profile is not DeckProfile) profile.Children[2].Opacity = focus;
        profile.Opacity = Math.Clamp(3 - 2 * distance, 0, 1) * (1 - side * (1 - room));
        // All three card types begin with a portrait, name and subtitle.
        for (int i = 3; i < profile.Children.Count; i++) profile.Children[i].Opacity = focus;
        if (root is not Grid layers) return;
        // The corner buttons belong to the front card. The UUID stays with the identity,
        // sliding to the bottom right as the card moves to the right of the deck.
        for (int i = layers.Children.IndexOf(profile) + 1; i < layers.Children.Count; i++)
        {
            if (layers.Children[i] is DeckFooter footer)
            {
                footer.IsEnabled = content.IsHitTestVisible;
                footer.Opacity = profile.Opacity;
                footer.Side = Math.Clamp(rank, 0, 1);
            }
            else layers.Children[i].Opacity = focus;
        }
    }

    private void OnDeckPress(object sender, MouseButtonEventArgs args)
    {
        Point at = args.GetPosition(_deck);
        FrameworkElement? hitCard = _cards
            .Where(card => card.IsVisible && card.IsHitTestVisible && card.Opacity > .05 &&
                new Rect(card.RenderSize).Contains(_deck.TranslatePoint(at, card)))
            .OrderByDescending(Panel.GetZIndex).FirstOrDefault();
        if (hitCard is null) return;
        int index = _cards.IndexOf(hitCard);
        if (index != _front)
        {
            SetFront(index); args.Handled = true; return;
        }
        // A UUID command owns its entire press, even if the pointer moves.
        for (var source = args.OriginalSource as DependencyObject; source is Visual; source = VisualTreeHelper.GetParent(source))
            if (source is DeckFooter) { _dragStart = null; return; }
        _dragStart = at; _dragOrigin = _deckPosition;
        // A card's glass can be hit-transparent where there is no foreground content.
        if (ReferenceEquals(args.OriginalSource, _deck)) args.Handled = true;
    }

    private void OnDeckDrag(object sender, MouseEventArgs args)
    {
        if (_dragStart is not Point start || args.LeftButton != MouseButtonState.Pressed) return;
        double dx = args.GetPosition(_deck).X - start.X;
        if (Math.Abs(dx) < 8) return;
        if (!_deck.IsMouseCaptured) _deck.CaptureMouse();
        _deckMotion.Snap(Math.Clamp(_dragOrigin - dx / _dragStep, -.4, _cards.Count - .6));
    }

    private void OnDeckRelease(object sender, MouseButtonEventArgs args)
    {
        if (_deck.IsMouseCaptured) { _deck.ReleaseMouseCapture(); SetFront((int)Math.Round(_deckPosition)); args.Handled = true; }
        _dragStart = null;
    }

    private string? _pendingTitle;

    // The deck title changes with a short fade (切换账号 ↔ 切换角色).
    private void SetDeckTitle(string text)
    {
        if ((_pendingTitle ?? _deckTitle.Text) == text) return;
        if (!MotionPreferences.AllowsAnimation || !_deckTitle.IsLoaded || _deckTitle.Text == text) {
            _pendingTitle = null;
            _deckTitle.BeginAnimation(UIElement.OpacityProperty, null);
            _deckTitle.Text = text;
            return;
        }
        _pendingTitle = text;
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(110));
        fade.Completed += (_, _) =>
        {
            if (_disposed || _pendingTitle != text) return;
            _pendingTitle = null;
            _deckTitle.Text = text;
            _deckTitle.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        };
        _deckTitle.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
