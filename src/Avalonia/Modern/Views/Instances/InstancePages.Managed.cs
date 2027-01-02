// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.UI.Shared;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    internal void ManagedTabs(StackPanel tabs)
    {
        void AddTab(string name, Route page)
        {
            if (!vm.IsPageHidden(page))
                tabs.Children.Add(SideTab(name, page, vm.Page == page, () => Go(page)));
        }
        bool known = vm.Selected?.ManagedId is { } id && id != Guid.Empty;
        tabs.Children.Add(SectionLabel(known ? "MMC / Prism" : "实例检查", true));
        AddTab("概览", Route.Overview);
        if (known)
        {
            AddTab("组件与补丁", Route.GameModify);
            if (vm.Services.Capabilities.CanEditManagedLaunch) AddTab("启动偏好", Route.GameJava);
            AddTab("整合包更新", Route.PackUpdate);
            AddTab("环境还原点", Route.Backups);
        }
        AddTab("诊断与修复", Route.GameOptions);
        tabs.Children.Add(SectionLabel("实例"));
        AddTab("选择实例", Route.Instances);
    }

    private void ManagedPage(Instance game)
    {
        var token = Token;
        var route = vm.Page;
        var unchanged = vm.CaptureSelection();
        var host = Stack();
        host.Spacing = 14;
        Add(host);
        bool IsCurrent() => !token.IsCancellationRequested && vm.Page == route &&
            ReferenceEquals(vm.Selected, game) && unchanged();
        _ = LoadInto(host, async () =>
        {
            ManagedView view;
            try { view = await Task.Run(() => ManagedInstances.Read(game, token), token); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                view = new(game, ManagedStatus.Unavailable, e.Message);
            }
            if (!IsCurrent()) return [];
            var name = view.Details == null ? "实例检查" : route switch
            {
                Route.GameModify => "组件与补丁",
                Route.GameJava => "启动偏好",
                Route.Backups => "环境还原点",
                Route.GameOptions => "诊断与修复",
                _ => "MMC / Prism"
            };
            var emblem = new Image { Source = Asset(view.Details == null ? "RedstoneBlock" : "CommandBlock"), Width = 38, Height = 38 };
            bool editable = vm.Services.Capabilities.CanEditManagedLaunch && view.Details is { HasGameDirectory: true };
            var header = Card(Pair(Leading(emblem,
                Lines(2, SingleLine(game.Id, 17, true), Hint(editable ? name : name + "  ·  只读"))),
                Symbol(ReloadIcon, "重新检查状态", Pages.Layout.Refresh)));
            InformationRise(header, 0);
            if (view.Details is not { } info) return [header, ManagedNotice(view)];

            if (route == Route.GameJava && editable)
            {
                var prefs = await Task.Run(() => ManagedInstances.Preferences(view, token), token);
                if (!IsCurrent()) return [];
                return [header, ManagedPreferences(view, prefs, IsCurrent, token)];
            }

            if (route is Route.GameModify or Route.Backups)
            {
                bool history = route == Route.Backups;
                var destination = Stack();
                _ = LoadInto(destination, async () =>
                {
                    if (!IsCurrent()) return [];
                    try
                    {
                        if (history)
                        {
                            var points = await Task.Run(() => ManagedInstances.HistoryAsync(view, token), token);
                            if (!IsCurrent()) return [];
                            return [ManagedHistory(points, editable ? view : null, IsCurrent, token)];
                        }
                        if (editable)
                        {
                            var editor = await Task.Run(() => ManagedInstances.OpenEditorAsync(view, token), token);
                            if (!IsCurrent()) return [];
                            return [ManagedEditor(view, editor, IsCurrent, token)];
                        }
                        var components = await Task.Run(() => ManagedInstances.ComponentsAsync(view, token), token);
                        if (!IsCurrent()) return [];
                        return [ManagedComponents(components, token)];
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                    {
                        if (!IsCurrent()) return [];
                        var title = history ? "无法核对还原点" : "无法核对组件来源";
                        return [Card(Caption(title, "请确认实例未被替换，且保留的文件完整、可读取。"),
                            Disclosure("查看检查结果", () => Hint(e.Message)), Nav("诊断与修复", Route.GameOptions))];
                    }
                }, token, Card(Pages.Logs.LogBusy(history ? "正在核对还原点索引…" : "正在从本地保留的来源解析组件…")));
                var version = string.Join(" · ", info.Loaders.Prepend("Minecraft " + info.Minecraft));
                return [header, Card(Caption(version, history
                    ? "环境还原点不包含个人存档。还原前会再次核对备份文件。"
                    : editable ? "选择一个已有组件并预览实际差异。Java 使用实例启动偏好，自动依赖由组件声明解析。"
                    : "这里显示作者声明和个人覆盖合并后的组件。若保留的来源不完整，请到「诊断与修复」查看处理方法。")),
                    destination];
            }
            if (route == Route.GameOptions)
                return [header, ManagedNotice(view), ManagedIdentity(info)];

            async Task Browse(MmcPathRole role)
            {
                if (!IsCurrent()) return;
                var path = await Task.Run(() => ManagedInstances.ExistingDirectory(view, role, token), token);
                if (IsCurrent()) vm.Services.Files.OpenFolder(path);
            }
            var folders = new WrapPanel();
            var openInstance = AsyncBtn("打开实例目录", () => Browse(MmcPathRole.Instance));
            openInstance.Margin = new Thickness(0, 0, 8, 4);
            folders.Children.Add(openInstance);
            if (info.HasGameDirectory) folders.Children.Add(AsyncBtn("打开游戏目录", () => Browse(MmcPathRole.Game)));
            string layout = info.GameLeaf + (info.HasGameDirectory ? "" : "（当前不存在）");
            var details = Lines(9,
                Pair(Caption("Minecraft " + info.Minecraft, string.Join(" · ", info.Loaders)), Chip(info.Profile, 12, true)),
                Divider(), ManagedFact("原始整合包", info.PackageName), ManagedFact("游戏目录", layout));
            if (info.HasInactiveTree) details.Children.Add(Hint("此实例包含两份游戏目录。当前使用管理记录指定的 " + info.GameLeaf + "。"));
            if (info.Platform != null) details.Children.Add(ManagedFact("来源记录", info.Platform));
            if (info.PublishedRuntime != null) details.Children.Add(ManagedFact("发布时的运行环境", info.PublishedRuntime));
            details.Children.Add(folders);
            var summary = Card(details);
            InformationRise(summary, 60);
            return [header, summary, ManagedIdentity(info),
                Card(Caption("受管实例", game.Problem ?? "按已发布的组件、Java 和游戏目录启动。包内命令仅在支持的平台经单独确认后执行。"),
                    game.ManagedSelection == null ? Hint("尚未确认可用的运行环境。") : AsyncBtn("启动游戏", () => vm.StartAsync()),
                    editable ? Row(Nav("启动偏好", Route.GameJava), Nav("诊断与修复", Route.GameOptions)) : Nav("诊断与修复", Route.GameOptions))];
        }, token, Card(Pages.Logs.LogBusy("正在检查实例管理记录…")));
    }

    private static Grid ManagedFact(string key, string value)
    {
        var label = Hint(key);
        label.Width = 115;
        return Leading(label, Text(value));
    }

    private Control ManagedIdentity(ManagedDetails details)
    {
        return Card(Pair(Text("管理记录", 15, true), Chip($"第 {details.Generation} 代", 12)),
            Pair(SingleLine(details.Id.ToString("D"), 13),
                AsyncBtn("复制实例 ID", () => Copy(details.Id.ToString("D")))),
            Hint($"{details.Overrides} 项个人覆盖  ·  {details.Locks} 个已锁定文件"),
            Disclosure("主定义 SHA-256", () => Stack(Text(details.PrimarySha256, 12),
                AsyncBtn("复制校验值", () => Copy(details.PrimarySha256)))));
    }

    private Control ManagedNotice(ManagedView view)
    {
        var (title, instruction) = view.Status switch
        {
            ManagedStatus.Consistent => ("管理记录一致", "可以按已发布的组件定义检查和补全运行文件，不会自动切换 Java 或整合包版本。"),
            ManagedStatus.Pending => ("有尚未完成的事务", "请等待导入、更新或移动完成。若导入意外中断，可到整合包页面选择「恢复 MMC 导入」。请勿删除管理目录。"),
            ManagedStatus.Unsupported => ("管理格式暂不支持", "请使用写入此实例的启动器或兼容的新版本。请勿删除管理目录。"),
            ManagedStatus.MissingProjection => ("缺少兼容版本 JSON", "主定义与安装清单中的身份一致。可以从已保存的定义重建兼容文件。"),
            ManagedStatus.ChangedProjection => ("兼容版本 JSON 已修改", "可以先核对内容，保留当前文件副本后从原组件定义重建。"),
            ManagedStatus.NeedsRepair => ("管理记录需要检查", "请保留实例目录和原始整合包，检查存储设备和访问权限。证据不完整时无法自动修复。"),
            ManagedStatus.Replaced => ("实例身份已变化", "请刷新实例列表，核对目录和实例名称后重新选择。此页面不会接管新的实例。"),
            _ => ("暂时无法使用此实例", "请检查版本文件和目录访问权限。若这是由其他启动器创建的实例，请先用原启动器检查配置和组件，再重新扫描。")
        };
        var panel = Lines(10, Text(title, 16, true), Text(instruction));
        if (view.Diagnostic is { Length: > 0 } diagnostic)
            panel.Children.Add(Disclosure("查看检查结果", () => Hint(diagnostic.Length > 1600 ? diagnostic[..1600] + "…" : diagnostic)));
        if (view.Status is ManagedStatus.Consistent or ManagedStatus.MissingProjection or ManagedStatus.ChangedProjection)
            panel.Children.Add(AsyncBtn("检查并修复运行文件", () => ReviewRepair(view)));
        panel.Children.Add(AsyncBtn("重新扫描实例列表", async () =>
        {
            Go(Route.Instances);
            await vm.RefreshAsync();
        }));
        return Card(panel);
    }

    private Control ManagedComponents(IReadOnlyList<ManagedComponent> items, CancellationToken token,
        Action<ManagedComponent>? edit = null)
    {
        if (items.Count == 0) return Card(Hint("没有解析到可显示的组件。"));
        var query = Edit("搜索组件 ID、版本或来源");
        var count = Hint("");
        var rows = new ViewportList<ManagedComponent>(ComponentRow, 10);
        var empty = Card(Hint("没有匹配的组件。"));
        var scroll = viewer;
        void Filter()
        {
            var term = query.Text?.Trim() ?? "";
            var matches = items.Where(item => $"{item.Uid} {item.Version} {item.Source}".Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            rows.ItemsSource = matches;
            empty.IsVisible = matches.Length == 0;
            count.Text = $"{matches.Length} / {items.Count}";
            scroll.Offset = default;
        }
        findVersion = () => { query.Focus(); query.SelectAll(); };
        InputChanges.Coalesce(query, token, Filter);
        Filter();
        return Stack(Card(Pair(query, count)), rows, empty);

        Control ComponentRow(ManagedComponent item)
        {
            var meta = item.Source + (item.Automatic ? " · 自动添加" : "") + (item.Overridden ? " · 个人覆盖" : "");
            var details = Disclosure(meta, () =>
                {
                    var facts = Stack();
                    if (item.AuthorVersion != null) facts.Children.Add(ManagedFact("原始版本", item.AuthorVersion));
                    if (item.Requires.Length > 0) facts.Children.Add(ManagedFact("依赖", item.Requires));
                    if (item.Conflicts.Length > 0) facts.Children.Add(ManagedFact("冲突", item.Conflicts));
                    facts.Children.Add(ManagedFact("补丁 SHA-256", item.PatchSha256));
                    return facts;
                });
            return Card(Pair(Caption(item.Uid, item.Version ?? "未指定版本"), Chip(item.Enabled ? "已启用" : "已禁用", 12, item.Enabled)),
                edit != null && item.Declared ? Pair(details, Btn("修改此组件", () => edit(item))) : details);
        }
    }

    private Control ManagedHistory(IReadOnlyList<ManagedHistoryItem> items, ManagedView? view, Func<bool> current,
        CancellationToken token)
    {
        if (items.Count == 0) return Card(Hint("此实例还没有环境还原点。"));
        var rows = new ViewportList<ManagedHistoryItem>(point =>
        {
            var label = string.IsNullOrWhiteSpace(point.Label) ? "未命名还原点" : point.Label;
            var scope = point.FullCoverage ? "完整安全环境" : point.ExtraPaths > 0 ? "扩展环境" : "基本环境";
            var commands = Row(AsyncBtn("复制还原点 ID", () => Copy(point.Id.ToString("D"))));
            if (view != null && !PackGuard.Locked(PackFeature.Restore))
                commands.Children.Add(AsyncBtn("还原环境", async () =>
                {
                    if (!current()) return;
                    RequireIdle();
                    var prompt = Stack(Text(LauncherText.Format("将「{0}」还原至「{1}」 · {2}", view.Owner.Id, label, LauncherText.Get(scope))),
                        Hint("将替换还原点覆盖的组件、补丁及环境文件。当前环境会先保存为新还原点，个人存档保持不变。"),
                        ManagedFact("还原点 ID", point.Id.ToString("D")), ManagedFact("清单 SHA-256", point.ManifestSha256));
                    if (!await Pages.Downloads.ResourceDialog("还原环境", prompt, "确认还原", token) || !current()) return;
                    await ManagedJob(view, "还原 MMC 环境", (_, ct) => ManagedInstances.RestoreAsync(view, point, ct),
                        current, InstanceOperation.Restore);
                }));
            return Card(Pair(Caption(label, point.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm")), Chip(scope)),
                Hint($"第 {point.Generation} 代  ·  {point.Files:N0} 个文件  ·  {point.Bytes / 1048576d:N2} MiB"), commands);
        }, 10) { ItemsSource = items };
        return Stack(Text($"环境还原点（{items.Count}）", 15, true), rows);
    }

    private async Task ManagedJob(ManagedView view, string title, Func<IProgress<Transfer>, CancellationToken, Task> work,
        Func<bool> current, InstanceOperation operation = InstanceOperation.Update)
    {
        if (!current()) return;
        RequireIdle();
        await vm.Job(LauncherText.Get(title) + " · " + view.Owner.Id, work, async () =>
        {
            if (vm.Root != view.Owner.Root) return;
            await vm.RefreshAsync();
            if (current()) vm.Redraw();
        }, retryable: false, access: ManagedInstances.WriteAccess(view, operation));
    }
}
