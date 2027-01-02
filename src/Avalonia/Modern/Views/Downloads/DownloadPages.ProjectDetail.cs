// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.InstancePages;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    // Keep only the compatibility data after closing details. A project's range
    // alone cannot establish that it has a file for a given version/loader pair.
    private readonly Dictionary<string, (string[] Versions, string[] Loaders)[]> projectVersions = new();

    // F5 rebuilds the document. Transfer the live editor state only to the same
    // project, without putting unfinished text into WorkspaceData.
    private sealed record NoteDraft(string Text, int Caret, int Start, int End, Vector BeforeEdit);
    private Func<NoteDraft?>? captureProjectNote;

    internal void LeaveDetail() => captureProjectNote = null;

    internal void DetailPage(Action<Vector> scrollTo)
    {
        var project = vm.Detail!;
        var ct = Token;
        body.Margin = new Thickness(24, 24, 24, 10);
        body.Spacing = 16;
        var stars = ProjectSummary(project, ct, scrollTo);
        if (project.Type == "map" && !CatalogIdentity.IsCurseForge(project.Id)) return;
        bool pack = project.Type == "modpack", mod = project.Type == "mod";
        var game = vm.Selected;
        var root = vm.Root;
        var filters = vm.DetailOrigin == Route.Favorites ? favoriteFilter : queries.GetValueOrDefault(vm.DetailOrigin);
        var packName = Edit("新实例名称", project.Title);
        var target = Stack();
        ComboBox? worlds = null;
        if (pack)
        {
            target.Children.Add(Caption("安装到新的独立实例", root));
            target.Children.Add(packName);
            target.Children.Add(Hint(CatalogIdentity.IsCurseForge(project.Id) ?
                "安装前向 CurseForge 核对项目、文件编号与校验值。仅安装必需文件和覆盖内容。" :
                "支持原版、Fabric、Forge、NeoForge 和 Quilt 的 Modrinth 整合包，其他文件可另存为。"));
        }
        else if (project.Type == "map")
            target.Children.Add(Pair(Hint("先另存为 ZIP 文件，再在存档管理中导入。"), Nav("管理存档", Route.Saves)));
        else if (game is not { HasDataDirectory: true })
            target.Children.Add(Pair(Hint("可另存为文件，或选择安装目标。"), Nav("选择实例", Route.Instances)));
        else
        {
            target.Children.Add(Pair(Caption(game.Id, $"{game.Version}  ·  {game.Loader}  ·  {(game.Isolated ? "独立目录" : "共享目录")}"),
                Nav("选择实例", Route.Instances)));
            if (mod && !game.HasLoader)
                target.Children.Add(Pair(Hint("当前实例未安装加载器，请选择兼容的实例或添加加载器。"), Btn("安装 Fabric", () =>
                {
                    if (!ReferenceEquals(game, vm.Selected)) throw new IOException("目标实例已更改，请重新选择。");
                    requestFabric = true;
                    Go(Route.GameModify);
                })));
            if (project.Type == "datapack")
            {
                var saves = DatapackWorlds(game);
                if (saves.Length == 0) target.Children.Add(Pair(Hint("当前实例没有可用存档。"), Nav("管理存档", Route.Saves)));
                else target.Children.Add(Leading(Text("安装到存档"), worlds = Combo(saves)));
            }
        }
        var include = new CheckBox { Content = LauncherText.Get("同时下载必需依赖"), IsChecked = true };
        if (mod && game is { HasDataDirectory: true, HasLoader: true })
        {
            target.Children.Add(include);
            target.Children.Add(Hint(CatalogIdentity.IsCurseForge(project.Id) ?
                "向 CurseForge 查询所选文件与前置。仅在本机比对已启用 Mod 的校验值。" :
                "安装前会向 Modrinth 查询已启用 Mod 的 SHA-512 校验值，用于检查已有版本和前置。"));
        }
        var rows = Stack();
        var destination = Card(target);
        destination.IsVisible = !pack;
        Add(destination, rows);
        var loading = ResourceStatus("正在获取版本列表", 46, false);
        _ = LoadInto(rows, async () =>
        {
            var files = await Catalog.FilesFor(project, "", "", ct);
            ct.ThrowIfCancellationRequested();
            if (projectVersions.Count >= 100) projectVersions.Remove(projectVersions.Keys.First());
            projectVersions[project.Id] = files.Select(f => (f.GameVersions, f.Loaders)).ToArray();
            if (files.Length == 0) return [ResourceStatus("此项目暂无可用文件。", 48, false, empty: true)];
            var versions = files.SelectMany(f => f.GameVersions).Distinct()
                .OrderByDescending(v => Version.TryParse(v, out var number) ? number : null).ToList();
            var loaders = files.SelectMany(f => f.Loaders).Distinct().ToList();
            var version = filters is { Version.Length: > 0 } ? filters.Version :
                !pack && game != null && versions.Contains(game.Version) ? game.Version : "";
            var loader = filters is { Loader.Length: > 0 } ? filters.Loader :
                mod && game?.HasLoader == true && files.Any(f => ProjectCompatibility.Matches(f, version, game.LoaderName)) ? game.LoaderName : "";
            if (version != "" && !versions.Contains(version)) versions.Insert(0, version);
            if (loader != "" && !loaders.Contains(loader)) loaders.Insert(0, loader);
            var mc = Combo(versions.Prepend("全部版本"), version);
            Avalonia.Automation.AutomationProperties.SetName(mc, "Minecraft 版本");
            mc.MaxDropDownHeight = 270;
            var list = Stack();
            var buttons = new WrapPanel();
            var filter = Stack(Leading(Text("Minecraft"), mc), buttons);
            buttons.IsVisible = loaders.Count > 0 && project.Type is "mod" or "modpack" or "shader";
            if (!buttons.IsVisible) loader = "";
            foreach (var value in loaders.Prepend(""))
            {
                var label = value == "" ? "全部加载器" : value;
                var button = Btn(label, () => { loader = value; Render(); });
                button.Classes.Clear();
                button.Classes.Add("segment");
                button.Padding = new Thickness(10, 0);
                button.Margin = new Thickness(0, 2, 5, 2);
                button.Tag = value;
                if (LoaderImage(value, 17) is { } mark) button.Content = Row(mark, Text(label, 13));
                buttons.Children.Add(button);
            }
            mc.SelectionChanged += (_, _) =>
            {
                version = mc.SelectedIndex > 0 ? (string)mc.SelectedItem! : "";
                Render();
            };
            CatalogFile[] displayed = [];
            stars.Click += (_, _) =>
            {
                if (ct.IsCancellationRequested || displayed.Length == 0) return;
                if (displayed.Length == 1) { Pages.Mods.ShowProjectModRelations(project, displayed[0]); return; }
                var flyout = new Flyout { FlyoutPresenterClasses = { "priority" } };
                var choices = new ViewportList<CatalogFile>(file =>
                {
                    var choice = Btn(file.Title, () =>
                    {
                        flyout.Hide();
                        if (!ct.IsCancellationRequested) Pages.Mods.ShowProjectModRelations(project, file);
                    });
                    choice.Classes.Clear();
                    choice.Classes.Add("row");
                    choice.Content = Stack(SingleLine(file.Title, 14, true), SingleLine(file.Name, 12));
                    ToolTip.SetTip(choice, file.Name);
                    return choice;
                }) { ItemsSource = displayed };
                var scroll = Scroll(choices);
                scroll.MaxHeight = 290;
                scroll.Width = Math.Clamp(deck.Bounds.Width - 120, 220, 390);
                flyout.Content = Stack(Text("选择要查看的文件", 14, true), scroll);
                flyout.ShowAt(stars);
            };
            void Render()
            {
                foreach (var button in buttons.Children.OfType<Button>())
                    button.Classes.Set("activeSegment", Equals(button.Tag, loader));
                list.Children.Clear();
                var matches = displayed = files.Where(f => ProjectCompatibility.Matches(f, version, loader)).ToArray();
                stars.IsVisible = mod && matches.Length > 0;
                bool canInstall = matches.Any(f => ProjectCompatibility.CanInstall(project, f, game, worlds?.SelectedItem as string));
                destination.IsVisible = !pack || canInstall;
                if (matches.Length == 0)
                {
                    list.Children.Add(Card(Pair(Hint("没有符合条件的版本"), Btn("重置条件", () =>
                    {
                        loader = "";
                        if (mc.SelectedIndex == 0) Render(); else mc.SelectedIndex = 0;
                    }))));
                    return;
                }
                var group = Stack();
                group.Spacing = 0;
                group.Margin = new Thickness(12, 0, 12, 10);
                var duplicates = matches.GroupBy(f => f.Title).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
                int shown = 0;
                // Build expensive row controls in pages. Filtering still examines the full version history.
                var more = new Button { Content = LauncherText.Get("显示更多"), Classes = { "slim" } };
                more.Click += (_, _) => Append();
                more.HorizontalAlignment = HorizontalAlignment.Center;
                void Append()
                {
                    group.Children.Remove(more);
                    int first = group.Children.Count;
                    foreach (var file in matches.Skip(shown).Take(30))
                    {
                        var title = duplicates.Contains(file.Title) ? Path.GetFileNameWithoutExtension(file.Name) : file.Title;
                        var installable = ProjectCompatibility.CanInstall(project, file, game, worlds?.SelectedItem as string);
                        group.Children.Add(ProjectFile(project, file, title, () =>
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!installable) return SaveProjectFile(file);
                            if (pack) return ImportPack(root, packName.Text ?? "", file.Name, file);
                            return PrepareProjects([project], game!, file, include.IsChecked == true, worlds?.SelectedItem as string, ct);
                        }, !installable));
                        shown++;
                    }
                    Cascade(group.Children.Skip(first));
                    if (shown < matches.Length)
                    {
                        more.Content = $"显示更多（{shown}/{matches.Length}）";
                        group.Children.Add(more);
                    }
                }
                Append();
                if (!canInstall)
                    list.Children.Add(Hint(pack ? "此版本的格式、游戏版本或加载器组合不支持直接安装，可以另存为。" :
                        "当前文件不适用于所选实例或缺少安装目标，点击文件可另存为。"));
                var label = string.Join(" · ", new[] { loader, version, pack ? "整合包版本" : "可用文件" }.Where(s => s.Length > 0));
                list.Children.Add(FoldSection(label, matches.Length, group, true));
            }
            Render();
            return [Card(filter), list];
        }, ct, loading, (message, retry) => ResourceStatus(message, 46, false, retry));
    }

    private static Image? LoaderImage(string name, int size)
    {
        var asset = name is "Fabric" or "Forge" or "NeoForge" or "Quilt" or "LiteLoader" or "OptiFine"
            ? ComponentIcon(name) : null;
        return asset == null ? null : new Image { Source = Asset(asset), Width = size, Height = size };
    }

    private Button ProjectSummary(Favorite project, CancellationToken ct, Action<Vector> scrollTo)
    {
        var content = Stack();
        var note = Card(content);
        var scroll = viewer;
        Vector? beforeEdit = null;
        var edit = new Button { Classes = { "slim" } };
        edit.Click += (_, _) => RenderNote(true);
        var actions = new WrapPanel();
        void Command(Button button)
        {
            button.Margin = new Thickness(0, 0, 10, 8);
            actions.Children.Add(button);
        }
        Command(project.Type == "map" && !CatalogIdentity.IsCurseForge(project.Id) ? Nav("浏览地图", Route.Map) :
            Btn("转到 " + CatalogIdentity.Source(project), () => Visit(CatalogIdentity.Website(project))));
        var stars = new Button { Content = LauncherText.Get("模组星图"), IsVisible = false, Classes = { "slim" } };
        Avalonia.Automation.AutomationProperties.SetAutomationId(stars, "Resource.ProjectStars");
        Command(stars);
        Command(AsyncBtn("复制名称", () => Copy(project.Title)));
        ToolTip.SetTip(edit, "给这个资源写一段只有自己看得到的备注，比如兼容情况或使用心得");
        Command(edit);
        var header = ProjectRow(project, ct, false, false, header: true);
        Add(Card(header, actions, ProjectFacts(project)), note);

        void SaveNote(string? text)
        {
            Data.SetProjectNote(project.Id, text);
            vm.Save();
            RenderNote(false);
        }
        void RevealEditor(TextBox field)
        {
            field.Focus();
            // Keep Save and Cancel above the bottom fade of the page scroller.
            var inset = scroll.OpacityMask == null ? 0 : scroll.Viewport.Height * .06 + 2;
            note.BringIntoView(new Rect(0, 0, note.Bounds.Width, note.Bounds.Height + inset));
        }
        void RenderNote(bool editing, NoteDraft? draft = null)
        {
            if (editing && content.Children.OfType<TextBox>().FirstOrDefault() is { } existing)
            {
                RevealEditor(existing);
                return;
            }
            if (editing) beforeEdit = draft?.BeforeEdit ?? scroll.Offset;
            else if (beforeEdit is { } offset)
            {
                beforeEdit = null;
                Dispatcher.UIThread.Post(() =>
                {
                    if (beforeEdit == null) scrollTo(offset);
                }, DispatcherPriority.Loaded);
            }
            string text = Data.NoteFor(project.Id);
            edit.Content = LauncherText.Get(text == "" ? "添加备注" : "编辑备注");
            content.Children.Clear();
            note.IsVisible = editing || text.Length > 0;
            if (!note.IsVisible) return;
            var title = Text("备注", 14, true);
            if (!editing)
            {
                var commands = Row(Btn("编辑", () => RenderNote(true)), Btn("删除", () => SaveNote(null)));
                content.Children.Add(Pair(title, commands));
                var quote = Text("“" + text + "”", 14);
                quote.LineHeight = 21;
                quote.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(quote);
                return;
            }
            var field = Edit("备注内容", draft?.Text ?? text);
            field.MaxLength = ResourceNoteStore.MaxLength;
            field.AcceptsReturn = true;
            field.ClearSelectionOnLostFocus = false;
            field.CaretIndex = draft?.Caret ?? text.Length;
            if (draft != null)
            {
                field.SelectionStart = draft.Start;
                field.SelectionEnd = draft.End;
            }
            field.TextWrapping = TextWrapping.Wrap;
            field.VerticalContentAlignment = VerticalAlignment.Top;
            field.MinHeight = 84;
            field.MaxHeight = 240;
            field.Padding = new Thickness(8, 6);
            ScrollViewer.SetVerticalScrollBarVisibility(field, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            Avalonia.Automation.AutomationProperties.SetName(field, LauncherText.Get("备注内容"));
            field.Loaded += (_, _) =>
            {
                if (ct.IsCancellationRequested || !content.Children.Contains(field)) return;
                RevealEditor(field);
            };
            content.Children.Add(title);
            content.Children.Add(field);
            content.Children.Add(Pair(Hint("备注只保存在本机，会显示在详情页和收藏列表里。"),
                Row(Btn("保存", () => SaveNote(field.Text), true), Btn("取消", () => RenderNote(false)))));
        }
        escapeAction = () =>
        {
            if (!content.Children.OfType<TextBox>().Any()) return false;
            RenderNote(false);
            return true;
        };
        var previous = captureProjectNote?.Invoke();
        captureProjectNote = () => ReferenceEquals(project, vm.Detail) && beforeEdit is { } offset &&
            content.Children.OfType<TextBox>().FirstOrDefault() is { } field
                ? new NoteDraft(field.Text ?? "", field.CaretIndex, field.SelectionStart, field.SelectionEnd, offset)
                : null;
        RenderNote(previous != null, previous);
        return stars;
    }

    private static Control ProjectFacts(Favorite project)
    {
        var facts = Stack();
        facts.Spacing = 6;
        facts.Margin = new Thickness(0, 4, 0, 14);
        if (!string.IsNullOrWhiteSpace(project.Description))
        {
            var summary = Text(project.Description.Trim(), 13);
            summary.LineHeight = 20;
            summary.Margin = new Thickness(0, 0, 0, 10);
            facts.Children.Add(summary);
        }
        void Fact(string name, Control value)
        {
            var key = Hint(name);
            key.Width = 84;
            key.VerticalAlignment = VerticalAlignment.Top;
            facts.Children.Add(Leading(key, value, 0));
        }
        if (!string.IsNullOrWhiteSpace(project.GameVersions)) Fact("支持版本", Text(project.GameVersions, 13));
        if (!string.IsNullOrWhiteSpace(project.Loaders)) Fact("加载器", Text(project.Loaders, 13));
        Fact("来源", Text(CatalogIdentity.Source(project), 13));
        if (project.Downloads > 0) Fact("下载次数", Text(project.Downloads.ToString("N0"), 13));
        if (project.Updated is { } time) Fact("更新时间", Text(time.ToLocalTime().ToString("yyyy-MM-dd"), 13));
        if (project.Tags is { Length: > 0 })
        {
            var chips = new WrapPanel();
            foreach (var tag in project.Tags.Distinct())
            {
                var chip = Chip(tag);
                chip.Margin = new Thickness(0, 0, 6, 3);
                chips.Children.Add(chip);
            }
            Fact("标签", chips);
        }
        return facts;
    }

    private Grid ProjectFile(Favorite project, CatalogFile file, string title, Func<Task> install, bool saveOnly)
    {
        var information = new List<string>();
        if (saveOnly) information.Add("另存为");
        if (file.Loaders.Length > 0) information.Add(string.Join("、", file.Loaders));
        if (file.GameVersions.Length > 0) information.Add("MC " + string.Join("、", file.GameVersions.Take(3))
            + (file.GameVersions.Length > 3 ? "…" : ""));
        var name = Path.GetFileNameWithoutExtension(file.Name);
        if (name != title) information.Add(name);
        if (file.Dependencies.Length > 0) information.Add($"{file.Dependencies.Length} 项前置");
        if (file.Downloads > 0) information.Add("下载 " + DownloadCount(file.Downloads));
        information.Add($"{file.Size / 1048576d:F2} MiB");
        var description = string.Join(" · ", information);
        var subtitle = SingleLine(description, 12);
        subtitle.Classes.Add("muted");
        var lines = Stack(SingleLine(title, 14, true), subtitle);
        lines.Spacing = 2;
        var icon = new Grid { Width = 34, Height = 34 };
        icon.Children.Add(new Image { Source = Asset(file.Channel), Width = 30, Height = 30 });
        if (file.Loaders is [var loader] && LoaderImage(loader, 16) is { } mark)
        {
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            mark.VerticalAlignment = VerticalAlignment.Bottom;
            icon.Children.Add(mark);
        }
        var open = AsyncBtn(title, install);
        open.Classes.Clear();
        open.Classes.Add("row");
        open.Height = 52;
        open.Padding = new Thickness(8, 0);
        open.Content = Leading(icon, lines);
        Avalonia.Automation.AutomationProperties.SetName(open, saveOnly ? "另存为 " + title : title);
        var date = file.Published?.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        ToolTip.SetTip(open, new TextBlock { MaxWidth = 430, TextWrapping = TextWrapping.Wrap,
            Text = title + "\n" + description + "\n" + file.Name + "\nMinecraft " + string.Join("、", file.GameVersions)
                + (date == null ? "" : "\n发布时间 " + date) });
        var save = Symbol(Filled(LegacyBaseIcons.IconButtonSave), "另存为", () => _ = Guard(() => SaveProjectFile(file)));
        save.Width = save.Height = 36;
        var actions = Row(save);
        if (project.Type == "mod")
            actions.Children.Insert(0, Symbol("M12,2 L15,9 22,9 17,14 19,22 12,18 5,22 7,14 2,9 9,9 Z",
                "星图", () => Pages.Mods.ShowProjectModRelations(project, file)));
        return WithHoverActions(open, actions);
    }

    internal async Task SaveProjectFile(CatalogFile file)
    {
        RequireIdle();
        var ct = Token;
        var target = await TopLevel.GetTopLevel(deck)!.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "另存为", SuggestedFileName = file.Name,
            DefaultExtension = Path.GetExtension(file.Name).TrimStart('.')
        });
        if (target?.TryGetLocalPath() is not { } path || ct.IsCancellationRequested) return;
        await vm.Job("保存 " + file.Name, (_, token) =>
            Downloads.GetAsync(file.Download(path), token));
    }
}
