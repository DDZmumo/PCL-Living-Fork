// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private void PackUpdatePage(Instance game)
    {
        var page = Token;
        var unchanged = vm.CaptureSelection();
        bool Selected() => unchanged() && ReferenceEquals(vm.Selected, game);
        void CheckTarget()
        {
            if (!Selected()) throw new IOException("实例已更改，请重新进入实例设置。");
        }
        var name = Text("整合包", 16, true);
        var version = Text("正在读取…", 26, true);
        var platform = Hint("");
        platform.FontSize = 13;
        var caption = Stack(name, version, platform);
        version.Margin = new(0, 3, 0, 5);
        caption.Spacing = 0;
        var actions = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
        var notice = Text("选择新版本后，可以预览文件变更并检查模组兼容性。");
        var query = Edit("搜索版本名称或 Minecraft 版本");
        var channels = new WrapPanel { Margin = new Thickness(3, 0, 3, 4) };
        var status = Hint("正在读取…");
        status.FontSize = 13;
        status.Margin = new(5, 0, 5, 10);
        var list = Stack();
        list.Spacing = 0;
        // WPF's GlassPageLayout lifts top-level titles out of their cards after loading.
        static StackPanel PackCard(string title, params Control[] controls)
        {
            var card = new GlassPanel { Child = Lines(0, controls), CornerRadius = new(10), Padding = new(16, 14) };
            return Lines(10, Badge(title), card);
        }
        var versionCard = PackCard("版本列表", channels, status, list);
        var waiting = Stack();
        waiting.IsVisible = false;
        var online = Btn("检查更新", vm.Redraw, true);
        DesktopPackUpdate? state = null;
        CatalogFile[] releases = [];
        bool managed = game.ManagedId != null;
        var previous = Edit("可选，选择当前版本原始整合包以核对作者文件");
        previous.IsReadOnly = true;
        var original = Pair(previous, Row(AsyncBtn("选择原始包", async () =>
        {
            if (await Pick("选择当前版本原始整合包", "*.mrpack", "*.zip") is { } path) previous.Text = path;
        }), Symbol("M4,4 L20,20 M4,20 L20,4", "清除原始包", () => previous.Text = "")));
        original.IsVisible = false;
        original.Margin = new(0, 10, 0, 0);
        var local = AsyncBtn("从文件更新", async () =>
        {
            CheckTarget();
            var file = managed ? await Pick("选择新版 MMC / Prism 整合包", "*.zip") :
                await Pick("选择新版 CurseForge 或 Modrinth 整合包", "*.mrpack", "*.zip");
            if (file != null)
                await Review(file, null);
        });
        var backups = Btn(managed ? "环境记录" : "更新备份", () =>
        {
            CheckTarget();
            if (managed) { Go(Route.Backups); return; }
            var folder = LibraryFiles.Child(game.Folder, "PCL/PackUpdateBackups");
            if (Directory.Exists(folder)) vm.Services.Files.OpenFolder(folder);
            else vm.Notify("此实例暂无整合包更新备份。");
        });
        local.Bind(Button.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        foreach (var command in new[] { online, local, backups })
        {
            command.MinWidth = 88;
            command.Height = 34;
            command.FontSize = 13.5;
            command.Padding = new(14, 0);
            command.Margin = new Thickness(0, 4, 15, 4);
            command.IsEnabled = false;
            actions.Children.Add(command);
        }
        if (managed)
        {
            var origin = AsyncBtn("核实平台来源", async () =>
            {
                if (state != null) await AttachManagedOrigin(state, Selected, page);
            });
            origin.IsEnabled = !PackGuard.Locked(PackFeature.OnlineUpdate);
            origin.Margin = new Thickness(0, 4, 15, 4);
            actions.Children.Add(origin);
        }
        body.Margin = new(0, 12, 0, 10);
        body.Spacing = 22;
        var noticeBand = Surface(notice, "Picked", 10, false);
        noticeBand.Padding = new(14, 10, 12, 10);
        var hintCard = new GlassPanel { CornerRadius = new(10), Child = noticeBand };
        void Notice(string message, bool warning)
        {
            notice.Text = LauncherText.Get(message);
            notice.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(warning ? "WarningInk" : "Ink"));
        }
        var bar = SearchBar(query, () => Task.CompletedTask, live: true);
        body.Children.AddRange([PackCard("整合包更新", Leading(InstanceIcon(game, 72, page), caption, 20), actions, original),
            hintCard, waiting, PackCard("搜索版本", bar), versionCard]);
        findVersion = () => { query.BringIntoView(); query.Focus(); query.SelectAll(); };
        escapeAction = () =>
        {
            if (string.IsNullOrEmpty(query.Text)) return false;
            query.Clear();
            return true;
        };
        var buttons = new List<Button>();
        int channel = 0;
        string[] labels = ["正式版", "测试版", "早期测试版", "全部"];
        string[] kinds = ["Release", "Beta", "Alpha", ""];
        string? error = null;
        bool reading = true;
        for (int i = 0; i < labels.Length; i++)
        {
            var index = i;
            var button = Btn(labels[index], () =>
            {
                if (channel == index) return;
                channel = index;
                Render();
                if (Data.Motion && Data.VisualMode != 2)
                {
                    var pose = new Pose(list);
                    var reveal = new Motion(list, 0, .24, .95, t => pose.Apply(t, (1 - t) * 7));
                    reveal.To(0, true);
                    reveal.To(1);
                }
            });
            button.Classes.Clear();
            button.Classes.Add("segment");
            button.Padding = new(12, 8);
            button.Margin = new(2, 0, 2, 6);
            button.Height = 38;
            button.CornerRadius = new(10);
            button.FontSize = 14;
            channels.Children.Add(button);
            buttons.Add(button);
        }
        InputChanges.Coalesce(query, page, Render);
        static Border VersionBadge(string title, bool current = false)
        {
            var label = SingleLine(title, 11, true);
            var badge = Surface(label, current ? "Picked" : "Field", 5, false);
            badge.Padding = new(7, 2);
            badge.Margin = new(0, 0, 6, 0);
            return badge;
        }
        void VersionRow(Button row, string title, string detail, bool current, string? type, bool downloadOnly = false)
        {
            var badges = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            if (current) badges.Children.Add(VersionBadge("当前版本", true));
            if (type != null) badges.Children.Add(VersionBadge(type));
            if (downloadOnly) badges.Children.Add(VersionBadge("另存为"));
            row.Classes.Clear();
            row.Classes.Add("row");
            row.Content = Leading(InstanceIcon(game, 34, page), Lines(0, Text(title, 14, true), Hint(detail), badges));
            row.MinHeight = 58;
            row.Margin = new(0, 0, 0, 3);
            row.Padding = new(8, 6);
            row.CornerRadius = new(6);
            row.IsHitTestVisible = row.Focusable = !current;
            if (!current) ToolTip.SetTip(row, detail);
            Avalonia.Automation.AutomationProperties.SetName(row, title);
            Avalonia.Automation.AutomationProperties.SetHelpText(row, detail);
            list.Children.Add(row);
        }
        void Render()
        {
            if (page.IsCancellationRequested) return;
            string filter = query.Text?.Trim() ?? "";
            bool Matches(string value) => value.Contains(filter, StringComparison.OrdinalIgnoreCase);
            var filtered = releases.Where(f => Matches(f.Title + " " + f.Version + " " + string.Join(" ", f.GameVersions))).ToArray();
            bool localOnly = state is { Version.Length: > 0 } && !releases.Any(state.IsCurrent);
            bool showLocal = localOnly && Matches(state!.Version + " " + state.Minecraft);
            for (int i = 0; i < labels.Length; i++)
            {
                int count = i == 3 ? filtered.Length + (showLocal ? 1 : 0) : filtered.Count(f => f.Channel == kinds[i]);
                buttons[i].Content = $"{LauncherText.Get(labels[i])}（{count}）";
                buttons[i].Classes.Set("activeSegment", i == channel);
            }
            list.Children.Clear();
            var rows = filtered.Where(f => channel == 3 || f.Channel == kinds[channel]).OrderByDescending(f => f.Published).ToArray();
            int offset = 0;
            var more = new Button { Content = LauncherText.Get("显示更多"), Classes = { "slim" } };
            more.Click += (_, _) => Append();
            void Append()
            {
                list.Children.Remove(more);
                foreach (var file in rows.Skip(offset).Take(40))
                {
                    bool current = state!.IsCurrent(file);
                    string games = string.Join("、", file.GameVersions);
                    var row = AsyncBtn(file.Title, async () =>
                    {
                        if (current) return;
                        if (!managed && !state.IsCurseForge && !ProjectCompatibility.SupportsPack(file)) { await Pages.Downloads.SaveProjectFile(file); return; }
                        await Review(null, file);
                    });
                    var detail = current ? "当前已安装版本" : $"{file.Published:yyyy-MM-dd} · Minecraft {games}";
                    int kind = Array.IndexOf(kinds, file.Channel);
                    VersionRow(row, file.Title, detail, current, kind is >= 0 and < 3 ? labels[kind] : "发布类型未知",
                        !current && !managed && !state.IsCurseForge && !ProjectCompatibility.SupportsPack(file));
                    offset++;
                }
                if (offset < rows.Length) list.Children.Add(more);
                else if (channel == 3 && showLocal)
                    VersionRow(new Button(), state!.Version!, managed ? "MMC 原整合包记录 · 发布类型未记录" :
                        "本地整合包记录 · 发布类型未记录", true, null);
            }
            Append();
            string scope = channel == 3 ? "全部版本" : labels[channel];
            status.Text = reading ? "正在读取发布平台的版本列表…" : error != null ? "读取失败：" + error :
                (state?.Online == true ? $"已获取 {releases.Length} 个版本，{scope}显示 {rows.Length + (channel == 3 && showLocal ? 1 : 0)} 个。点击版本查看并选择更新。" :
                    managed ? "此处仅显示已核实的本地 MMC 记录。" : "没有可用的在线来源记录，可从文件预览。");
            if (!reading && localOnly && channel != 3) status.Text += " 当前版本仅有本地记录，可在“全部”中查看。";
            if (!reading && error == null && list.Children.Count == 0)
            {
                var empty = Hint(filter.Length > 0 ? $"没有找到符合搜索条件的{(channel == 3 ? "版本" : scope)}。" :
                    $"暂无{(channel == 3 ? "可显示的版本" : scope)}。");
                empty.FontSize = 13;
                empty.Margin = new(5, 4, 5, 0);
                list.Children.Add(empty);
            }
        }
        void ShowRecovery(PackUpdateInterruptedException error)
        {
            if (page.IsCancellationRequested || !Selected()) return;
            state = null;
            local.IsEnabled = online.IsEnabled = false;
            original.IsVisible = versionCard.IsVisible = false;
            backups.IsEnabled = true;
            version.Text = "需要恢复上次修改";
            Notice(error.Message, true);
            actions.Children.Add(Btn("前往恢复", () =>
            {
                CheckTarget();
                Go(Route.Backups);
            }, true));
        }
        async Task Review(string? file, CatalogFile? release)
        {
            if (state == null || waiting.Children.Count != 0) return;
            CheckTarget();
            RequireIdle();
            if (!managed && file != null &&
                !await vm.Confirm("核对本地整合包", "只有清单包含 CurseForge 文件引用时，才会把文件编号发送给 CurseForge 以核实项目、文件名和校验值。不会上传本地文件。")) return;
            if (release != null && !await vm.Confirm("更新整合包",
                $"{release.Title}\n将下载并核对当前与所选平台版本，必要时下载新版文件以检查模组组合。确认之前不会修改原实例。")) return;
            page.ThrowIfCancellationRequested();
            using var work = CancellationTokenSource.CreateLinkedTokenSource(page);
            var info = Text("正在读取整合包…");
            var progress = new Progress<Transfer>(value => info.Text = value.Label);
            waiting.Children.Add(Card(Pair(info, Btn("取消", work.Cancel)), new ProgressBar { Height = 3, IsIndeterminate = true }));
            waiting.IsVisible = true;
            actions.IsEnabled = versionCard.IsEnabled = false;
            try
            {
                if (managed)
                {
                    var localJava = vm.Runtimes.ToArray();
                    int workers = Data.Parallelism;
                    if (file != null)
                    {
                        var report = await Task.Run(() => state.InspectManagedZip(file, work.Token), work.Token);
                        if (report.Original) { vm.Notify("与原始 ZIP 一致，无需更新。可在诊断与修复中检查缺失文件。"); return; }
                        if (!await vm.Confirm("预览本地 MMC 更新", $"将读取 {Path.GetFileName(file)}，核对 {report.Files.Length} 个文件并下载缺少的运行库。请确认来源可信。\n采用本地 ZIP 后，原平台来源需要重新核实。")) return;
                    }
                    CheckTarget();
                    await using var update = await Task.Run(() => state.PrepareManaged(file, release,
                        localJava, workers, progress, work.Token), work.Token);
                    work.Token.ThrowIfCancellationRequested();
                    CheckTarget();
                    await DecideManagedUpdate(state.Managed, update, Selected, work.Token);
                    return;
                }
                await using var preview = await DesktopPackPreview.Prepare(state, file, release,
                    string.IsNullOrWhiteSpace(previous.Text) ? null : previous.Text, progress, work.Token);
                work.Token.ThrowIfCancellationRequested();
                CheckTarget();
                waiting.Children.Clear();
                waiting.Children.Add(Card(Pair(Hint("确认后可在任务管理中查看进度或取消。"), Nav("任务管理", Route.Tasks))));
                await PackUpdateDecision(preview, game, CheckTarget, work.Token);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (PackUpdateInterruptedException)
            {
                if (!work.IsCancellationRequested && Selected()) vm.Redraw();
            }
            finally
            {
                waiting.Children.Clear();
                waiting.IsVisible = false;
                actions.IsEnabled = versionCard.IsEnabled = true;
            }
        }
        async Task Read()
        {
            try
            {
                state = await Task.Run(() => new DesktopPackUpdate(game, page), page);
                if (page.IsCancellationRequested || !Selected()) return;
                name.Text = string.IsNullOrWhiteSpace(state.Name) || state.Name == state.Version ? game.Id : state.Name;
                version.Text = state.Version ?? "未记录整合包版本";
                platform.Text = $"{state.Platform ?? (managed ? "MMC / Prism 本地整合包" : "本地整合包")} · Minecraft {state.Minecraft}";
                local.IsEnabled = !PackGuard.Locked(PackFeature.LocalUpdate);
                original.IsVisible = !managed && !state.HasBaseline && local.IsEnabled;
                backups.IsEnabled = true;
                Notice(managed ? "可从新版 ZIP 预览更新。用原始 ZIP 核实 Modrinth 或 CurseForge 项目后，可检查同一项目的在线版本。" :
                    state.IsCurseForge ? "通过 CurseForge 官方接口核实两个版本及引用文件。需要 PCL_CURSEFORGE_API_KEY。游戏或加载器变化时，需安装为新实例。" :
                    !state.HasBaseline ? "尚未找到完整的整合包记录。从文件更新时，可选择正确的原始整合包补全记录。" :
                    "以整合包新版为准，保留兼容的个人修改。确认更新前可查看全部文件变更。", managed || !state.HasBaseline);
                if (state.Online) releases = await Task.Run(() => state.Versions(page), page);
                else if (state.Platform != null && !managed) error = "此平台来源暂不可用于在线更新，请从文件预览。";
            }
            catch (OperationCanceledException) when (page.IsCancellationRequested) { }
            catch (PackUpdateInterruptedException e) { ShowRecovery(e); }
            catch (Exception e)
            {
                if (state == null) { version.Text = "记录读取失败"; Notice(e.Message, true); }
                error = e.Message;
                backups.IsEnabled = true;
            }
            finally
            {
                reading = false;
                online.IsEnabled = state?.Online == true;
                Render();
            }
        }
        Render();
        _ = Read();
    }

    private async Task PackUpdateDecision(DesktopPackPreview preview, Instance game, Action check, CancellationToken token)
    {
        var summary = string.Join(" · ", preview.Differences.GroupBy(item => item.Action).Select(g => $"{g.Key} {g.Count()}"));
        var content = Stack(Text(preview.Title, 15, true), Hint(preview.Status),
            Text(summary.Length == 0 ? "未发现文件变更。" : summary));
        var name = Edit("新实例名称", game.Id + "-新版");
        bool install = !preview.CanApply && preview.CanInstall && !PackGuard.Locked(PackFeature.Create) && !PackGuard.Locked(PackFeature.Import);
        if (install)
        {
            content.Children.Add(Hint("将安装到新的独立实例，原实例和存档保持不变。新版不会自动继承个人数据。"));
            content.Children.Add(name);
        }
        if (preview.CanApply) content.Children.Add(Hint($"目标实例 · {game.Folder}\n只应用列出的变更。存档、截图和个人数据不会被替换。"));
        if (install || preview.CanApply) content.Children.Add(Hint("整合包中的 Mod 可执行代码，请确认你信任该项目和文件来源。"));
        var files = Stack();
        var more = new Button { Content = LauncherText.Get("显示更多"), Classes = { "slim" } };
        int offset = 0;
        void Append()
        {
            files.Children.Remove(more);
            foreach (var item in preview.Differences.Skip(offset).Take(60))
            {
                files.Children.Add(Leading(Chip(item.Action), Lines(2, Text(item.Path, 13, true), Hint(item.Detail))));
                offset++;
            }
            if (offset < preview.Differences.Count) files.Children.Add(more);
        }
        more.Click += (_, _) => Append();
        Append();
        content.Children.Add(files);
        var confirm = preview.CanApply ? "确认更新" : install ? "安装为新实例" : "关闭";
        if (!await Pages.Downloads.ResourceDialog("预览文件变更", content, confirm, token) || !preview.CanApply && !install) return;
        check();
        RequireIdle();
        if (install)
        {
            var target = LibraryFiles.Leaf(name.Text?.Trim() ?? "");
            _ = Downloads.NewTarget(game.Root, target);
            int workers = Data.Parallelism;
            await vm.Job("安装整合包 " + target, (progress, ct) =>
            {
                check();
                return preview.InstallNew(target, workers, progress, ct);
            }, vm.AfterInstall(game.Root, target), retryable: false, access: JobAccess.Install(game.Root, target));
        }
        else
            await vm.Job("更新整合包 " + game.Id, (progress, ct) =>
            {
                preview.Apply(progress, ct, check);
                return Task.CompletedTask;
            }, () => { if (!token.IsCancellationRequested) vm.Redraw(); return Task.CompletedTask; },
                retryable: false, access: JobAccess.Update(game));
    }
}
