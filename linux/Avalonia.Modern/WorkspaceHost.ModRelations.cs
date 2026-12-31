// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void ShowLocalModRelations(Instance game, string path)
    {
        string java = Data.For(game).Java;
        var runtime = string.IsNullOrWhiteSpace(java) ? vm.SelectedJava : vm.Runtimes.FirstOrDefault(r => r.Path == java);
        _ = Guard(() => OpenModRelations(Path.GetFileName(path), token => ModRelations.ForLocal(game, path, token, runtime)));
    }

    private void ShowProjectModRelations(Favorite project, CatalogFile file)
    {
        var known = cached.Values.SelectMany(entry => entry.Results.Hits).Concat(Data.Favorites).ToArray();
        _ = Guard(() => OpenModRelations(file.Name, _ => ModRelations.ForProject(project, file, known)));
    }

    private async Task OpenModRelations(string name, Func<CancellationToken, ModRelations> load)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var token = lifetime.Token;
        token.ThrowIfCancellationRequested();
        var dialog = new Window
        {
            Title = LauncherText.Get("模组依赖关系"), FontFamily = owner.FontFamily, Foreground = owner.Foreground,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, MinWidth = 580, MinHeight = 390,
            Width = Math.Clamp(owner.Bounds.Width - 36, 680, 1030), Height = Math.Clamp(owner.Bounds.Height - 42, 450, 740)
        };
        dialog.Bind(Window.BackgroundProperty, new DynamicResourceExtension("Sheet"));
        var tabs = new WrapPanel();
        var content = new Border { Child = Text("正在分析模组依赖…") };
        var heading = SingleLine(name, 17, true);
        ToolTip.SetTip(heading, name);
        var exit = Btn("关闭", () => dialog.Close());
        var emblem = Surface(Glyph(Filled(LegacyBaseIcons.IconButtonList)), "Picked", 9, false);
        emblem.Padding = new Thickness(9, 8, 5, 8);
        var header = Pair(Leading(emblem, heading, 9), exit);
        Grid.SetRow(tabs, 1);
        Grid.SetRow(content, 2);
        var layout = new Grid
        {
            Margin = new Thickness(18, 10, 18, 16), RowDefinitions = new("Auto,Auto,*"), RowSpacing = 10,
            Children = { header, tabs, content }
        };
        dialog.Content = layout;
        var entry = new Pose(layout);
        if (ResourceMotion)
        {
            entry.Apply(0, 12, .975);
            dialog.Opened += (_, _) => new Motion(layout, 0, .29, .9,
                progress => entry.Apply(progress, 12 * (1 - progress), .975 + .025 * progress)).To(1, !ResourceMotion);
        }
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        dialog.Closed += (_, _) => lifetime.Cancel();
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close();
        }));
        var closed = dialog.ShowDialog<bool>(owner);
        try
        {
            var data = await Task.Run(() => load(token), token);
            token.ThrowIfCancellationRequested();
            if (data.Local) LocalRelationTabs(data, tabs, content, token);
            else
            {
                tabs.Children.Add(Hint("Modrinth · 仅显示此文件声明的必需依赖及指定版本。"));
                content.Child = ModStarMap(data, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) content.Child = Scroll(Text(ex.GetBaseException().Message));
        }
        await closed;
    }

    private void LocalRelationTabs(ModRelations data, WrapPanel tabs, Border content, CancellationToken token)
    {
        Control? stars = null;
        IReadOnlyList<ModCandidateGroup>? groups = null;
        string? details = null;
        int revision = 0;
        int active = -1;
        var pose = new Pose(content);
        int direction = 1;
        var show = new Motion(content, 0, .28, .94, value =>
        {
            pose.Apply(value, 0, .99 + .01 * value);
            pose.Offset.X = direction * 12 * (1 - value);
        });
        void Present(Control next)
        {
            content.Child = next;
            if (!ResourceMotion) { show.To(1, true); return; }
            show.To(0, true);
            show.To(1);
        }
        string[] labels = ["依赖关系", "模组星图", "候选版本", "文字详情"];
        void Select(int index, string? id = null)
        {
            if (token.IsCancellationRequested || active == index && id == null) return;
            direction = index > active ? 1 : -1;
            active = index;
            int version = ++revision;
            for (int i = 0; i < tabs.Children.Count; i++)
                tabs.Children[i].Classes.Set("activeSegment", i == index);
            if (index == 0) Present(ModRelationColumns(data, target => Select(2, target)));
            else if (index == 1) Present(stars ??= ModStarMap(data, token));
            else _ = ShowDetails();

            async Task ShowDetails()
            {
                content.Child = Text("正在读取…");
                try
                {
                    if (index == 2)
                    {
                        groups ??= await Task.Run(() => data.Candidates(token), token);
                        if (!token.IsCancellationRequested && version == revision)
                            Present(ModCandidates(data, groups, id, token));
                    }
                    else
                    {
                        details ??= await Task.Run(() => data.Details(token), token);
                        if (token.IsCancellationRequested || version != revision) return;
                        var copy = AsyncBtn("复制", () => Copy(details));
                        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
                        // Bound text layout too. A nested archive may declare many hundreds of requirements.
                        var lines = details.Split('\n');
                        Present(RelationPages(lines, 80, page =>
                        {
                            text.Text = string.Join("\n", page);
                            return text;
                        }, copy));
                    }
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested && version == revision)
                        content.Child = Scroll(Text(ex.GetBaseException().Message));
                }
            }
        }
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var button = Btn(labels[i], () => Select(index));
            button.Classes.Clear();
            button.Classes.Add("segment");
            button.CornerRadius = new CornerRadius(9);
            button.Padding = new Thickness(12, 0);
            button.Height = 32;
            button.Margin = new Thickness(0, 0, 5, 0);
            button.KeyDown += (_, e) =>
            {
                int target = e.Key switch
                {
                    Key.Left => (index + labels.Length - 1) % labels.Length,
                    Key.Right => (index + 1) % labels.Length,
                    Key.Home => 0, Key.End => labels.Length - 1, _ => -1
                };
                if (target < 0) return;
                e.Handled = true;
                Select(target);
                tabs.Children[target].Focus();
            };
            tabs.Children.Add(button);
        }
        Select(0);
    }

    private Control ModRelationColumns(ModRelations data, Action<string> lookup)
    {
        var grid = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 9, RowDefinitions = new("Auto,*"), RowSpacing = 9 };
        var note = Hint(data.Incomplete ? "部分文件的元数据未读完整，缺失依赖仅供参考。" :
            "箭头指向前置 · 点击模组查看候选版本及版本要求。");
        Grid.SetColumnSpan(note, 3);
        grid.Children.Add(note);
        void Lane(int column, string title, IReadOnlyList<ModRelations.Row> rows, string empty)
        {
            var header = Pair(SingleLine(title, 14, true), Chip((column == 1 ? data.Contents.Count : rows.Count).ToString(), 12, true));
            Control Tiles(IEnumerable<ModRelations.Row> page)
            {
                var list = Stack();
                list.VerticalAlignment = VerticalAlignment.Top;
                foreach (var item in page)
                {
                    var label = Text(item.Name, 13, true);
                    if (item.Warning) label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
                    var labels = Stack(label, Hint(item.Detail));
                    labels.Spacing = 3;
                    if (!string.IsNullOrWhiteSpace(item.DependencyId))
                    {
                        var node = Btn(item.Name, () => lookup(item.DependencyId));
                        node.Classes.Remove("slim");
                        node.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Sheet"));
                        var mark = Glyph("M8,4 L16,12 8,20");
                        mark.Width = mark.Height = 11;
                        mark.Margin = default;
                        node.Content = Pair(labels, mark);
                        var offset = new TranslateTransform();
                        mark.RenderTransform = offset;
                        var emphasis = new Motion(node, 0, .22, .91, t =>
                        {
                            mark.Opacity = .52 + .48 * Motion.Unit(t);
                            offset.X = 3 * t;
                        });
                        emphasis.To(0, true);
                        node.PointerEntered += (_, _) => emphasis.To(1, !ResourceMotion);
                        node.PointerExited += (_, _) => emphasis.To(node.IsKeyboardFocusWithin ? 1 : 0, !ResourceMotion);
                        node.GotFocus += (_, _) => emphasis.To(1, !ResourceMotion);
                        node.LostFocus += (_, _) => emphasis.To(node.IsPointerOver ? 1 : 0, !ResourceMotion);
                        node.MinHeight = 54;
                        node.HorizontalAlignment = HorizontalAlignment.Stretch;
                        node.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        node.Padding = new Thickness(10, 8);
                        AutomationProperties.SetName(node, item.Name);
                        list.Children.Add(node);
                    }
                    else list.Children.Add(new Border { Classes = { "card" }, Child = labels });
                }
                return list;
            }
            var body = rows.Count == 0 ? (Control)Hint(empty) : RelationPages(rows, 12, Tiles);
            Grid.SetRow(body, 1);
            var columnBody = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 9, Children = { header, body } };
            var shell = Surface(columnBody, column == 1 ? "Picked" : "Field", 12);
            shell.Padding = new Thickness(9);
            Grid.SetRow(shell, 1);
            Grid.SetColumn(shell, column);
            grid.Children.Add(shell);
        }
        Lane(0, "依赖它的模组  →", data.Dependents, "未发现其他依赖方。");
        Lane(1, "当前文件与内嵌模组", [.. data.Contents.Take(1), .. data.Issues, .. data.Contents.Skip(1)],
            "未识别到支持的本地模组元数据，请查看文字详情。");
        Lane(2, "→  必需前置", data.Required, "未检测到必需前置。");
        return grid;
    }

    private Control RelationPages<T>(IReadOnlyList<T> items, int size, Func<IEnumerable<T>, Control> draw,
        Control? action = null)
    {
        var view = Scroll(new Border());
        SmoothScroll(view);
        var pager = Row();
        int page = 0;
        void Render()
        {
            pager.Children.Clear();
            if (action != null) pager.Children.Add(action);
            if (items.Count > size)
            {
                int last = (items.Count - 1) / size;
                var back = Btn("‹", () => { page--; Render(); });
                var next = Btn("›", () => { page++; Render(); });
                AutomationProperties.SetName(back, LauncherText.Get("上一页"));
                AutomationProperties.SetName(next, LauncherText.Get("下一页"));
                back.IsEnabled = page > 0;
                next.IsEnabled = page < last;
                back.Padding = next.Padding = new Thickness(8, 3);
                pager.Children.AddRange([back, Hint($"{page + 1} / {last + 1}"), next]);
            }
            view.Content = draw(items.Skip(page * size).Take(size));
            view.Offset = default;
        }
        Render();
        Grid.SetRow(pager, 1);
        return new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 6, Children = { view, pager } };
    }

    private Control ModCandidates(ModRelations data, IReadOnlyList<ModCandidateGroup> groups, string? id,
        CancellationToken token)
    {
        if (groups.Count == 0) return Hint("没有可查看的候选版本。");
        var picker = new ComboBox { ItemsSource = groups.Select(g => g.Id).ToArray(), MinWidth = 180,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        if (id != null && !groups.Any(g => g.Id == id))
            return Hint(LauncherText.Format("未找到 {0} 的候选版本。", id));
        picker.SelectedItem = id ?? groups[0].Id;
        AutomationProperties.SetName(picker, LauncherText.Get("依赖 ID"));
        var list = new Border();
        var evidence = Hint("");
        int revision = 0;
        var preview = AsyncBtn("试算移除", async () =>
        {
            if (token.IsCancellationRequested || picker.SelectedIndex < 0) return;
            int version = revision;
            string key = groups[picker.SelectedIndex].Id;
            evidence.Text = LauncherText.Get("正在分析…");
            try
            {
                var result = await Task.Run(() => data.Preview(key, token), token);
                if (!token.IsCancellationRequested && version == revision) evidence.Text = result.Message;
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && version == revision) evidence.Text = ex.GetBaseException().Message;
            }
        });
        void Render()
        {
            if (picker.SelectedIndex < 0) return;
            revision++;
            evidence.Text = LauncherText.Get("仅按本地声明试算，不会更改文件。");
            var group = groups[picker.SelectedIndex];
            var rows = new List<ModRelations.Row>();
            foreach (var requirement in group.Requirements) rows.Add(new("版本要求", requirement));
            foreach (var item in group.Candidates)
            {
                string active = item.Status switch
                {
                    ModCandidateStatus.Selected => "已选用", ModCandidateStatus.Excluded => "已排除", _ => "待核实"
                };
                string detail = $"{item.Loader} · {item.FileName}";
                if (item.IsNested) detail += $"\n内嵌 · {item.ParentId} · {item.MetadataPath}";
                if (item.ModId != group.Id) detail += $"\n提供 {group.Id} {item.ProvidedVersion}";
                rows.Add(new($"{active} · {item.Name} {item.Version}", detail + "\n" + item.Reason));
            }
            if (group.Candidates.Count == 0) rows.Add(new("没有候选版本", group.Id));
            list.Child = RelationPages(rows, 12, page =>
            {
                var stack = Stack();
                stack.VerticalAlignment = VerticalAlignment.Top;
                foreach (var row in page)
                    stack.Children.Add(new Border { Classes = { "card" }, Child = Caption(row.Name, row.Detail) });
                return stack;
            });
        }
        picker.SelectionChanged += (_, _) => Render();
        Render();
        Grid.SetRow(list, 1);
        Grid.SetRow(evidence, 2);
        return new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10,
            Children = { Pair(picker, preview), list, evidence } };
    }
}
