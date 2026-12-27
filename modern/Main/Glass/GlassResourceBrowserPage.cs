// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using MeloongCore;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using SearchRequest = PCL.ResourceSearcher.SearchRequest;
using McInstance = PCL.ModMinecraft.McInstance;
using Path = System.Windows.Shapes.Path;
using ItemRules = PCLCS.ResourceItemController<PCL.ResourceProject, PCL.ResourceSearcher.SearchResult, PCL.ResourceSearcher.SearchRequest,
    PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstance.McInstanceState, PCL.ModMinecraft.McInstanceCardType, PCL.ModAnimation.AniData>;

namespace PCL;

internal sealed class GlassResourceBrowserPage : ContentControl, IDisposable
{
    // Favorites share the downloads page's "items per page" setting and pager.
    private int _favoritesPerPage = LauncherResourceBrowser.PageSize;
    private const double ExitThreshold = .018;
    private readonly FormMain _window;
    private readonly LauncherResourceBrowser? _search;
    private readonly GlassPageResources _resources;
    private readonly Grid _layout = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _query;
    private readonly ComboBox _version, _source, _tags, _loader;
    private readonly StackPanel _loaderField, _filterContent, _rows = new();
    private readonly GlassSurface _filterPlate;
    private readonly Grid _statusHost;
    private readonly ScrollViewer _filterScroll;
    private readonly Button _filter, _retry;
    private readonly GlassPagination _pager;
    private readonly TextBlock _status, _warning;
    private readonly FrameworkElement _warningPlate;
    private readonly BlockCurveLoader _loading;
    private readonly ProgressBar _progress;
    private readonly GlassStatusGlyph _failed, _empty;
    private readonly SpringMotion _filterMotion, _rowMotion;
    private readonly TranslateTransform _rowY = new();
    private readonly ScaleTransform _rowDepth = new();
    private readonly List<ProjectSlot> _displayedRows = new();
    private readonly StaggeredEntrance.RowSequence _entrance = new();
    private bool _enterRows;
    // Favorites: notes under their rows (issue #62), folded to one line unless expanded; one toolbar button folds them all.
    private Button? _notesToggle;
    private FrameworkElement? _notesSlot;
    private bool _notesExpanded = true;
    private const double NoteIndent = 52; // the row's padding + icon + gap, so a note lines up with the project name
    private readonly HashSet<ResourceFavoriteIdentity> _selectedFavorites = new();
    private Button? _selectFavoritePage, _clearFavoriteSelection, _downloadFavorites, _removeFavorites;
    private Button? _addToFolder, _removeFromFolder, _exportSelection;
    private ComboBox? _favoriteFolders;
    private readonly FrameworkElement? _favoriteFolderBar;
    internal FrameworkElement FavoriteFolderBar => _favoriteFolderBar ?? throw new InvalidOperationException("Not a favorites page.");
    private string? _favoriteFolder;
    private bool _changingFolders;
    private IReadOnlyList<ResourceFavorite>? _folderEntries;
    private IReadOnlyList<ResourceFavorite> FolderEntries => _folderEntries ?? _favorites ?? Array.Empty<ResourceFavorite>();
    private GlassSelectionDock? _favoriteDock;
    private Border? _favoriteDockTail;
    private bool _favoriteBatchBusy;
    // Selection starts from a checkbox and lasts while anything is chosen; until then a row click opens the project.
    private bool SelectingFavorites => _selectedFavorites.Count > 0;
    private readonly DispatcherTimer _viewportTimer;
    private const int RetainedRows = 16;
    private int _firstVisible;
    private static readonly Lazy<Task> WikiIndex = new(() => Task.Run(() =>
    {
        try { ResourceWikiIdentity.WarmCache(); }
        catch (Exception error) { Logger.Warn(error, "预读资源中心百科索引失败"); }
    }));
    private bool _waitingForIndex;
    private static readonly Geometry Placeholder = Geometry.Parse(
        "M4,0 H28 Q32,0 32,4 V28 Q32,32 28,32 H4 Q0,32 0,28 V4 Q0,0 4,0 Z M44,7 H162 V16 H44 Z M44,21 H124 V27 H44 Z");
    private double _filterHeight;
    private bool _active, _disposed, _filterOpen, _synchronizingChoices, _readingFavorites;
    private ResourceTypes? _category;
    private int _favoritePage = 0;
    private ResourceFavoriteFilter _favoriteFilter = new();
    private IReadOnlyList<ResourceFavorite>? _favorites;
    private Exception? _favoriteError;
    private ResourceFavorite[]? _filteredFavorites;
    private ResourceFavoriteCompatibilityState[]? _filteredFavoriteStates;
    private long _filteredVersionCacheRevision = -1;
    private ResourceProject[]? _favoriteProjects;
    private string?[]? _favoriteCompatibilityNotices;
    private int _favoriteDisplayPage = -1;
    private Rows? _pending, _displayed;
    private DispatcherOperation? _swap;
    internal ScrollViewer Scroll { get; }
    private bool CanAnimate => _active && IsLoaded && IsVisible && MotionPreferences.AllowsAnimation;

    private sealed record Rows(object Key, int Page, IReadOnlyList<ResourceProject> Projects, SearchRequest? Request, bool ShowVersion, bool ShowLoader,
        IReadOnlyList<string?>? CompatibilityNotices = null)
    {
        internal bool SamePage(Rows? other) => other is not null && ReferenceEquals(Key, other.Key) && Page == other.Page;
    }

    // Hold the placeholder, the live row and its note in the same animation and layout slot.
    private sealed class ProjectSlot : Grid
    {
        private CheckBox? _selection;
        private bool _selecting;
        internal ResourceProject Project { get; }
        internal UIElement Row => Children[0];
        internal GlassResourceProjectRow? CachedRow { get; private set; }
        internal GlassFavoriteNote? Note { get; private set; }

        internal ProjectSlot(ResourceProject project, UIElement placeholder)
        {
            Project = project;
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(GlassResourceProjectRow.RowHeight) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Children.Add(placeholder);
        }

        internal void Realize(GlassResourceProjectRow row)
        {
            CachedRow = null;
            Children.RemoveAt(0);
            if (_selection is not null) SetColumn(row, 1);
            Children.Insert(0, row);
            if (Note is { } note) note.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;
        }

        internal void ReleaseRow(bool cache)
        {
            if (!cache) CachedRow = null;
            if (Row is not GlassResourceProjectRow row) return;
            if (cache) CachedRow = row;
            Children.RemoveAt(0);
            var placeholder = CreatePlaceholder();
            if (_selection is not null) SetColumn(placeholder, 1);
            Children.Insert(0, placeholder);
            if (cache) Visibility = Visibility.Hidden;
            if (Note is { } note) note.Visibility = Visibility.Hidden;
        }

        internal void SetNote(string? text, bool expanded)
        {
            GlassFavoriteNote? current = Note;
            if (text == current?.Note) return;
            if (current is not null) Children.Remove(current);
            Note = null;
            if (text is null) return;
            var note = new GlassFavoriteNote(text, current?.IsExpanded ?? expanded) { Margin = new Thickness(NoteIndent, 2, 16, 8) };
            // Preserve the note's space so realizing a nearby row never moves the rest of the list.
            note.Visibility = Row is GlassResourceProjectRow ? Visibility.Visible : Visibility.Hidden;
            if (_selection is not null) SetColumn(note, 1);
            SetRow(note, 1);
            Children.Add(note);
            Note = note;
        }

        // Every favorite reserves the checkbox column so rows without one (non-Mod resources) stay aligned.
        internal void SetSelection(bool? selected, bool busy, bool selecting, Style style, Action<bool> change)
        {
            _selecting = selecting;
            if (_selection is null)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                ColumnDefinitions.Add(new ColumnDefinition());
                SetColumn(Row, 1);
                if (Note is { } note) SetColumn(note, 1);
                // The same flat row selector as instance resource management: the thumb sits in a full-height hit band.
                var check = new CheckBox { Style = style, Width = 28, MinHeight = GlassResourceProjectRow.RowHeight,
                    Margin = new Thickness(6, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(check, LauncherText.Get("选择 ") + Project.TranslatedName);
                check.Click += (_, _) => change(check.IsChecked == true);
                Children.Add(check);
                _selection = check;
                // While selecting, the whole row toggles its checkbox instead of opening details or favoriting.
                PreviewMouseLeftButtonDown += (_, args) =>
                {
                    if (!_selecting || _selection is not { IsVisible: true, IsEnabled: true } box || box.IsMouseOver || !Row.IsMouseOver) return;
                    args.Handled = true;
                    box.IsChecked = box.IsChecked != true;
                    change(box.IsChecked == true);
                };
            }
            ColumnDefinitions[0].Width = new GridLength(34);
            _selection.Visibility = selected.HasValue ? Visibility.Visible : Visibility.Hidden;
            _selection.IsEnabled = !busy;
            _selection.IsChecked = selected == true;
        }
    }

    internal GlassResourceBrowserPage(FormMain window, ResourceBrowserCategory? category)
    {
        _window = window;
        _category = category?.Type;
        if (category is not null)
        {
            _search = new LauncherResourceBrowser(category.Type, work => Dispatcher.InvokeAsync(work, DispatcherPriority.Background));
            _search.Changed += Refresh;
        }
        else ResourceFavorites.Observe(this, (_, _) => UpdateFavorites());
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        Content = _layout;
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition());

        var toolbar = new Grid { Height = GlassControls.SearchHeight, Margin = new Thickness(0, 0, 0, 18) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.Children.Add(toolbar);
        _query = new TextBox { Name = "ResourceSearchInput" };
        var searchBox = new GlassSearchField(_query, LauncherText.Get("搜索"), () => Search(), frosted: true,
            afterClear: () => Search(closeFilters: false));
        AutomationProperties.SetName(_query, LauncherText.Get("搜索资源"));
        toolbar.Children.Add(searchBox);
        var filterSlot = new Grid { Margin = new Thickness(12, 0, 0, 0) };
        filterSlot.Children.Add(Frost(null, 8));
        _filter = ActionButton(LauncherText.Get("筛选设置"), (_, _) => ToggleFilters(!_filterOpen), size: GlassControls.Size.Search);
        _filter.Name = "ResourceFilterButton";
        filterSlot.Children.Add(_filter);
        Grid.SetColumn(filterSlot, 1);
        toolbar.Children.Add(filterSlot);
        if (_search is null)
        {
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var notesSlot = new Grid { Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
            notesSlot.Children.Add(Frost(null, 8));
            _notesToggle = ActionButton(LauncherText.Get("收起备注"), (_, _) => {
                _notesExpanded = !_notesExpanded;
                foreach (ProjectSlot slot in _displayedRows) slot.Note?.SetExpanded(_notesExpanded);
                UpdateNotesCaption();
            }, size: GlassControls.Size.Search);
            _notesToggle.ToolTip = LauncherText.Get("展开或收起本页所有收藏的备注");
            notesSlot.Children.Add(_notesToggle);
            Grid.SetColumn(notesSlot, 2);
            toolbar.Children.Add(notesSlot);
            _notesSlot = notesSlot;
            ResourceNotes.Observe(this, () => { if (!_disposed) SyncNotes(); });
            AddFavoriteActions();
            _favoriteFolderBar = BuildFavoriteFolderBar();
        }

        _filterContent = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        var fields = new UniformGrid { Columns = 2 };
        _version = Choice(editable: true);
        _source = Choice();
        _tags = Choice();
        _loader = Choice();
        fields.Children.Add(Field(LauncherText.Get("版本"), _version));
        fields.Children.Add(Field(LauncherText.Get("来源"), _source));
        fields.Children.Add(Field(LauncherText.Get("类型"), _tags));
        _loaderField = Field(LauncherText.Get("加载器"), _loader);
        fields.Children.Add(_loaderField);
        _filterContent.Children.Add(fields);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (_category == ResourceTypes.ModPack && _search is not null)
            actions.Children.Add(ActionButton(LauncherText.Get("安装已有整合包"), (_, _) => ModModpack.ModpackInstall()));
        actions.Children.Add(ActionButton(LauncherText.Get("重置条件"), (_, _) => {
            ResetFilters();
            if (_search is null) Search(closeFilters: false);
            MeasureFilter();
        }));
        actions.Children.Add(ActionButton(LauncherText.Get("应用筛选"), (_, _) => Search(), GlassControls.Tone.Primary));
        foreach (FrameworkElement action in actions.Children) action.Margin = new Thickness(8, 0, 0, 0);
        _filterContent.Children.Add(actions);
        _filterScroll = new ScrollViewer { Content = _filterContent, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _filterPlate = Frost(_filterScroll);
        _filterPlate.Name = "ResourceFilterPanel";
        _filterPlate.ClipToBounds = true;
        Grid.SetRow(_filterPlate, 1);
        _layout.Children.Add(_filterPlate);
        _filterMotion = new SpringMotion(_filterPlate, 0, ApplyFilterPose, new SpringParameters(.28, 1));
        ApplyFilterPose(0);

        var results = new StackPanel();
        _warning = _resources.Text("");
        _warning.TextWrapping = TextWrapping.Wrap;
        _warningPlate = CreateWarning(_warning);
        results.Children.Add(_warningPlate);
        _rows.Name = "ResourceFlatResults";
        _rows.RenderTransformOrigin = new Point(.5, .1);
        _rows.RenderTransform = new TransformGroup { Children = { _rowDepth, _rowY } };
        results.Children.Add(_rows);
        _rowMotion = new SpringMotion(_rows, 1, ApplyRowsPose, MotionTokens.Reveal);
        var status = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 16, 18, 12) };
        _loading = new BlockCurveLoader { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center };
        _loading.SetResourceReference(BlockCurveLoader.ForegroundProperty, "GlassPresentationAccent");
        _failed = new GlassStatusGlyph(GlassStatusGlyph.Kind.Failed, 48) { HorizontalAlignment = HorizontalAlignment.Center };
        _empty = new GlassStatusGlyph(GlassStatusGlyph.Kind.Empty, 48) { HorizontalAlignment = HorizontalAlignment.Center };
        _progress = new ProgressBar { Width = 138, Height = 3, Margin = new Thickness(0, 10, 0, 0), Maximum = 1, BorderThickness = new Thickness() };
        _progress.SetResourceReference(Control.ForegroundProperty, "GlassPresentationAccent");
        _progress.SetResourceReference(Control.BackgroundProperty, "GlassPresentationTrack");
        _status = _resources.Note("", 14);
        _status.TextAlignment = TextAlignment.Center;
        _status.Margin = new Thickness(0, 10, 0, 0);
        _status.MaxWidth = 475;
        _retry = ActionButton(LauncherText.Get("重试"), (_, _) => Reload());
        _retry.HorizontalAlignment = HorizontalAlignment.Center;
        _retry.Margin = new Thickness(0, 12, 0, 0);
        foreach (UIElement element in new UIElement[] { _loading, _failed, _empty, _progress, _status, _retry }) status.Children.Add(element);
        // With no rows, the status sits in the middle of the results card instead of at its top edge.
        _statusHost = new Grid { Children = { status } };
        results.Children.Add(_statusHost);

        _pager = new GlassPagination(_resources, () => ChangePage(0), () => ChangePage(PageNumber - 1),
            () => ChangePage(PageNumber + 1), size =>
            {
                Settings.Set(LauncherResourceBrowser.PageSizeSetting, size);
                if (_search is { } search) search.Resize(size);
                else ResizeFavorites(size);
            });
        results.Children.Add(_pager);
        Scroll = new ScrollViewer { Name = "ResourceResultsScroll", Content = results, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
        SmoothScroll.SetIsEnabled(Scroll, true);
        _viewportTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _viewportTimer.Tick += (_, _) => PrepareViewport();
        Scroll.ScrollChanged += (_, e) => {
            if (e.VerticalChange != 0 && e.VerticalOffset > 0) StopEntrance();
            ScheduleViewport();
        };
        Scroll.SizeChanged += (_, args) => { if (args.WidthChanged) FitPager(); ScheduleViewport(); };
        Scroll.SizeChanged += (_, args) => { if (args.HeightChanged) CenterStatus(); };
        // Feather the material by itself. Rows, hit targets and the scrollbar stay on the sharp foreground layer.
        var background = new GlassSurface {
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(), Margin = new Thickness(4),
            BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0, IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = 14, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
        };
        background.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        var resultsPlate = new Grid { Name = "ResourceResultsPlate", ClipToBounds = true };
        resultsPlate.Children.Add(background);
        var fade = new ScrollEdgeFade(Scroll) { Margin = new Thickness(6, 4, 2, 4) };
        resultsPlate.Children.Add(fade);
        Grid.SetRow(resultsPlate, 2);
        _layout.Children.Add(resultsPlate);
#if NEURO_SCENE
        if (NeuroSceneOptions.Enabled)
            NeuroCardPins.Attach(_layout, NeuroCardPins.Kind.Rose, 1, -4, row: 2);
#endif
        if (_favoriteDock is { } dock)
        {
            // Float the batch commands over the list like instance resource management, and pad the list so its tail stays reachable.
            var tail = new Border { Height = 0 };
            results.Children.Add(tail);
            _favoriteDockTail = tail;
            dock.SizeChanged += (_, _) => RefreshFavoriteDockTail();
            Scroll.SizeChanged += (_, _) => RefreshFavoriteDockTail();
            dock.SetBackdropSource(Scroll);
            resultsPlate.Children.Add(dock);
        }

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (!_filterOpen)
            {
                if (_search is not null || !SelectingFavorites || _favoriteBatchBusy) return;
                e.Handled = true;
                ClearFavoriteSelection();
                return;
            }
            e.Handled = true;
            ToggleFilters(false);
            _filter.Focus();
        };
        _version.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => {
            if (!_synchronizingChoices && !_version.IsDropDownOpen) UpdateLoaderVisibility(present: true);
        }));
        _version.DropDownClosed += (_, _) => {
            if (!_synchronizingChoices) UpdateLoaderVisibility(present: true);
        };
        SizeChanged += (_, _) => { if (_filterOpen) MeasureFilter(); };
        Loaded += (_, _) => {
            if (_search is null) ResourceVersion.ProjectFilesCache.Changed += OnVersionCacheChanged;
            FitPager(); Refresh(); ScheduleViewport();
        };
        Unloaded += (_, _) => {
            ResourceVersion.ProjectFilesCache.Changed -= OnVersionCacheChanged;
            _viewportTimer.Stop();
            StopEntrance();
            if (!_active) ReleaseRows(keepViewport: _search is not null && !_disposed);
        };
        InitializeChoices();
    }

    internal void Open(ResourceBrowserCategory? category, (McInstance Instance, string? Name)? target, bool loadData = true)
    {
        _active = true;
        _pending = null;
        if (!loadData)
        {
            ToggleFilters(_filterOpen, animate: false);
            return;
        }
        if (_search is { } search)
        {
            // Start the translation index alongside the provider request. Never block the
            // dispatcher on the first Mod / data pack title or on another thread's Lazy lock.
            if (_category is ResourceTypes.Mod or ResourceTypes.DataPack && !_waitingForIndex && !WikiIndex.Value.IsCompleted)
                _ = WaitForIndexAsync();
            SelectPageSize();
            if (target is { } selected)
            {
                ResetFilters();
                search.DownloadTarget = selected.Instance;
                _version.Text = selected.Instance.Version.VanillaName ?? ResourceBrowserCatalog.AnyVersion;
                UpdateLoaderVisibility();
                var available = selected.Instance.Version.ModLoaders;
                var type = new[] { ModLoaders.Forge, ModLoaders.Fabric, ModLoaders.NeoForge }.FirstOrDefault(loader => available.HasFlag(loader));
                Select(_loader, type);
                _query.Text = selected.Name ?? "";
                Search(closeFilters: false);
            }
            else if (search.Snapshot.Request is null) Search(closeFilters: false);
            else search.Resize(LauncherResourceBrowser.PageSize);
        }
        else
        {
            if (_category != category?.Type)
            {
                _category = category?.Type;
                _selectedFavorites.Clear();
                _favoritePage = 0;
                _filteredFavorites = null;
                UpdateFavoriteChoices();
                _favoriteFilter = ReadFavoriteFilter();
                Scroll.ScrollToTop();
            }
            // The size may have been changed on a downloads page since this page was last shown.
            SelectPageSize();
            if (_favoritesPerPage != LauncherResourceBrowser.PageSize) ResizeFavorites(LauncherResourceBrowser.PageSize, present: false);
            ReloadFavorites();
        }
        ToggleFilters(_filterOpen, animate: false);
        Refresh();
        ScheduleViewport();
    }

    internal void Leave()
    {
        _active = false;
        if (_favoriteFolderBar is not null) _favoriteFolderBar.IsEnabled = false;
        _loading.IsActive = false;
        _filterMotion.Snap(_filterOpen ? 1 : 0);
        _viewportTimer.Stop();
        StopEntrance();
        _swap?.Abort();
        _swap = null;
        if (!IsLoaded) ReleaseRows(keepViewport: _search is not null && !_disposed);
    }

    private async Task WaitForIndexAsync()
    {
        _waitingForIndex = true;
        await WikiIndex.Value.ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.InvokeAsync(() => {
            _waitingForIndex = false;
            if (_active && !_disposed) ScheduleViewport();
        }, DispatcherPriority.Background);
    }

    internal void ReleaseInactiveRows()
    {
        if (!_active && !IsLoaded) ReleaseRows(keepViewport: false);
    }

    private void ReleaseRows(bool keepViewport)
    {
        // A category hop usually returns to the same scroll position. Keep at most one
        // screen until the window's idle cleanup, never the entire scroll history.
        for (int i = 0; i < _displayedRows.Count; i++)
        {
            int offset = i - _firstVisible;
            bool keep = keepViewport && offset is >= 0 and < RetainedRows;
            // Reattaching a whole tree at once forces WPF to rebind and measure it
            // in a single frame. Mount the remaining cached controls in viewport batches.
            if (!keep || offset >= 3) _displayedRows[i].ReleaseRow(keep);
        }
    }

    internal void Reload()
    {
        if (_search is { } search) search.Refresh();
        else ReloadFavorites();
    }

    internal void Refresh()
    {
        if (!_active || _disposed) return;
        _resources.ApplyPalette();
        if (_search is not { } search) { PresentFavorites(); return; }
        ResourceSearchSnapshot snapshot = search.Snapshot;
        SetWarning(snapshot.Warning);
        SetStatus(snapshot.Loading && snapshot.Results.Count < LauncherResourceBrowser.PageSize, snapshot.Error,
            snapshot.Request is not null && !snapshot.Loading && snapshot.Results.Count == 0 && snapshot.Error is null ? LauncherText.Get("没有符合条件的结果") : null,
            snapshot.Results.Count == 0 ? LauncherText.Get("正在获取列表") : LauncherText.Format("已显示 {0} 项，正在补充…", snapshot.Results.Count), search.Progress,
            partial: snapshot.Results.Count > 0);
        UpdatePager(snapshot.Page, snapshot.CanPrevious, snapshot.CanNext, true);
        if (snapshot.Request is { } request)
            Present(new(request, snapshot.Page, snapshot.Results, request, request.GameVersion is null,
                request.ModLoaders == ModLoaders.None && request.Type is ResourceTypes.Mod or ResourceTypes.ModPack));
    }

    private int PageNumber => _search?.Snapshot.Page ?? _favoritePage;

    private void ChangePage(int number)
    {
        if (_search is { } search) search.Navigate(number);
        else if (number >= 0 && number != _favoritePage)
        {
            _favoritePage = number;
            PresentFavorites();
        }
    }

    private void Search(bool closeFilters = true)
    {
        if (!_active) return;
        if (closeFilters) ToggleFilters(false);
        if (_search is { } search)
        {
            var source = _category == ResourceTypes.Map ? ResourcePlatforms.CurseForge : Value(_source, ResourcePlatforms.Any);
            search.Start(new(_query.Text, GameVersion, Value(_tags, ""), _loaderField.Visibility == Visibility.Visible
                ? Value(_loader, ModLoaders.None) : ModLoaders.None, source), LauncherResourceBrowser.PageSize);
        }
        else
        {
            _favoritePage = 0;
            _favoriteFilter = ReadFavoriteFilter();
            _filteredFavorites = null;
            if (_favoriteError is not null) ReloadFavorites();
            else PresentFavorites();
        }
    }

    private async void ReloadFavorites()
    {
        if (_readingFavorites || _disposed) return;
        _readingFavorites = true;
        PresentFavorites();
        await Task.Run(ResourceFavorites.Store.Reload).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.InvokeAsync(() => {
            _readingFavorites = false;
            if (!_disposed) UpdateFavorites(force: true);
        }, DispatcherPriority.Background);
    }

    private void UpdateFavorites(bool force = false)
    {
        if (!_active || _readingFavorites || _changingFolders) return;
        var store = ResourceFavorites.Store;
        var list = store.Snapshot;
        Exception? error = store.LoadError ?? store.LastOperationError;
        bool versionCacheChanged = _filteredFavorites is not null && _filteredVersionCacheRevision != ResourceVersion.ProjectFilesCache.Revision;
        if (!versionCacheChanged && ReferenceEquals(list, _favorites) && ReferenceEquals(error, _favoriteError))
        {
            // Reload preserves the snapshot when nothing on disk changed. Clear the busy
            // state without rebuilding filters, project models, row controls and icons.
            if (force) { PresentFavorites(); SyncNotes(); }
            return;
        }
        if (!ReferenceEquals(list, _favorites))
        {
            _favorites = list;
            RefreshFavoriteFolders(store);
        }
        if (_selectedFavorites.Count > 0)
            _selectedFavorites.IntersectWith(FolderEntries.Where(IsSelectableFavorite).Select(entry => entry.Identity));
        _favoriteError = error;
        _filteredFavorites = null;
        UpdateFavoriteChoices();
        PresentFavorites();
    }

    private int _cacheRefreshQueued;
    private void OnVersionCacheChanged()
    {
        if (Dispatcher.HasShutdownStarted || System.Threading.Interlocked.Exchange(ref _cacheRefreshQueued, 1) != 0) return;
        _ = Dispatcher.InvokeAsync(() => {
            System.Threading.Interlocked.Exchange(ref _cacheRefreshQueued, 0);
            if (IsLoaded && !_disposed && _active && _search is null) UpdateFavorites();
        }, DispatcherPriority.Background);
    }

    private void PresentFavorites()
    {
        if (!_active) return;
        var entries = FolderEntries;
        long versionCacheRevision = ResourceVersion.ProjectFilesCache.Revision;
        if (_filteredFavorites is not null && _filteredVersionCacheRevision != versionCacheRevision)
            _filteredFavorites = null;
        if (_filteredFavorites is null)
        {
            var snapshot = ResourceVersion.ProjectFilesCache.Snapshot(out _filteredVersionCacheRevision);
            var evaluated = entries.Select(entry => (Entry: entry, State: _favoriteFilter.EvaluateCached(entry, snapshot)))
                .Where(item => item.State != ResourceFavoriteCompatibilityState.Mismatch)
                .OrderBy(item => item.State == ResourceFavoriteCompatibilityState.Unverified ? 1 : 0)
                .ToArray();
            _filteredFavorites = evaluated.Select(item => item.Entry).ToArray();
            _filteredFavoriteStates = evaluated.Select(item => item.State).ToArray();
            _favoriteDisplayPage = -1;
        }
        int pages = Math.Max(1, (_filteredFavorites.Length + _favoritesPerPage - 1) / _favoritesPerPage);
        _favoritePage = Math.Clamp(_favoritePage, 0, pages - 1);
        if (_favoriteDisplayPage != _favoritePage)
        {
            _favoriteDisplayPage = _favoritePage;
            int skip = _favoritePage * _favoritesPerPage;
            var pageEntries = _filteredFavorites.Skip(skip).Take(_favoritesPerPage).ToArray();
            var pageStates = (_filteredFavoriteStates ?? Array.Empty<ResourceFavoriteCompatibilityState>()).Skip(skip).Take(_favoritesPerPage).ToArray();
            _favoriteProjects = pageEntries.Select(entry => new ResourceProject(entry.ProjectJson)).ToArray();
            _favoriteCompatibilityNotices = pageStates
                .Select(state => state == ResourceFavoriteCompatibilityState.Unverified ? LauncherText.Get("兼容性待确认") : null)
                .ToArray();
        }
        bool hasUnverified = _filteredFavoriteStates?.Any(state => state == ResourceFavoriteCompatibilityState.Unverified) == true;
        SetWarning(_favoriteError is not null
            ? LauncherText.Format("无法读取或保存收藏，原文件已保留。点击搜索可重试。\n{0}", _favoriteError.Message)
            : hasUnverified
                ? LauncherText.Get("部分收藏仅有项目级标签，尚未核对文件级版本与加载器组合，已标为「兼容性待确认」；打开详情获取文件列表后可自动核实。")
                : null);
        SetStatus(_readingFavorites, null, _filteredFavorites.Length > 0 || _readingFavorites ? null : EmptyFavoritesMessage(entries),
            LauncherText.Get("正在读取收藏"), null);
        UpdatePager(_favoritePage, !_readingFavorites && _favoritePage > 0, !_readingFavorites && _favoritePage + 1 < pages, _filteredFavorites.Length > 0);
        UpdateFavoriteActions();
        // A store reload can rebuild the result array without changing the current view's filters or page.
        Present(new(_favoriteFilter, _favoritePage, _favoriteProjects!,
            null, _favoriteFilter.GameVersion is null, _favoriteFilter.Loader == ModLoaders.None, _favoriteCompatibilityNotices));
    }

    private string EmptyFavoritesMessage(IReadOnlyList<ResourceFavorite> entries)
    {
        if (_favoriteError is not null && entries.Count == 0) return LauncherText.Get("收藏暂时不可用。修复收藏文件后点击搜索重试。");
        if (_favoriteFolder is not null && !entries.Any(IsSelectableFavorite))
            return _favoriteFolder.Length == 0 ? LauncherText.Get("尚未分组的收藏会显示在这里。")
                : LauncherText.Get("此收藏夹暂无当前类型的资源。请在全部收藏中勾选资源，再点击「添加到收藏夹」。");
        return entries.Count == 0 ? LauncherText.Get("还没有收藏。点击资源项目旁的收藏按钮即可添加。") : LauncherText.Get("没有符合当前筛选条件的收藏。");
    }

    // Keep the first favorite of the current page in view when the page size changes.
    private void ResizeFavorites(int size, bool present = true)
    {
        if (size <= 0 || size == _favoritesPerPage) return;
        int first = _favoritePage * _favoritesPerPage;
        _favoritesPerPage = size;
        _favoritePage = first / size;
        _favoriteDisplayPage = -1;
        if (present) PresentFavorites();
    }

    private ResourceFavoriteFilter ReadFavoriteFilter() => new() {
        Category = _category, Name = _query.Text, GameVersion = GameVersion, Tag = Value(_tags, ""),
        Source = Value(_source, ResourcePlatforms.Any), Loader = _loaderField.Visibility == Visibility.Visible ? Value(_loader, ModLoaders.None) : ModLoaders.None
    };

    // Each favorites category selects only its own type, so one batch never mixes resource kinds.
    private bool IsSelectableFavorite(ResourceFavorite entry) => _category is not { } type || (entry.Types & type) != 0;

    private FrameworkElement BuildFavoriteFolderBar()
    {
        // The selector lives outside this page's visual tree. Share its live palette and control styles.
        var bar = new StackPanel { Resources = Resources, Margin = new Thickness(6, 0, 6, 4), IsEnabled = false };
        var heading = new DockPanel { Margin = new Thickness(6, 0, 0, 5) };
        Button Tool(string label, string geometry)
        {
            var glyph = new Path { Data = Geometry.Parse(geometry), Width = 16, Height = 16, Stretch = Stretch.None,
                StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            glyph.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
            var button = GlassControls.Icon(glyph, LauncherText.Get(label), 28);
            DockPanel.SetDock(button, Dock.Right);
            heading.Children.Add(button);
            return button;
        }
        var menu = Tool("管理收藏夹", "M2,8 h1 M7.5,8 h1 M13,8 h1");
        menu.Click += (_, _) => ShowFavoriteFolderMenu(menu);
        var create = Tool("新建收藏夹", "M2,8 H14 M8,2 V14");
        create.Click += async (_, _) => await ManageFavoriteFolderAsync("create");
        var title = _resources.Text(LauncherText.Get("收藏夹"));
        title.FontSize = 12;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
        heading.Children.Add(title);
        bar.Children.Add(heading);
        _favoriteFolders = Choice();
        _favoriteFolders.Name = "FavoriteFolders";
        _favoriteFolders.Padding = new Thickness(34, 0, 30, 0);
        AutomationProperties.SetLabeledBy(_favoriteFolders, title);
        _favoriteFolders.SelectionChanged += OnFavoriteFolderChanged;
        var icon = new Path { Data = Geometry.Parse(ModBase.Logo.IconButtonOpen), Stretch = Stretch.Uniform,
            Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(10, 0, 0, 0), IsHitTestVisible = false };
        icon.SetResourceReference(Shape.FillProperty, "GlassPresentationSecondary");
        bar.Children.Add(new Grid { Children = { _favoriteFolders, icon } });
        return bar;
    }

    private void ShowFavoriteFolderMenu(Button target)
    {
        var options = new List<GlassChoicePopup.Option> {
            new(LauncherText.Get("导入分享码"), async () => await ManageFavoriteFolderAsync("import"), GlassSidebarIcons.Download),
            new(LauncherText.Get("导出分享码"), async () => await ManageFavoriteFolderAsync("export"), ModBase.Logo.IconButtonSave)
        };
        if (_favoriteFolder is { Length: > 0 })
        {
            options.Add(new(LauncherText.Get("重命名"), async () => await ManageFavoriteFolderAsync("rename"), ModBase.Logo.IconButtonEdit));
            options.Add(new(LauncherText.Get("删除"), async () => await ManageFavoriteFolderAsync("delete"), ModBase.Logo.IconButtonDelete));
        }
        GlassChoicePopup.Show(target, options);
    }

    private async Task ManageFavoriteFolderAsync(string action)
    {
        if (_changingFolders || _favoriteBatchBusy || _readingFavorites) return;
        _changingFolders = true;
        UpdateFavoriteActions();
        try
        {
            // A rename also raises Store.Changed. Wait for the new name before selecting a fallback.
            var next = await FavoriteFolders.ManageAsync(ResourceFavorites.Store, _favoriteFolder, action);
            if (!_disposed && next != _favoriteFolder)
            {
                ResetFolderSelection(next);
                // Importing IDs that already exist can select a different folder without changing the store.
                _favorites = _folderEntries = null;
            }
        }
        finally
        {
            _changingFolders = false;
            if (!_disposed) UpdateFavorites(force: true);
        }
    }

    private void RefreshFavoriteFolders(ResourceFavoriteStore store)
    {
        var picker = _favoriteFolders!;
        picker.SelectionChanged -= OnFavoriteFolderChanged;
        try
        {
            picker.Items.Clear();
            void Add(string label, string? folder, int count)
            {
                var item = Item(LauncherText.Format("{0} ({1})", label, count), folder);
                item.ToolTip = item.Content;
                picker.Items.Add(item);
            }
            Add(LauncherText.Get("全部收藏"), null, _favorites!.Count);
            Add(LauncherText.Get("默认收藏夹"), "", _favorites.Count(entry => store.InGroup("", entry.Identity)));
            foreach (var group in store.Groups) Add(group.Name, group.Name, group.Members.Count);
            var selected = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals((string?)item.Tag, _favoriteFolder, StringComparison.OrdinalIgnoreCase)) ?? (ComboBoxItem)picker.Items[0];
            picker.SelectedItem = selected;
            if (_favoriteFolder != (string?)selected.Tag) ResetFolderSelection((string?)selected.Tag);
            ApplyFolderScope(store);
        }
        finally { picker.SelectionChanged += OnFavoriteFolderChanged; }
    }

    private void ResetFolderSelection(string? name)
    {
        _favoriteFolder = name;
        _selectedFavorites.Clear();
        _favoritePage = 0;
        _filteredFavorites = null;
        Scroll.ScrollToTop();
    }

    private void ApplyFolderScope(ResourceFavoriteStore store)
    {
        _favoriteFolders!.ToolTip = (_favoriteFolders.SelectedItem as ComboBoxItem)?.Content;
        _folderEntries = _favoriteFolder is null ? null : _favorites?.Where(entry => store.InGroup(_favoriteFolder, entry.Identity)).ToArray();
    }

    private void OnFavoriteFolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_favoriteFolders?.SelectedItem is not ComboBoxItem item || _favoriteFolder == (string?)item.Tag) return;
        ResetFolderSelection((string?)item.Tag);
        ApplyFolderScope(ResourceFavorites.Store);
        UpdateFavoriteChoices();
        _favoriteFilter = ReadFavoriteFilter();
        PresentFavorites();
    }

    private void AddFavoriteActions()
    {
        var dock = new GlassSelectionDock { KeepSingleRow = true };
        Button Command(string caption, RoutedEventHandler click)
        {
            var button = new Button { Content = caption };
            button.Click += click;
            return button;
        }
        _selectFavoritePage = Command(LauncherText.Get("全选本页"), (_, _) => {
            foreach (var entry in SelectableFavoritesOnPage()) _selectedFavorites.Add(entry.Identity);
            UpdateFavoriteActions();
        });
        _downloadFavorites = Command(LauncherText.Get("批量下载"), async (_, _) => await RunFavoriteBatchAsync(FavoriteAction.Download));
        _addToFolder = Command(LauncherText.Get("添加到收藏夹"), async (_, _) => await RunFavoriteBatchAsync(FavoriteAction.AddToFolder));
        _removeFromFolder = Command(LauncherText.Get("移出收藏夹"), async (_, _) => await RunFavoriteBatchAsync(FavoriteAction.RemoveFromFolder));
        _exportSelection = Command(LauncherText.Get("导出所选"), (_, _) => FavoriteFolders.CopyCode(_selectedFavorites));
        _removeFavorites = Command(LauncherText.Get("取消收藏"), async (_, _) => await RunFavoriteBatchAsync(FavoriteAction.Unfavorite));
        _removeFavorites.ToolTip = LauncherText.Get("取消收藏会从所有收藏夹移除");
        // Like LauncherText.Get("取消选择") in instance resource management: drop the selection and let the dock leave.
        _clearFavoriteSelection = Command(LauncherText.Get("取消选择"), (_, _) => ClearFavoriteSelection());
        dock.AddCommand(_selectFavoritePage, ModBase.Logo.IconButtonCheck);
        dock.AddCommand(_downloadFavorites, GlassSidebarIcons.Download);
        dock.AddCommand(_addToFolder, ModBase.Logo.IconButtonOpen);
        dock.AddCommand(_removeFromFolder, GlassSelectionDock.DisableIcon);
        dock.AddCommand(_exportSelection, ModBase.Logo.IconButtonSave);
        dock.AddCommand(_removeFavorites, GlassSelectionDock.DeleteIcon, danger: true);
        dock.AddCommand(_clearFavoriteSelection, GlassSelectionDock.CancelIcon, dismiss: true);
        _favoriteDock = dock;
    }

    private void RefreshFavoriteDockTail()
    {
        if (_favoriteDock is { } dock && _favoriteDockTail is { } tail) tail.Height = dock.ScrollClearance(Scroll);
    }

    private IEnumerable<ResourceFavorite> SelectableFavoritesOnPage() =>
        (_filteredFavorites ?? Array.Empty<ResourceFavorite>()).Skip(_favoritePage * _favoritesPerPage).Take(_favoritesPerPage).Where(IsSelectableFavorite);

    private void ClearFavoriteSelection()
    {
        if (_favoriteBatchBusy || !SelectingFavorites) return;
        _selectedFavorites.Clear();
        UpdateFavoriteActions();
    }

    private void UpdateFavoriteActions()
    {
        if (_favoriteDock is not { } dock) return;
        bool available = !_readingFavorites && !_favoriteBatchBusy && !_changingFolders;
        _favoriteFolderBar!.IsEnabled = _active && available;
        var page = SelectableFavoritesOnPage();
        int count = _selectedFavorites.Count;
        dock.Status.Text = LauncherText.Format("已选 {0} 项", count);
        _selectFavoritePage!.IsEnabled = available && page.Any(entry => !_selectedFavorites.Contains(entry.Identity));
        // Modpacks each install as a whole instance, so they can be removed together but not downloaded together.
        bool downloadable = _category is { } type && FavoriteModBatch.CanBatchDownload(type);
        _downloadFavorites!.Visibility = VisibilityFor(downloadable);
        _removeFromFolder!.Visibility = VisibilityFor(_favoriteFolder is { Length: > 0 });
        _addToFolder!.IsEnabled = _removeFromFolder.IsEnabled = _exportSelection!.IsEnabled = available && count > 0;
        _downloadFavorites.IsEnabled = _removeFavorites!.IsEnabled = available && count > 0;
        _clearFavoriteSelection!.IsEnabled = !_favoriteBatchBusy && count > 0;
        // Keep the dock up while a batch runs, even if the store reload trims the selection underneath it.
        dock.ShowSelection(count, CanAnimate && IsVisible, count > 0 || _favoriteBatchBusy);
        RefreshFavoriteDockTail();
        foreach (ProjectSlot slot in _displayedRows) SyncFavoriteSelection(slot);
    }

    private bool TrySelectIdentity(ResourceProject project, out ResourceFavoriteIdentity identity)
    {
        identity = default;
        return (_category is not { } type || (project.Types & type) != 0) &&
            ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out identity);
    }

    private void SyncFavoriteSelection(ProjectSlot slot)
    {
        bool selectable = TrySelectIdentity(slot.Project, out var identity);
        slot.SetSelection(selectable ? _selectedFavorites.Contains(identity) : null, _favoriteBatchBusy || _readingFavorites || _changingFolders,
            SelectingFavorites, _resources.Style("GlassPresentationRowSelector"), selected => ChooseFavorite(identity, selected));
    }

    private void ChooseFavorite(ResourceFavoriteIdentity identity, bool selected)
    {
        if (_favoriteBatchBusy || _readingFavorites) return;
        if (selected) _selectedFavorites.Add(identity);
        else _selectedFavorites.Remove(identity);
        UpdateFavoriteActions();
    }

    private enum FavoriteAction { AddToFolder, RemoveFromFolder, Download, Unfavorite }

    private async Task RunFavoriteBatchAsync(FavoriteAction action)
    {
        if (_favoriteBatchBusy || _readingFavorites || _changingFolders) return;
        var selected = FolderEntries.Where(entry => _selectedFavorites.Contains(entry.Identity)).ToArray();
        if (selected.Length == 0) return;
        _favoriteBatchBusy = true;
        UpdateFavoriteActions();
        try
        {
            if (action == FavoriteAction.Unfavorite) await FavoriteModBatch.RemoveAsync(selected, ResourceFavorites.Store);
            else if (action is FavoriteAction.AddToFolder or FavoriteAction.RemoveFromFolder)
            {
                var ids = selected.Select(entry => entry.Identity).ToArray();
                bool saved = action == FavoriteAction.AddToFolder
                    ? await FavoriteFolders.AddAsync(ResourceFavorites.Store, ids)
                    : _favoriteFolder is { Length: > 0 } name && await FavoriteFolders.RemoveAsync(ResourceFavorites.Store, name, ids);
                if (saved) _selectedFavorites.Clear();
            }
            else if (_category is { } type && FavoriteModBatch.CanBatchDownload(type))
                await GlassFavoriteBatchView.RunAsync(selected, type, () => _window?.RefreshGlassLocalResources());
        }
        finally
        {
            _favoriteBatchBusy = false;
            if (!_disposed) UpdateFavoriteActions();
        }
    }

    private void Present(Rows next)
    {
        if (_pending is { } pending && next.SamePage(pending) && next.Projects.SequenceEqual(pending.Projects, ReferenceEqualityComparer.Instance)) return;
        _pending = next;
        if (!next.SamePage(_displayed) && _displayedRows.Count > 0 && CanAnimate && _rowMotion.Value > ExitThreshold)
        {
            _rows.IsHitTestVisible = false;
            if (_rowMotion.Target != 0) _rowMotion.Retarget(0);
            return;
        }
        CommitRows();
    }

    private void StopEntrance()
    {
        _enterRows = false;
        _entrance.Stop();
    }

    private void ApplyRowsPose(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        _rows.Opacity = p;
        _rowY.Y = MotionTokens.PageTravel * (1 - p);
        _rowDepth.ScaleX = _rowDepth.ScaleY = MotionTokens.RevealScale + (1 - MotionTokens.RevealScale) * p;
        if (p > ExitThreshold || _rowMotion.Target != 0 || _swap?.Status == DispatcherOperationStatus.Pending) return;
        _swap = Dispatcher.InvokeAsync(CommitRows, DispatcherPriority.Background);
    }

    private void CommitRows()
    {
        _swap = null;
        if (!_active || _pending is not { } next) return;
        bool replace = !next.SamePage(_displayed);
        bool changed = replace || !next.Projects.SequenceEqual(_displayed!.Projects, ReferenceEqualityComparer.Instance);
        if (!changed && _displayedRows.Count == next.Projects.Count)
        {
            // A quick A -> B -> A can reverse an exit before the queued swap runs.
            _displayed = next;
            _rows.IsHitTestVisible = true;
            if (_rowMotion.Target != 1) _rowMotion.Retarget(1, !CanAnimate);
            ScheduleViewport();
            return;
        }
        if (replace || _displayedRows.Count == 0)
        {
            _firstVisible = 0;
            _entrance.Stop();
            _enterRows = true;
        }
        int common = 0;
        if (!replace)
            while (common < _displayedRows.Count && common < next.Projects.Count &&
                ReferenceEquals(_displayedRows[common].Project, next.Projects[common])) common++;
        for (int index = _displayedRows.Count - 1; index >= common; index--)
        {
            _rows.Children.RemoveAt(index);
            _displayedRows.RemoveAt(index);
        }
        _displayed = next;
        _rows.IsHitTestVisible = true;
        if (replace) Scroll.ScrollToTop();
        // Only the exit moves the whole stack. The new rows own the entrance, including notes.
        if (_rowMotion.Target != 1 || _rowMotion.IsRunning) _rowMotion.Snap(1);
        double height = Math.Max(Scroll.ViewportHeight, ActualHeight);
        int firstScreen = height > 0 ? (int)Math.Ceiling(height / GlassResourceProjectRow.RowHeight) : next.Projects.Count;
        bool hidePlaceholders = _enterRows && MotionPreferences.AllowsAnimation;
        for (int index = common; index < next.Projects.Count; index++)
        {
            var slot = new ProjectSlot(next.Projects[index], CreatePlaceholder());
            // Keep the layout space but don't flash skeletons and checkboxes before the reveal.
            if (hidePlaceholders && index < firstScreen) slot.Visibility = Visibility.Hidden;
            _displayedRows.Add(slot);
            _rows.Children.Add(slot);
            if (_search is null) SyncFavoriteSelection(slot);
        }
        SyncNotes();
        ScheduleViewport();
    }

    private static Path CreatePlaceholder()
    {
        var placeholder = new Path { Data = Placeholder, Stretch = Stretch.None, Opacity = .18,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        placeholder.SetResourceReference(Shape.FillProperty, "GlassPresentationSecondary");
        return placeholder;
    }

    private void ScheduleViewport()
    {
        if (!_active || _waitingForIndex || _viewportTimer.IsEnabled || _displayedRows.Count == 0 || !IsVisible) return;
        // Start after layout and input, without an extra timer period before the first row.
        _viewportTimer.Interval = TimeSpan.Zero;
        _viewportTimer.Start();
    }

    private void PrepareViewport()
    {
        if (!_active || !IsVisible || !IsLoaded || Scroll.ViewportHeight <= 0 ||
            _displayed is not { } displayed || !displayed.SamePage(_pending))
        {
            _viewportTimer.Stop();
            return;
        }
        _viewportTimer.Interval = TimeSpan.FromMilliseconds(8);
        if (!_rows.IsArrangeValid) return; // The timer will retry after WPF lays out the new slots.
        var viewport = Scroll.Template?.FindName("PART_ScrollContentPresenter", Scroll) as FrameworkElement ?? Scroll;
        double top = -_rows.TranslatePoint(new Point(), viewport).Y;
        double bottom = top + Scroll.ViewportHeight;
        double margin = Math.Min(208, Scroll.ViewportHeight / 2);
        int screenRows = (int)Math.Ceiling(Scroll.ViewportHeight / GlassResourceProjectRow.RowHeight);
        bool animate = _enterRows && CanAnimate;
        int prepared = 0;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        bool Prepare(double from, double to, bool visible)
        {
            // Use actual layout offsets (including variable-height notes), never animated positions.
            int first = 0, end = _displayedRows.Count;
            while (first < end)
            {
                int mid = first + (end - first) / 2;
                var slot = _displayedRows[mid];
                if (VisualTreeHelper.GetOffset(slot).Y + slot.RenderSize.Height <= from) first = mid + 1;
                else end = mid;
            }
            if (visible) _firstVisible = first;
            for (int currentIndex = first; currentIndex < _displayedRows.Count; currentIndex++)
            {
                var entry = _displayedRows[currentIndex];
                if (VisualTreeHelper.GetOffset(entry).Y >= to) break;
                if (entry.Row is GlassResourceProjectRow existing)
                {
                    if (visible) existing.LoadIcon();
                    continue;
                }
                if (prepared >= 4 || prepared > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 3) return true;
                var project = entry.Project;
                string? compatibilityNotice = displayed.CompatibilityNotices is not null && currentIndex < displayed.CompatibilityNotices.Count
                    ? displayed.CompatibilityNotices[currentIndex] : null;
                var row = entry.CachedRow ?? new GlassResourceProjectRow(project, _resources, displayed.ShowVersion, displayed.ShowLoader,
                    () => {
                        if (_search is null && SelectingFavorites && TrySelectIdentity(project, out var identity))
                            ChooseFavorite(identity, !_selectedFavorites.Contains(identity));
                        else OpenDetail(project, displayed.Request);
                    }, showStatistics: _search is not null, compatibilityNotice: compatibilityNotice);
                entry.Realize(row);
                if (visible)
                {
                    if (animate) _entrance.Append(entry, screenRows);
                    row.LoadIcon();
                }
                prepared++;
            }
            return false;
        }
        if (!Prepare(top, bottom, true) && !Prepare(top - margin, bottom + margin, false)) _viewportTimer.Stop();
    }

    // Update the note without moving its row to a different visual parent during an entrance.
    private void SyncNotes()
    {
        if (_search is not null || _notesToggle is null) return;
        bool any = false;
        foreach (ProjectSlot entry in _displayedRows)
        {
            string? note = ResourceNotes.Get(entry.Project);
            entry.SetNote(note, _notesExpanded);
            any |= note is not null;
        }
        _notesSlot!.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        UpdateNotesCaption();
        if (any) ScheduleViewport();
    }

    private void UpdateNotesCaption() => _notesToggle!.Content = _notesExpanded ? LauncherText.Get("收起备注") : LauncherText.Get("展开备注");

    private void OpenDetail(ResourceProject project, SearchRequest? request)
    {
        var page = _search is null ? FormMain.PageType.Favorites : FormMain.PageType.Download;
        object[] args = ItemRules.BuildDetailArguments(project, (int)page, request, null, _search?.DownloadTarget,
            (int)FormMain.PageType.Download, (int)FormMain.PageType.ResourceDetail, (int)FormMain.PageType.InstanceSetup);
        if (_search is null)
        {
            if (_category is { } type && project.Types.HasFlag(type)) args[4] = type;
            else if ((ResourceTypes)args[4] == ResourceTypes.ModOrDataPack) args[4] = ResourceTypes.Mod;
        }
        Logger.Info("按下资源工程列表项：" + project.TranslatedName);
        _window.PageChange(new FormMain.PageStackData { Page = FormMain.PageType.ResourceDetail, Additional = args });
    }

    private void InitializeChoices()
    {
        _source.Items.Add(Item(LauncherText.Get("全部"), ResourcePlatforms.Any));
        _source.Items.Add(Item("CurseForge", ResourcePlatforms.CurseForge));
        _source.Items.Add(Item("Modrinth", ResourcePlatforms.Modrinth));
        foreach (var (label, loader) in new[] { ("任意 Mod 加载器", ModLoaders.None), ("Forge", ModLoaders.Forge),
            ("NeoForge", ModLoaders.NeoForge), ("Fabric", ModLoaders.Fabric), ("LiteLoader", ModLoaders.LiteLoader) })
            _loader.Items.Add(Item(label, loader));
        if (_search is null) UpdateFavoriteChoices();
        else
        {
            // Searches only need the selected values. Avoid creating dozens of hidden
            // ComboBoxItems on the dispatcher during the first visit to every category.
            _version.Items.Add(Item(ResourceBrowserCatalog.AnyVersion));
            _tags.Items.Add(Item(LauncherText.Get("全部"), ""));
        }
        ResetFilters();
    }

    private void EnsureDownloadChoices()
    {
        if (_search is null || _version.Items.Count > 1) return;
        var versions = ResourceBrowserCatalog.GameVersions;
        if (ModDownload.AllDrops?.FirstOrDefault() > 250 && McVersion.DropToVersion(ModDownload.AllDrops[0]) is { } highest &&
            !versions.Contains(highest)) _version.Items.Add(Item(highest));
        foreach (string version in versions.Skip(1)) _version.Items.Add(Item(version));
        foreach (var tag in ResourceBrowserCatalog.Tags(_category!.Value).Skip(1))
        {
            var item = Item(LauncherText.Get(tag.Label), tag.Value);
            item.IsEnabled = !tag.Heading;
            item.Padding = new Thickness(tag.Indent + 10, 5, 10, 5);
            _tags.Items.Add(item);
        }
    }

    private void UpdateFavoriteChoices()
    {
        string version = _version.Text;
        string tag = Value(_tags, "");
        ModLoaders loader = Value(_loader, ModLoaders.None);
        var scope = FolderEntries.Where(entry => entry.Matches(_category, null)).ToArray();
        _synchronizingChoices = true;
        try
        {
            _version.Items.Clear();
            _version.Items.Add(Item(ResourceBrowserCatalog.AnyVersion));
            var versions = scope.SelectMany(entry => entry.KnownGameVersions);
            if (_favoriteFilter.Category == _category && _favoriteFilter.GameVersion is { Length: > 0 } appliedVersion &&
                ResourceFavoriteFilter.IsGameVersionLabel(appliedVersion))
                versions = versions.Append(appliedVersion);
            foreach (var value in versions.Distinct(StringComparer.Ordinal)
                .OrderByDescending(value => value, Comparer<string>.Create(McUtils.CompareVersion)))
                _version.Items.Add(Item(value));
            var matchingVersion = !string.IsNullOrEmpty(version)
                ? _version.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Content as string, version, StringComparison.Ordinal))
                : null;
            if (matchingVersion is not null) _version.SelectedItem = matchingVersion;
            else _version.SelectedIndex = 0;
            if (!string.IsNullOrEmpty(version)) _version.Text = version;
            _tags.Items.Clear();
            _tags.Items.Add(Item(LauncherText.Get("全部"), ""));
            var tags = scope.SelectMany(entry => entry.Tags);
            if (_favoriteFilter.Category == _category && _favoriteFilter.Tag is { Length: > 0 } appliedTag) tags = tags.Append(appliedTag);
            foreach (var value in tags.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal))
                _tags.Items.Add(Item(value, value));
            Select(_tags, tag);
        }
        finally
        {
            _synchronizingChoices = false;
        }
        UpdateLoaderVisibility();
        if (_loaderField.Visibility == Visibility.Visible) Select(_loader, loader);
        else if (_favoriteFilter.Loader != ModLoaders.None)
        {
            _favoriteFilter = WithFavoriteLoader(_favoriteFilter, ModLoaders.None);
            _filteredFavorites = null;
        }
    }

    private static ResourceFavoriteFilter WithFavoriteLoader(ResourceFavoriteFilter filter, ModLoaders loader) => new() {
        Category = filter.Category, Name = filter.Name, Source = filter.Source,
        Tag = filter.Tag, GameVersion = filter.GameVersion, Loader = loader
    };

    private void ResetFilters()
    {
        if (_search is not null) _search.DownloadTarget = null;
        _synchronizingChoices = true;
        try
        {
            _query.Text = "";
            _version.SelectedIndex = 0;
            _version.Text = ResourceBrowserCatalog.AnyVersion;
            _source.SelectedIndex = _category == ResourceTypes.Map && _search is not null ? 1 : 0;
            _source.IsEnabled = _category != ResourceTypes.Map || _search is null;
            _tags.SelectedIndex = 0;
            _loader.SelectedIndex = 0;
        }
        finally
        {
            _synchronizingChoices = false;
        }
        UpdateLoaderVisibility();
    }

    private string? GameVersion
    {
        get
        {
            string value = _version.Text.Trim();
            if (value.Length == 0 || value == ResourceBrowserCatalog.AnyVersion) return null;
            return _search is null || value.Contains('.') || value.Contains('w') ? value : null;
        }
    }

    private void UpdateLoaderVisibility(bool present = false)
    {
        if (_synchronizingChoices) return;
        bool available = _category == ResourceTypes.Mod && GameVersion is { } value && (value.Contains('.') || value.Contains('w'));
        _loaderField.Visibility = VisibilityFor(available);
        if (!available)
        {
            _loader.SelectedIndex = 0;
            if (_search is null && _favoriteFilter.Loader != ModLoaders.None)
            {
                _favoriteFilter = WithFavoriteLoader(_favoriteFilter, ModLoaders.None);
                _filteredFavorites = null;
                if (present) PresentFavorites();
            }
        }
    }

    private void SelectPageSize() => _pager.SelectSize(LauncherResourceBrowser.PageSize);

    private void SetStatus(bool loading, Exception? error, string? empty, string title, double? progress, bool partial = false)
    {
        _loading.IsActive = loading && !partial;
        _loading.Visibility = VisibilityFor(loading && !partial);
        _failed.Visibility = VisibilityFor(error is not null);
        _empty.Visibility = VisibilityFor(empty is not null);
        _progress.Visibility = VisibilityFor(loading && !partial && progress.HasValue);
        if (progress is { } value && double.IsFinite(value)) _progress.Value = Math.Clamp(value, 0, 1);
        _status.Text = loading ? title : error?.Message ?? empty ?? "";
        _status.Visibility = VisibilityFor(_status.Text.Length > 0);
        _retry.Visibility = VisibilityFor(error is not null);
        if (_status.Parent is FrameworkElement host) host.Visibility = _status.Visibility;
        CenterStatus();
    }

    private void CenterStatus()
    {
        bool alone = _rows.Children.Count == 0 && _status.Visibility == Visibility.Visible;
        _statusHost.MinHeight = alone && Scroll.ActualHeight > 0 ? Math.Max(0, Scroll.ActualHeight - 24) : 0;
    }

    private void SetWarning(string? warning)
    {
        _warning.Text = warning ?? "";
        _warningPlate.Visibility = VisibilityFor(!string.IsNullOrWhiteSpace(warning));
    }

    private void UpdatePager(int index, bool canPrevious, bool canNext, bool visible) =>
        _pager.UpdateNavigation(index, canPrevious, canNext, visible);

    private void FitPager()
    {
        if (_window?.GlassView is not { ActualWidth: > 0 } view || !view.IsAncestorOf(this)) return;
        // Reserve the full unfolded dock width so its motion never reflows the list or grabs a pager click.
        double left = _pager.TranslatePoint(new Point(), view).X;
        double width = Math.Max(_pager.NextButton.Width, Math.Floor(view.ActualWidth - view.MusicDockReservedWidth - left - 8));
        _pager.MaxWidth = width;
        _pager.SizeChoice.MaxWidth = Math.Max(0, width - _pager.SizeChoice.Margin.Right);
    }

    private GlassSurface Frost(UIElement? content, double radius = 10)
    {
        var surface = new GlassSurface { Child = content, CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(.7),
            BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0, IsHitTestVisible = content is not null };
        surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        surface.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return surface;
    }

    private FrameworkElement CreateWarning(UIElement content)
    {
        var surface = Frost(content);
        surface.Padding = new Thickness(12, 9, 12, 9);
        surface.Margin = new Thickness(0, 4, 8, 12);
        surface.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationWarnEdge");
        return surface;
    }

    private ComboBox Choice(bool editable = false) => new() { Style = _resources.Style("GlassPresentationComboBox"),
        IsEditable = editable, IsTextSearchEnabled = false };
    private static ComboBoxItem Item(string label, object? tag = null) => new() { Content = label, Tag = tag };
    private static T Value<T>(ComboBox combo, T fallback) => combo.SelectedItem is ComboBoxItem { Tag: T value } ? value : fallback;
    private static void Select<T>(ComboBox combo, T value)
    {
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value));
        if (combo.SelectedItem is null && combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private StackPanel Field(string title, FrameworkElement editor)
    {
        AutomationProperties.SetName(editor, title);
        var label = _resources.Text(title);
        label.FontSize = 13;
        label.Margin = new Thickness(0, 0, 0, 6);
        return new StackPanel { Margin = new Thickness(0, 0, 12, 12), Children = { label, editor } };
    }

    private static Button ActionButton(string text, RoutedEventHandler click,
        GlassControls.Tone tone = GlassControls.Tone.Normal, GlassControls.Size size = GlassControls.Size.Standard)
    {
        var button = GlassControls.Command(text, tone: tone, size: size);
        button.Click += click;
        return button;
    }

    private void ToggleFilters(bool open, bool animate = true)
    {
        _filterOpen = open;
        if (open)
        {
            EnsureDownloadChoices();
            MeasureFilter();
        }
        _filterMotion.Retarget(open ? 1 : 0, !animate || !CanAnimate);
    }

    private void MeasureFilter()
    {
        _filterContent.Measure(new Size(Math.Max(160, ActualWidth - 2), double.PositiveInfinity));
        double available = ActualHeight > 0 ? Math.Max(72, ActualHeight - 156) : 240;
        _filterHeight = Math.Min(_filterContent.DesiredSize.Height + 2, available);
        ApplyFilterPose(_filterMotion.Value);
    }

    private void ApplyFilterPose(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        _filterPlate.Visibility = VisibilityFor(_filterOpen || p > .001);
        _filterPlate.Height = p * _filterHeight;
        _filterPlate.Opacity = p;
        _filterPlate.Margin = new Thickness(0, 0, 0, 18 * p);
        _filterPlate.IsHitTestVisible = _filterOpen;
        _filterScroll.VerticalScrollBarVisibility = _filterOpen && p > .999 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
    }

    private static Visibility VisibilityFor(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Leave();
        ResourceVersion.ProjectFilesCache.Changed -= OnVersionCacheChanged;
        _search?.Dispose();
        _rowMotion.Dispose();
        _filterMotion.Dispose();
        _favoriteDock?.Dispose();
    }
}
