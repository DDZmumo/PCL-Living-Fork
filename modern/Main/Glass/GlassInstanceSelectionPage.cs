// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MeloongCore;
using Microsoft.VisualBasic.CompilerServices;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using McInstance = PCL.ModMinecraft.McInstance;
using CardType = PCL.ModMinecraft.McInstanceCardType;
using SelectionHost = PCLCS.InstanceSelectionPageHost<PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstanceCardType>;
using Selection = PCLCS.InstanceSelectionPageController<PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstance.McInstanceState,
    PCL.ModMinecraft.McInstanceCardType, PCL.InstanceCloneGroupNode, PCL.InstanceCloneGroupSet>;
using CloneSelection = PCLCS.InstanceCloneSelectionPresenter<PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstanceCardType,
    PCL.InstanceCloneGroupNode, PCL.InstanceCloneGroupSet>;
using Path = System.Windows.Shapes.Path;

namespace PCL;

internal sealed class GlassInstanceSelectionPage : ContentControl, IDisposable
{
    private readonly TextBox _query = new() { Name = "InstanceSearch" };
    private readonly Grid _toolbar = new() { Margin = new Thickness(0, 10, 0, 2), UseLayoutRounding = true };
    private readonly TextBlock _noMatch;
    private readonly Button _tiles, _list;
    private bool _compact;
    private readonly FormMain _window;
    private readonly GlassPageResources _resources;
    private readonly Dictionary<string, Geometry> _actionIcons = new();
    private readonly Dictionary<string, ImageSource> _packIcons = new(StringComparer.Ordinal);
    private readonly Selection _controller;
    private readonly StackPanel _groups = new(), _empty = new(), _status = new();
    private readonly TextBlock _emptyTitle, _emptyText, _statusText;
    private readonly BlockCurveLoader _loader = new() { Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly GlassStatusGlyph _failed = new(GlassStatusGlyph.Kind.Failed) { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _download, _retry;
    private readonly ModLoader.LoaderBase _instanceLoader = ModMinecraft.McInstanceListLoader;
    private DispatcherOperation? _render;
    private bool _active, _disposed, _loadData;
    internal bool ShowHidden { get; set; }
    internal ScrollViewer Scroll { get; }

    internal GlassInstanceSelectionPage(FormMain window)
    {
        _window = window;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        _toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        _toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var search = new GlassSearchField(_query, LauncherText.Get("搜索实例、版本或加载器"), ApplyFilter, frosted: true, live: true);
        // Stretch the input to the same bounds as its frosted backing and view switch.
        _query.Height = double.NaN;
        _query.TextChanged += (_, _) => ApplyFilter();
        _query.PreviewKeyDown += (_, e) => {
            if (e.Key != Key.Escape || _query.Text.Length == 0) return;
            _query.Clear();
            e.Handled = true;
        };
        _toolbar.Children.Add(search);
        _tiles = ViewButton("卡片视图", "M1,1H8V8H1Z M12,1H19V8H12Z M1,12H8V19H1Z M12,12H19V19H12Z", false);
        _list = ViewButton("列表视图", "M1,2H4V5H1Z M7,2H19V5H7Z M1,9H4V12H1Z M7,9H19V12H7Z M1,16H4V19H1Z M7,16H19V19H7Z", true);
        var switcher = GlassPageResources.Plate(new StackPanel {
            Orientation = Orientation.Horizontal, Children = { _tiles, _list }
        }, new Thickness(10, 0, 0, 0));
        switcher.Padding = new Thickness(3);
        switcher.CornerRadius = new CornerRadius(8);
        Grid.SetColumn(switcher, 1);
        _toolbar.Children.Add(switcher);
        root.Children.Add(_toolbar);
        _noMatch = _resources.Note(LauncherText.Get("没有匹配的实例"), 14);
        _noMatch.HorizontalAlignment = HorizontalAlignment.Center;
        _noMatch.VerticalAlignment = VerticalAlignment.Center;
        _noMatch.Visibility = Visibility.Collapsed;
        _groups.Margin = new Thickness(0, 10, 0, 10);
        Scroll = new ScrollViewer { Content = _groups, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly };
        SmoothScroll.SetIsEnabled(Scroll, true);
        var results = new Grid();
        Grid.SetRow(results, 1);
        root.Children.Add(results);
        results.Children.Add(new ScrollEdgeFade(Scroll));
        results.Children.Add(_noMatch);
        SetView(false);
        _emptyTitle = _resources.Text("");
        _emptyTitle.FontWeight = FontWeights.SemiBold;
        _emptyTitle.FontSize = 18;
        _emptyText = _resources.Note("", 14);
        _emptyText.Margin = new Thickness(0, 8, 0, 12);
        _emptyText.MaxWidth = 480;
        _download = Button(LauncherText.Get("下载游戏"), () => window.PageChange(FormMain.PageType.Download), "GlassPresentationAccentButton");
        _empty.Children.Add(_emptyTitle);
        _empty.Children.Add(_emptyText);
        _empty.Children.Add(_download);
        var emptyPlate = GlassPageResources.Plate(_empty, new Thickness(0, 8, 0, 0));
        NameScope.SetNameScope(this, new NameScope());
        RegisterName("PanEmpty", emptyPlate);
        results.Children.Add(emptyPlate);
        ((FrameworkElement)_empty.Parent).VerticalAlignment = VerticalAlignment.Top;

        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _statusText = _resources.Note("", 14);
        _statusText.Margin = new Thickness(0, 10, 0, 10);
        _statusText.TextAlignment = TextAlignment.Center;
        _statusText.MaxWidth = 450;
        _retry = Button(LauncherText.Get("重试"), () => Reload(force: true));
        _loader.SetResourceReference(BlockCurveLoader.ForegroundProperty, "GlassPresentationAccent");
        foreach (var element in new UIElement[] { _loader, _failed, _statusText, _retry }) _status.Children.Add(element);
        results.Children.Add(_status);
        Content = root;

        var host = CreateHost();
        var cloneHost = new InstanceCloneSelectionHost<McInstance, CardType, InstanceCloneGroupNode> {
            HiddenCategory = CardType.Hidden, StarCategory = CardType.Star, SwappedHeight = 6,
            IsCollapsedCategory = card => card is CardType.Rubbish or CardType.Error or CardType.Fool,
            IsLocked = instance => ModMinecraft.McInstanceLock.BlocksNavigation(instance),
            AllowsInstance = instance => ModModpackMode.AllowsInstance(instance.PathVersion),
            VersionPath = instance => instance.PathVersion, Name = instance => instance.Name, Info = instance => instance.Info,
            SelectedPath = () => ModMinecraft.McInstanceSelected?.PathVersion,
            CreateRow = (instance, initial) => {
                var row = new InstanceRow(instance, _resources, LoadIcon(instance),
                    string.Equals(instance.PathVersion, ModMinecraft.McInstanceSelected?.PathVersion, StringComparison.OrdinalIgnoreCase));
                initial(row, EventArgs.Empty);
                return row;
            },
            InitializeRow = (item, _) => Selection.RowContent((FrameworkElement)item, host),
            // The structured node below also tells us whether the source is visible.
            SetRowInfo = (_, _) => { },
            CreateCard = (title, margin) => new ChoiceCard(title, _resources, this, margin.Left > 0),
            AdaptCard = item => (ChoiceCard)item
        };
        _controller = new Selection(host, new CloneSelection(InstanceCloneGroups.Service, cloneHost));
        _instanceLoader.OnStateChangedUi += OnLoaderChanged;
    }

    private Button ViewButton(string label, string data, bool compact)
    {
        var glyph = new Path { Data = Geometry.Parse(data), Width = 16, Height = 16, Stretch = Stretch.Uniform };
        glyph.SetResourceReference(Shape.FillProperty, "GlassPresentationText");
        var button = GlassControls.Icon(glyph, label, 35, 30, () => SetView(compact));
        button.HorizontalAlignment = HorizontalAlignment.Center;
        return button;
    }

    private void SetView(bool compact)
    {
        _compact = compact;
        foreach (var button in new[] { _tiles, _list }) {
            bool active = (button == _list) == compact;
            if (active) button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationSelected");
            else button.Background = Brushes.Transparent;
            AutomationProperties.SetItemStatus(button, active ? "当前视图" : "");
        }
        foreach (ChoiceCard card in _groups.Children) card.SetView(compact);
    }

    internal void RenderInstances()
    {
        _packIcons.Clear();
        _controller.Render();
        _toolbar.Visibility = Display(_groups.Children.Count > 0);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string[] words = _query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool any = false;
        foreach (ChoiceCard card in _groups.Children) any |= card.Filter(words) > 0;
        _noMatch.Visibility = Display(!any && words.Length > 0 && _groups.Children.Count > 0);
        Scroll.ScrollToTop();
    }

    internal void Open(bool loadData)
    {
        _query.Clear();
        _active = true;
        _loadData = loadData;
        _resources.ApplyPalette();
        if (loadData) _controller.Loaded();
        Regenerate();
    }

    internal void Reload(bool force)
    {
        if (!_active || !_loadData) return;
        LauncherGameFolders.RefreshInstances(force);
        Regenerate();
    }

    internal void Leave()
    {
        _active = false;
        _loader.IsActive = false;
        _render?.Abort();
        _render = null;
    }

    internal void ReleaseInactiveRows() {
        if (_active || _disposed || IsLoaded || _render != null) return;
        // Open enumerates the current instance snapshot again. The detached buttons
        // and their image sources need not stay alive between visits.
        _groups.Children.Clear();
        _packIcons.Clear();
    }

    internal void RefreshPalette() => _resources.ApplyPalette();

    private void OnLoaderChanged(ModLoader.LoaderBase _, ModBase.LoadState state, ModBase.LoadState former)
    {
        if (_instanceLoader.State == state) Regenerate();
    }

    private void Regenerate()
    {
        if (!_active || _disposed) return;
        bool busy = _loadData && _instanceLoader.State == ModBase.LoadState.Loading;
        bool error = _loadData && _instanceLoader.State == ModBase.LoadState.Failed;
        _loader.IsActive = busy;
        _loader.Visibility = Display(busy);
        _failed.Visibility = _retry.Visibility = Display(error);
        _statusText.Text = error ? _instanceLoader.Error?.Message ?? "加载实例列表失败" : LauncherText.Get("正在读取本地游戏实例");
        _status.Visibility = Display(busy || error);
        if (busy || error || !_loadData)
        {
            _noMatch.Visibility = _toolbar.Visibility = Visibility.Collapsed;
            ((FrameworkElement)_empty.Parent).Visibility = Scroll.Visibility = Visibility.Collapsed;
            return;
        }
        if (_render?.Status == DispatcherOperationStatus.Pending) return;
        _render = Dispatcher.InvokeAsync(() => {
            _render = null;
            if (!_active || _disposed || _instanceLoader.State != ModBase.LoadState.Finished) return;
            RenderInstances();
        }, DispatcherPriority.Background);
    }

    private SelectionHost CreateHost() => new() {
        View = () => new InstanceSelectionPageView {
            Main = _groups, Back = Scroll, Empty = (FrameworkElement)_empty.Parent, Download = _download,
            EmptyTitle = _emptyTitle, EmptyContent = _emptyText, ScrollHome = Scroll.ScrollToTop, ForceResize = () => { }
        },
        ShowHidden = () => ShowHidden,
        ModpackEnabled = () => ModModpackMode.Enabled,
        HiddenDownload = () => Settings.Get<bool>("UiHiddenPageDownload"),
        HiddenForceShow = () => LauncherAppearanceSettings.HiddenForceShow,
        LoaderFailed = () => _instanceLoader.State == ModBase.LoadState.Failed,
        Shift = () => (Keyboard.Modifiers & ModifierKeys.Shift) != 0,
        RefreshInstances = LauncherGameFolders.RefreshInstances,
        Instances = () => ModMinecraft.McInstanceList,
        SetInstances = instances => ModMinecraft.McInstanceList = instances,
        SelectedInstance = () => ModMinecraft.McInstanceSelected,
        SetSelectedInstance = instance => ModMinecraft.McInstanceSelected = instance,
        InstancePage = () => LauncherInstanceContext.Instance,
        SetInstancePage = instance => LauncherInstanceContext.Instance = instance,
        MinecraftFolder = () => ModMinecraft.McFolderSelected,
        NewInstance = path => new McInstance(path),
        Locked = ModMinecraft.McInstanceLock.IsLocked,
        BlocksNavigation = ModMinecraft.McInstanceLock.BlocksNavigation,
        AllowsInstance = ModModpackMode.AllowsInstance,
        ForceRefresh = () => ModMinecraft.McInstanceListForceRefresh = true,
        PageBack = _window.PageBack,
        OpenDownload = () => _window.PageChange(FormMain.PageType.Download),
        OpenInstanceFolder = PageInstanceOverall.OpenInstanceFolder,
        OpenInstanceSetup = instance => {
            LauncherInstanceContext.Instance = instance;
            _window.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceOverall);
        },
        Hint = LauncherGameFolders.Hint,
        Message = LauncherGameFolders.Ask,
        Button = IconButton,
        SetButtons = (item, buttons) => { foreach (var button in buttons) ((InstanceRow)item).Actions.Children.Add(button); },
        BindClick = (item, action) => ((InstanceRow)item).Select.Click += (_, e) => action(item, e),
        BindRightClick = (item, action) => item.MouseRightButtonUp += (_, _) => action(),
        WriteIni = (file, key, value) => ModBase.WriteIni(file, key, Conversions.ToString(value)),
        DeleteConfirmed = LauncherInstanceDeletion.Start,
        BeginManagedDelete = MmcDeleteUi.PromptDelete
    };

    private ImageSource? LoadIcon(McInstance instance)
    {
        string? address = instance.Logo;
        bool packed = address?.StartsWith("pack://", StringComparison.OrdinalIgnoreCase) == true;
        if (packed && _packIcons.TryGetValue(address!, out var cached)) return cached;
        try {
            var image = GlassShellRuntime.LoadInstanceIcon(address, instance.PathVersion);
            if (packed && image is { IsFrozen: true }) _packIcons[address!] = image;
            return image;
        }
        // LegacyBitmap wraps missing pack resources in a plain Exception.
        catch (Exception ex) when (ex is not OutOfMemoryException) {
            Logger.Warn(ex, "读取实例图标失败");
            return null;
        }
    }

    private FrameworkElement IconButton(string kind, string label, double scale, Visibility visibility, Action invoke)
    {
        if (!_actionIcons.TryGetValue(kind, out var geometry)) {
            geometry = Geometry.Parse(kind switch {
                "like-fill" => ModBase.Logo.IconButtonLikeFill, "like-line" => ModBase.Logo.IconButtonLikeLine,
                "delete" => ModBase.Logo.IconButtonDelete, "setup" => ModBase.Logo.IconButtonSetup,
                "open" => ModBase.Logo.IconButtonOpen, _ => throw new ArgumentOutOfRangeException(nameof(kind))
            });
            geometry.Freeze();
            _actionIcons.Add(kind, geometry);
        }
        var icon = new Path { Data = geometry, Stretch = Stretch.Uniform, Width = 14 * scale, Height = 14 * scale };
        icon.SetResourceReference(Shape.FillProperty, kind == "like-fill" ? "GlassPresentationAccent" : "GlassPresentationText");
        var button = GlassControls.Icon(icon, label, 30, invoke);
        button.HorizontalAlignment = HorizontalAlignment.Center;
        if (kind == "delete") {
            icon.SetResourceReference(Shape.FillProperty, "GlassPresentationSecondary");
            button.MouseEnter += (_, _) => icon.SetResourceReference(Shape.FillProperty, "GlassPresentationDanger");
            button.MouseLeave += (_, _) => icon.SetResourceReference(Shape.FillProperty, "GlassPresentationSecondary");
        }
        button.Visibility = visibility;
        return button;
    }

    private Button Button(string text, Action invoke, string style = "GlassPresentationButton")
    {
        var button = new Button { Content = text, Style = _resources.Style(style), HorizontalAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => invoke();
        return button;
    }

    private static Border InstanceChip(string text)
    {
        var chip = GlassHeroCard.Chip(text, accent: true);
        chip.CornerRadius = new CornerRadius(6);
        chip.MinHeight = 22;
        chip.Padding = new Thickness(8, 2, 8, 2);
        chip.VerticalAlignment = VerticalAlignment.Center;
        return chip;
    }

    private static Visibility Display(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Leave();
        _instanceLoader.OnStateChangedUi -= OnLoaderChanged;
    }

    private sealed class ChoiceCard : ContentControl, IInstanceCloneSelectionCard<InstanceCloneGroupNode>
    {
        private readonly Expander _expander;
        private Action? _build;
        public FrameworkElement Element => this;
        public bool IsSwapped { get => !_expander.IsExpanded; set { if (!value) BuildContent(); else _expander.IsExpanded = false; } }
        private readonly GlassInstanceSelectionPage _owner;
        private readonly InstanceGrid _items = new();
        private readonly bool _nested;
        private Action<int>? _updateCopies;
        private bool? _wasExpanded;
        private readonly TextBlock? _count;
        private readonly int _total = 1;

        public ChoiceCard(string title, GlassPageResources resources, GlassInstanceSelectionPage owner, bool nested)
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Focusable = false;
            _owner = owner;
            _nested = nested;
            _items.Compact = nested || owner._compact;
            _expander = new Expander { Style = resources.Style(nested ? "GlassInstanceCopies" : "GlassPresentationExpander") };
            _expander.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, _expander)) BuildContent(); };
            AutomationProperties.SetName(_expander, title);
            if (nested) {
                Content = _expander;
                return;
            }
            var header = new DockPanel { LastChildFill = true };
            int split = title.LastIndexOf(" (", StringComparison.Ordinal);
            string heading = title;
            if (split > 0 && title.EndsWith(')') && int.TryParse(title[(split + 2)..^1], out int total)) {
                heading = title[..split];
                _total = total;
                var count = InstanceChip(total.ToString());
                _count = (TextBlock)count.Child;
                count.Margin = new Thickness();
                DockPanel.SetDock(count, Dock.Right);
                header.Children.Add(count);
            }
            var caption = resources.Text(heading);
            caption.FontSize = 15;
            caption.FontWeight = FontWeights.SemiBold;
            caption.VerticalAlignment = VerticalAlignment.Center;
            caption.TextWrapping = TextWrapping.NoWrap;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            header.Children.Add(caption);
            _expander.Header = header;
            var plate = GlassPageResources.Plate(_expander, new Thickness(0, 0, 0, 12));
            plate.Padding = new Thickness(14, 9, 14, 9);
            Content = plate;
        }

        private void AttachTo(InstanceRow source, InstanceCloneGroupNode node)
        {
            int total = InstanceCloneGroups.Flatten(node).Count - 1;
            var glyph = new Path { Data = Geometry.Parse("M5,5 H15 V15 H5 Z M2,11 V2 H11"),
                StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform, Width = 13, Height = 13 };
            var arrow = new Path { Data = Geometry.Parse("M1,1 L5,5 9,1"), Width = 10, Height = 6,
                StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(6, 0, 0, 0),
                RenderTransformOrigin = new Point(.5, .5) };
            foreach (var path in new[] { glyph, arrow }) path.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
            var chip = InstanceChip(total.ToString());
            chip.Margin = new Thickness();
            var label = (TextBlock)chip.Child;
            chip.Child = null;
            label.FontWeight = FontWeights.Medium;
            label.Margin = new Thickness(4, 0, 0, 0);
            var toggle = _owner.Button("", () => _expander.IsExpanded = !_expander.IsExpanded, "GlassPresentationBandRow");
            var caption = _owner._resources.Text(LauncherText.Get("副本"));
            caption.FontSize = 12;
            caption.Margin = new Thickness(4, 0, 0, 0);
            chip.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, caption, label, arrow } };
            toggle.Content = chip;
            toggle.Padding = new Thickness();
            toggle.MinHeight = 30; // Preserve the action-row hit area around the 22 DIP chip.
            void Paint() => chip.SetResourceReference(Border.BackgroundProperty,
                toggle.IsMouseOver || toggle.IsKeyboardFocused ? "GlassPresentationHover" :
                _expander.IsExpanded ? "GlassPresentationSelected" : "GlassPresentationTrack");
            toggle.MouseEnter += (_, _) => Paint();
            toggle.MouseLeave += (_, _) => Paint();
            toggle.IsKeyboardFocusedChanged += (_, _) => Paint();
            source.AddCopiesButton(toggle, caption);
            void Update()
            {
                bool open = _expander.IsExpanded;
                arrow.RenderTransform = new RotateTransform(open ? 180 : 0);
                Paint();
                string hint = (open ? "收起" : "展开") + $"测试副本（{label.Text}）";
                toggle.ToolTip = hint;
                AutomationProperties.SetName(toggle, hint);
            }
            _expander.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, _expander)) Update(); };
            _expander.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, _expander)) Update(); };
            _updateCopies = matches => {
                toggle.Visibility = Display(matches > 0);
                label.Text = matches.ToString();
                Update();
            };
            Update();
        }
        public void SetContent(Panel content)
        {
            content.Margin = new Thickness();
            content.Children.Add(_items);
            _expander.Content = content;
        }
        public void SetContentBuilder(IEnumerable<InstanceCloneGroupNode> items, Func<InstanceCloneGroupNode, FrameworkElement> builder)
        {
            _build = () => {
                foreach (var item in items) {
                    var child = builder(item);
                    if (child is StackPanel family) {
                        var source = (InstanceRow)family.Children[0];
                        ((ChoiceCard)family.Children[1]).AttachTo(source, item);
                        source.SetOrigin(item);
                    } else ((InstanceRow)child).SetOrigin(item);
                    _items.Children.Add(child);
                }
                SetView(_owner._compact);
            };
        }
        public void SetView(bool compact)
        {
            compact |= _nested;
            _items.Compact = compact;
            foreach (FrameworkElement child in _items.Children) {
                if (child is InstanceRow row) row.SetView(compact);
                else if (child is StackPanel family) {
                    ((InstanceRow)family.Children[0]).SetView(compact);
                    ((ChoiceCard)family.Children[1]).SetView(compact);
                }
            }
        }

        public int Filter(string[] words)
        {
            if (words.Length == 0 && _wasExpanded == null) return _total;
            _wasExpanded ??= _expander.IsExpanded;
            if (_build != null) BuildContent();
            int matches = 0;
            foreach (FrameworkElement child in _items.Children) {
                int count;
                if (child is StackPanel family) {
                    var parent = (InstanceRow)family.Children[0];
                    var copies = (ChoiceCard)family.Children[1];
                    // Keep the source visible for context, count only actual matches.
                    count = copies.Filter(words) + (parent.Matches(words) ? 1 : 0);
                } else count = ((InstanceRow)child).Matches(words) ? 1 : 0;
                child.Visibility = Display(count > 0);
                matches += count;
            }
            if (_count != null) _count.Text = (words.Length == 0 ? _total : matches).ToString();
            Visibility = Display(matches > 0);
            _updateCopies?.Invoke(matches);
            _expander.IsExpanded = words.Length == 0 ? _wasExpanded.Value : matches > 0;
            if (words.Length == 0) _wasExpanded = null;
            return matches;
        }

        public void BuildContent()
        {
            Action? build = _build;
            _build = null;
            build?.Invoke();
            _expander.IsExpanded = true;
        }
    }

    // Anchor each source to its column throughout the expand animation.
    // Only cards below that source should move.
    private sealed class InstanceGrid : Panel
    {
        private const double Gap = 10;
        private bool _compact;
        internal bool Compact {
            get => _compact;
            set { if (_compact != value) { _compact = value; InvalidateMeasure(); } }
        }

        protected override Size MeasureOverride(Size availableSize) => Layout(availableSize.Width, false);
        protected override Size ArrangeOverride(Size finalSize) { Layout(finalSize.Width, true); return finalSize; }

        private Size Layout(double width, bool arrange)
        {
            if (!double.IsFinite(width)) width = 320;
            int count = 0;
            foreach (UIElement child in InternalChildren)
                if (child.Visibility != Visibility.Collapsed) count++;
            int columns = Compact ? 1 : Math.Clamp((int)((width + Gap) / 288), 1, Math.Clamp(count, 1, 4));
            double cell = Math.Max(0, (width - Gap * (columns - 1)) / columns);
            Span<double> heights = stackalloc double[4];
            heights.Clear();
            double height = 0;
            int column = 0;
            foreach (UIElement child in InternalChildren) {
                if (child.Visibility == Visibility.Collapsed) continue;
                double y = heights[column];
                if (y > 0) y += Compact ? 4 : Gap;
                if (!arrange) child.Measure(new Size(cell, double.PositiveInfinity));
                else child.Arrange(new Rect(column * (cell + Gap), y, cell, child.DesiredSize.Height));
                heights[column] = y + child.DesiredSize.Height;
                height = Math.Max(height, heights[column]);
                column = (column + 1) % columns;
            }
            return new Size(width, height);
        }
    }

    private sealed class InstanceRow : Grid
    {
        private const double BranchWidth = 24;
        private readonly Grid _content = new();
        private bool _compact;
        private readonly DockPanel _description = new();
        private readonly Border _surface;
        private readonly Image _icon;
        private readonly TextBlock _title;
        private readonly string _metadata;
        private readonly bool _current;
        private readonly WrapPanel _footer = new();
        private readonly string _generated;
        private string _origin = "";
        private bool _copy;
        private TextBlock? _copiesCaption;
        private Button? _copiesToggle;
        private readonly McInstance _instance;
        private TextBlock Info { get; }
        internal Button Select { get; }
        internal StackPanel Actions { get; } = new() {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 6)
        };

        internal InstanceRow(McInstance instance, GlassPageResources resources, ImageSource? image, bool current)
        {
            Tag = instance;
            _current = current;
            bool error = instance.State == McInstance.McInstanceState.Error;
            var version = error ? null : instance.Version;
            _instance = instance;
            _generated = error ? "" : instance.VersionDisplayName();
            var tags = new List<string>();
            if (version != null) {
                if (version.VanillaName is { Length: > 0 } game && game != "Unknown") tags.Add(game);
                foreach (ModLoaders loader in version.ModLoaderVersions.Keys)
                    if (loader != ModLoaders.None) tags.Add(loader.ToString());
                if (version.HasOptiFine) tags.Add("OptiFine");
                if (instance.State == McInstance.McInstanceState.Original && version.ModLoaders == ModLoaders.None && !version.HasOptiFine)
                    tags.Add("原版");
            }
            _metadata = string.Join(" ", tags);
            _surface = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(current ? 1.5 : .8) };
            _surface.SetResourceReference(Border.BorderBrushProperty, current ? "GlassPresentationAccent" : "GlassPresentationControlStroke");
            Children.Add(_surface);
            _content.ColumnDefinitions.Add(new ColumnDefinition());
            _content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _content.RowDefinitions.Add(new RowDefinition());
            _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _icon = new Image { Stretch = Stretch.Uniform, Source = image };
            var artwork = new Grid { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            if (_icon.Source == null) {
                var fallback = new Path { Data = Geometry.Parse("M10,1 L19,6 19,16 10,21 1,16 1,6 Z M1,6 L10,11 19,6 M10,11 V21"),
                    StrokeThickness = 1.6, Width = 23, Height = 25, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round };
                fallback.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
                artwork.Children.Add(fallback);
            }
            artwork.Children.Add(_icon);
            DockPanel.SetDock(artwork, Dock.Left);
            _description.Children.Add(artwork);
            _title = resources.Text(instance.Name);
            _title.FontWeight = FontWeights.SemiBold;
            _title.TextWrapping = TextWrapping.NoWrap;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            Info = resources.Note(instance.Info, 12);
            Info.Margin = new Thickness(0, 3, 0, 0);
            Info.TextWrapping = TextWrapping.NoWrap;
            Info.TextTrimming = TextTrimming.CharacterEllipsis;
            if (current || error) {
                var badge = InstanceChip(error ? "需要修复" : "已选择");
                badge.Margin = new Thickness(6, 0, 0, 0);
                badge.SetResourceReference(Border.BackgroundProperty, error ? "GlassPresentationWarnFill" : "GlassPresentationAccent");
                ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, error ? "GlassPresentationWarnText" : "GlassPresentationOnAccent");
                DockPanel.SetDock(badge, Dock.Right);
                _description.Children.Add(badge);
            }
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, Info } };
            _description.Children.Add(labels);
            _content.Children.Add(_description);
            foreach (var tag in tags) {
                var chip = InstanceChip(tag);
                chip.Margin = new Thickness(0, 2, 6, 2);
                chip.MaxWidth = 139;
                var label = (TextBlock)chip.Child;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.TextWrapping = TextWrapping.NoWrap;
                label.FontWeight = FontWeights.Medium;
                // A tiny colour key distinguishes loader families without tinting the whole tile.
                var color = tag switch {
                    "Fabric" => 0xBE995F, "Forge" => 0x698ED3, "NeoForge" => 0xEB8047,
                    "LiteLoader" => 0x9484D0, "OptiFine" => 0xD95B65, "原版" => 0x50A677, _ => 0
                };
                if (color != 0) {
                    var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0), Fill = new SolidColorBrush(Color.FromRgb(
                            (byte)(color >> 16), (byte)((color >> 8) & 255), (byte)(color & 255))) };
                    chip.Child = null;
                    chip.Child = new DockPanel { Children = { dot, label } };
                }
                _footer.Children.Add(chip);
            }
            _footer.MinHeight = 26;
            _footer.VerticalAlignment = VerticalAlignment.Center;
            SetRow(_footer, 1);
            _content.Children.Add(_footer);
            Select = new Button { Content = _content, Style = resources.Style("GlassPresentationBandRow") };
            AutomationProperties.SetName(Select, instance.Name);
            AutomationProperties.SetItemStatus(Select, error ? "需要修复" : current ? "已选择" : "");
            SetInfo(instance.Info);
            Children.Add(Select);
            Children.Add(Actions);
            MouseEnter += (_, _) => RefreshSurface();
            MouseLeave += (_, _) => RefreshSurface();
            IsKeyboardFocusWithinChanged += (_, _) => RefreshSurface();
            RefreshSurface();
        }

        internal void AddCopiesButton(Button toggle, TextBlock caption)
        {
            _copiesToggle = toggle;
            toggle.HorizontalAlignment = HorizontalAlignment.Right;
            Children.Add(toggle);
            _copiesCaption = caption;
        }

        internal void SetOrigin(InstanceCloneGroupNode node)
        {
            if (node.DeclaredSourceFolder == null) return;
            _copy = node.ParentFolder != null;
            _origin = System.IO.Path.GetFileName(node.DeclaredSourceFolder);
            if (_copy) {
                // Keep the branch outside the selected surface and its hit area in both views.
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BranchWidth) });
                ColumnDefinitions.Add(new ColumnDefinition());
                foreach (UIElement element in Children) SetColumn(element, 1);
                // Keep arbitrary clone names, abbreviate the launcher's "Source - 测试…" convention.
                string prefix = _origin + " - ";
                if (_instance.Name.StartsWith(prefix + "测试", StringComparison.OrdinalIgnoreCase))
                    _title.Text = _instance.Name[prefix.Length..];
                var branch = new Path { Data = Geometry.Parse("M1,0 V6 Q1,10 5,10 H12 M8,6 L12,10 8,14"),
                    StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, Width = 14, Height = 16,
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    IsHitTestVisible = false };
                branch.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
                Children.Add(branch);
            }
            SetInfo(_instance.Info);
        }

        private void SetInfo(string info)
        {
            string text = info ?? "";
            if (_origin.Length > 0 && text == "测试副本 · 来自 " + _origin) text = "";
            if (_generated.Length > 0 && _metadata.Length > 0 &&
                (text == _generated || text.StartsWith(_generated + " · 来源：", StringComparison.Ordinal) ||
                    text.StartsWith(_generated + ", ", StringComparison.Ordinal)))
                text = text[_generated.Length..].TrimStart(' ', '·', ',');
            string origin = _origin.Length > 0 ? "来源：" + _origin : "";
            Info.Text = !_copy && origin.Length > 0 && text.Length == 0 ? origin : text;
            Info.Visibility = Display(Info.Text.Length > 0);
            Select.ToolTip = string.Join(Environment.NewLine, new[] { _instance.Name, origin, text, _generated, _instance.PathVersion }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        internal bool Matches(string[] words) => words.All(word => _instance.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            _origin.Contains(word, StringComparison.OrdinalIgnoreCase) || (_copy && "测试副本".Contains(word, StringComparison.Ordinal)) ||
            Info.Text.Contains(word, StringComparison.OrdinalIgnoreCase) || _metadata.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            _generated.Contains(word, StringComparison.OrdinalIgnoreCase));

        private void RefreshSurface()
        {
            _surface.SetResourceReference(Border.BackgroundProperty, IsMouseOver || IsKeyboardFocusWithin
                ? "GlassPresentationHover" : _current ? "GlassPresentationSelected" : "GlassPresentationField");
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            // In a wide list align metadata with the actions; narrow lists can wrap
            // below the name. Reserve room for the action buttons in either layout.
            double cardWidth = availableSize.Width - (_copy ? BranchWidth : 0);
            bool inline = _compact && cardWidth >= 560;
            bool tight = cardWidth < 330;
            if (_copy || _copiesToggle != null) {
                foreach (Button action in Actions.Children) action.Width = tight ? 25 : 30;
                foreach (Border chip in _footer.Children)
                    chip.Padding = tight ? new Thickness(5, 2, 5, 2) : new Thickness(8, 2, 8, 2);
                if (_copiesToggle?.Content is Border copies)
                    copies.Padding = tight ? new Thickness(5, 2, 5, 2) : new Thickness(8, 2, 8, 2);
            }
            var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
            Actions.Measure(natural);
            double actionSpace = Math.Max(0, Actions.DesiredSize.Width - Actions.Margin.Right);
            double titleSpace = 0;
            if (_copiesToggle is { Visibility: Visibility.Visible } toggle) {
                // Fit actual text metrics (version, loader, DPI and font), not a particular column count.
                double free = cardWidth - Select.Padding.Left - Select.Padding.Right - actionSpace;
                foreach (Border chip in _footer.Children) {
                    chip.Measure(natural);
                    free -= chip.DesiredSize.Width;
                }
                _copiesCaption!.Visibility = Display(!tight && free >= 94);
                toggle.Measure(natural);
                double buttonSpace = toggle.DesiredSize.Width - toggle.Margin.Right + 5;
                bool above = !_compact && buttonSpace > free;
                toggle.VerticalAlignment = above ? VerticalAlignment.Top : Actions.VerticalAlignment;
                toggle.Margin = above ? new Thickness(0, 14, 12, 0) :
                    new Thickness(0, 0, Actions.DesiredSize.Width + 5, Actions.Margin.Bottom);
                if (above) titleSpace = buttonSpace + 4;
                else actionSpace += buttonSpace;
            }
            SetRow(_footer, inline ? 0 : 1);
            SetColumn(_footer, inline ? 1 : 0);
            _footer.MaxWidth = inline ? cardWidth * .48 : double.PositiveInfinity;
            _footer.Margin = new Thickness(inline ? 10 : _compact ? (_copy ? 40 : 46) : 0, _compact ? 0 : 7, actionSpace, 0);
            _description.Margin = new Thickness(0, 0, _compact && (!inline || _footer.Visibility == Visibility.Collapsed) ? actionSpace : titleSpace, 0);
            return base.MeasureOverride(availableSize);
        }

        internal void SetView(bool compact)
        {
            _compact = compact;
            InvalidateMeasure();
            _footer.Visibility = Display(_footer.Children.Count > 0);
            _title.FontSize = compact ? 14 : 16;
            _icon.Width = _icon.Height = _copy ? 28 : compact ? 34 : 42;
            _description.MinHeight = compact ? 0 : 42;
            _icon.Clip = new RectangleGeometry(new Rect(0, 0, _icon.Width, _icon.Height), 8, 8);
            Select.MinHeight = compact ? 56 : 100;
            Select.Padding = compact ? new Thickness(12, 5, 10, 5) : new Thickness(14, 10, 10, 7);
            Actions.VerticalAlignment = compact ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            Actions.Margin = new Thickness(0, 0, 8, compact ? 0 : 9);
        }
    }
}
