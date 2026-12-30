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
using MeloongCore;
using PCLLF.Presentation.Mods;
using Path = System.Windows.Shapes.Path;

namespace PCL;

public sealed class GlassLocalModRow : Grid
{
    private readonly PageInstanceMod _owner;
    private readonly CheckBox _check;
    private readonly Image _art = new() { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center,
        Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7) };
    private Border? _disabledBadge;
    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subtitle = new() { FontSize = 12, TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _labels = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private LinearGradientBrush? _actionMask;
    private Button? _update;
    private readonly Button _favorite;
    private readonly Button _body;
    private string? _artworkUrl;
    private (string? Version, bool Update, bool Locked, bool Enabled, string? Label, string? Tip, bool Connector)? _chipState;
    private Button? _updateLock;
    private string? _loaderWarning;
    private string? _loaderLabel, _loaderTip;
    private bool _viaConnector;
    private bool _actionsInitialized;
    private bool _showActions;
    private Button? _more;
    public LocalResourceFile Entry { get; private set; }
    private LocalResourceFile? _observed;
    public bool Checked { get => _check.IsChecked == true; set => _check.IsChecked = value; }
    internal event Action<GlassLocalModRow>? SelectionChanged;

    internal GlassLocalModRow(PageInstanceMod owner, LocalResourceFile entry, bool selected)
    {
        _owner = owner;
        Entry = entry;
        MinHeight = GlassPageLayout.CompactResourceRowHeight;
        Background = Brushes.Transparent; // the whole row, not just the text, tracks the pointer
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // hover actions
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // persistent favorite
        // Edge-to-edge hover band behind the whole row; it fades in and out on a short spring.
        GlassControls.AddHoverBand(this);
        _check = new CheckBox {
            Style = GlassDialogControls.Style("GlassPresentationRowSelector"),
            Width = 28, MinHeight = GlassPageLayout.CompactResourceRowHeight, Margin = new Thickness(0, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = selected
        };
        _check.Checked += (_, _) => SelectionChanged?.Invoke(this);
        _check.Unchecked += (_, _) => SelectionChanged?.Invoke(this);
        _check.PreviewMouseLeftButtonDown += (_, _) => _owner.BeginSelectionRange(this);
        Children.Add(_check);

        // Keep the filename aligned with ordinary rows; the update glyph follows the title.
        var titleLine = new Grid { HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 21 };
        GlassPageLayout.PreserveRowSize(titleLine);
        titleLine.ColumnDefinitions.Add(new ColumnDefinition());
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLine.Children.Add(_title);
        // Status at a glance beside the name: version, available update, disabled, loader problems.
        Grid.SetColumn(_chips, 2);
        titleLine.Children.Add(_chips);
        _labels.Children.Add(titleLine);
        _labels.Children.Add(_subtitle);
        _title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        var content = new DockPanel();
        var artwork = new Grid { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0), Children = { _art } };
        DockPanel.SetDock(artwork, Dock.Left);
        content.Children.Add(artwork);
        content.Children.Add(_labels);
        _body = new Button { Content = content, Style = GlassDialogControls.Style("GlassPresentationBandRow"),
            MinHeight = GlassPageLayout.CompactResourceRowHeight, Padding = GlassPageLayout.CompactResourceRowPadding,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _body.Click += (_, _) => Checked = !Checked;
        _body.PreviewMouseLeftButtonDown += (_, _) => {
            if (_update?.IsMouseOver != true) _owner.BeginSelectionRange(this);
        };
        _body.PreviewMouseRightButtonUp += OpenDetails;
        _check.PreviewMouseRightButtonUp += OpenDetails;
        SetColumn(_body, 1);
        SetColumnSpan(_body, 2); // Hover commands cover the faded label without reflowing the row.
        Children.Add(_body);

        _favorite = CreateButton(LauncherText.Get("收藏"), ModBase.Logo.IconButtonLikeLine);
        _favorite.Click += (_, _) => { if (Entry.Project is { } project) FavoriteFolders.Click(_favorite, project, Entry.ProjectVersion); };
        ResourceFavorites.Observe(this, (_, _) => RefreshFavorite());
        SetColumn(_favorite, 3);
        Children.Add(_favorite);
        SetColumn(_actions, 2);
        Children.Add(_actions);
        _actions.Visibility = Visibility.Collapsed;
        _actions.SizeChanged += (_, _) => UpdateActionMask();
        _labels.SizeChanged += (_, args) => {
            // The title has priority when there isn't room for the version and status chips.
            if (args.WidthChanged)
                _chips.Visibility = args.NewSize.Width < 180 ? Visibility.Collapsed : Visibility.Visible;
            UpdateActionMask();
        };
        SizeChanged += (_, args) => { if (_showActions && args.WidthChanged) ArrangeActions(); };
        var separator = new Border { Height = .7, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(76, 0, 8, 0), IsHitTestVisible = false };
        separator.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        SetColumnSpan(separator, 4);
        Children.Add(separator);
        MouseEnter += (_, _) => RefreshActionVisibility(true);
        MouseLeave += (_, _) => RefreshActionVisibility(IsKeyboardFocusWithin);
        IsKeyboardFocusWithinChanged += (_, _) => RefreshActionVisibility(IsMouseOver || IsKeyboardFocusWithin);
        Loaded += (_, _) => { Observe(Entry); Refresh(); };
        Unloaded += (_, _) => Observe(null);
    }

    // Rows are retained across list refreshes. Create optional elements on first use
    // and keep them for later state changes without rebuilding the surrounding row.
    private void RefreshDisabledBadge()
    {
        if (_disabledBadge is null) {
            if (Entry.IsEnabled) return;
            _disabledBadge = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, -5, -3),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
            _disabledBadge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSecondary");
            _disabledBadge.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationPopup");
            var minus = new Border { Width = 10, Height = 2, CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            minus.SetResourceReference(Border.BackgroundProperty, "GlassPresentationPopup");
            _disabledBadge.Child = minus;
            ((Grid)_art.Parent).Children.Insert(1, _disabledBadge);
        }
        _disabledBadge.Visibility = Entry.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CreateUpdateMarker()
    {
        _update = CreateButton(LauncherText.Get("更新"), GlassSelectionDock.UpdateIcon);
        ((Path)_update.Content).SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
        _update.Width = _update.Height = 21;
        _update.MinWidth = _update.MinHeight = 0;
        _update.Padding = new Thickness(3);
        _update.Margin = new Thickness(2, 0, 0, 0);
        _update.VerticalAlignment = VerticalAlignment.Center;
        _update.HorizontalContentAlignment = HorizontalAlignment.Center;
        _update.VerticalContentAlignment = VerticalAlignment.Center;
        _update.Opacity = .4;
        ToolTipService.SetInitialShowDelay(_update, 100);
        _update.Click += (_, args) => { args.Handled = true; Update(); };
        _update.MouseRightButtonUp += (_, args) => { args.Handled = true; OpenChangelog(); };
        SetColumn(_update, 1);
        ((Grid)_title.Parent).Children.Insert(1, _update);
    }

    internal void Rebind(LocalResourceFile entry)
    {
        Entry = entry;
        if (_observed is null) return;
        Observe(entry);
        Refresh();
    }

    private void Observe(LocalResourceFile? entry)
    {
        if (ReferenceEquals(_observed, entry)) return;
        if (_observed is not null) _observed.OnUpdate -= OnUpdate;
        _observed = entry;
        if (entry is not null) entry.OnUpdate += OnUpdate;
    }

    private void OnUpdate(LocalResourceFile entry) => ModBase.RunInUi(() => {
        if (ReferenceEquals(_observed, entry)) Refresh();
    });

    private void OpenDetails(object sender, MouseButtonEventArgs args)
    {
        if (_update != null && args.OriginalSource is Visual hit && (ReferenceEquals(hit, _update) || _update.IsAncestorOf(hit))) return;
        args.Handled = true;
        _owner.Info_Click(this, args);
    }

    internal void SetButtons(IEnumerable<Button> buttons)
    {
        _actions.Children.Clear();
        _updateLock = CreateButton("", ModBase.Logo.IconButtonCheck);
        LocalResourceUi.SetUpdateLock(_updateLock, Entry.UpdateLocked);
        _updateLock.Click += (_, _) => _owner.ToggleUpdateLock(this);
        _actions.Children.Add(_updateLock);
        foreach (var button in buttons) _actions.Children.Add(button);
    }

    private void RefreshActionVisibility(bool show)
    {
        if (show && !_actionsInitialized) {
            _actionsInitialized = true;
            _owner.CreateRowActions(this);
        }
        _showActions = show;
        ArrangeActions();
    }

    private void ArrangeActions()
    {
        if (_more != null && GlassChoicePopup.Current(_more)?.IsOpen == true) return;
        // Preserve the checkbox, artwork and enough of the name to identify the row.
        bool compact = _showActions && ActualWidth > 0 && ActualWidth <
            84 + 100 + (_actions.Children.Count + (_favorite.Visibility == Visibility.Visible ? 1 : 0)) * ActionPitch;
        if (compact && _more == null)
        {
            const string dots = "M0,2 A2,2 0 1 0 4,2 A2,2 0 1 0 0,2 M7,2 A2,2 0 1 0 11,2 A2,2 0 1 0 7,2 M14,2 A2,2 0 1 0 18,2 A2,2 0 1 0 14,2";
            _more = CreateButton(LauncherText.Get("更多操作"), dots);
            _more.Click += (_, _) => OpenActions();
            _more.SizeChanged += (_, _) => UpdateActionMask();
            SetColumn(_more, 2);
            Children.Add(_more);
        }
        if (_more != null) _more.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        _actions.Visibility = _showActions && !compact ? Visibility.Visible : Visibility.Collapsed;
        UpdateActionMask();
    }

    private void OpenActions()
    {
        if (_more is null) return;
        var entry = Entry;
        var choices = _actions.Children.OfType<Button>()
            .Where(button => button.IsEnabled && button.Visibility == Visibility.Visible)
            .Select(button => new GlassChoicePopup.Option(AutomationProperties.GetName(button), () => {
                if (ReferenceEquals(entry, Entry) && button.IsEnabled && button.Visibility == Visibility.Visible &&
                    _actions.Children.Contains(button))
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }, (button.Content as Path)?.Data?.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();
        if (choices.Length == 0) return;
        var popup = GlassChoicePopup.Show(_more, choices);
        popup.Closed += (_, _) => Dispatcher.InvokeAsync(ArrangeActions);
    }

    private void UpdateActionMask()
    {
        FrameworkElement anchor = _more?.Visibility == Visibility.Visible ? _more : _actions;
        if (anchor.Visibility != Visibility.Visible || anchor.ActualWidth <= 0) {
            _labels.OpacityMask = null;
            return;
        }
        double fadeEnd = anchor.TranslatePoint(new Point(), _labels).X - 4;
        if (fadeEnd <= 0) {
            _labels.OpacityMask = Brushes.Transparent;
            return;
        }
        _actionMask ??= new LinearGradientBrush(Colors.Black, Colors.Transparent, new Point(), new Point(1, 0)) {
            MappingMode = BrushMappingMode.Absolute
        };
        _actionMask.StartPoint = new Point(Math.Max(0, fadeEnd - 12), 0);
        _actionMask.EndPoint = new Point(fadeEnd, 0);
        _labels.OpacityMask = _actionMask;
    }

    internal void RefreshLoaderWarning(string folder, ModDependencyInspector.InspectionContext context)
    {
        var (warning, viaConnector, loader) = Entry.IsEnabled
            ? ModDependencyInspector.LoaderStatusFor(folder, Entry.File.FullName, context) : ("", false, "");
        string? label = viaConnector ? LauncherText.Get("信雅互联") : string.IsNullOrEmpty(warning) ? null :
            LauncherText.Format("不适用于 {0}", loader);
        if (warning == _loaderWarning && label == _loaderLabel && viaConnector == _viaConnector) return;
        _loaderWarning = warning;
        _loaderLabel = label;
        _viaConnector = viaConnector;
        _loaderTip = viaConnector ? LauncherText.Format("Fabric 模组，已通过信雅互联匹配 {0}。实际兼容性需在游戏中确认。", loader) : warning;
        if (IsLoaded) Refresh();
    }

    internal void RefreshFavorite() => SetFavoriteState(_favorite, Entry.Project);

    internal static void SetFavoriteState(Button button, ResourceProject? project)
    {
        bool available = project is not null && ResourceFavorites.CanFavorite(project);
        button.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available) return;
        button.IsEnabled = !ResourceFavorites.IsBusy(project);
        bool selected = ResourceFavorites.IsFavorite(project);
        var glyph = (Path)button.Content;
        var data = selected ? FavoriteFilled : FavoriteOutline;
        if (!ReferenceEquals(glyph.Data, data)) glyph.Data = data;
        button.ToolTip = ResourceFavorites.Store.Groups.Count > 0 ? LauncherText.Get("管理收藏夹") : selected ? LauncherText.Get("取消收藏") : LauncherText.Get("收藏");
        AutomationProperties.SetName(button, (string)button.ToolTip);
    }

    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

    private void RefreshChips(bool canUpdate)
    {
        bool locked = Entry.UpdateLocked;
        var state = (Entry.Version, canUpdate, locked, Entry.IsEnabled, _loaderLabel, _loaderTip, _viaConnector);
        if (_chipState == state) return;
        ResourceLockArtwork.Set((Grid)_art.Parent, locked ? _art : null, 32, disabled: !Entry.IsEnabled);
        _chipState = state;
        _chips.Children.Clear();
        void Add(string text, string fill, string foreground, string? tip = null)
        {
            var label = new TextBlock { Text = text.ReplaceLineEndings(" "), FontSize = 11, FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, MaxWidth = 170,
                TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
            var chip = new Border { Child = label, CornerRadius = new CornerRadius(10), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center, ToolTip = tip ?? text };
            chip.SetResourceReference(Border.BackgroundProperty, fill);
            _chips.Children.Add(chip);
        }
        if (!string.IsNullOrEmpty(Entry.Version)) Add(Entry.Version, "GlassPresentationField", "GlassPresentationSecondary");
        if (locked) Add(LauncherText.Get("已锁定更新"), "GlassPresentationField", "GlassPresentationText");
        else if (canUpdate) Add("可更新", "GlassPresentationSelected", "GlassPresentationText");
        if (_updateLock is not null) LocalResourceUi.SetUpdateLock(_updateLock, locked);
        if (!Entry.IsEnabled) Add("已禁用", "GlassPresentationField", "GlassPresentationSecondary");
        else if (_loaderLabel != null)
            Add(_loaderLabel, _viaConnector ? "GlassPresentationSelected" : "GlassPresentationCautionFill",
                _viaConnector ? "GlassPresentationText" : "GlassPresentationCautionText", _loaderTip);
    }

    public void Refresh()
    {
        string name = PathUtils.GetFileNameWithoutExtension(Entry.EnabledName ?? Entry.File.Name);
        var project = Entry.Project;
        string title = project?.GetControlTitle(false).Title ?? Entry.Display ?? name;
        string description = project?.Description ?? Entry.Description ?? "";
        string metadata = "";
        bool useFileName = Settings.Get<int>("ToolModLocalNameStyle") == 1;
        _title.Text = useFileName ? name : title;
        string tags = project is null ? "" : string.Join(" / ", project.Tags ?? []);
        _subtitle.Text = string.Join(" · ", new[] { metadata, useFileName ? title : name, tags, description.ReplaceLineEndings(" ") }.Where(value => value.Length > 0));
        AutomationProperties.SetName(_body, _title.Text);
        AutomationProperties.SetName(_check, LauncherText.Get("选择 ") + _title.Text);
        _body.ToolTip = _title.Text + "\n" + _subtitle.Text;
        _title.TextDecorations = Entry.IsEnabled ? null : TextDecorations.Strikethrough;
        _title.SetResourceReference(TextBlock.ForegroundProperty, Entry.IsEnabled ? "GlassPresentationText" : "GlassPresentationSecondary");
        RefreshDisabledBadge();
        bool canUpdate = LauncherInstanceContext.Instance is not null && Entry.HasUpdate;
        AutomationProperties.SetItemStatus(_body, string.Join(" · ", new[] {
            Entry.IsEnabled ? _loaderLabel ?? "" : "已禁用", Entry.UpdateLocked ? LauncherText.Get("已锁定更新") : canUpdate ? "可更新" : ""
        }.Where(value => value.Length > 0)));
        if (canUpdate && _update is null) CreateUpdateMarker();
        if (_update is not null) {
            _update.Visibility = canUpdate ? Visibility.Visible : Visibility.Collapsed;
            _update.ToolTip = canUpdate ? UpdateDescription() + LauncherText.Get("\n点击以更新，右键查看更新日志。") : null;
        }
        RefreshChips(canUpdate);
        RefreshFavorite();
        // A cache restore creates new project objects even when the logo did not change.
        if (_artworkUrl != project?.LogoUrl || (_artworkUrl is null && _art.Source is null)) {
            _artworkUrl = null;
            _art.Source = GlassResourceProjectRow.PlaceholderIcon;
        }
        if (IsLoaded && project?.LogoUrl is { Length: > 0 } url && _artworkUrl != url) {
            _artworkUrl = url;
            _ = RefreshArtwork(project, url);
        }
    }

    private async System.Threading.Tasks.Task RefreshArtwork(ResourceProject project, string url)
    {
        var image = await ResourceThumbnails.ReadAsync(project);
        if (_artworkUrl != url) return;
        if (image is null) _artworkUrl = null;
        else _art.Source = image;
    }

    private string UpdateDescription() =>
        LegacyLocalModText.Compare<LocalResourceFile, ResourceProject, ResourceVersion>(Entry, StringUtils.FormatTimeSpan);

    private void Update()
    {
        if (LauncherInstanceContext.Instance is null || !Entry.HasUpdate) return;
        int action = ModMain.MyMsgBox(LauncherText.Format("是否要更新 {0}？\r\n\r\n{1}", Entry.Display, UpdateDescription()), LauncherText.Get("Mod 更新确认"), LauncherText.Get("更新"), LauncherText.Get("查看更新日志"), LauncherText.Get("取消"));
        if (action == 1) _owner.UpdateMods([Entry]);
        else if (action == 2) OpenChangelog();
    }

    private void OpenChangelog()
    {
        string? modrinth = Entry.ChangelogUrls.FirstOrDefault(url => url.Contains("modrinth.com", StringComparison.OrdinalIgnoreCase));
        string? curseforge = Entry.ChangelogUrls.FirstOrDefault(url => url.Contains("curseforge.com", StringComparison.OrdinalIgnoreCase));
        string? address;
        if (modrinth is null || curseforge is null) address = Entry.ChangelogUrls.FirstOrDefault();
        else address = ModMain.MyMsgBox(LauncherText.Get("要在哪个网站上查看更新日志？"), LauncherText.Get("查看更新日志"), "Modrinth", "CurseForge", LauncherText.Get("取消")) switch {
            1 => modrinth, 2 => curseforge, _ => null
        };
        if (address is not null) ModBase.OpenWebsite(address);
    }

    private const double ActionPitch = 26;
    internal static Button CreateButton(string label, string icon, double scale = 1)
    {
        // Keep the 26 DIP icon pitch and a 25 DIP click target, including the persistent favorite.
        var button = GlassControls.Icon(Glyph(icon, 15 * scale), label, ActionPitch - 1, 30);
        button.Margin = new Thickness(.5, 0, .5, 0);
        return button;
    }

    private static readonly Geometry FavoriteOutline = SharedGlyph(ModBase.Logo.IconButtonLikeLine);
    private static readonly Geometry FavoriteFilled = SharedGlyph(ModBase.Logo.IconButtonLikeFill);
    private static readonly Geometry UpdateArrow = SharedGlyph(GlassSelectionDock.UpdateIcon);

    private static Geometry SharedGlyph(string icon)
    {
        var data = Geometry.Parse(icon);
        data.Freeze();
        return data;
    }

    private static Path Glyph(string icon, double size)
    {
        var data = icon == ModBase.Logo.IconButtonLikeLine ? FavoriteOutline :
            icon == GlassSelectionDock.UpdateIcon ? UpdateArrow : Geometry.Parse(icon);
        var path = new Path { Data = data, Width = size, Height = size, Stretch = Stretch.Uniform };
        path.SetResourceReference(Shape.FillProperty, "GlassPresentationText");
        return path;
    }
}
