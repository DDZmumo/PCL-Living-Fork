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
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using SkiaSharp;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private bool ResourceMotion => Data.Motion && Data.VisualMode != 2;

    private static Button ResourceBody(string name, Control art, Control caption)
    {
        // Keep focus on the row when a synchronous selection changes.
        var button = new Button
        {
            Classes = { "row" }, Height = 44, Padding = new Thickness(16, 2, 6, 2),
            Content = Leading(art, caption)
        };
        AutomationProperties.SetName(button, name);
        return button;
    }

    // Match the compact WPF resource rows. The tools share the label's column, so
    // entering the row never moves the thumbnail or remeasures a long title.
    private Grid ResourceBand(Control content, CheckBox? check = null, StackPanel? tools = null, Control? labels = null)
    {
        var hover = Surface(new Border(), "Hover", 8, false);
        hover.IsHitTestVisible = false;
        var row = new Grid { Background = Brushes.Transparent, Children = { hover, content } };
        var shift = new TranslateTransform();
        if (tools != null)
        {
            tools.HorizontalAlignment = HorizontalAlignment.Right;
            tools.VerticalAlignment = VerticalAlignment.Center;
            tools.RenderTransform = shift;
            row.Children.Add(tools);
        }
        LinearGradientBrush? mask = null;
        double amount = 0;
        void Mask()
        {
            if (labels == null || tools == null) return;
            if (amount <= 0 || tools.Bounds.Width <= 0 || tools.TranslatePoint(default, labels) is not { } point)
            {
                labels.OpacityMask = null;
                return;
            }
            double end = point.X - 4;
            mask ??= new LinearGradientBrush
            {
                GradientStops = { new GradientStop(Colors.Black, 0), new GradientStop(Colors.Transparent, 1) }
            };
            mask.GradientStops[1].Color = Color.FromArgb((byte)(255 * (1 - amount)), 0, 0, 0);
            mask.StartPoint = new RelativePoint(end - 12, 0, RelativeUnit.Absolute);
            mask.EndPoint = new RelativePoint(end, 0, RelativeUnit.Absolute);
            labels.OpacityMask = mask;
        }
        if (tools != null && labels != null)
        {
            tools.SizeChanged += (_, _) => Mask();
            labels.SizeChanged += (_, _) => Mask();
        }
        var focus = new Motion(row, 0, .18, 1, value =>
        {
            amount = Motion.Unit(value);
            hover.Opacity = amount * .72;
            if (tools == null) return;
            tools.Opacity = amount;
            shift.X = 7 * (1 - amount);
            Mask();
        });
        bool active = false;
        void Activate(bool snap = false)
        {
            bool next = row.IsPointerOver || row.IsKeyboardFocusWithin;
            if (!snap && next == active) return;
            active = next;
            if (tools != null) tools.IsHitTestVisible = tools.IsEnabled = active;
            focus.To(active ? 1 : 0, snap || !ResourceMotion);
        }
        row.PointerEntered += (_, _) => Activate();
        row.PointerExited += (_, _) => Activate();
        row.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsKeyboardFocusWithinProperty) Activate(); };
        Activate(true);
        if (check != null)
        {
            var picked = Surface(new Border(), "Picked", 8, false);
            picked.IsHitTestVisible = false;
            row.Children.Insert(0, picked);
            var select = new Motion(row, 0, .18, 1, t => picked.Opacity = Motion.Unit(t));
            void Paint(bool snap) => select.To(check.IsChecked == true ? 1 : 0, snap || !ResourceMotion);
            check.IsCheckedChanged += (_, _) => Paint(false);
            Paint(true);
        }
        return row;
    }

    private void ResourceEnter(Control element, bool returning = false)
    {
        if (!ResourceMotion) return;
        var pose = new Pose(element);
        var reveal = new Motion(element, 0, returning ? .22 : .30, 1, t =>
            pose.Apply(t, (returning ? -8 : 12) * (1 - t), returning ? 1 : .97 + .03 * t));
        reveal.To(0, true);
        reveal.To(1);
    }

    // Only animate rows which have actually reached the first viewport. The
    // recycled Border containers must never carry a transform to a later row.
    private void EnterResourceRows(ItemsControl list)
    {
        if (!ResourceMotion || !list.IsVisible) return;
        var scroll = viewer;
        var page = Token;
        void Ready(object? sender, EventArgs args)
        {
            list.LayoutUpdated -= Ready;
            if (page.IsCancellationRequested || scroll.Offset.Y > 0 || !list.IsEffectivelyVisible) return;
            Cascade(list.GetRealizedContainers().OfType<Border>().Select(item => item.Child)
                .OfType<Control>().Where(row => row.TranslatePoint(default, scroll) is { } point &&
                    point.Y < scroll.Bounds.Height && point.Y + row.Bounds.Height > 0));
        }
        list.LayoutUpdated += Ready;
    }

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
        private readonly TextBox search = Edit("搜索" + InstanceResourceKindRules.Title((int)kind) +
            (kind is AssetKind.ResourcePack or AssetKind.ShaderPack ? "名称 / 描述 / 标签" : "名称 / 文件信息"));
        private readonly WrapPanel actions = new() { ItemSpacing = 8, LineSpacing = 8 }, filters = new() { ItemSpacing = 2, LineSpacing = 3 };
        private readonly Dictionary<int, Button> filterButtons = [];
        private readonly GlassPanel updateBanner = new() { IsVisible = false };
        private readonly TextBlock updateCount = SingleLine("", 14, true);
        private ResourcePager pager = null!;
        private int sort;
        private readonly TextBlock breadcrumb = SingleLine("", 12);
        private readonly TextBlock empty = Hint("");
        private readonly HashSet<AssetEntry> selected = [];
        private readonly Dictionary<AssetEntry, AssetUpdate> updates = [];
        private readonly StackPanel renamePanel = Stack();
        private readonly TextBlock updateStatus = Hint("");
        private bool ShowUpdates => library.CanLock && !host.vm.IsFeatureHidden("UiHiddenFunctionModUpdate");
        private bool CanUpdate(AssetEntry item) => !item.Locked && updates.ContainsKey(item);
        private readonly HashSet<Action> bound = [];
        // A single high-resolution screenshot can occupy far more memory than a pack icon.
        private readonly SemaphoreSlim screenshotSlot = new(1);
        private ResourceDock dock = null!;
        private Button update = null!, pin = null!, release = null!;
        private AssetEntry[] all = [], visible = [];
        private AssetEntry? anchor;
        private AssetLibrary library = new(game, kind);
        private string folder = "";
        private bool loading;
        private int filter;
        private ViewportList<AssetEntry> rows = null!;
        private Button selectAll = null!;
        private Control? preview;
        private bool renaming;

        internal void Show()
        {
            rows = new(RenderRow);
            breadcrumb.Classes.Add("muted");
            empty.Margin = new Thickness(8, 22);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            foreach (var (index, icon) in new[] { (0, Filled(LegacyBaseIcons.IconButtonList)), (4, UpdateIcon), (3, LockIcon),
                (1, "F0 M4,2 H14 L20,8 V22 H4 Z M6,4 V20 H18 V10 H12 V4 Z M14,5 V8 H17 Z"), (2, Icon(Route.Instances)) })
            {
                filterButtons[index] = host.ResourceFilter(filters, icon, () => { filter = index; Fill(); });
            }
            var bar = host.SearchBar(search, () => { Fill(); return Task.CompletedTask; });
            var updateAll = host.AsyncBtn("全部更新", () => ApplyUpdates(all));
            host.ResourceUpdateBanner(updateBanner, updateCount, updateAll, () => { filter = 4; Fill(); },
                () => updateBanner.IsVisible = false);
            pager = new ResourcePager(host, () => Fill(false));
            host.ResourceList(bar, actions, [breadcrumb, updateStatus, renamePanel], updateBanner, filters,
                mode => { sort = mode; Fill(); }, rows, empty, pager);
            dock = new ResourceDock(host);
            update = dock.Command("更新", UpdateIcon, () => ApplyUpdates(selected.ToArray()));
            pin = dock.Command("锁定", LockIcon, () => Lock(selected.ToArray(), true));
            release = dock.Command("解锁", UnlockIcon, () => Lock(selected.ToArray(), false));
            dock.Command("导出", Filled(LegacyBaseIcons.IconButtonSave), () => Export(selected.ToArray()));
            dock.Finish(() => Delete(selected.ToArray()), Clear);
            host.findVersion = () => { search.Focus(); search.SelectAll(); };
            host.escapeAction = () =>
            {
                if (preview != null) { ClosePreview(); return true; }
                if (renaming) { CloseRename(); return true; }
                if (selected.Count != 0 || folder == "") return false;
                Up();
                return true;
            };
            InputChanges.Coalesce(search, lifetime, () => Fill());
            pane.KeyDown += (_, args) =>
            {
                if (host.InWorldPreview || search.IsKeyboardFocusWithin || renamePanel.IsKeyboardFocusWithin || preview != null || lifetime.IsCancellationRequested) return;
                if (args.Key == Key.A && args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
                {
                    args.Handled = true;
                    SelectAll(toggle: false);
                }
            };
            DragDrop.SetAllowDrop(scroll, true);
            scroll.AddHandler(DragDrop.DragOverEvent, (_, args) =>
            {
                args.DragEffects = args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled = true;
            });
            scroll.AddHandler(DragDrop.DropEvent, (_, args) =>
            {
                args.Handled = true;
                if (args.DataTransfer.TryGetFiles() is { } files) _ = host.Guard(() => Import(files, library));
            });
            Reload();
        }

        private void EnterFolder(string next)
        {
            filter = 0;
            search.Text = "";
            folder = next;
            Reload();
        }

        private void Up()
        {
            int index = folder.LastIndexOf('/');
            EnterFolder(index < 0 ? "" : folder[..index]);
        }

        private void Reload()
        {
            if (lifetime.IsCancellationRequested) return;
            var current = library = new AssetLibrary(game, kind, folder);
            updates.Clear();
            updateStatus.IsVisible = renaming = false;
            host.Reveal(renamePanel, false, true);
            renamePanel.Children.Clear();
            if (filter == 4) filter = 0;
            actions.Children.Clear();
            updateBanner.IsVisible = false;
            if (folder != "") ResourceCommand(actions, host.Btn("上一级", Up), Filled(LegacyBaseIcons.IconButtonArrowUp));
            ResourceCommand(actions, host.Btn("打开文件夹", () => Open(current.DirectoryPath)), Filled(LegacyBaseIcons.IconButtonOpen), true);
            ResourceCommand(actions, host.AsyncBtn("从文件安装", Pick), Filled(WorkbenchIcons.Install));
            var downloadPage = page == Route.Packs ? Route.ResourcePack : Route.Shader;
            if (current.Packs && !host.vm.IsPageHidden(downloadPage))
                ResourceCommand(actions, host.Nav("下载新" + current.Title, downloadPage), Filled(LegacyBaseIcons.IconButtonArrowDown));
            selectAll = ResourceCommand(actions, host.Btn("全选", () => SelectAll(toggle: true)), Filled(LegacyBaseIcons.IconButtonCheck));
            if (page == Route.InstanceSchematics && !host.vm.IsPageHidden(Route.Schematics))
                ResourceCommand(actions, host.Nav("投影管理", Route.Schematics), Filled(LegacyBaseIcons.IconButtonList));
            if (ShowUpdates) host.ResourceCheckUpdates(actions, CheckUpdates);
            SizeResourceCommands(actions);
            var path = current.Title + (folder == "" ? "" : "  /  " + folder);
            breadcrumb.Text = path;
            breadcrumb.IsVisible = folder.Length > 0;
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
                    host.EnterResourceRows(rows);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (lifetime.IsCancellationRequested || library != current) return;
                    loading = false;
                    empty.Text = ex.GetBaseException().Message + "  ·  请刷新重试。";
                }
            });
        }

        private void Fill(bool reset = true)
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
            foreach (var (i, button) in filterButtons)
            {
                int count = found.Count(e => Match(e, i));
                SetResourceFilter(button, LauncherText.Get(labels[i]) + $" ({count})", i == filter, i switch
                {
                    3 => library.CanLock && count > 0, 4 => ShowUpdates && count > 0, 1 or 2 => mixed, _ => true
                });
            }
            var matches = found.Where(e => Match(e, filter));
            visible = sort switch
            {
                2 or 3 => LocalResourceSort.ByName(matches, sort == 2, e => e.Name, e => e.Name).ToArray(),
                _ => LocalResourceSort.ByTime(matches, sort == 0,
                    e => e.CreatedUtc > DateTime.FromFileTimeUtc(0) ? e.CreatedUtc : null,
                    e => e.Name, e => e.Name).ToArray()
            };
            selected.IntersectWith(visible);
            scroll.Offset = default;
            rows.ItemsSource = pager.Slice(visible, reset);
            rows.IsVisible = selectAll.IsEnabled = visible.Length > 0;
            empty.IsVisible = !rows.IsVisible;
            empty.Text = loading ? "正在读取游戏资源…" : all.Length != 0 ? "没有匹配的文件" :
                $"暂无{library.Title}，可以从本地文件安装" + (kind == AssetKind.Screenshot ? "或拖入图片。" : "或拖入文件夹。");
            RefreshSelection();
        }

        private void SelectAll(bool toggle)
        {
            if (toggle && selected.Count == visible.Length) { Clear(); return; }
            selected.UnionWith(visible);
            RefreshSelection();
        }
        private void Clear() { selected.Clear(); anchor = null; RefreshSelection(); }
        private void RefreshSelection()
        {
            foreach (var refresh in bound.ToArray()) refresh();
            bool show = selected.Count != 0 && preview == null;
            host.cancelSelection = preview != null ? ClosePreview : show ? Clear : null;
            if (show)
            {
                update.IsVisible = ShowUpdates;
                update.IsEnabled = selected.Any(CanUpdate);
                bool canLock = library.CanLock && selected.All(item => !item.Directory);
                pin.IsVisible = canLock && selected.Any(e => !e.Locked);
                release.IsVisible = canLock && selected.Any(e => e.Locked);
            }
            dock.Show(show ? selected.Count : 0, preview != null);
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

        private void CloseRename()
        {
            renaming = false;
            host.Reveal(renamePanel, false);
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
                host.Btn("取消", CloseRename))));
            renaming = true;
            host.Reveal(renamePanel, true);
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
            updateBanner.IsVisible = false;
            filter = 0;
            Fill();
            AssetUpdate[] found = [];
            await host.vm.Job("检查" + current.Title + "更新", async (progress, ct) =>
                found = await current.CheckUpdates(items, progress, ct), () =>
            {
                if (lifetime.IsCancellationRequested || current != library) return Task.CompletedTask;
                foreach (var update in found) updates.Add(update.Entry, update);
                updateCount.Text = $"{updates.Count} 个{current.Title}有可用更新";
                updateBanner.IsVisible = updates.Count > 0;
                updateStatus.Text = "Modrinth 未找到可用的更新。";
                updateStatus.IsVisible = updates.Count == 0;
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
            if (!await host.vm.Confirm("更新" + current.Title, $"从 Modrinth 更新 {planned.Length} 项？旧版将移到系统回收站。\n\n" + names)) return;
            lifetime.ThrowIfCancellationRequested();
            host.RequireIdle();
            if (current != library || !ReferenceEquals(game, host.vm.Selected)) throw new IOException("实例或目录已变化。");
            await host.vm.Job("更新" + current.Title, (p, ct) => current.ApplyUpdates(planned, p, ct),
                retryable: false, access: JobAccess.Update(game));
            if (!lifetime.IsCancellationRequested && current == library) Reload();
        }

        private async Task Delete(AssetEntry[] items)
        {
            var current = library;
            if (!await host.vm.Confirm("删除" + current.Title, $"将 {items.Length} 项移到系统回收站？\n\n" +
                string.Join("\n", items.Take(5).Select(e => e.Name)))) return;
            lifetime.ThrowIfCancellationRequested();
            host.RequireIdle();
            if (current != library || !ReferenceEquals(game, host.vm.Selected)) throw new IOException("目录或实例已切换，请重新选择。");
            await host.vm.Job("删除" + current.Title, (_, ct) => current.DeleteAsync(items, ct),
                retryable: false, access: JobAccess.Update(game));
            if (!lifetime.IsCancellationRequested && current == library) Reload();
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
            var check = ResourceCheck(item.Name);
            var title = SingleLine(item.Directory ? item.Name : Path.GetFileNameWithoutExtension(item.Name), 14, true);
            var info = SingleLine(item.Detail, 12);
            info.Classes.Add("muted");
            var hasUpdate = updates.TryGetValue(item, out var update) && !item.Locked;
            Control heading = title;
            if (hasUpdate || item.Locked)
            {
                var badge = Chip(item.Locked ? "已锁定更新" : "可更新", accent: hasUpdate);
                var line = Pair(title, badge);
                line.HorizontalAlignment = HorizontalAlignment.Left;
                line.ColumnSpacing = 7;
                heading = line;
            }
            heading.MinHeight = 21;
            var caption = Stack(heading, info);
            caption.Spacing = 0;
            title.LineHeight = 19;
            info.LineHeight = 16;
            var body = ResourceBody(item.Name, Artwork(current, item, info), caption);
            body.Click += (_, _) => check.IsChecked = check.IsChecked != true;
            ToolTip.SetTip(body, item.Name + "\n" + item.Detail);
            var menuItems = new List<MenuItem>();
            var shortcuts = Row();
            shortcuts.Spacing = 0;
            void Tool(string icon, string text, Func<Task> action)
            {
                var button = host.Symbol(icon, text, () => _ = host.Guard(action));
                button.Width = 26;
                button.Height = 30;
                shortcuts.Children.Add(button);
                menuItems.Add(host.Menu(text, icon, action));
            }
            if (hasUpdate && update != null)
                Tool(Filled(LegacyBaseIcons.IconButtonArrowUp), "更新至 " + update.Version, () => ApplyUpdates([item]));
            if (!item.Directory && current.CanLock)
                Tool(item.Locked ? LockIcon : UnlockIcon, item.Locked ? "解除更新锁定" : "锁定更新", () => Lock([item], !item.Locked));
            void OpenOnActivation(Func<Task> open)
            {
                body.DoubleTapped += (_, e) => { e.Handled = true; _ = host.Guard(open); };
                // Handle Enter before Button translates it into a selection click.
                body.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                    e.Handled = true;
                    _ = host.Guard(open);
                }, RoutingStrategies.Tunnel);
            }
            if (item.Directory)
            {
                Task Enter()
                {
                    current.Resolve(item);
                    EnterFolder(folder == "" ? item.Name : folder + "/" + item.Name);
                    return Task.CompletedTask;
                }
                Tool(Icon(Route.Instances), "进入文件夹", Enter);
                OpenOnActivation(Enter);
            }
            else if (kind == AssetKind.Screenshot) OpenOnActivation(() => Preview(current, item));
            if (!item.Directory || current.Packs)
                Tool(kind == AssetKind.Schematic ? "M5,3 L20,12 L5,21 Z" : Filled(LegacyBaseIcons.IconButtonInfo),
                    kind == AssetKind.Schematic ? "3D 预览" : "预览", () => Preview(current, item));
            if (!item.Directory)
                Tool(Filled(LegacyBaseIcons.IconButtonOpen), "定位文件", () => DesktopPaths.RevealFileAsync(current.Resolve(item)));
            Tool(Filled(LegacyBaseIcons.IconButtonEdit), "重命名", () => Rename(item));
            menuItems.Add(host.Menu("复制路径", Filled(WorkbenchIcons.Copy), () => host.Copy(current.Resolve(item))));
            menuItems.Add(host.Menu("导出", Filled(LegacyBaseIcons.IconButtonSave), () => Export([item])));
            Tool(Filled(LegacyBaseIcons.IconButtonDelete), "删除", () => Delete([item]));
            var menu = new ContextMenu { Classes = { "folderMenu" }, ItemsSource = menuItems };
            var buttons = Row(shortcuts);
            buttons.Spacing = 0;
            var row = host.ResourceBand(Leading(check, body, 0), check, buttons, caption);
            row.ContextMenu = menu;
            var more = host.Symbol(Filled("M2,9 H6 V13 H2 Z M9,9 H13 V13 H9 Z M16,9 H20 V13 H16 Z"),
                "更多操作", () => menu.Open(row));
            more.Width = more.Height = 26;
            more.IsVisible = false;
            buttons.Children.Add(more);
            var separator = ResourceDivider();
            row.SizeChanged += (_, e) =>
            {
                bool compact = e.NewSize.Width < 366;
                if (more.IsVisible == compact) return;
                bool focused = buttons.IsKeyboardFocusWithin;
                shortcuts.IsVisible = !compact;
                more.IsVisible = compact;
                if (focused) (compact ? more : body).Focus();
            };
            separator.IsVisible = item != visible.LastOrDefault();
            row.Children.Add(separator);
            row.AddHandler(InputElement.PointerPressedEvent, (_, e) => range = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                RoutingStrategies.Tunnel);
            row.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key is Key.Space or Key.Enter) range = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            }, RoutingStrategies.Tunnel);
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
                check.IsChecked = selected.Contains(item);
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
            bool shot = kind == AssetKind.Screenshot;
            var image = new Image { Source = Asset("NoIcon"), Width = 32, Height = 32, Stretch = Stretch.Uniform,
                Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7) };
            if (current.Packs || shot && !item.Directory)
            {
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
                            var thumbnail = shot ? ScaleImage(data.Image, 128) : DecodeThumbnail(data.Image);
                            return data with { Image = item.Locked ? GrayThumbnail(thumbnail) : thumbnail };
                        }, ct);
                        ct.ThrowIfCancellationRequested();
                        if (current != library) return null;
                        if (!shot && result.Detail.Length > 0)
                        {
                            detail.Text = result.Detail.ReplaceLineEndings(" ");
                            ToolTip.SetTip(detail, result.Detail);
                        }
                        return result.Image;
                    }
                    finally { slots.Release(); }
                });
            }
            if (!item.Locked) return image;
            return new Grid { Width = 32, Height = 32, Children = { image, ResourceLockBadge() } };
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
            host.ResourceEnter(preview);
            RefreshSelection();
        }

        private void ClosePreview()
        {
            if (preview == null) return;
            pane.Children.Remove(preview);
            preview = null;
            scroll.IsVisible = true;
            host.ResourceEnter(scroll, returning: true);
            RefreshSelection();
        }
    }
}
