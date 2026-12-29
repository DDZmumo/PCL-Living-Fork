// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using PCLCS;

#if PCLLF_CLASSIC
using OptionCheck = PCL.MyCheckBox;
#else
using OptionCheck = System.Windows.Controls.CheckBox;
#endif

namespace PCL;

// A small window over the selection, independent of the order and visibility of export rules.
internal sealed class GlassExportResources : StackPanel
{
    private const int PageSize = 4;
    private sealed record Item(string Path, string Name, string Detail, OptionCheck? Source = null, bool Disabled = false);
    private sealed record Info(string Name, string Detail, ImageSource? Image);
    private readonly Expander _owner;
    private readonly Panel? _files;
    private readonly OptionCheck? _disabled;
    private readonly Grid _art;
    private readonly Grid? _strip;
    private int _coverLimit = ExportVisuals.MaxStackedIcons;
    private readonly UIElement _fallback;
    private readonly TextBox _filter = ExportVisuals.TextBox();
    private readonly Grid _search;
    private readonly TextBlock _empty = new() { Text = LauncherText.Get("没有匹配的文件"), Margin = new Thickness(0, 8, 0, 8) };
    private readonly UniformGrid _rows = new() { Columns = 2 };
    private readonly StackPanel _pager = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _number = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
    private readonly Button _prev, _next;
    private readonly List<(Item Item, Action<Info> Apply)> _visibleRows = new();
    private readonly List<Item> _available = new();
    private readonly Dictionary<string, Info> _cache = new(StringComparer.Ordinal);
    private Item[] _items = [];
    private bool? _includingDisabled;
    private Item[] _covers = [];
    private int _page;
    private bool _expanded, _on;
    private CancellationTokenSource? _pending;
    internal int Count => _items.Length;
    internal event Action? CoverLoaded;
    internal string Summary => string.Join("、", _items.Take(2).Select(i =>
        _cache.TryGetValue(i.Path, out var data) ? data.Name : Path.GetFileNameWithoutExtension(i.Name))) + (Count > 2 ? "…" : "");

    internal GlassExportResources(Expander owner, Grid art, Panel? files, OptionCheck? disabled, bool stackIcons)
    {
        _owner = owner;
        _files = files;
        _disabled = disabled;
        _art = art;
        _fallback = art.Children[0];
        if (stackIcons) {
            _strip = new Grid { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            ExportVisuals.PreserveRowSize(_strip);
            art.Children.Add(_strip);
        }
        _search = ExportVisuals.WithPlaceholder(_filter, LauncherText.Get("按文件名筛选"));
        _search.Margin = new Thickness(0, 2, 0, 6);
        _filter.TextChanged += (_, _) => { _page = 0; if (_expanded) Render(); };
        Children.Add(_search);
        Children.Add(_empty);
        Children.Add(_rows);
        _prev = ExportVisuals.PagerButton(LauncherText.Get("上一页"), () => { _page--; Render(); });
        _next = ExportVisuals.PagerButton(LauncherText.Get("下一页"), () => { _page++; Render(); });
        _pager.Children.Add(_prev);
        _pager.Children.Add(_number);
        _pager.Children.Add(_next);
        Children.Add(_pager);
        _rows.SizeChanged += (_, e) => { if (e.WidthChanged) _rows.Columns = e.NewSize.Width < 500 ? 1 : 2; };
        owner.Expanded += (_, _) => Update(_on);
        owner.Collapsed += (_, _) => Update(_on);
        art.Loaded += (_, _) => Render();
        art.Unloaded += (_, _) => Stop();
    }

    internal void Reload(string root, IReadOnlyList<string> entries)
    {
        Stop();
        _expanded = false;
        _filter.Clear();
        _items = [];
        _available.Clear();
        _cache.Clear();
        _includingDisabled = null;
        _page = 0;
        _covers = [];
        _strip?.Children.Clear();
        _fallback.Visibility = Visibility.Visible;
        if (_files == null) {
            foreach (var entry in entries.Where(x => x.StartsWith(@"mods\", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) {
                var name = Path.GetFileName(entry);
                bool disabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase);
                if (disabled) name = Path.GetFileNameWithoutExtension(name);
                if (Path.GetExtension(name).ToLowerInvariant() is ".jar" or ".zip" or ".litemod")
                    _available.Add(new Item(Path.Combine(root, entry), name, Path.GetFileName(entry), Disabled: disabled));
            }
        } else {
            foreach (var check in _files.Children.OfType<OptionCheck>()) {
                if (check.Visibility != Visibility.Visible || check.Tag is not ExportOption { Title: { } name } option) continue;
                string folder = _files.Name switch {
                    "PanOptionsSaves" => "saves", "PanOptionsShaderPacks" => "shaderpacks",
                    _ => option.Rules?.StartsWith("texturepacks/", StringComparison.OrdinalIgnoreCase) == true ? "texturepacks" : "resourcepacks"
                };
                _available.Add(new Item(Path.Combine(root, folder, name), name, option.Description ?? "", check));
            }
        }
    }

    internal void Update(bool on)
    {
        bool include = _disabled != null && ExportVisuals.Selected(_disabled);
        bool changed = include != _includingDisabled;
        if (changed) {
            _includingDisabled = include;
            _items = _available.Where(i => include || !i.Disabled).ToArray();
            _page = 0;
        }
        // Preview the selection, independent of the search query and current page.
        Item[] covers = on && _strip != null ? _items.Where(item => item.Source == null || ExportVisuals.Selected(item.Source))
            .Take(ExportVisuals.MaxStackedIcons).ToArray() : [];
        bool expanded = on && _owner.IsExpanded;
        bool coversChanged = !_covers.SequenceEqual(covers);
        if (!changed && _expanded == expanded && _on == on && !coversChanged) return;
        bool keepRows = !changed && expanded && _expanded;
        if (coversChanged) {
            _covers = covers;
            RefreshCovers();
        }
        _on = on;
        _expanded = expanded;
        Render(keepRows);
    }

    internal void FitCovers(double width)
    {
        int limit = width < 230 ? 1 : width < 310 ? 3 : ExportVisuals.MaxStackedIcons;
        if (limit == _coverLimit) return;
        _coverLimit = limit;
        RefreshCovers();
    }

    private void RefreshCovers()
    {
        if (_strip == null) return;
        int index = 0;
        foreach (var item in _covers) {
            if (!_cache.TryGetValue(item.Path, out var info) || info.Image == null) continue;
            if (index == _strip.Children.Count) ExportVisuals.AddStackedIcon(_strip, info.Image);
            else ((Image)((Border)_strip.Children[index]).Child).Source = info.Image;
            if (++index == _coverLimit) break;
        }
        if (_strip.Children.Count > index) _strip.Children.RemoveRange(index, _strip.Children.Count - index);
        _fallback.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Stop()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    private void Render(bool keepRows = false)
    {
        Stop();
        if (!keepRows) {
            _rows.Children.Clear();
            _visibleRows.Clear();
        }
        Visibility = _expanded && Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var loads = new List<(Item Item, Action<Info> Apply)>();
        foreach (var cover in _covers) {
            if (!_cache.ContainsKey(cover.Path)) loads.Add((cover, _ => {
                RefreshCovers();
                CoverLoaded?.Invoke();
            }));
        }
        if (_expanded && !keepRows) {
            _search.Visibility = Count > PageSize ? Visibility.Visible : Visibility.Collapsed;
            string query = Count > PageSize ? _filter.Text.Trim() : "";
            var matches = query.Length == 0 ? _items : _items.Where(item =>
                Path.GetFileName(item.Path).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            _empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            int pages = (matches.Length + PageSize - 1) / PageSize;
            _pager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            _number.Text = $"{_page + 1} / {pages}";
            _prev.IsEnabled = _page > 0;
            _next.IsEnabled = _page + 1 < pages;
            foreach (var item in matches.Skip(_page * PageSize).Take(PageSize))
                _visibleRows.Add((item, AddRow(item)));
        }
        loads.AddRange(_visibleRows);
        if (!_art.IsLoaded || loads.Count == 0) return;
        var missing = new Dictionary<string, (Item Item, Action<Info> Apply)>(StringComparer.Ordinal);
        foreach (var (item, apply) in loads) {
            if (_cache.TryGetValue(item.Path, out var info)) apply(info);
            else if (missing.TryGetValue(item.Path, out var previous)) missing[item.Path] = (item, previous.Apply + apply);
            else missing.Add(item.Path, (item, apply));
        }
        if (missing.Count == 0) return;
        _pending = new CancellationTokenSource();
        _ = LoadAsync(missing.Values, _pending.Token);
    }

    private async Task LoadAsync(IEnumerable<(Item Item, Action<Info> Apply)> loads, CancellationToken token)
    {
        try {
            foreach (var (item, apply) in loads) {
                token.ThrowIfCancellationRequested();
                Info info;
                try {
                    info = await Task.Run(() => Inspect(item, token), token).ConfigureAwait(false);
                } catch (Exception ex) when (ex is not OperationCanceledException) {
                    // A broken or removed resource is still selectable by its original export rule.
                    info = new Info(item.Name, item.Detail, null);
                }
                await Dispatcher.InvokeAsync(() => {
                    if (token.IsCancellationRequested) return;
                    _cache[item.Path] = info;
                    apply(info);
                }, System.Windows.Threading.DispatcherPriority.Background, token);
            }
        } catch (OperationCanceledException) { }
    }

    private static Info Inspect(Item item, CancellationToken token)
    {
        if (item.Source == null) {
            var report = ModDependencyInspector.ReadSingleArchive(item.Path, new(), token);
            var mod = report.Mods.FirstOrDefault(m => !m.IsNested && !m.IsMetadataOnly && !m.IsGeneratedLibrary);
            if (mod == null) return new Info(Path.GetFileNameWithoutExtension(item.Name), item.Detail, null);
            string subtitle = string.IsNullOrEmpty(mod.Version) ? item.Detail : mod.Version + " · " + item.Detail;
            return new Info(mod.Name ?? item.Name, subtitle, ModDependencyIconFiles.Read(item.Path, mod.IconPath));
        }
        var attributes = File.GetAttributes(item.Path);
        if ((attributes & FileAttributes.ReparsePoint) != 0) return new Info(item.Name, item.Detail, null);
        if (Path.GetFileName(Path.GetDirectoryName(item.Path)) == "saves")
            return new Info(item.Name, item.Detail, InstanceResourceStore.LoadImage(Path.Combine(item.Path, "icon.png"), 32));
        var entry = new InstanceResourceEntry { FullPath = item.Path, IsDirectory = (attributes & FileAttributes.Directory) != 0 };
        string detail = entry.IsDirectory ? item.Detail : InstanceResourceDetailsRules.FormatSize(new FileInfo(item.Path).Length);
        try {
            InstanceResourceCatalog.ReadPackInfo(entry, ref detail,
                (resource, file, width) => resource.Icon = InstanceResourceStore.LoadImage(file, width),
                (resource, stream, width) => resource.Icon = InstanceResourceImages.Decode(stream, width),
                text => text.ReplaceLineEndings(" "));
        } catch (InvalidDataException) { /* Keep the file size when the archive cannot be read. */ }
        return new Info(item.Name, detail, entry.Icon);
    }

    private static Image Thumbnail() => new() { Width = 32, Height = 32, Stretch = Stretch.Uniform,
        Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7), VerticalAlignment = VerticalAlignment.Center };

    private Action<Info> AddRow(Item item)
    {
        var image = Thumbnail();
        image.Source = ExportVisuals.PlaceholderIcon;
        image.Margin = new Thickness(0, 0, 10, 0);
        var name = new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        var detail = new TextBlock { Text = item.Detail, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        var body = new DockPanel { MinHeight = 46, Margin = new Thickness(0, 0, 10, 0),
            Children = { image, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } } } };
        if (item.Source != null) {
            var check = new CheckBox { Content = body, Style = ExportVisuals.Style("GlassPresentationCheckBox") };
            check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(ExportVisuals.SelectionProperty) { Source = item.Source, Mode = BindingMode.TwoWay });
            AutomationProperties.SetName(check, item.Name);
            _rows.Children.Add(check);
        } else _rows.Children.Add(body);
        return info => {
            image.Source = info.Image ?? ExportVisuals.PlaceholderIcon;
            name.Text = info.Name;
            detail.Text = info.Detail;
            body.ToolTip = info.Name + "\n" + info.Detail;
        };
    }
}
