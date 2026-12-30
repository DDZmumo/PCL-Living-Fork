// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using static PCL.GlassAccountWorkspace;
#if PCLLF_CLASSIC
using SkinLoaders = PCL.PageLaunchLeft;
#else
using SkinLoaders = PCL.LauncherSkinLoaders;
#endif

namespace PCL;

/// <summary>
/// Skin library page of the account workspace. Side card: the selected skin in 3D (drag to turn), its name, the
/// classic / slim switch and "apply to account". Scene: 皮肤 / 披风 tabs over a grid of full-body cards, with import,
/// folder, rename and delete. Applying follows the account: offline characters get the local texture service,
/// Microsoft accounts upload (capes: choose one the account owns), third-party logins open the site's wardrobe.
/// All files and account operations go through <see cref="SkinLibraryApplicationService"/>.
/// </summary>
internal sealed class GlassSkinLibrary : IDisposable
{
    private const string FolderGlyph = "M3,7 V18 A1,1 0 0 0 4,19 H20 A1,1 0 0 0 21,18 V9 A1,1 0 0 0 20,8 H12 L10,5 H4 A1,1 0 0 0 3,6 Z";
    private const string ImportGlyph = "M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19";
    private const string RenameGlyph = "M4,20 H8 L19,9 15,5 4,16 Z";
    private const string TrashGlyph = "M5,7 H19 M10,7 V5 H14 V7 M7,7 L8,20 H16 L17,7";
    private const string RefreshGlyph = "M19,8 A8,8 0 1 0 20,13 M19,3 V8 H14";
    private const string AccountGlyph = "M12,12 A4,4 0 1 0 12,4 A4,4 0 1 0 12,12 M4,20 A8,6 0 0 1 20,20";

    private readonly SkinLibraryApplicationService _library;
    private readonly Func<SkinLibraryTarget, CancellationToken, Task<IReadOnlyList<MicrosoftCape>>> _readMicrosoftCapes;
    private readonly Func<bool> _darkText;
    private readonly Action _back;
    private readonly GlassSkinViewer _viewer = new() { Height = 250 };
    private readonly TextBlock _name = Text("", 19, FontWeights.SemiBold), _meta = Text("", 12.5, FontWeights.Normal, secondary: true);
    private readonly TextBlock _target = Text("", 12, FontWeights.Normal, secondary: true);
    private readonly StackPanel _models = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _apply, _resetOfflineSkin, _offlineRolePicker;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _grid = new() { Margin = new Thickness(0, 2, 0, 12) };
    private readonly StackPanel _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    // The empty-library message sits on a frosted card so it reads clearly over any wallpaper.
    private Border _emptyCard = null!;
    private readonly SkinGallery _gallery;
    private (string Source, uint[] Pixels, SkinModel Model)? _wornSkin;
    private SkinTextureKind _kind = SkinTextureKind.Skin;
    private string? _selectedSkin, _selectedCape;
    // Keep only file choices and identity fields across visits, never the account snapshot or its images.
    private readonly record struct PreviewOwner(AccountProvider? Provider, string? Name, string? ProfileId, string? Server);
    private PreviewOwner CurrentOwner => new(_account.Target?.Provider, _account.Target?.Name, _account.Target?.ProfileId, _account.Target?.Server);
    private (PreviewOwner Owner, string? Skin, string? Cape)? _savedPreview;
    private SkinLibraryEntry[] _entries = [];
    private IReadOnlyList<MicrosoftCape>? _microsoftCapes;
    private SkinLibraryAccount _account = new(null, null, false, new(), null);
    private bool _closed;
    private string? _offlinePlayer;
    private CancellationTokenSource? _work;
    private long _selectionRevision;
    private bool _busy;

    internal FrameworkElement Side { get; }
    internal FrameworkElement Scene { get; }

    internal GlassSkinLibrary(Func<bool> darkText, Action back,
        Func<SkinLibraryTarget, CancellationToken, Task<IReadOnlyList<MicrosoftCape>>>? readMicrosoftCapes = null,
        SkinLibraryApplicationService? library = null)
    {
        _darkText = darkText; _back = back;
        _gallery = new(_grid, RefreshViewer);
        _library = library ?? LauncherApplicationServices.SkinLibrary;
        _readMicrosoftCapes = readMicrosoftCapes ?? _library.GetMicrosoftCapesAsync;
        _apply = Pill(LauncherText.Get("应用到账号"), PillKind.Primary, () => _ = ApplyAsync());
        _offlineRolePicker = Pill(LauncherText.Get("选择离线角色"), PillKind.Plain, () => BuildOfflineRoleMenu().Show());
        _offlineRolePicker.Visibility = Visibility.Collapsed;
        _offlineRolePicker.Margin = new Thickness(0, 0, 0, 8);
        ((TextBlock)_offlineRolePicker.Content).TextTrimming = TextTrimming.CharacterEllipsis;
        _resetOfflineSkin = Pill(LauncherText.Get("恢复默认皮肤"), PillKind.Plain, ResetOfflineSkin);
        _resetOfflineSkin.Visibility = Visibility.Collapsed;
        _resetOfflineSkin.Margin = new Thickness(0, 6, 0, 0);
        Side = BuildSide();
        Scene = BuildScene();
#if PCLLF_CLASSIC
        // The classic glass host collapses the scene at the end of its exit animation.
        Scene.IsVisibleChanged += (_, _) =>
        {
            if (!Scene.IsVisible)
                Scene.Dispatcher.InvokeAsync(() => { if (Scene.Visibility == Visibility.Collapsed) Close(); });
        };
#endif
    }

    // ---------- Layout ----------

    private FrameworkElement BuildSide()
    {
        var root = new Grid { Margin = new Thickness(16, 18, 16, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // Top-left back button, then the title: the way out is where every page puts it.
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var back = IconButton("M14,6 L8,12 14,18", LauncherText.Get("返回游戏账号"), () => _back(), 32);
        back.Margin = new Thickness(-4, 0, 10, 0); back.VerticalAlignment = VerticalAlignment.Center;
        var title = Text(LauncherText.Get("皮肤库"), 20, FontWeights.SemiBold); title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(back); header.Children.Add(title);
        root.Children.Add(header);

        var stage = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        // A soft pool of light under the model.
        var floor = new Ellipse { Width = 150, Height = 26, Margin = new Thickness(0, -26, 0, 0), IsHitTestVisible = false,
            Fill = new RadialGradientBrush(Color.FromArgb(70, 0, 0, 0), Colors.Transparent) };
        stage.Children.Add(_viewer); stage.Children.Add(floor);
        _name.HorizontalAlignment = HorizontalAlignment.Center; _name.Margin = new Thickness(0, 8, 0, 0); _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _meta.HorizontalAlignment = HorizontalAlignment.Center; _meta.Margin = new Thickness(0, 3, 0, 0);
        stage.Children.Add(_name); stage.Children.Add(_meta); stage.Children.Add(_models);
        Grid.SetRow(stage, 1); root.Children.Add(stage);

        var footer = new StackPanel();
        _apply.HorizontalAlignment = HorizontalAlignment.Stretch; _apply.Height = 38;
        _target.HorizontalAlignment = HorizontalAlignment.Center; _target.Margin = new Thickness(0, 8, 0, 0); _target.TextTrimming = TextTrimming.CharacterEllipsis;
        footer.Children.Add(_offlineRolePicker);
        footer.Children.Add(_apply);
        footer.Children.Add(_resetOfflineSkin);
        footer.Children.Add(_target);
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        return root;
    }

    private FrameworkElement BuildScene()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        // The right end stays clear of the window's minimise / close capsule, which sits over the scene's top-right corner.
        var header = new DockPanel { Margin = new Thickness(4, 6, 116, 14), LastChildFill = false };
        var title = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var frost = new GlassSurface();
        frost.SetResourceReference(FrameworkElement.StyleProperty, "GlassPageTitleFrost");
        title.Children.Add(frost);
        title.Children.Add(Text(LauncherText.Get("皮肤库"), 22, FontWeights.SemiBold));
        header.Children.Add(title);
        header.Children.Add(Frosted(_tabs));
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(tools, Dock.Right);
        foreach (Button tool in new[]
        {
            IconButton(ImportGlyph, LauncherText.Get("导入 PNG"), Import, 34),
            IconButton(AccountGlyph, LauncherText.Get("导入当前账号的皮肤"), () => ImportCurrent(), 34),
            IconButton(FolderGlyph, LauncherText.Get("打开文件夹"), () => ModBase.OpenExplorer(_library.DirectoryFor(_kind)), 34),
            IconButton(RefreshGlyph, LauncherText.Get("刷新"), () => Reload(refreshMicrosoftCapes: true), 34)
        }) { tool.Margin = new Thickness(tools.Children.Count == 0 ? 0 : 4, 0, 0, 0); tools.Children.Add(tool); }
        FrameworkElement toolBar = Frosted(tools);
        DockPanel.SetDock(toolBar, Dock.Right);
        header.Children.Add(toolBar);
        root.Children.Add(header);

        var scroller = new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(4, 0, 4, 0) };
        SmoothScroll.SetIsEnabled(scroller, true);
        var body = new Grid();
        _emptyCard = Card(new Thickness(32, 26, 32, 26));
        _emptyCard.Child = _empty;
        _emptyCard.HorizontalAlignment = HorizontalAlignment.Center; _emptyCard.VerticalAlignment = VerticalAlignment.Center;
        _emptyCard.MinWidth = 320; _emptyCard.Visibility = Visibility.Collapsed;
        body.Children.Add(scroller); body.Children.Add(_emptyCard);
        Grid.SetRow(body, 1); root.Children.Add(body);
        // Files dropped on the page are imported.
        root.AllowDrop = true;
        root.Drop += (_, args) => { if (args.Data.GetData(DataFormats.FileDrop) is string[] files) _ = ImportFilesAsync(files); };
        return root;
    }

    // A frosted capsule behind a row of pills or icon buttons, so they read over any wallpaper.
    private static FrameworkElement Frosted(Panel row)
    {
        var capsule = Card(new Thickness(4));
        capsule.CornerRadius = new CornerRadius(CapsuleRadius);
        capsule.VerticalAlignment = VerticalAlignment.Center;
        if (row.Parent is Panel owner) owner.Children.Remove(row);
        capsule.Child = row;
        if (row is StackPanel { Children.Count: > 0 } && row.Children[^1] is FrameworkElement last) last.Margin = new Thickness(last.Margin.Left, 0, 0, 0);
        return capsule;
    }

    // ---------- State ----------

    /// <summary>Called when the page opens: re-reads the account and the library.</summary>
    internal void Open()
    {
        _closed = false;
        _offlinePlayer = null;
        RefreshAccount(updateContent: false);
        if (_savedPreview is { } saved && saved.Owner == CurrentOwner)
        {
            _selectedSkin = saved.Skin ?? _selectedSkin;
            _selectedCape = saved.Cape ?? _selectedCape;
        }
        _savedPreview = null;
        Reload();
    }

    /// <summary>Periodic refresh while the page is open: follows account switches.</summary>
    internal void Refresh() { if (!_closed) RefreshAccount(); }

    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _selectionRevision++;
        _work?.Cancel();
        _work?.Dispose();
        _work = null;
        _gallery.Close();
        _grid.Children.Clear();
        _viewer.Show(null, SkinModel.Classic, null);
        _wornSkin = null;
        _entries = [];
        _offlinePlayer = null;
        _microsoftCapes = null;
        // Worn files follow the latest binding when we reopen. Only manual previews should override it.
        var worn = _account.OfflineAppearance;
        string? skin = _selectedSkin == worn.SkinId ? null : _selectedSkin;
        string? cape = _selectedCape == worn.CapeId ? null : _selectedCape;
        _savedPreview = skin is null && cape is null ? null : (CurrentOwner, skin, cape);
        _selectedSkin = _selectedCape = null;
        _account = new(null, null, false, new(), null);
    }

    private void RefreshAccount(bool updateContent = true)
    {
        var previous = _account;
        try { _account = _library.ReadAccount(_offlinePlayer); }
        catch (Exception error) { Logger.Warn(error, "读取皮肤库账号失败"); return; }
        if (_account.Target is not { Provider: AccountProvider.Offline } role || role.Name != _offlinePlayer)
            _offlinePlayer = null;
        if (previous == _account) return;

        bool targetChanged = previous.Target != _account.Target;
        bool bindingsChanged = previous.OfflineAppearance != _account.OfflineAppearance;
        // Follow external changes to the worn item without replacing a different manual preview.
        if (targetChanged || bindingsChanged && (_selectedSkin is null || _selectedSkin == previous.OfflineAppearance.SkinId))
            _selectedSkin = _account.OfflineAppearance.SkinId;
        if (targetChanged || bindingsChanged && (_selectedCape is null || _selectedCape == previous.OfflineAppearance.CapeId))
            _selectedCape = _account.OfflineAppearance.CapeId;
        _wornSkin = null;
        bool appearanceChanged = previous.Appearance != _account.Appearance &&
            !ReferenceEquals(_microsoftCapes, _account.Appearance?.Capes);
        if (targetChanged || appearanceChanged) _microsoftCapes = _account.Appearance?.Capes;
        if (!updateContent) return;
        if (targetChanged || bindingsChanged || appearanceChanged) Reload(); else RefreshSide();
    }

    private GlassActionMenu BuildOfflineRoleMenu()
    {
        var menu = new GlassActionMenu(_offlineRolePicker, _darkText()) { Placement = PlacementMode.Bottom };
        foreach (string player in SkinLibraryApplicationService.ReadOfflinePlayers())
            menu.AddCommand(LauncherText.Format("角色 {0}", player), () =>
            {
                _offlinePlayer = player;
                RefreshAccount();
            }, check: _account.Target?.Name == player);
        return menu;
    }

    private string ProviderLabel(AccountProvider provider) => provider switch
    {
        AccountProvider.Offline => LauncherText.Get("离线"), AccountProvider.Microsoft => LauncherText.Get("正版"), AccountProvider.Auth => LauncherText.Get("外置登录"), AccountProvider.Nide => LauncherText.Get("统一通行证"), _ => ""
    };

    private void RefreshTabs()
    {
        _tabs.Children.Clear();
        foreach ((string label, SkinTextureKind kind) in new[] { (LauncherText.Get("皮肤"), SkinTextureKind.Skin), (LauncherText.Get("披风"), SkinTextureKind.Cape) })
        {
            var tab = Pill(label, _kind == kind ? PillKind.Primary : PillKind.Plain, () => {
                if (_kind == kind) return;
                _kind = kind;
                _viewer.TurnTo(kind == SkinTextureKind.Cape ? 156 : -24);
                Reload();
            });
            tab.Margin = new Thickness(0, 0, 6, 0);
            _tabs.Children.Add(tab);
        }
    }

    private bool MicrosoftCapes => _kind == SkinTextureKind.Cape && _account.Target?.Provider == AccountProvider.Microsoft;

    private void Reload(bool refreshMicrosoftCapes = false)
    {
        _selectionRevision++;
        RefreshGallery(refreshMicrosoftCapes);
    }

    private void RefreshGallery(bool refreshMicrosoftCapes)
    {
        if (_closed) return;
        RefreshTabs();
        _work?.Cancel();
        _work?.Dispose();
        _work = new CancellationTokenSource();
        CancellationToken token = _work.Token;
        _gallery.Begin(_library, token, refreshMicrosoftCapes);
        _capesRequested = false;
        if (refreshMicrosoftCapes) _wornSkin = null;
        if (MicrosoftCapes)
        {
            _entries = [];
            _ = LoadMicrosoftCapes(token, refreshMicrosoftCapes);
            return;
        }
        try { _entries = _library.List(_kind).ToArray(); }
        catch (Exception error) { Logger.Warn(error, "读取皮肤库失败"); _entries = Array.Empty<SkinLibraryEntry>(); }
        if (_kind == SkinTextureKind.Skin && (_selectedSkin is null || _entries.All(entry => entry.Id != _selectedSkin)))
            _selectedSkin = _account.OfflineAppearance.SkinId is { } used && _entries.Any(entry => entry.Id == used) ? used : _entries.FirstOrDefault()?.Id;
        if (_kind == SkinTextureKind.Cape && _selectedCape is not null && _entries.All(entry => entry.Id != _selectedCape)) _selectedCape = null;
        BuildCards();
        RefreshSide();
    }

    // ---------- Cards ----------

    private void BuildCards()
    {
        _grid.Children.Clear();
        bool empty = _entries.Length == 0;
        _empty.Children.Clear();
        _emptyCard.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            var heading = Text(_kind == SkinTextureKind.Skin ? LauncherText.Get("皮肤库是空的") : LauncherText.Get("还没有披风"), 18, FontWeights.SemiBold); heading.HorizontalAlignment = HorizontalAlignment.Center;
            var note = Text(_kind == SkinTextureKind.Skin ? LauncherText.Get("导入 64×64 或 64×32 的 PNG 皮肤，也可以直接拖到这里") : LauncherText.Get("导入 64×32（或其整数倍）的 PNG 披风"), 12.5, FontWeights.Normal, secondary: true);
            note.HorizontalAlignment = HorizontalAlignment.Center; note.Margin = new Thickness(0, 6, 0, 16);
            var import = Pill(LauncherText.Get("导入"), PillKind.Primary, Import); import.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.Children.Add(heading); _empty.Children.Add(note); _empty.Children.Add(import);
            StaggeredEntrance.Play(new UIElement[] { _emptyCard });
            return;
        }
        if (_kind == SkinTextureKind.Cape && _account.Target?.Provider == AccountProvider.Offline)
            _grid.Children.Add(NoCapeCard(_account.OfflineAppearance.CapeId is null, () => ApplyOfflineCape(null)));
        foreach (SkinLibraryEntry entry in _entries) _grid.Children.Add(EntryCard(entry));
        StaggeredEntrance.Play(_grid.Children.OfType<UIElement>().Take(18));
    }

    private FrameworkElement EntryCard(SkinLibraryEntry entry)
    {
        bool skin = entry.Kind == SkinTextureKind.Skin;
        bool inUse = skin ? _account.OfflineAppearance.SkinId == entry.Id : _account.OfflineAppearance.CapeId == entry.Id;
        bool selected = skin ? _selectedSkin == entry.Id : _selectedCape == entry.Id;
        var picture = new Image { Width = skin ? 62 : 60, Height = skin ? 120 : 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(picture, skin ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);
        var name = Text(entry.Name, 13.5, FontWeights.SemiBold); name.HorizontalAlignment = HorizontalAlignment.Center; name.TextTrimming = TextTrimming.CharacterEllipsis; name.Margin = new Thickness(0, 10, 0, 0);
        string detail = skin ? (entry.Model == SkinModel.Slim ? LauncherText.Get("纤细") : LauncherText.Get("经典")) + " · " + entry.Width + "×" + entry.Height : entry.Width + "×" + entry.Height;
        var meta = Text(inUse ? LauncherText.Format("使用中 · {0}", detail) : detail, 11.5, FontWeights.Normal, secondary: true); meta.HorizontalAlignment = HorizontalAlignment.Center; meta.Margin = new Thickness(0, 2, 0, 0);
        var stack = new StackPanel();
        stack.Children.Add(picture); stack.Children.Add(name); stack.Children.Add(meta);
        var card = CardShell(stack, selected, entry.Name, () => Select(entry));
        card.Tag = entry.Id;
        AttachTools(card, entry, name, meta);
        _gallery.Track(card, picture, entry);
        return card;
    }

    // Card chrome: frosted rounded tile, accent outline when selected, a small lift on hover and press feedback.
    private Border CardShell(UIElement content, bool selected, string name, Action click)
    {
        var card = Card(new Thickness(12, 14, 12, 12));
        card.Width = 132; card.Margin = new Thickness(0, 0, 12, 12); card.Cursor = Cursors.Hand;
        // GlassSurface paints nothing itself (its frost is a separate layer that ignores the pointer), so only the drawn
        // parts of the content counted as "on the card": crossing a gap on the way to the hover tools left the card and
        // hid them, and clicking a blank spot did nothing. A transparent backing over the whole card, padding included,
        // makes every point of it hoverable and clickable.
        Thickness padding = card.Padding;
        if (content is FrameworkElement inner)
            inner.Margin = new Thickness(inner.Margin.Left + padding.Left, inner.Margin.Top + padding.Top, inner.Margin.Right + padding.Right, inner.Margin.Bottom + padding.Bottom);
        card.Child = new Grid { Background = Brushes.Transparent, Margin = new Thickness(-padding.Left, -padding.Top, -padding.Right, -padding.Bottom), Children = { content } };
        Selector.SetIsSelected(card, selected);
        if (selected) { card.BorderThickness = new Thickness(2); card.SetResourceReference(Border.BorderBrushProperty, "GlassAccentBrush"); }
        var lift = new TranslateTransform();
        card.RenderTransform = lift;
        var motion = new SpringMotion(card, 0, value => lift.Y = -3 * value, new SpringParameters(.3, .8));
        card.MouseEnter += (_, _) => motion.Retarget(1, !MotionPreferences.AllowsAnimation);
        card.MouseLeave += (_, _) => motion.Retarget(0, !MotionPreferences.AllowsAnimation);
        card.MouseLeftButtonUp += (_, args) => { if (args.OriginalSource is DependencyObject source && FindButton(source, card)) return; click(); };
        AutomationProperties.SetName(card, name);
        card.SetValue(PCLLF.Wpf.Glass.GlassLauncherView.PreventWindowDragProperty, true);
        return card;
    }

    private static bool FindButton(DependencyObject source, DependencyObject stop)
    {
        for (DependencyObject? item = source; item is not null && !ReferenceEquals(item, stop); item = VisualTreeHelper.GetParent(item))
            if (item is ButtonBase or TextBoxBase) return true;
        return false;
    }

    // Rename and delete appear on hover at the card's top corners; delete asks once more ("删除?") before removing.
    private void AttachTools(Border card, SkinLibraryEntry entry, TextBlock name, TextBlock meta)
    {
        var host = new Grid();
        var content = (UIElement)card.Child;
        card.Child = null;
        host.Children.Add(content);
        var rename = IconButton(RenameGlyph, LauncherText.Get("重命名"), () => BeginRename(card, entry, name), 30);
        var delete = IconButton(TrashGlyph, LauncherText.Get("删除"), () => { }, 30);
        rename.HorizontalAlignment = HorizontalAlignment.Left; delete.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (Button tool in new[] { rename, delete }) { tool.VerticalAlignment = VerticalAlignment.Top; tool.Margin = new Thickness(-4, -6, -4, 0); /* inside the card, so the pointer never leaves it while on them */ tool.Opacity = 0; tool.IsHitTestVisible = false; host.Children.Add(tool); }
        var reveal = new SpringMotion(host, 0, value => { foreach (Button tool in new[] { rename, delete }) { tool.Opacity = Math.Clamp(value, 0, 1); tool.IsHitTestVisible = value > .5; } }, new SpringParameters(.28, 1));
        bool armed = false;
        string original = meta.Text;
        var disarm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        void Disarm() { disarm.Stop(); armed = false; meta.Text = original; meta.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush"); }
        disarm.Tick += (_, _) => Disarm();
        delete.Click += (_, _) =>
        {
            if (!armed)
            {
                armed = true; meta.Text = LauncherText.Get("再点一次删除");
                meta.Foreground = new SolidColorBrush(_darkText() ? Color.FromRgb(196, 43, 28) : Color.FromRgb(255, 128, 118));
                disarm.Start(); return;
            }
            Disarm();
            Remove(entry, card);
        };
        card.MouseEnter += (_, _) => reveal.Retarget(1, !MotionPreferences.AllowsAnimation);
        card.MouseLeave += (_, _) =>
        {
            if (card.IsMouseOver) return; // moving onto the card's own buttons is still "on the card"
            reveal.Retarget(0, !MotionPreferences.AllowsAnimation);
            if (armed) Disarm();
        };
        card.Child = host;
    }

    private void BeginRename(Border card, SkinLibraryEntry entry, TextBlock name)
    {
        if (name.Parent is not StackPanel stack) return;
        int index = stack.Children.IndexOf(name);
        var box = RenameBox(entry.Name, name.Margin);
        AutomationProperties.SetName(box, entry.Kind == SkinTextureKind.Skin ? LauncherText.Get("皮肤名称") : LauncherText.Get("披风名称"));
        stack.Children.RemoveAt(index); stack.Children.Insert(index, box);
        bool done = false;
        void Finish(bool commit)
        {
            if (done) return; done = true;
            string value = box.Text.Trim();
            stack.Children.Remove(box); stack.Children.Insert(index, name);
            if (!commit || value.Length == 0 || value == entry.Name) return;
            try
            {
                SkinLibraryEntry renamed = _library.Rename(entry.Id, value, entry.Kind);
                if (entry.Kind == SkinTextureKind.Skin)
                {
                    if (_selectedSkin == entry.Id) _selectedSkin = renamed.Id;
                }
                else
                {
                    if (_selectedCape == entry.Id) _selectedCape = renamed.Id;
                }
                RefreshAccount(updateContent: false); Reload();
            }
            catch (Exception error) { ModMain.Hint(LauncherText.Format("重命名失败：{0}", error.Message), ModMain.HintType.Red); }
        }
        box.KeyDown += (_, args) => { if (args.Key == Key.Enter) Finish(true); else if (args.Key == Key.Escape) Finish(false); };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    private void Remove(SkinLibraryEntry entry, Border card)
    {
        try { _library.Remove(entry.Id, entry.Kind); }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("删除失败：{0}", error.Message), ModMain.HintType.Red); return; }
        // Stop pending thumbnail publications before the fade detaches the card.
        card.Tag = null;
        _selectionRevision++;
        if (entry.Kind == SkinTextureKind.Skin)
        {
            if (_selectedSkin == entry.Id) _selectedSkin = null;
        }
        else
        {
            if (_selectedCape == entry.Id) _selectedCape = null;
        }
        // The card lifts away and fades, then the grid settles.
        var lift = card.RenderTransform as TranslateTransform ?? new TranslateTransform();
        card.RenderTransform = lift; card.IsHitTestVisible = false;
        var leave = new SpringMotion(card, 0, value => { lift.Y = -40 * value; card.Opacity = 1 - Math.Clamp(value, 0, 1); }, new SpringParameters(.32, 1));
        leave.Retarget(1, !MotionPreferences.AllowsAnimation);
        var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MotionPreferences.AllowsAnimation ? 260 : 0) };
        var work = _work;
        later.Tick += (_, _) =>
        {
            later.Stop();
            if (work != _work || _closed) return;
            RefreshAccount(updateContent: false);
            Reload();
        };
        later.Start();
    }

    private Border NoCapeCard(bool active, Action choose)
    {
        var slot = new Border { Width = 60, Height = 96, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.4), HorizontalAlignment = HorizontalAlignment.Center };
        slot.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        var cross = Glyph("M7,7 L17,17 M17,7 L7,17", 18); cross.HorizontalAlignment = HorizontalAlignment.Center; cross.VerticalAlignment = VerticalAlignment.Center; cross.Opacity = .6;
        slot.Child = cross;
        var title = Text(LauncherText.Get("不显示披风"), 13.5, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 10, 0, 0);
        var meta = Text(active ? LauncherText.Get("使用中") : LauncherText.Get("隐藏披风"), 11.5, FontWeights.Normal, secondary: true); meta.HorizontalAlignment = HorizontalAlignment.Center; meta.Margin = new Thickness(0, 2, 0, 0);
        var stack = new StackPanel(); stack.Children.Add(slot); stack.Children.Add(title); stack.Children.Add(meta);
        return CardShell(stack, active && (MicrosoftCapes || _selectedCape is null), LauncherText.Get("不显示披风"), choose);
    }

    // Microsoft capes come from the account itself: one card per cape it owns, plus "不显示披风".
    private async Task LoadMicrosoftCapes(CancellationToken token, bool refresh)
    {
        if (_microsoftCapes is null) _grid.Children.Clear();
        _emptyCard.Visibility = Visibility.Collapsed;
        RefreshSide();
        if (_account.Target is not { } target) return;
        try
        {
            var capes = _microsoftCapes;
            if (refresh || capes is null) capes = await _readMicrosoftCapes(target, token);
            if (token.IsCancellationRequested || _account.Target != target) return;
            _microsoftCapes = capes;
            ShowMicrosoftCapes(target);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && _account.Target == target)
            {
                if (_microsoftCapes is not null) ShowMicrosoftCapes(target);
                ModMain.Hint(LauncherText.Format("读取正版披风失败：{0}", error.Message), ModMain.HintType.Red);
            }
        }
    }

    private void ShowMicrosoftCapes(SkinLibraryTarget target)
    {
        _gallery.ClearTiles();
        _grid.Children.Clear();
        IReadOnlyList<MicrosoftCape> capes = _microsoftCapes ?? Array.Empty<MicrosoftCape>();
        _grid.Children.Add(NoCapeCard(capes.All(cape => !cape.Active), () => _ = ApplyMicrosoftCape(target, null)));
        foreach (MicrosoftCape cape in capes)
        {
            var picture = new Image { Width = 60, Height = 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
            var title = Text(cape.Name, 13.5, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center; title.TextTrimming = TextTrimming.CharacterEllipsis; title.Margin = new Thickness(0, 10, 0, 0);
            var meta = Text(cape.Active ? LauncherText.Get("使用中") : LauncherText.Get("正版披风"), 11.5, FontWeights.Normal, secondary: true); meta.HorizontalAlignment = HorizontalAlignment.Center; meta.Margin = new Thickness(0, 2, 0, 0);
            var stack = new StackPanel(); stack.Children.Add(picture); stack.Children.Add(title); stack.Children.Add(meta);
            MicrosoftCape chosen = cape;
            var card = CardShell(stack, cape.Active, cape.Name, () => _ = ApplyMicrosoftCape(target, chosen.Id));
            _grid.Children.Add(card);
            if (cape.Texture is { } uri) _gallery.Track(card, picture, remote: uri);
        }
        StaggeredEntrance.Play(_grid.Children.OfType<UIElement>().Take(18));
        RefreshSide();
    }

    // ---------- Side card ----------

    private void Select(SkinLibraryEntry entry)
    {
        _selectionRevision++;
        if (entry.Kind == SkinTextureKind.Skin) _selectedSkin = entry.Id; else _selectedCape = entry.Id;
        foreach (Border card in _grid.Children.OfType<Border>())
        {
            bool on = Equals(card.Tag, entry.Id);
            if (Selector.GetIsSelected(card) == on) continue;
            Selector.SetIsSelected(card, on);
            card.BorderThickness = new Thickness(on ? 2 : 1);
            card.SetResourceReference(Border.BorderBrushProperty, on ? "GlassAccentBrush" : "GlassOutlineBrush");
        }
        RefreshSide();
    }

    private SkinLibraryEntry? SelectedEntry =>
        _entries.FirstOrDefault(entry => entry.Id == (_kind == SkinTextureKind.Skin ? _selectedSkin : _selectedCape));

    private void RefreshSide()
    {
        if (_closed) return;
        SkinLibraryEntry? entry = SelectedEntry;
        RefreshViewer();
        _models.Children.Clear();
        if (_kind == SkinTextureKind.Skin && entry is not null)
        {
            _name.Text = entry.Name;
            _meta.Text = entry.Width + "×" + entry.Height + (_account.OfflineAppearance.SkinId == entry.Id ? " · " + LauncherText.Get("使用中") : "");
            foreach ((string label, SkinModel model) in new[] { (LauncherText.Get("经典"), SkinModel.Classic), (LauncherText.Get("纤细"), SkinModel.Slim) })
            {
                var pill = Pill(label, entry.Model == model ? PillKind.Primary : PillKind.Plain, () => SetModel(entry, model));
                pill.Height = 30; pill.Margin = new Thickness(3, 0, 3, 0);
                _models.Children.Add(pill);
            }
        }
        else if (_kind == SkinTextureKind.Cape && entry is not null) { _name.Text = entry.Name; _meta.Text = LauncherText.Get("披风") + " · " + entry.Width + "×" + entry.Height; }
        else if (MicrosoftCapes) { _name.Text = LauncherText.Get("正版披风"); _meta.Text = LauncherText.Get("在右侧选择要显示的披风"); }
        else {
            _name.Text = _entries.Length == 0
                ? (_kind == SkinTextureKind.Skin ? LauncherText.Get("还没有皮肤") : LauncherText.Get("还没有披风"))
                : (_kind == SkinTextureKind.Skin ? LauncherText.Get("选择一个皮肤") : LauncherText.Get("选择一个披风"));
            _meta.Text = "";
        }

        SkinLibraryTarget? target = _account.Target;
        bool offline = target?.Provider == AccountProvider.Offline;
        bool showRolePicker = offline || target is null && SkinLibraryApplicationService.ReadOfflinePlayers().Length > 0;
        _offlineRolePicker.Visibility = showRolePicker ? Visibility.Visible : Visibility.Collapsed;
        _offlineRolePicker.IsEnabled = !_busy;
        ((TextBlock)_offlineRolePicker.Content).Text = offline ? LauncherText.Format("离线角色 · {0} ▾", target!.Name) : LauncherText.Get("选择离线角色 ▾");
        AutomationProperties.SetName(_offlineRolePicker, LauncherText.Get("选择离线角色"));
        AutomationProperties.SetItemStatus(_offlineRolePicker, offline ? target!.Name : string.Empty);
        _target.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
        _target.Text = target is null ? LauncherText.Get("当前没有可以应用的角色") : LauncherText.Format("应用到：{0} · {1}", target.Name, ProviderLabel(target.Provider));
        string label2 = target?.Provider switch
        {
            AccountProvider.Auth => LauncherText.Get("在网站衣柜中上传"),
            AccountProvider.Nide => LauncherText.Get("由统一通行证网站管理"),
            AccountProvider.Microsoft when _kind == SkinTextureKind.Cape => LauncherText.Get("在右侧选择正版披风"),
            AccountProvider.Microsoft => LauncherText.Get("上传到正版账号"),
            AccountProvider.Offline => LauncherText.Get("应用到此角色"),
            _ => LauncherText.Get("应用到账号")
        };
        ((TextBlock)_apply.Content).Text = _busy ? LauncherText.Get("正在应用…") : label2;
        AutomationProperties.SetName(_apply, ((TextBlock)_apply.Content).Text);
        _apply.IsEnabled = !_busy && target is not null && target.Provider != AccountProvider.Nide && !MicrosoftCapes &&
            (target.Provider == AccountProvider.Auth || entry is not null);
        _resetOfflineSkin.Visibility = _kind == SkinTextureKind.Skin && target?.Provider == AccountProvider.Offline &&
            _account.OfflineAppearance.SkinId is not null ? Visibility.Visible : Visibility.Collapsed;
        _resetOfflineSkin.IsEnabled = !_busy;
    }

    private void RefreshViewer()
    {
        if (_closed) return;
        string? skinId = _selectedSkin ?? _account.OfflineAppearance.SkinId;
        var skin = _gallery.Skin(skinId, _kind == SkinTextureKind.Skin ? SelectedEntry?.Model : null);
        var cape = ViewerCape();
        if (skin is { } shown)
            _viewer.Show(shown.Pixels, shown.Model, cape);
        else if (_kind == SkinTextureKind.Cape && ReadWornSkin() is { } worn)
            _viewer.Show(worn.Pixels, worn.Model, cape);
        else _viewer.Show(null, SkinModel.Classic, null);
    }

    private (string Source, uint[] Pixels, SkinModel Model)? ReadWornSkin()
    {
        try
        {
            string source = _library.WornSkinSource(_account.Target);
            if (_wornSkin?.Source != source)
            {
                var (pixels, model) = _library.ReadWornSkin(_account.Target, source);
                _wornSkin = (source, pixels, model);
            }
            return _wornSkin;
        }
        catch (Exception error) { Logger.Info(error, "读取披风预览所用皮肤失败"); return null; }
    }

    // The cape shown on the model: the one picked in the cape tab, else the cape the account currently wears.
    private BitmapSource? ViewerCape()
    {
        if (_account.Target is { Provider: AccountProvider.Microsoft } target)
        {
            if (_microsoftCapes is null && !MicrosoftCapes && _work is not null)
                _ = PreloadMicrosoftCapes(target, _work.Token);
            return _gallery.Cape(remote: _microsoftCapes?.FirstOrDefault(cape => cape.Active)?.Texture);
        }
        return _gallery.Cape(_kind == SkinTextureKind.Cape && _selectedCape is { } picked
            ? picked : _account.OfflineAppearance.CapeId);
    }

    private bool _capesRequested;
    private async Task PreloadMicrosoftCapes(SkinLibraryTarget target, CancellationToken token)
    {
        if (_capesRequested) return;
        _capesRequested = true;
        try
        {
            var capes = await _readMicrosoftCapes(target, token);
            if (token.IsCancellationRequested || _account.Target != target || _microsoftCapes is not null) return;
            _microsoftCapes = capes;
            RefreshViewer();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Logger.Info(error, "读取正版披风失败"); }
    }

    private void SetModel(SkinLibraryEntry entry, SkinModel model)
    {
        if (_kind != SkinTextureKind.Skin || entry.Kind != _kind) return;
        int index = Array.FindIndex(_entries, item => item.Id == entry.Id);
        if (index < 0 || _entries[index].Model == model) return;
        SkinLibraryEntry updated;
        try { updated = _library.SetModel(entry.Id, model); }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("切换模型失败：{0}", error.Message), ModMain.HintType.Red); RefreshSide(); return; }

        _selectionRevision++;
        _entries[index] = updated;
        _gallery.Remove((FrameworkElement)_grid.Children[index]);
        var replacement = EntryCard(updated);
        _grid.Children.RemoveAt(index);
        _grid.Children.Insert(index, replacement);
        if (_selectedSkin == entry.Id) RefreshSide();
    }

    // ---------- Import ----------

    private void Import()
    {
        var picker = new OpenFileDialog { Title = _kind == SkinTextureKind.Skin ? LauncherText.Get("导入皮肤") : LauncherText.Get("导入披风"), Filter = LauncherText.Get("PNG 图片") + "|*.png", Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog(Window.GetWindow(Scene)) == true) _ = ImportFilesAsync(picker.FileNames);
    }

    private Task ImportFilesAsync(string[] files)
    {
        var kind = _kind;
        long revision = ++_selectionRevision;
        return SkinGallery.ImportAsync(_library, files, kind, id =>
        {
            if (_closed || _kind != kind) return;
            // Keep completed imports visible, but only the most recent user action may select.
            if (_selectionRevision == revision)
            {
                if (kind == SkinTextureKind.Skin) _selectedSkin = id; else _selectedCape = id;
            }
            RefreshGallery(refreshMicrosoftCapes: false);
        });
    }

    private void ImportCurrent()
    {
        if (_account.Target is not { } target || !_account.CanImportCurrent)
        {
            ModMain.Hint(LauncherText.Get("当前账号的皮肤还没有加载，或者没有可以导入的皮肤"), ModMain.HintType.Red);
            return;
        }
        try
        {
            SkinLibraryEntry entry = _library.ImportCurrent(target, target.Name);
            // The account's own skin keeps its arm width: slim (Alex) skins leave the outer arm columns empty.
            try
            {
                uint[] pixels = GlassSkinTexture.Normalise(_library.LoadPreview(entry.Id).Texture);
                if (GlassSkinTexture.LooksSlim(pixels) && entry.Model != SkinModel.Slim) entry = _library.SetModel(entry.Id, SkinModel.Slim);
            }
            catch (Exception error) { Logger.Info(error, "判断皮肤模型失败"); }
            _kind = SkinTextureKind.Skin; _selectedSkin = entry.Id;
            ModMain.Hint(LauncherText.Format("已把 {0} 的皮肤导入皮肤库", target.Name), ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("导入失败：{0}", error.Message), ModMain.HintType.Red); }
        Reload();
    }

    // ---------- Apply ----------

    private async Task ApplyAsync()
    {
        if (_busy || _account.Target is not { } target) return;
        SkinLibraryEntry? entry = SelectedEntry;
        try
        {
            if (target.Provider == AccountProvider.Offline)
            {
                if (entry is null) return;
                _library.SetOfflineTexture(target, _kind, entry.Id);
                ModMain.Hint(LauncherText.Format("已应用到 {0}，启动游戏后生效", target.Name), ModMain.HintType.Green);
            }
            else if (target.Provider == AccountProvider.Auth && _kind == SkinTextureKind.Cape)
            {
                if (_account.Wardrobe is { } wardrobe) { ModBase.OpenWebsite(wardrobe.AbsoluteUri); ModMain.Hint(LauncherText.Get("请在网站的衣柜中更换披风")); }
            }
            else
            {
                if (entry is null && target.Provider != AccountProvider.Auth) return;
                // Uploading replaces the skin on the real Microsoft account: always ask first.
                if (target.Provider == AccountProvider.Microsoft && entry is not null &&
                    ModMain.MyMsgBox(LauncherText.Format("要把「{0}」上传为正版账号 {1} 的皮肤吗？", entry.Name, target.Name) + Environment.NewLine + LauncherText.Get("上传后会替换这个账号现在的皮肤。"), LauncherText.Get("上传皮肤"), LauncherText.Get("上传"), LauncherText.Get("取消")) != 1)
                    return;
                SetBusy(true);
                using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                Uri? wardrobe = entry is null ? _account.Wardrobe : await _library.ApplySkinAsync(target, entry.Id, cancel.Token);
                if (_closed || _account.Target != target) return;
                if (wardrobe is not null)
                {
                    ModBase.OpenWebsite(wardrobe.AbsoluteUri);
                    if (entry is not null) ModBase.OpenExplorer(_library.DirectoryFor(SkinTextureKind.Skin));
                    ModMain.Hint(LauncherText.Get("已打开网站衣柜，请在那里上传这个皮肤（皮肤文件夹也已打开）"));
                }
                else { RefreshAccountSkin(target.Provider); ModMain.Hint(LauncherText.Get("皮肤已上传到正版账号"), ModMain.HintType.Green); }
            }
        }
        catch (Exception) when (_closed || _account.Target != target) { }
        catch (OperationCanceledException) { ModMain.Hint(LauncherText.Get("应用超时，请稍后再试"), ModMain.HintType.Red); }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("应用失败：{0}", error.Message), ModMain.HintType.Red); }
        finally { SetBusy(false); }
        if (_closed || _account.Target != target) return;
        RefreshAccount(updateContent: false); Reload();
    }

    private void ResetOfflineSkin()
    {
        if (_busy || _kind != SkinTextureKind.Skin || _account.Target is not { Provider: AccountProvider.Offline } target) return;
        try
        {
            _library.SetOfflineTexture(target, SkinTextureKind.Skin, null);
            _selectedSkin = null;
            ModMain.Hint(LauncherText.Format("已恢复 {0} 的默认皮肤", target.Name), ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("恢复失败：{0}", error.Message), ModMain.HintType.Red); }
        RefreshAccount(updateContent: false);
        Reload();
    }

    private void ApplyOfflineCape(string? id)
    {
        if (_account.Target is not { Provider: AccountProvider.Offline } target) return;
        try
        {
            _library.SetOfflineTexture(target, SkinTextureKind.Cape, id);
            _selectedCape = id;
            ModMain.Hint(id is null ? LauncherText.Format("已隐藏 {0} 的披风", target.Name) : LauncherText.Get("已应用披风，启动游戏后生效"), ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("应用失败：{0}", error.Message), ModMain.HintType.Red); }
        RefreshAccount(updateContent: false); Reload();
    }

    private async Task ApplyMicrosoftCape(SkinLibraryTarget target, string? capeId)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var capes = await _library.ApplyMicrosoftCapeAsync(target, capeId, cancel.Token);
            if (_closed || _account.Target != target) return;
            RefreshAccountSkin(target.Provider);
            ModMain.Hint(capeId is null ? LauncherText.Get("已隐藏正版披风") : LauncherText.Get("已更换正版披风"), ModMain.HintType.Green);
            _microsoftCapes = capes;
            if (MicrosoftCapes) ShowMicrosoftCapes(target);
        }
        catch (Exception) when (_closed || _account.Target != target) { }
        catch (Exception error) { ModMain.Hint(LauncherText.Format("更换披风失败：{0}", error.Message), ModMain.HintType.Red); }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy) { _busy = busy; RefreshSide(); }

    // The two glass hosts expose different theme resources.
#if PCLLF_CLASSIC
    private static double CapsuleRadius => PCLLF.Presentation.Controls.ClassicTheme.CardRadius;

    private static TextBox RenameBox(string text, Thickness margin)
    {
        var box = new TextBox
        {
            Text = text, FontSize = 13.5, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = margin,
            Padding = new Thickness(4, 2, 4, 2), BorderThickness = new Thickness(1), Background = Brushes.Transparent
        };
        box.SetResourceReference(Control.ForegroundProperty, "GlassTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "GlassOutlineBrush");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "GlassTextBrush");
        return box;
    }

#else
    private const double CapsuleRadius = 21;
    private static TextBox RenameBox(string text, Thickness margin) => new()
    {
        Text = text, Style = GlassDialogControls.Style("GlassInlineTextBox"),
        TextAlignment = TextAlignment.Center, Margin = margin
    };
#endif

    // The account head (side card, rail avatar) reloads from the changed skin right away.
    private static void RefreshAccountSkin(AccountProvider provider)
    {
        try
        {
            switch (provider)
            {
                case AccountProvider.Offline: SkinLoaders.SkinLegacy.Start(IsForceRestart: true); break;
                case AccountProvider.Microsoft: SkinLoaders.SkinMs.Start(IsForceRestart: true); break;
            }
        }
        catch (Exception error) { Logger.Info(error, "刷新账号皮肤失败"); }
    }

    public void Dispose() => Close();
}
