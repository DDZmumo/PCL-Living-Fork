// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using SkiaSharp;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void AssetLibraryPage(Instance game, Route page) => new AssetBrowser(this, game, page, page switch
    {
        Route.Packs => AssetKind.ResourcePack,
        Route.Shaders => AssetKind.ShaderPack,
        Route.Screenshots => AssetKind.Screenshot,
        Route.Schematics or Route.InstanceSchematics => AssetKind.Schematic,
        _ => throw new ArgumentOutOfRangeException(nameof(page))
    }).Show();

    private sealed class AssetBrowser(WorkspaceHost host, Instance game, Route page, AssetKind kind)
    {
        private readonly CancellationToken lifetime = host.Token;
        private readonly Grid pane = host.documentHost;
        private readonly ScrollViewer scroll = host.viewer;
        private readonly TextBox search = Edit("搜索" + InstanceResourceKindRules.Title((int)kind) + "名称 / 文件信息");
        private readonly WrapPanel actions = new() { ItemSpacing = 8, LineSpacing = 8 }, filters = new() { ItemSpacing = 2, LineSpacing = 3 };
        private readonly Dictionary<int, (Button Button, TextBlock Label)> filterButtons = [];
        private readonly List<(Button Button, TextBlock Label, double Width)> toolbar = [];
        private int sort;
        // Geometry and sizes from GlassLocalResourcesPage, LocalResourceUi and ResourceLockArtwork.
        private const string SortDown = "F0 M3 15L0 12L1.4 10.6L2 11.2V1H4V11.2L4.6 10.6L6 12Z M8 2H16V4H8Z M8 7H14V9H8Z M8 12H12V14H8Z";
        private const string SortUp = "F0 M3 1L0 4L1.4 5.4L2 4.8V15H4V4.8L4.6 5.4L6 4Z M8 2H12V4H8Z M8 7H14V9H8Z M8 12H16V14H8Z";
        private const string UpdateIcon = "F0 M640 768H384l-32-32V509H213L190 454l298-298h45l298 298L810 509h-138v226z m-224-64h192V477l32-32h93L512 223 290 445H384l32 32zM352 831h320v64h-320z";
        private const string LockBody = " M5,10 H19 Q21,10 21,12 V20 Q21,22 19,22 H5 Q3,22 3,20 V12 Q3,10 5,10 Z M5,12 V20 H19 V12 Z M11,14 H13 V18 H11 Z";
        private const string LockIcon = "F0 M6,10 V7 A6,6 0 0 1 18,7 V10 H16 V7 A4,4 0 0 0 8,7 V10 Z" + LockBody;
        private const string UnlockIcon = "F0 M6,10 V7 A6,6 0 0 1 18,7 H16 A4,4 0 0 0 8,7 V10 Z" + LockBody;
        private readonly TextBlock breadcrumb = SingleLine("", 12);
        private readonly TextBlock empty = Hint("");
        private readonly HashSet<AssetEntry> selected = [];
        private readonly Dictionary<AssetEntry, AssetUpdate> updates = [];
        private readonly StackPanel renamePanel = Stack();
        private readonly TextBlock updateStatus = Hint("");
        private Button? updateAll;
        private bool ShowUpdates => library.CanLock && !host.vm.IsFeatureHidden("UiHiddenFunctionModUpdate");
        private bool CanUpdate(AssetEntry item) => !item.Locked && updates.ContainsKey(item);
        private readonly HashSet<Action> bound = [];
        // A single high-resolution screenshot can occupy far more memory than a pack icon.
        private readonly SemaphoreSlim screenshotSlot = new(1);
        private readonly GlassPanel dock = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(10, 6), Margin = new Thickness(6, 0, 6, 8) };
        private AssetEntry[] all = [], visible = [];
        private AssetEntry? anchor;
        private AssetLibrary library = new(game, kind);
        private string folder = "";
        private bool trash, loading;
        private int filter;
        private ViewportList<AssetEntry> rows = null!;
        private Button selectAll = null!;
        private Control? preview;

        internal void Show()
        {
            rows = new(RenderRow) { Margin = new Thickness(4, 0, 4, 0) };
            breadcrumb.Classes.Add("muted");
            empty.Margin = new Thickness(8, 22);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            actions.SizeChanged += (_, _) => FitToolbar();
            foreach (var (index, icon) in new[] { (0, Filled(LegacyBaseIcons.IconButtonList)), (4, UpdateIcon), (3, LockIcon),
                (1, "F0 M4,2 H14 L20,8 V22 H4 Z M6,4 V20 H18 V10 H12 V4 Z M14,5 V8 H17 Z"), (2, Icon(Route.Instances)) })
            {
                var button = host.Btn("", () => { filter = index; Fill(); });
                button.Classes.Clear();
                button.Classes.Add("segment");
                button.Padding = new Thickness(8, 0);
                var label = SingleLine("", 12.5);
                label.FontWeight = FontWeight.Medium;
                button.Content = WithIcon(icon, label, 13.5, 5.5);
                filterButtons[index] = (button, label);
                filters.Children.Add(button);
            }
            var bar = host.SearchBar(search, () => { Fill(); return Task.CompletedTask; });
            var list = Stack(SortHeader(), rows, empty);
            list.Spacing = 3;
            var commands = Stack(bar, actions, breadcrumb, updateStatus, renamePanel);
            commands.Spacing = 10;
            host.body.Children.AddRange([new GlassPanel { Padding = new Thickness(12), Child = commands },
                new GlassPanel { Padding = new Thickness(12), Child = list }]);
            pane.Children.Add(dock);
            dock.SizeChanged += (_, _) => Clearance();
            host.findVersion = () => { search.Focus(); search.SelectAll(); };
            host.escapeAction = () =>
            {
                if (preview != null) { ClosePreview(); return true; }
                if (renamePanel.IsVisible) { renamePanel.IsVisible = false; return true; }
                if (selected.Count != 0 || (!trash && folder == "")) return false;
                Up();
                return true;
            };
            InputChanges.Coalesce(search, lifetime, Fill);
            pane.KeyDown += (_, args) =>
            {
                if (search.IsKeyboardFocusWithin || renamePanel.IsKeyboardFocusWithin || preview != null || lifetime.IsCancellationRequested) return;
                if (args.Key == Key.A && args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
                {
                    args.Handled = true;
                    SelectAll();
                }
            };
            DragDrop.SetAllowDrop(scroll, true);
            scroll.AddHandler(DragDrop.DragOverEvent, (_, args) =>
            {
                args.DragEffects = !trash && args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled = true;
            });
            scroll.AddHandler(DragDrop.DropEvent, (_, args) =>
            {
                args.Handled = true;
                if (!trash && args.DataTransfer.TryGetFiles() is { } files) _ = host.Guard(() => Import(files, library));
            });
            Reload();
        }

        private static StackPanel WithIcon(string icon, TextBlock label, double size, double gap)
        {
            var glyph = Glyph(icon);
            glyph.Margin = default;
            glyph.Width = glyph.Height = size;
            var line = Row(glyph, label);
            line.Spacing = gap;
            return line;
        }

        private static TextBlock LabelButton(Button button, string icon, bool compact)
        {
            var text = (string)button.Content!;
            var label = SingleLine(text, compact ? 12.5 : 14);
            var content = WithIcon(icon, label, compact ? 13.5 : 15, compact ? 5.5 : 7);
            if (button.Classes.Contains("primary"))
                content.Children[0].Bind(Avalonia.Controls.Shapes.Shape.FillProperty,
                    new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Contrast"));
            button.Content = content;
            button.MinWidth = 0;
            button.Height = compact ? 32 : 34;
            button.Padding = new Thickness(8, 0);
            ToolTip.SetTip(button, text);
            AutomationProperties.SetName(button, text);
            return label;
        }

        private Button Command(Button button, string icon)
        {
            var label = LabelButton(button, icon, false);
            actions.Children.Add(button);
            label.Measure(new Size(double.PositiveInfinity, 34));
            toolbar.Add((button, label, Math.Ceiling(label.DesiredSize.Width) + 42));
            return button;
        }

        private void FitToolbar()
        {
            var commands = toolbar.Where(t => t.Button.IsVisible).ToArray();
            if (commands.Length == 0 || actions.Bounds.Width <= 0) return;
            var width = actions.Bounds.Width - (commands.Length - 1) * 8;
            var iconOnly = commands.Sum(t => t.Width) > width;
            foreach (var (button, label, _) in commands)
            {
                label.IsVisible = !iconOnly;
                button.Width = iconOnly ? Math.Clamp(Math.Floor(width / commands.Length), 24, 36) : double.NaN;
                button.Padding = iconOnly ? default : new Thickness(8, 0);
            }
        }

        private Control SortHeader()
        {
            string[] titles = ["添加时间 · 倒序", "添加时间 · 正序", "文件名 · A→Z", "文件名 · Z→A",
                "最近修改", "最早修改", "文件最大", "文件最小"];
            string[] options = ["添加时间 · 最近在前", "添加时间 · 最早在前", "文件名 · A → Z", "文件名 · Z → A",
                "最近修改", "最早修改", "文件最大", "文件最小"];
            string Arrow(int mode) => mode is 0 or 3 or 4 or 6 ? SortDown : SortUp;
            var menu = new ContextMenu { Classes = { "folderMenu" }, Placement = PlacementMode.Bottom };
            Button button = null!;
            button = host.Btn("", () => menu.Open(button));
            button.ContextMenu = menu;
            button.VerticalAlignment = VerticalAlignment.Top;
            var header = Pair(filters, button);
            header.ColumnSpacing = 8;
            void Fit()
            {
                string text = LauncherText.Get(titles[sort]);
                var compact = header.Bounds.Width is > 0 and < 570;
                var label = SingleLine(text);
                label.IsVisible = !compact;
                button.Content = WithIcon(Arrow(sort), label, 16, 8);
                button.Padding = new Thickness(compact ? 8 : 16, 0);
                ToolTip.SetTip(button, text);
                AutomationProperties.SetName(button, text);
            }
            menu.ItemsSource = options.Select((text, index) => host.Menu(text, Arrow(index), () =>
            {
                sort = index;
                Fit();
                Fill();
                return Task.CompletedTask;
            })).ToArray();
            header.SizeChanged += (_, e) => { if ((e.NewSize.Width < 570) != (e.PreviousSize.Width < 570) ||
                e.PreviousSize.Width == 0) Fit(); };
            Fit();
            return header;
        }

        private void EnterFolder(string next, bool recycled)
        {
            filter = 0;
            search.Text = "";
            folder = next;
            trash = recycled;
            Reload();
        }

        private void Up()
        {
            int index = folder.LastIndexOf('/');
            EnterFolder(trash ? folder : index < 0 ? "" : folder[..index], false);
        }

        private void Reload()
        {
            if (lifetime.IsCancellationRequested) return;
            var current = library = new AssetLibrary(game, kind, folder, trash);
            updates.Clear();
            updateStatus.IsVisible = renamePanel.IsVisible = false;
            renamePanel.Children.Clear();
            if (filter == 4) filter = 0;
            actions.Children.Clear();
            toolbar.Clear();
            if (trash || folder != "") Command(host.Btn(trash ? "返回列表" : "上一级", Up), Filled(LegacyBaseIcons.IconButtonArrowUp));
            Command(host.Btn("打开文件夹", () => Open(current.DirectoryPath), true), Icon(Route.Instances));
            if (!trash)
            {
                Command(host.AsyncBtn("从文件安装", Pick), Filled(WorkbenchIcons.Install));
                if (current.Packs) Command(host.Nav("下载新资源", page == Route.Packs ? Route.ResourcePack : Route.Shader),
                    Filled(LegacyBaseIcons.IconButtonArrowDown));
            }
            selectAll = Command(host.Btn("全选", SelectAll), Filled(LegacyBaseIcons.IconButtonCheck));
            if (!trash)
            {
                if (ShowUpdates)
                {
                    var check = Command(host.AsyncBtn("检查更新", CheckUpdates), UpdateIcon);
                    ToolTip.SetTip(check, "仅向 Modrinth 提交未锁定资源的文件哈希与游戏版本。");
                    updateAll = Command(host.AsyncBtn("全部更新", () => ApplyUpdates(all)), Filled(LegacyBaseIcons.IconButtonArrowUp));
                    updateAll.IsVisible = false;
                }
                if (page == Route.InstanceSchematics) Command(host.Nav("投影管理", Route.Schematics), Filled(LegacyBaseIcons.IconButtonList));
                Command(host.Btn("回收站", () => EnterFolder(folder, true)), Filled(LegacyBaseIcons.IconButtonDelete));
            }
            Command(host.Btn("刷新", Reload), Filled(LegacyBaseIcons.IconButtonRefresh));
            FitToolbar();
            var path = current.Title + (folder == "" ? "" : "  /  " + folder);
            breadcrumb.Text = path + (trash ? "  /  回收站 · 可还原到原目录" : "  ·  可拖入文件或文件夹");
            breadcrumb.IsVisible = trash || folder.Length > 0;
            ToolTip.SetTip(breadcrumb, path);
            selected.Clear();
            anchor = null;
            all = [];
            loading = true;
            Fill();
            _ = host.Guard(async () =>
            {
                try
                {
                    var entries = await Task.Run(() => current.List(lifetime), lifetime);
                    if (lifetime.IsCancellationRequested || library != current) return;
                    all = entries;
                    loading = false;
                    Fill();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (lifetime.IsCancellationRequested || library != current) return;
                    loading = false;
                    empty.Text = ex.GetBaseException().Message + "  ·  请刷新重试。";
                }
            });
        }

        private void Fill()
        {
            if (lifetime.IsCancellationRequested) return;
            var query = search.Text?.Trim() ?? "";
            var found = query.Length == 0 ? all : all.Where(e => e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            bool Match(AssetEntry item, int index) => index switch
            {
                1 => !item.Directory, 2 => item.Directory, 3 => item.Locked, 4 => CanUpdate(item), _ => true
            };
            string[] labels = [query == "" ? "全部" : "搜索结果", "文件", "文件夹", "已锁定", "可更新"];
            bool mixed = all.Any(e => e.Directory) && all.Any(e => !e.Directory);
            foreach (var (i, controls) in filterButtons)
            {
                var (button, label) = controls;
                int count = found.Count(e => Match(e, i));
                button.IsVisible = i == filter || (i switch { 3 => library.CanLock && count > 0, 4 => ShowUpdates && count > 0,
                    1 or 2 => mixed, _ => true });
                button.Classes.Set("activeSegment", i == filter);
                label.Text = LauncherText.Get(labels[i]) + $" ({count})";
                AutomationProperties.SetName(button, label.Text);
            }
            var matches = found.Where(e => Match(e, filter));
            visible = sort switch
            {
                2 or 3 => LocalResourceSort.ByName(matches, sort == 2, e => e.Name, e => e.Name).ToArray(),
                6 => matches.OrderByDescending(e => e.Length).ThenBy(e => e.Name, StringComparer.Ordinal).ToArray(),
                7 => matches.OrderBy(e => e.Length).ThenBy(e => e.Name, StringComparer.Ordinal).ToArray(),
                _ => LocalResourceSort.ByTime(matches, sort is 0 or 4,
                    e => sort >= 4 ? e.ModifiedUtc : e.CreatedUtc > DateTime.FromFileTimeUtc(0) ? e.CreatedUtc : null,
                    e => e.Name, e => e.Name).ToArray()
            };
            selected.IntersectWith(visible);
            scroll.Offset = default;
            rows.ItemsSource = visible;
            rows.IsVisible = selectAll.IsEnabled = visible.Length > 0;
            empty.IsVisible = !rows.IsVisible;
            empty.Text = loading ? "正在读取游戏资源…" : all.Length != 0 ? "没有匹配的文件" :
                trash ? "此目录的回收站为空。" : $"还没有{library.Title}，可拖入文件或文件夹。";
            RefreshSelection();
        }

        private void SelectAll() { selected.UnionWith(visible); RefreshSelection(); }
        private void Clear() { selected.Clear(); anchor = null; RefreshSelection(); }
        private void Clearance()
        {
            if (!lifetime.IsCancellationRequested) host.body.Margin = new Thickness(0, 0, 0, dock.IsVisible ? dock.Bounds.Height + 18 : 4);
        }
        private void RefreshSelection()
        {
            foreach (var refresh in bound.ToArray()) refresh();
            dock.IsVisible = selected.Count != 0 && preview == null;
            host.cancelSelection = preview != null ? ClosePreview : dock.IsVisible ? Clear : null;
            Clearance();
            if (!dock.IsVisible) { dock.Child = null; return; }
            var items = selected.ToArray();
            var commands = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
            commands.Children.Add(Chip($"已选 {items.Length} 项", 13, true));
            void Action(Button button, string icon)
            {
                var label = LabelButton(button, icon, true);
                label.IsVisible = pane.Bounds.Width >= 590;
                commands.Children.Add(button);
            }
            if (items.Any(CanUpdate)) Action(host.AsyncBtn("更新", () => ApplyUpdates(items), true), UpdateIcon);
            if (library.CanLock && items.All(e => !e.Directory))
            {
                if (items.Any(e => !e.Locked)) Action(host.AsyncBtn("锁定更新", () => Lock(items, true)), LockIcon);
                if (items.Any(e => e.Locked)) Action(host.AsyncBtn("解锁", () => Lock(items, false)), UnlockIcon);
            }
            Action(host.AsyncBtn("导出", () => Export(items)), Filled(LegacyBaseIcons.IconButtonSave));
            Action(host.AsyncBtn(trash ? "还原" : "移至回收站", () => Recycle(items), trash),
                trash ? ReloadIcon : Filled(LegacyBaseIcons.IconButtonDelete));
            Action(host.Btn("取消选择", Clear), Filled(LegacyBaseIcons.IconButtonCross));
            dock.Child = commands;
        }

        private async Task Pick()
        {
            var current = library;
            string[] extensions = kind switch
            {
                AssetKind.Screenshot => ["*.png", "*.jpg", "*.jpeg", "*.bmp"],
                AssetKind.Schematic => ["*.litematic", "*.schem", "*.schematic", "*.nbt"],
                _ => ["*.zip"]
            };
            var items = await TopLevel.GetTopLevel(host)!.StorageProvider.OpenFilePickerAsync(new()
            {
                AllowMultiple = true, Title = "导入" + current.Title,
                FileTypeFilter = [new FilePickerFileType(current.Title) { Patterns = extensions }]
            });
            if (items.Count != 0) await Import(items, current);
        }

        private Task Import(IEnumerable<IStorageItem> items, AssetLibrary current)
        {
            var files = items.Select(item => item.TryGetLocalPath() ?? throw new IOException("请使用本地文件。")).ToArray();
            return Run(current, "导入" + current.Title, (progress, ct) => current.Import(files, progress, ct));
        }

        private async Task Export(AssetEntry[] items)
        {
            var current = library;
            var folders = await TopLevel.GetTopLevel(host)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "导出到文件夹" });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            await Run(current, "导出" + current.Title, (p, ct) => current.Export(items, path, p, ct), true);
        }

        private Task Lock(AssetEntry[] items, bool value)
        {
            var current = library;
            return Run(current, value ? "锁定更新" : "解锁更新", (_, ct) => current.Lock(items, value, ct));
        }

        private Task Rename(AssetEntry item)
        {
            var current = library;
            var field = Edit("新名称", item.Name);
            async Task Save()
            {
                var name = field.Text ?? "";
                await Run(current, "重命名", (_, ct) => current.Rename(item, name, ct));
            }
            host.Enter(field, Save);
            renamePanel.Children.Clear();
            renamePanel.Children.Add(Pair(field, Row(host.AsyncBtn("重命名", Save, true),
                host.Btn("取消", () => renamePanel.IsVisible = false))));
            renamePanel.IsVisible = true;
            scroll.Offset = default;
            field.Focus();
            field.SelectionStart = 0;
            field.SelectionEnd = item.Directory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length;
            return Task.CompletedTask;
        }

        private async Task CheckUpdates()
        {
            if (!ShowUpdates || loading) return;
            host.RequireIdle();
            lifetime.ThrowIfCancellationRequested();
            if (!ReferenceEquals(game, host.vm.Selected)) throw new IOException("实例已切换，请刷新。");
            var current = library;
            var items = all;
            updates.Clear();
            updateStatus.IsVisible = false;
            updateAll!.IsVisible = false;
            filter = 0;
            Fill();
            AssetUpdate[] found = [];
            await host.vm.Job("检查" + current.Title + "更新", async (progress, ct) =>
                found = await current.CheckUpdates(items, progress, ct), () =>
            {
                if (lifetime.IsCancellationRequested || current != library) return Task.CompletedTask;
                foreach (var update in found) updates.Add(update.Entry, update);
                updateAll!.IsVisible = updates.Count != 0;
                FitToolbar();
                updateStatus.Text = $"Modrinth  ·  Minecraft {game.Version}  ·  {updates.Count} 项可更新，已跳过锁定项和文件夹。";
                updateStatus.IsVisible = true;
                Fill();
                return Task.CompletedTask;
            }, retryable: false, access: JobAccess.Snapshot(game));
        }

        private async Task ApplyUpdates(AssetEntry[] items)
        {
            if (!ShowUpdates) return;
            var current = library;
            var planned = items.Where(CanUpdate).Select(item => updates[item]).ToArray();
            if (planned.Length == 0) return;
            var names = string.Join("\n", planned.Take(5).Select(u => u.Entry.Name + " → " + u.Name));
            if (!await host.vm.Confirm("更新" + current.Title, $"从 Modrinth 更新 {planned.Length} 项？旧版将保存在回收站。\n\n" + names)) return;
            lifetime.ThrowIfCancellationRequested();
            host.RequireIdle();
            if (current != library || !ReferenceEquals(game, host.vm.Selected)) throw new IOException("实例或目录已变化。");
            await host.vm.Job("更新" + current.Title, (p, ct) => current.ApplyUpdates(planned, p, ct),
                retryable: false, access: JobAccess.Update(game));
            if (!lifetime.IsCancellationRequested && current == library) Reload();
        }

        private async Task Recycle(AssetEntry[] items)
        {
            var current = library;
            var title = trash ? "还原" : "移至回收站";
            if (!trash && !await host.vm.Confirm(title, $"将 {items.Length} 项移至本目录的回收站？可随时还原。\n\n" +
                string.Join("\n", items.Take(5).Select(e => e.Name)))) return;
            await Run(current, title, (_, ct) => current.Recycle(items, ct));
        }

        private async Task Run(AssetLibrary current, string title, Action<IProgress<Transfer>, CancellationToken> job, bool snapshot = false)
        {
            lifetime.ThrowIfCancellationRequested();
            host.RequireIdle();
            if (current != library || !ReferenceEquals(game, host.vm.Selected)) throw new IOException("目录或实例已切换，请重新选择。");
            await host.vm.Job(title, (progress, ct) => { job(progress, ct); return Task.CompletedTask; },
                retryable: false, access: snapshot ? JobAccess.Snapshot(game) : JobAccess.Update(game));
            if (!lifetime.IsCancellationRequested && current == library && !snapshot) Reload();
        }

        private Control RenderRow(AssetEntry item)
        {
            var current = library;
            bool syncing = false, range = false;
            var check = new CheckBox { Width = 28, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            AutomationProperties.SetName(check, "选择 " + item.Name);
            var title = SingleLine(item.Name, 14, true);
            var info = SingleLine(item.Detail, 12);
            info.Classes.Add("muted");
            var caption = Stack(title, info);
            caption.Spacing = 0;
            title.MinHeight = 21;
            var body = host.Btn(item.Name, () => check.IsChecked = check.IsChecked != true);
            body.Classes.Clear();
            body.Classes.Add("row");
            body.MinHeight = kind == AssetKind.Screenshot ? 74 : 44;
            body.Padding = new Thickness(8, 2);
            body.Content = Leading(Artwork(current, item, info), caption);
            ToolTip.SetTip(body, item.Name + "\n" + item.Detail);
            AutomationProperties.SetName(body, item.Name);
            var highlight = Surface(new Border(), "Picked", 8, false);
            highlight.IsHitTestVisible = false;
            var menuItems = new List<MenuItem>
            {
                host.Menu("复制路径", Filled(WorkbenchIcons.Copy), () => host.Copy(current.Resolve(item))),
                host.Menu("导出", Filled(LegacyBaseIcons.IconButtonSave), () => Export([item])),
                host.Menu(trash ? "还原" : "移至回收站", trash ? ReloadIcon : Filled(LegacyBaseIcons.IconButtonDelete), () => Recycle([item]))
            };
            if (!trash) menuItems.Insert(0, host.Menu("重命名", Filled(LegacyBaseIcons.IconButtonEdit), () => Rename(item)));
            var menu = new ContextMenu { Classes = { "folderMenu" }, ItemsSource = menuItems };
            var buttons = Row();
            void Tool(string icon, string text, Func<Task> action)
            {
                var button = host.Symbol(icon, text, () => _ = host.Guard(action));
                button.Width = button.Height = 30;
                buttons.Children.Add(button);
            }
            if (updates.TryGetValue(item, out var update) && !item.Locked)
            {
                Tool(Filled(LegacyBaseIcons.IconButtonArrowUp), "更新至 " + update.Version, () => ApplyUpdates([item]));
                title.Text = item.Name + "  →  " + update.Version;
            }
            if (!item.Directory && current.CanLock)
                Tool(item.Locked ? LockIcon : UnlockIcon, item.Locked ? "解除更新锁定" : "锁定更新", () => Lock([item], !item.Locked));
            if (item.Directory && !trash)
            {
                Task Enter()
                {
                    current.Resolve(item);
                    EnterFolder(folder == "" ? item.Name : folder + "/" + item.Name, false);
                    return Task.CompletedTask;
                }
                Tool(Icon(Route.Instances), "进入文件夹", Enter);
                body.DoubleTapped += (_, e) => { e.Handled = true; _ = host.Guard(Enter); };
                body.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    e.Handled = true;
                    _ = host.Guard(Enter);
                };
            }
            if (!item.Directory || current.Packs)
                Tool(kind == AssetKind.Schematic ? "M5,3 L20,12 L5,21 Z" : Filled(LegacyBaseIcons.IconButtonInfo),
                    kind == AssetKind.Schematic ? "3D 预览" : "预览", () => Preview(current, item));
            if (!trash) Tool(Filled(LegacyBaseIcons.IconButtonEdit), "重命名", () => Rename(item));
            Tool(trash ? ReloadIcon : Filled(LegacyBaseIcons.IconButtonDelete), trash ? "还原" : "移至回收站", () => Recycle([item]));
            Tool(Filled("M2,10 H6 V14 H2 Z M10,10 H14 V14 H10 Z M18,10 H22 V14 H18 Z"),
                "更多操作", () => { menu.Open(body); return Task.CompletedTask; });
            buttons.Spacing = 0;
            var line = Leading(check, Pair(body, buttons), 0);
            var separator = Divider();
            separator.Height = .7;
            separator.Margin = new Thickness(kind == AssetKind.Screenshot ? 144 : 76, 0, 8, 0);
            separator.VerticalAlignment = VerticalAlignment.Bottom;
            separator.IsHitTestVisible = false;
            var row = new Grid { Background = Brushes.Transparent, ContextMenu = menu, Children = { highlight, line, separator } };
            buttons.IsVisible = false;
            row.PointerEntered += (_, _) => buttons.IsVisible = true;
            row.PointerExited += (_, _) => buttons.IsVisible = row.IsKeyboardFocusWithin;
            row.GotFocus += (_, _) => buttons.IsVisible = true;
            row.LostFocus += (_, _) => buttons.IsVisible = row.IsPointerOver || row.IsKeyboardFocusWithin;
            row.AddHandler(InputElement.PointerPressedEvent, (_, e) => range = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                RoutingStrategies.Tunnel);
            check.IsCheckedChanged += (_, _) =>
            {
                if (syncing || lifetime.IsCancellationRequested || current != library) return;
                int end = Array.IndexOf(visible, item);
                if (end < 0) return;
                int start = range && anchor != null ? Array.IndexOf(visible, anchor) : -1;
                if (start < 0) { anchor = item; start = end; }
                range = false;
                for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                {
                    if (check.IsChecked == true) selected.Add(visible[i]);
                    else selected.Remove(visible[i]);
                }
                RefreshSelection();
            };
            void Refresh()
            {
                syncing = true;
                highlight.IsVisible = selected.Contains(item);
                check.IsChecked = highlight.IsVisible;
                syncing = false;
            }
            row.AttachedToVisualTree += (_, _) => { bound.Add(Refresh); Refresh(); };
            row.DetachedFromVisualTree += (_, _) =>
            {
                bound.Remove(Refresh);
                if (menu.IsOpen) menu.Close();
            };
            Refresh();
            return row;
        }

        private Control Artwork(AssetLibrary current, AssetEntry item, TextBlock detail)
        {
            var fallback = Glyph(item.Directory ? Icon(Route.Instances) : Icon(page));
            fallback.Width = fallback.Height = 23;
            fallback.HorizontalAlignment = HorizontalAlignment.Center;
            fallback.Margin = default;
            bool shot = kind == AssetKind.Screenshot;
            int width = shot ? 100 : 32, height = shot ? 62 : 32;
            var panel = new Grid { Width = width, Height = height, Children = { fallback },
                Clip = new RectangleGeometry(new Rect(0, 0, width, height), 7, 7) };
            if (current.Packs || shot && !item.Directory)
            {
                var image = new Image { Stretch = shot ? Stretch.UniformToFill : Stretch.Uniform };
                panel.Children.Add(image);
                var slots = shot ? screenshotSlot : host.iconSlots;
                ViewportImage.Load(image, lifetime, async ct =>
                {
                    await slots.WaitAsync(ct);
                    try
                    {
                        var result = await Task.Run(() =>
                        {
                            var data = current.Preview(item, ct);
                            ct.ThrowIfCancellationRequested();
                            if (data.Image == null) return data;
                            return data with { Image = shot ? ScaleImage(data.Image, 220) : DecodeThumbnail(data.Image) };
                        }, ct);
                        ct.ThrowIfCancellationRequested();
                        if (current != library) return null;
                        if (!shot && result.Detail.Length > 0)
                        {
                            detail.Text = (item.Locked ? "已锁定  ·  " : "") + result.Detail;
                            ToolTip.SetTip(detail, result.Detail);
                        }
                        fallback.IsVisible = result.Image == null;
                        return result.Image;
                    }
                    finally { slots.Release(); }
                });
            }
            return Surface(panel, "Field", 7, false);
        }

        // Screenshots are often 4K. Keep only viewport-sized pixels and bound the source decode.
        private static byte[] ScaleImage(byte[] payload, int limit)
        {
            using var bytes = SKData.CreateCopy(payload);
            using var codec = SKCodec.Create(bytes) ?? throw new InvalidDataException("无法读取图片。");
            var size = codec.Info;
            if (size.Width < 1 || size.Height < 1 || (long)size.Width * size.Height > 36_000_000 ||
                size.Width > 16384 || size.Height > 16384) throw new InvalidDataException("图片尺寸超出预览范围。");
            using var source = SKBitmap.Decode(codec) ?? throw new InvalidDataException("图片数据不完整。");
            double scale = Math.Min(1, (double)limit / Math.Max(size.Width, size.Height));
            var target = new SKImageInfo(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)));
            using var resized = source.Resize(target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var png = resized.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }

        private async Task Preview(AssetLibrary current, AssetEntry item)
        {
            if (current != library || lifetime.IsCancellationRequested) return;
            if (kind == AssetKind.Schematic)
            {
                await host.ShowSchematicAsync(current.Resolve(item));
                return;
            }
            var result = await Task.Run(() =>
            {
                var data = current.Preview(item, lifetime);
                lifetime.ThrowIfCancellationRequested();
                if (data.Image == null && kind == AssetKind.Screenshot) throw new IOException("截图过大或无法读取。");
                return data.Image == null ? data : data with { Image = ScaleImage(data.Image, 1920) };
            }, lifetime);
            if (current != library || lifetime.IsCancellationRequested || preview != null) return;
            var header = Pair(SingleLine(item.Name, 16, true), host.Btn("返回列表", ClosePreview));
            var note = Hint(current.Packs && result.Detail.Length != 0 ? result.Detail + "\n" + item.Detail : item.Detail);
            Control artwork = Text("此资源没有封面。");
            if (result.Image != null)
            {
                using var input = new MemoryStream(result.Image, false);
                var bitmap = new Bitmap(input);
                artwork = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                artwork.DetachedFromVisualTree += (_, _) => bitmap.Dispose();
            }
            var content = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 14 };
            Grid.SetRow(artwork, 1);
            Grid.SetRow(note, 2);
            content.Children.AddRange([header, artwork, note]);
            preview = new GlassPanel { Child = content, Padding = new Thickness(18) };
            scroll.IsVisible = false;
            pane.Children.Add(preview);
            RefreshSelection();
        }

        private void ClosePreview()
        {
            if (preview == null) return;
            pane.Children.Remove(preview);
            preview = null;
            scroll.IsVisible = true;
            RefreshSelection();
        }
    }
}
