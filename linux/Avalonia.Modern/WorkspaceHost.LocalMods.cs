// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private string[] removedMods = [];

    private void LocalModsPage(Instance game) => new ModPage(this, game).Show();

    private sealed partial class ModPage
    {
        private readonly WorkspaceHost host;
        private readonly Instance game;
        private readonly CancellationToken lifetime;
        private readonly ScrollViewer scroll;
        private readonly TextBox search = Edit("搜索 Mod 名称 / 描述 / 文件名 / ID");
        private readonly TextBlock report = Hint("");
        private readonly TextBlock empty = Text("");
        private readonly TextBlock status = Hint("");
        private readonly WrapPanel commands = new();
        private readonly GlassPanel dock = new() { Padding = new Thickness(10, 6), IsVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 8) };
        private readonly Dictionary<string, LocalModInfo> info = [];
        private readonly Dictionary<string, LocalModUpdate> updates = [];
        private readonly HashSet<string> selected = [];
        private readonly Dictionary<string, Action> realized = [];
        private readonly Dictionary<Filter, Button> filters = [];
        private HashSet<string> duplicates = [];
        private string[] all = [], visible = [];
        private string? anchor;
        private Filter filter;
        private int generation;
        private bool reviewing, checkedUpdates;
        private ViewportList<string> rows = null!;
        private Button selectAll = null!, updateAll = null!, undo = null!;
        private Workbench Model => host.vm;
        private bool ShowUpdates => !Model.IsFeatureHidden("UiHiddenFunctionModUpdate") && !Model.Data.For(game).DisableModUpdates;
        private enum Filter { All, Enabled, Disabled, Update, Duplicate, Locked }

        internal ModPage(WorkspaceHost host, Instance game)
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
            selectAll = host.Btn("全选", SelectAll);
            updateAll = host.AsyncBtn("全部更新", () => ApplyUpdates(all));
            undo = host.AsyncBtn("撤销上次移除", () => Remove(host.removedMods, true));
            var install = host.AsyncBtn("从文件安装", PickFiles);
            var checkUpdates = host.AsyncBtn("检查更新", CheckUpdates);
            var download = host.Nav("下载新 Mod", Route.Mod);
            download.IsVisible = !Model.IsPageHidden(Route.Mod);
            var open = host.Btn("打开文件夹", () => Open(LocalMods.Folder(game)));
            open.Content = Label(LegacyBaseIcons.IconButtonOpen, "打开文件夹", 15, true);
            open.Classes.Add("emphasis");
            AutomationProperties.SetName(open, "打开文件夹");
            AddCommands(commands, open, install, download, selectAll, host.AsyncBtn("检查依赖", Review), checkUpdates, undo);
            commands.Margin = new Thickness(-4);
            commands.SizeChanged += (_, e) =>
            {
                bool compact = e.NewSize.Width < 630;
                foreach (var item in commands.Children.OfType<Button>())
                {
                    item.Margin = new Thickness(compact ? 2 : 4);
                    item.Padding = new Thickness(compact ? 8 : 13, 4);
                }
            };
            checkUpdates.IsVisible = ShowUpdates;
            ToolTip.SetTip(checkUpdates, "使用 Modrinth 按文件哈希检查当前游戏版本的更新，跳过已锁定的 Mod。");
            ToolTip.SetTip(install, "也可以将一个或多个 .jar 文件拖到此页面。");
            ToolTip.SetTip(open, folder);
            var bar = host.SearchBar(search, () => { Fill(true); return Task.CompletedTask; });
            report.IsVisible = false;
            var header = new GlassPanel { Padding = new Thickness(13, 12), Child = Stack(commands, status, report) };
            UpdateBanner();
            var tabs = new WrapPanel();
            foreach (var key in Enum.GetValues<Filter>())
            {
                if (!ShowUpdates && key == Filter.Update) continue;
                var button = host.Btn("", () => { filter = key; Fill(true); });
                button.Classes.Clear();
                button.Classes.Add("segment");
                button.CornerRadius = new CornerRadius(9);
                button.Padding = new Thickness(10, 0);
                button.Height = 30;
                button.Margin = new Thickness(0, 0, 5, 2);
                tabs.Children.Add(filters[key] = button);
            }
            var sort = SortButton();
            empty.Margin = new Thickness(10, 28);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            var list = Stack(Pair(tabs, sort), rows, empty);
            list.Spacing = 3;
            host.body.Children.AddRange([bar, header, updateBanner, new GlassPanel { Padding = new Thickness(13, 12), Child = list }]);
            host.documentHost.Children.Add(dock);
            dock.SizeChanged += (_, _) => SetClearance();
            host.findVersion = () => { search.Focus(); search.SelectAll(); };
            InputChanges.Coalesce(search, lifetime, () => Fill(true));
            host.documentHost.KeyDown += (_, e) =>
            {
                if (e.Key != Key.A || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
                    search.IsKeyboardFocusWithin || lifetime.IsCancellationRequested) return;
                e.Handled = true;
                SelectAll();
            };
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

        private static void AddCommands(WrapPanel panel, params Control[] controls)
        {
            foreach (var item in controls)
            {
                item.Margin = new Thickness(2);
                if (item is Button button) button.Padding = new Thickness(10, 4);
                panel.Children.Add(item);
            }
        }

        private void Reload(bool keepUpdates = false)
        {
            if (lifetime.IsCancellationRequested) return;
            generation++;
            all = LocalMods.List(game);
            selected.Clear();
            anchor = null;
            info.Clear();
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
            undo.IsVisible = host.removedMods.Length > 0 &&
                Path.GetDirectoryName(host.removedMods[0]) == LocalMods.Folder(game);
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
                button.Content = Label(FilterIcon(key), label);
                AutomationProperties.SetName(button, label);
                button.Classes.Set("activeSegment", key == filter);
                button.IsVisible = key is not (Filter.Update or Filter.Duplicate or Filter.Locked) || count != 0 || key == filter;
            }
            var chosen = matches.Where(path => Matches(path, filter));
            var next = (sortIndex switch
            {
                1 => chosen.Reverse(),
                2 => chosen.OrderBy(path => Path.GetFileName(path), StringComparer.CurrentCultureIgnoreCase),
                3 => chosen.OrderByDescending(path => Path.GetFileName(path), StringComparer.CurrentCultureIgnoreCase),
                _ => chosen
            }).ToArray();
            if (reset) scroll.Offset = default;
            if (force || !visible.SequenceEqual(next))
            {
                visible = next;
                selected.IntersectWith(visible);
                rows.ItemsSource = visible;
            }
            rows.IsVisible = visible.Length > 0;
            empty.IsVisible = !rows.IsVisible;
            empty.Text = all.Length == 0 ? "尚未安装 Mod，可直接拖入 .jar 文件。" :
                filter == Filter.Update && !checkedUpdates ? "点击「检查更新」查询可用版本。" :
                info.Count < all.Length ? "正在读取模组…" : "没有匹配的 Mod。";
            selectAll.IsEnabled = rows.IsVisible;
            int available = updates.Keys.Count(CanUpdate);
            updateCount.Text = $"{available} 个 Mod 有可用更新";
            updateBanner.IsVisible = ShowUpdates && !dismissed && available > 0;
            status.IsVisible = game.Fabric == null || checkedUpdates && available == 0;
            status.Text = game.Fabric == null ? "原版不会加载 Mod，请先安装 Fabric。" : "Modrinth 未找到可用的更新。";
            RefreshSelection();
        }

        private async Task PickFiles()
        {
            var items = await TopLevel.GetTopLevel(host)!.StorageProvider.OpenFilePickerAsync(new()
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

        private async Task Remove(string[] paths, bool restore = false)
        {
            if (!restore && !await Confirm("移除 Mod", paths, "将选中的 Mod 移至此目录下的 .pcllf-trash 文件夹？")) return;
            await Write(restore ? "撤销移除" : "移除 Mod", (_, ct) =>
            {
                LocalMods.MoveToTrash(game, paths, restore, ct);
                return Task.CompletedTask;
            }, () => host.removedMods = restore ? [] : paths);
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

        private async Task ApplyUpdates(IEnumerable<string> paths)
        {
            if (!ShowUpdates) return;
            var items = paths.Where(CanUpdate).Select(path => updates[path]).ToArray();
            if (items.Length == 0 || !await Confirm("更新 Mod", items.Select(item => item.Name).ToArray(),
                "将从 Modrinth 下载并替换这些 Mod。更新前请备份存档，更新后请检查依赖。")) return;
            if (ShowUpdates) await Write("更新 Mod", (p, ct) => LocalModUpdates.Apply(game, items, p, ct));
        }
    }
}
