// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private void LocalModsPage(Instance game) => new ModPage(this, game).Show();

    private sealed partial class ModPage
    {
        private readonly WorkspaceLayout host;
        private readonly Instance game;
        private readonly CancellationToken lifetime;
        private readonly ScrollViewer scroll;
        private readonly TextBox search = Edit("搜索 Mod 名称 / 描述 / 标签");
        private readonly TextBlock report = Hint("");
        private readonly TextBlock empty = Text("");
        private readonly TextBlock status = Hint("");
        private readonly WrapPanel commands = new();
        private readonly Dictionary<string, LocalModInfo> info = [];
        private readonly Dictionary<string, LocalModUpdate> updates = [];
        private readonly HashSet<string> selected = [];
        private readonly Dictionary<string, Action> realized = [];
        private readonly Dictionary<Filter, Button> filters = [];
        private HashSet<string> duplicates = [];
        private string[] all = [], visible = [];
        private IReadOnlyDictionary<string, DateTime?> timestamps = null!;
        private string? anchor, optiFabricInput;
        private Filter filter;
        private int generation;
        private bool reviewing, checkedUpdates;
        private ViewportList<string> rows = null!;
        private Button selectAll = null!, updateAll = null!;
        private ResourcePager pager = null!;
        private Workbench Model => host.vm;
        private bool ShowUpdates => !Model.IsFeatureHidden("UiHiddenFunctionModUpdate") && !Model.Data.For(game).DisableModUpdates;
        private enum Filter { All, Enabled, Disabled, Update, Duplicate, Locked }

        internal ModPage(WorkspaceLayout host, Instance game)
        {
            this.host = host;
            this.game = game;
            lifetime = host.Token;
            scroll = host.viewer;
        }

        internal void Show()
        {
            string folder = LocalMods.Folder(game);
            rows = new ViewportList<string>(RenderRow);
            WireRange();
            scroll.ScrollChanged += (_, _) => { if (!entered && scroll.Offset.Y > 0) FinishEntrance(); };
            rows.DetachedFromVisualTree += (_, _) => FinishEntrance();
            selectAll = host.Btn("全选", SelectAll);
            updateAll = host.AsyncBtn("全部更新", () => ApplyUpdates(all));
            var install = host.AsyncBtn("从文件安装", PickFiles);
            var download = host.Nav("下载新 Mod", Route.Mod);
            download.IsVisible = !Model.IsPageHidden(Route.Mod);
            var open = host.Btn("打开文件夹", () => host.Open(LocalMods.Folder(game)));
            ResourceCommand(commands, open, Filled(LegacyBaseIcons.IconButtonOpen), true);
            ResourceCommand(commands, install, Filled(WorkbenchIcons.Install));
            ResourceCommand(commands, download, Filled(LegacyBaseIcons.IconButtonArrowDown));
            if (!game.HasLoader)
                ToolTip.SetTip(download, "原版不会加载 Mod，请先安装对应加载器。");
            ResourceCommand(commands, selectAll, Filled(LegacyBaseIcons.IconButtonCheck));
            ResourceCommand(commands, host.AsyncBtn("检查依赖", Review), Filled(LegacyBaseIcons.IconButtonList));
            var checkUpdates = host.ResourceCheckUpdates(commands, CheckUpdates);
            checkUpdates.IsVisible = ShowUpdates;
            ToolTip.SetTip(checkUpdates, "使用 Modrinth 按文件哈希检查当前游戏版本的更新，跳过已锁定的 Mod。");
            ToolTip.SetTip(install, "也可以将一个或多个 .jar 文件拖到此页面。");
            ToolTip.SetTip(open, folder);
            var bar = host.SearchBar(search, () => { Fill(true); return Task.CompletedTask; });
            report.IsVisible = false;
            host.ResourceUpdateBanner(updateBanner, updateCount, updateAll,
                () => { filter = Filter.Update; Fill(true); },
                () =>
                {
                    dismissed = true;
                    updateBanner.IsVisible = false;
                    Model.Data.ShowModUpdateBanner = false;
                    if (!Model.TrySave()) Model.Data.ShowModUpdateBanner = true;
                });
            var tabs = new WrapPanel();
            foreach (var key in Enum.GetValues<Filter>())
            {
                if (!ShowUpdates && key == Filter.Update) continue;
                filters[key] = host.ResourceFilter(tabs, Filled(FilterIcon(key)), () => { filter = key; Fill(true); });
            }
            pager = new ResourcePager(host, () => { scroll.Offset = default; Fill(false, force: true); });
            host.ResourceList(bar, commands, [status, report], updateBanner, tabs,
                mode => { sortIndex = mode; Fill(true); }, rows, empty, pager);
            CreateSelectionDock();
            host.findVersion = () => { search.Focus(); search.SelectAll(); };
            InputChanges.Coalesce(search, lifetime, () => Fill(true));
            host.documentHost.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.A || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
                    lifetime.IsCancellationRequested || visible.Length == 0) return;
                // Keep native text selection for a nonempty query. In an empty field the
                // shortcut belongs to the filtered list, as it does in LegacyModPage.
                if (search.IsKeyboardFocusWithin)
                {
                    if (!string.IsNullOrEmpty(search.Text)) return;
                    selectAll.Focus();
                }
                else if (e.Source is TextBox or ComboBox) return;
                e.Handled = true;
                SelectVisible();
            }, RoutingStrategies.Tunnel);
            DragDrop.SetAllowDrop(scroll, true);
            scroll.Background = Brushes.Transparent;
            scroll.AddHandler(DragDrop.DragOverEvent, (_, args) =>
            {
                args.DragEffects = args.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled = true;
            });
            scroll.AddHandler(DragDrop.DropEvent, (_, args) =>
            {
                args.Handled = true;
                if (args.DataTransfer.TryGetFiles() is { } items) _ = host.Guard(() => Import(items));
            });
            Reload();
        }

        private void Reload(bool keepUpdates = false)
        {
            if (lifetime.IsCancellationRequested) return;
            generation++;
            all = LocalMods.List(game, out timestamps);
            selected.Clear();
            anchor = null;
            info.Clear();
            optiFabricInput = null;
            duplicates.Clear();
            if (!keepUpdates)
            {
                updates.Clear();
                checkedUpdates = false;
                if (filter == Filter.Update) filter = Filter.All;
            }
            else
            {
                foreach (string removed in updates.Keys.Except(all).ToArray()) updates.Remove(removed);
            }
            report.IsVisible = false;
            Fill(false, force: true);
            _ = host.Guard(() => ReadMetadata(generation));
        }

        private async Task ReadMetadata(int scan)
        {
            // Group UI notifications so a large directory cannot enqueue one dispatcher operation per file.
            foreach (var batch in all.Chunk(48))
            {
                var result = await Task.Run(() => batch.Select(path =>
                {
                    try { return LocalMods.ReadInfo(game, path, lifetime); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        return new LocalModInfo(path, Path.GetFileName(path), [], null, null, null, true, false)
                            { Problem = e.Message };
                    }
                }).ToArray(), lifetime);
                if (lifetime.IsCancellationRequested || generation != scan) return;
                foreach (var mod in result)
                {
                    info[mod.Path] = mod;
                    if (realized.TryGetValue(mod.Path, out var refresh)) refresh();
                }
            }
            if (game.Fabric != null)
            {
                optiFabricInput = OptiFineCatalog.BridgedInput(info.Values
                    .Where(mod => LocalMods.Enabled(mod.Path)).Select(mod => (mod.Path, mod.OptiFabric)));
                if (optiFabricInput != null && realized.TryGetValue(optiFabricInput, out var updateInput)) updateInput();
            }
            duplicates = info.Values.SelectMany(mod => mod.Ids.Select(id => (id, mod.Path)))
                .GroupBy(item => item.id).Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(item => item.Path)).ToHashSet();
            Fill(false);
        }

        private bool Locked(string path) => info.GetValueOrDefault(path) is { Locked: true, Problem: null };
        private bool CanUpdate(string path) => updates.ContainsKey(path) && info.GetValueOrDefault(path) is { Locked: false };
        private bool Matches(string path, Filter option) => option switch
        {
            Filter.Enabled => LocalMods.Enabled(path),
            Filter.Disabled => !LocalMods.Enabled(path),
            Filter.Update => CanUpdate(path),
            Filter.Duplicate => duplicates.Contains(path),
            Filter.Locked => Locked(path),
            _ => true
        };

        private void Fill(bool reset, bool force = false)
        {
            if (lifetime.IsCancellationRequested) return;
            string query = search.Text?.Trim() ?? "";
            var matches = query.Length == 0 ? all : all.Where(path =>
                Path.GetFileName(path).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                info.GetValueOrDefault(path)?.Matches(query) == true).ToArray();
            foreach (var (key, button) in filters)
            {
                string name = key switch
                {
                    Filter.Enabled => "启用", Filter.Disabled => "禁用", Filter.Update => "可更新",
                    Filter.Duplicate => "重复", Filter.Locked => "已锁定", _ => "全部"
                };
                int count = matches.Count(path => Matches(path, key));
                string label = $"{LauncherText.Get(name)} ({count})";
                if (key == Filter.All && query != "") label = $"{LauncherText.Get("搜索结果")} ({count})";
                SetResourceFilter(button, label, key == filter, key switch
                {
                    Filter.All => true, Filter.Enabled => count > 0 && count < matches.Length, _ => count > 0
                });
            }
            var chosen = matches.Where(path => Matches(path, filter));
            var next = (sortIndex switch
            {
                1 => LocalResourceSort.ByTime(chosen, false, path => timestamps[path], path => Path.GetFileName(path), path => path),
                2 or 3 => LocalResourceSort.ByName(chosen, sortIndex == 2, path => Path.GetFileName(path), path => path),
                _ => chosen
            }).ToArray();
            var pageItems = pager.Slice(next, reset);
            if (reset) { FinishEntrance(); scroll.Offset = default; }
            if (reset || force || !visible.SequenceEqual(next))
            {
                EndRange();
                visible = next;
                selected.IntersectWith(visible);
                rows.ItemsSource = pageItems;
            }
            rows.IsVisible = visible.Length > 0;
            empty.IsVisible = !rows.IsVisible;
            empty.Text = all.Length == 0 ? "尚未安装 Mod，可直接拖入 .jar 文件。" :
                filter == Filter.Update && !checkedUpdates ? "点击「检查更新」查询可用版本。" :
                info.Count < all.Length ? "正在读取模组…" : "没有匹配的 Mod。";
            selectAll.IsEnabled = rows.IsVisible;
            int available = updates.Keys.Count(CanUpdate);
            updateCount.Text = $"{available} 个 Mod 有可用更新";
            updateBanner.IsVisible = ShowUpdates && Model.Data.ShowModUpdateBanner && !dismissed && available > 0;
            status.IsVisible = checkedUpdates && available == 0;
            status.Text = "Modrinth 未找到可用的更新。";
            RefreshSelection();
        }

        private async Task PickFiles()
        {
            var items = await TopLevel.GetTopLevel(host.deck)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "从文件安装 Mod", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Mod") { Patterns = ["*.jar"] }]
            });
            if (!lifetime.IsCancellationRequested && items.Count != 0) await Import(items);
        }

        private async Task Import(IEnumerable<IStorageItem> items)
        {
            string[] paths = items.Select(item => item is IStorageFile file && file.TryGetLocalPath() is { } path &&
                path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? path : throw new IOException("请拖入本地 .jar 文件。")).ToArray();
            if (paths.Length == 0 || !await Confirm("安装 Mod", paths, "Mod 会在游戏中运行代码，请确认文件来源可信。")) return;
            await Write("安装 Mod", (_, ct) => { LocalMods.Install(game, paths, ct); return Task.CompletedTask; });
        }

        private async Task Review()
        {
            if (reviewing) return;
            reviewing = true;
            int current = generation;
            try
            {
                var text = await Task.Run(() => Dependencies.Inspect(game, lifetime), lifetime);
                if (current != generation || lifetime.IsCancellationRequested) return;
                report.Text = text;
                report.IsVisible = true;
            }
            finally { reviewing = false; }
        }

        private void RequireReady()
        {
            lifetime.ThrowIfCancellationRequested();
            host.RequireIdle();
            if (!ReferenceEquals(game, Model.Selected)) throw new IOException("实例已切换，请重新选择。");
        }

        private async Task<bool> Confirm(string title, string[] paths, string warning)
        {
            RequireReady();
            string names = string.Join(Environment.NewLine, paths.Take(4).Select(Path.GetFileName));
            if (paths.Length > 4) names += $"\n… 共 {paths.Length} 项";
            return await Model.Confirm(title, warning + "\n\n" + names);
        }

        private async Task Write(string title, Func<IProgress<Transfer>, CancellationToken, Task> work,
            Action? completed = null, bool keepUpdates = false)
        {
            RequireReady();
            await Model.Job(title, work, () =>
            {
                completed?.Invoke();
                return Task.CompletedTask;
            }, retryable: false, access: JobAccess.Update(game));
            // The core can commit part of a status batch before cancellation. Always re-read the directory.
            Reload(keepUpdates);
        }

        private Task Toggle(string[] paths, bool enabled) => Write(enabled ? "启用 Mod" : "禁用 Mod", (_, ct) =>
        {
            LocalMods.SetEnabled(game, paths, enabled, ct);
            return Task.CompletedTask;
        });

        private Task Lock(string[] paths, bool locked) => Write(locked ? "锁定更新" : "解锁更新", (_, ct) =>
        {
            LocalMods.Lock(game, paths, locked, ct);
            return Task.CompletedTask;
        }, keepUpdates: true);

        private async Task Remove(string[] paths)
        {
            if (!await Confirm("删除 Mod", paths, "将选中的 Mod 移到系统回收站？")) return;
            await Write("删除 Mod", (_, ct) => LocalMods.DeleteAsync(game, paths, ct, host.vm.Services.Files));
        }

        private async Task CheckUpdates()
        {
            if (!ShowUpdates) return;
            RequireReady();
            var files = all;
            IReadOnlyList<LocalModUpdate> result = [];
            await Model.Job("检查 Mod 更新", async (p, ct) =>
            {
                result = await LocalModUpdates.Check(game, files, p, ct);
            }, () =>
            {
                if (lifetime.IsCancellationRequested) return Task.CompletedTask;
                updates.Clear();
                foreach (var item in result) updates[item.Path] = item;
                dismissed = false;
                checkedUpdates = true;
                Fill(false);
                return Task.CompletedTask;
            }, retryable: false, access: JobAccess.Snapshot(game));
        }

        private string UpdateDescription(LocalModUpdate item)
        {
            var mod = info.GetValueOrDefault(item.Path);
            string title = mod?.Title ?? Path.GetFileName(item.Path);
            string before = mod?.Version is { Length: > 0 } installed ? installed : Path.GetFileName(item.Path);
            return $"{title} · {before} → {item.Version}".ReplaceLineEndings(" ");
        }

        private async Task ApplyUpdates(IEnumerable<string> paths)
        {
            if (!ShowUpdates) return;
            var items = paths.Where(CanUpdate).Select(path => updates[path]).ToArray();
            if (items.Length == 0) return;
            RequireReady();
            string changes = string.Join(Environment.NewLine, items.Take(4).Select(item =>
                $"{UpdateDescription(item)}（{item.Name}）"));
            if (items.Length > 4) changes += $"\n… 共 {items.Length} 项";
            if (!await Model.Confirm("更新 Mod", "将从 Modrinth 下载并替换这些 Mod。更新前请备份存档，更新后请检查依赖。\n\n" + changes)) return;
            if (ShowUpdates) await Write("更新 Mod", (p, ct) => LocalModUpdates.Apply(game, items, p, ct, host.vm.Services.Files));
        }
    }
}
