// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.SettingsPages;

namespace PCLLF.Modern;

internal sealed partial class DownloadPages : WorkspacePage
{
    // The development host checks the published release on request. Downloading
    // or replacing the launcher is deliberately outside this preview's UI.
    internal void LauncherUpdatesPage()
    {
        var page = Token;
        body.Margin = new Thickness(0, 6, 0, 18);
        body.Spacing = 14;
        var halo = new Grid { Width = 176, Height = 176, HorizontalAlignment = HorizontalAlignment.Center };
        var glow = new Border { Width = 166, Height = 166, CornerRadius = new(83), Opacity = .3 };
        glow.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Picked"));
        var track = new Border { Width = 148, Height = 148, CornerRadius = new(74),
            BorderThickness = new Thickness(4), Opacity = .55 };
        track.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("LineBrush"));
        var turn = new RotateTransform();
        var arc = new Avalonia.Controls.Shapes.Path
        {
            Width = 176, Height = 176, Stretch = Stretch.None, IsVisible = false,
            Data = Geometry.Parse("M88,14 A74,74 0 0 1 152.09,125"), StrokeThickness = 4,
            StrokeLineCap = PenLineCap.Round, RenderTransformOrigin = RelativePoint.Center, RenderTransform = turn
        };
        arc.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("Action"));
        var logo = new BrandMark { Width = 104, Height = 104 };
        var badge = Surface(new Border(), "Action", 19);
        badge.Width = badge.Height = 38;
        badge.BorderThickness = new Thickness(3);
        badge.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Sheet"));
        badge.VerticalAlignment = VerticalAlignment.Bottom;
        badge.HorizontalAlignment = HorizontalAlignment.Right;
        badge.Margin = new Thickness(0, 0, 26, 26);
        badge.IsVisible = false;
        halo.Children.AddRange([glow, track, arc, logo, badge]);
        var product = Text("PCL Living Fork", 30, true);
        product.FontWeight = FontWeight.Bold;
        product.Margin = new Thickness(0, 18, 0, 0);
        var updates = PreviewUpdates.Current();
        string releasePage = Repository + "/releases";
        var subtitle = Text("现代预览  ·  " + DesktopTarget.Current.Label, 20, true);
        subtitle.Classes.Add("muted");
        subtitle.Margin = new Thickness(0, 2, 0, 0);
        var title = Text("尚未检查更新", 16.5, true);
        title.Margin = new Thickness(0, 14, 0, 0);
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        var detail = Hint(updates.Hint);
        detail.FontSize = 13;
        detail.Margin = new Thickness(32, 4, 32, 0);
        var checkedAt = Hint("");
        checkedAt.FontSize = 11.5;
        checkedAt.Opacity = .8;
        checkedAt.Margin = new Thickness(0, 12, 0, 0);
        checkedAt.IsVisible = false;
        foreach (var label in new[] { product, subtitle, title, detail, checkedAt })
        {
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.TextAlignment = TextAlignment.Center;
        }
        var notes = Stack();
        notes.IsVisible = false;
        var revealTitle = Pages.Instances.JavaReveal(title, 14);
        var revealBadge = Pages.Instances.JavaReveal(badge, 6);
        bool busy = false;
        int pass = 0;
        void State(string headline, string description, string? icon = null)
        {
            title.Text = LauncherText.Get(headline);
            detail.Text = LauncherText.Get(description);
            revealTitle();
            badge.IsVisible = icon != null;
            if (icon == null) return;
            var glyph = Glyph(icon);
            glyph.Margin = default;
            glyph.Width = glyph.Height = 18;
            glyph.StrokeThickness = 2.6;
            glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("Contrast"));
            badge.Child = glyph;
            revealBadge();
        }
        Button check = null!;
        async Task Check()
        {
            if (page.IsCancellationRequested || busy) return;
            if (updates.Package == null && !updates.Development) { State("手动更新", updates.Hint); return; }
            releasePage = Repository + "/releases";
            busy = true;
            int run = ++pass;
            notes.IsVisible = checkedAt.IsVisible = false;
            notes.Children.Clear();
            State("正在检查更新", "正在连接 GitHub Releases");
            check.Content = LauncherText.Get("正在检查…");
            arc.IsVisible = true;
            turn.Angle = 0;
            void Spin(TimeSpan time)
            {
                if (!busy || pass != run || page.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 ||
                    TopLevel.GetTopLevel(arc) is not { IsVisible: true } top) return;
                turn.Angle = time.TotalSeconds * 310 % 360;
                top.RequestAnimationFrame(Spin);
            }
            if (Data.Motion && Data.VisualMode != 2) TopLevel.GetTopLevel(arc)?.RequestAnimationFrame(Spin);
            try
            {
                var results = await Downloads.Json("https://api.github.com/repos/DDZmumo/PCL-Living-Fork/releases" +
                    (updates.Development ? "/latest" : "?per_page=20"), page);
                page.ThrowIfCancellationRequested();
                var release = updates.Development
                    ? new PreviewRelease((string?)results["tag_name"] ?? throw new InvalidDataException("无法读取发布信息。"),
                        (string?)results["body"] ?? "", "")
                    : updates.Select(results);
                checkedAt.Text = LauncherText.Format("上次检查 · 今天 {0}", DateTime.Now.ToString("HH:mm"));
                checkedAt.IsVisible = true;
                if (release == null)
                {
                    State("未找到匹配的预览包", $"最近的发布中没有 {updates.Package}。请沿用当前版本或从原渠道更新。");
                    return;
                }
                string tag = release.Tag;
                var text = release.Notes;
                if (updates.Development) State("本机开发构建", $"最新正式版为 {tag}。开发构建不会自动更新。");
                else
                {
                    releasePage = release.ReleasePage;
                    State("可手动获取匹配的预览包", $"{tag} · {release.Package}。请核对版本和校验值，本程序不会自动替换。",
                        "M5,12 L10,17 19,7");
                }
                var contents = Text(string.IsNullOrWhiteSpace(text) ? "此版本未提供更新说明。" : text, 13);
                var rule = Surface(new Border(), "Action", 2, false);
                rule.Width = 3;
                contents.LineHeight = 21;
                notes.Children.Add(new GlassPanel { CornerRadius = new(20), Padding = new Thickness(24, 20, 24, 22),
                    Child = Lines(16, Pair(Text(LauncherText.Format("{0} 更新内容", tag), 18, true), Chip(updates.Development ? "正式版" : "预览包", 12, true)),
                        Leading(rule, contents, 16)) });
                notes.IsVisible = true;
                InformationRise(notes, 0);
            }
            catch (Exception e) when (!page.IsCancellationRequested)
            {
                State("检查更新未完成", LauncherText.Format("读取版本列表失败：{0}", e.GetBaseException().Message),
                    "M12,4 L21,20 3,20 Z M12,10 V14 M12,17 V17.1");
            }
            finally
            {
                busy = false;
                arc.IsVisible = false;
                check.Content = LauncherText.Get("检查更新");
            }
        }
        check = AsyncBtn("检查更新", Check, true);
        var releases = Btn("发布页", () => Visit(releasePage));
        var actions = Row(check, releases);
        actions.HorizontalAlignment = HorizontalAlignment.Center;
        actions.Margin = new Thickness(0, 22, 0, 0);
        actions.Spacing = 12;
        foreach (Button command in actions.Children)
        {
            command.CornerRadius = new(22);
            command.Height = 44;
            command.MinWidth = 150;
            command.Padding = new Thickness(24, 0);
            command.FontSize = 15;
            command.FontWeight = FontWeight.SemiBold;
        }
        var hero = Lines(0, halo, product, subtitle, title, detail, actions, checkedAt);
        hero.Margin = new Thickness(0, 22, 0, 26);
        hero.SizeChanged += (_, e) => actions.Orientation = e.NewSize.Width < 312 ? Orientation.Vertical : Orientation.Horizontal;
        var plate = new GlassPanel { Child = hero, CornerRadius = new(20), Padding = new Thickness(24, 20, 24, 22) };
        Add(plate, notes);
        InstallTransition(halo, 0, 10);
    }

    internal void InstallTransition(Control view, double distance, double lift = 0)
    {
        var shift = new TranslateTransform();
        view.RenderTransform = shift;
        var slide = new Motion(view, 0, .30, .92, t =>
        {
            shift.X = (1 - t) * distance;
            shift.Y = (1 - t) * lift;
            view.Opacity = Motion.Unit(t * 1.35);
        });
        view.Loaded += (_, _) =>
        {
            bool animate = Data.Motion && Data.VisualMode != 2 && TopLevel.GetTopLevel(view) is { IsVisible: true };
            if (animate) slide.To(0, true);
            slide.To(1, !animate);
        };
    }

    private static Image Block(Channel channel, int size) => new()
    {
        Source = Asset(channel switch
        {
            Channel.Stable => "Grass", Channel.Preview => "CommandBlock",
            Channel.Special => "GoldBlock", _ => "CobbleStone"
        }),
        Width = size, Height = size, Stretch = Stretch.Uniform
    };

    private async Task SaveJar(Release item, bool server)
    {
        string target = (server ? "minecraft_server." : "minecraft.") + item.Id + ".jar";
        var ct = Token;
        var file = await TopLevel.GetTopLevel(deck)!.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = server ? "下载服务端" : "另存为",
            SuggestedFileName = target, DefaultExtension = "jar"
        });
        if (file?.TryGetLocalPath() is not { } path || ct.IsCancellationRequested) return;
        await vm.Job("保存 " + item.Name, (_, token) => Downloads.SaveJar(item, path, server, token));
    }

    private Control ComponentRow(Button choose, ComponentFile item, Func<bool> current)
    {
        async Task Save()
        {
            if (!current()) return;
            PackGuard.ThrowIfLocked(PackFeature.Loader);
            var file = await TopLevel.GetTopLevel(choose)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "另存为", SuggestedFileName = item.FileName, DefaultExtension = "jar"
            });
            if (file?.TryGetLocalPath() is not { } path || !current()) return;
            await vm.Job("保存 " + item.FileName, (progress, ct) => Downloads.SaveComponent(item, path, progress, ct));
        }
        var save = Symbol(Filled(LegacyBaseIcons.IconButtonSave), "另存为", () => _ = Guard(Save));
        var info = Symbol(Filled(LegacyBaseIcons.IconButtonInfo), "更新日志", () => { if (current()) Visit(item.ChangeLog); });
        AutomationProperties.SetName(save, "另存为 " + item.FileName);
        AutomationProperties.SetName(info, item.Name + " " + item.Version + " 更新日志");
        return WithHoverActions(choose, Row(save, info));
    }

    private Control VersionRow(Release item, Action<Release> choose)
    {
        var details = Stack(SingleLine(item.Name, 15, true), Hint(item.Date));
        details.Spacing = 2;
        var open = Btn(item.Name, () => choose(item));
        open.Classes.Clear();
        open.Classes.Add("row");
        open.Padding = new Thickness(8, 0);
        open.Height = 52;
        open.Content = Leading(Block(item.Channel, 32), details);
        Avalonia.Automation.AutomationProperties.SetName(open, item.Name);
        var actions = Row(
            Symbol(Filled(LegacyBaseIcons.IconButtonSave), "另存为", () => _ = Guard(() => SaveJar(item, false))),
            Symbol(Filled(LegacyBaseIcons.IconButtonInfo), "更新日志", () => Visit("https://zh.minecraft.wiki/w/Java版" + Uri.EscapeDataString(item.Name))),
            Symbol(Filled(LegacyBaseIcons.IconButtonServer), "下载服务端", () => _ = Guard(() => SaveJar(item, true))));
        return WithHoverActions(open, actions);
    }

    private Grid WithHoverActions(Button open, StackPanel actions)
    {
        actions.Spacing = 0;
        actions.Opacity = 0;
        actions.IsHitTestVisible = false;
        var row = Pair(open, actions);
        var slide = new Pose(actions);
        var motion = new Motion(actions, 0, .22, .95, v => slide.Apply(v, 0, .88 + v * .12));
        void Update()
        {
            bool visible = row.IsPointerOver || row.IsKeyboardFocusWithin;
            actions.IsHitTestVisible = visible;
            motion.To(visible ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
        }
        row.PointerEntered += (_, _) => Update();
        row.PointerExited += (_, _) => Update();
        row.GotFocus += (_, _) => Update();
        row.LostFocus += (_, _) => Update();
        return row;
    }

    private Control VersionGroup(string name, Release[] rows, Action<Release> choose, bool expanded)
    {
        var arrow = Glyph("M7,4 L15,12 7,20");
        arrow.Width = arrow.Height = 9;
        arrow.Margin = default;
        var rotate = new RotateTransform();
        arrow.RenderTransform = rotate;
        var circle = Surface(arrow, "Picked", 13, false);
        circle.Width = circle.Height = 26;
        var list = new ListBox
        {
            Classes = { "versions" }, Height = 0, IsVisible = false,
            Margin = new Thickness(10, 0, 10, 8),
            ItemTemplate = new FuncDataTemplate<Release>((entry, _) => entry == null ? null : VersionRow(entry, choose))
        };
        Avalonia.Automation.AutomationProperties.SetName(list, name + "版本列表");
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.Source is Button || list.SelectedItem is not Release release) return;
            e.Handled = true;
            choose(release);
        };
        var motion = new Motion(list, 0, .31, .96, v =>
        {
            var t = Motion.Unit(v);
            rotate.Angle = 90 * t;
            list.Height = Math.Min(440, rows.Length * 52) * t;
            list.Opacity = t;
            list.IsVisible = t > 0;
        });
        Button toggle = null!;
        void Expand(bool value, bool immediate)
        {
            expanded = value;
            if (expanded) list.ItemsSource ??= rows;
            if (!expanded && list.IsKeyboardFocusWithin) toggle.Focus();
            list.IsEnabled = list.IsHitTestVisible = expanded;
            Avalonia.Automation.AutomationProperties.SetItemStatus(toggle, LauncherText.Get(expanded ? "已展开" : "已收起"));
            motion.To(expanded ? 1 : 0, immediate || !Data.Motion || Data.VisualMode == 2);
        }
        toggle = Btn(name, () => Expand(!expanded, false));
        toggle.Classes.Clear();
        toggle.Classes.Add("row");
        toggle.Height = 57;
        toggle.Padding = new Thickness(18, 0);
        var category = Text(name, 15, true);
        toggle.Content = Pair(Row(category, Hint(rows.Length.ToString())), circle);
        Avalonia.Automation.AutomationProperties.SetName(toggle, name + "，" + rows.Length + " 个版本");
        ToolTip.SetTip(toggle, $"{name}  ·  {rows.Length} 个版本");
        var group = Stack(toggle, list);
        group.Spacing = 0;
        Expand(expanded, true);
        return new GlassPanel { Child = group, Padding = default };
    }

    private Control Latest(Release item, Action<Release> choose)
    {
        var info = Hint((item.Channel == Channel.Stable ? "最新正式版，发布于 " : "最新预览版，发布于 ") + item.Date);
        info.FontSize = 12.5;
        var install = Text(item.Installable ? "安装 →" : "查看 →", 13, true);
        install.Margin = new Thickness(0, 7, 0, 0);
        var version = SingleLine(item.Name, 24);
        version.FontWeight = FontWeight.SemiBold;
        var labels = Stack(version, info, install);
        labels.Spacing = 3;
        var button = Btn(item.Name, () => choose(item));
        button.Classes.Clear();
        button.Classes.Add("row");
        button.Classes.Add("bandContent");
        button.MinHeight = 112;
        button.Padding = new Thickness(20, 14);
        button.Content = Leading(Block(item.Channel, 44), labels, 16);
        var shift = new TranslateTransform();
        install.RenderTransform = shift;
        var highlight = new Motion(install, 0, .25, .91, t => shift.X = t * 5);
        void UpdateAction()
        {
            bool animate = Data.Motion && Data.VisualMode != 2;
            highlight.To(animate && (button.IsPointerOver || button.IsFocused) ? 1 : 0, !animate);
        }
        button.PointerEntered += (_, _) => UpdateAction();
        button.PointerExited += (_, _) => UpdateAction();
        button.GotFocus += (_, _) => UpdateAction();
        button.LostFocus += (_, _) => UpdateAction();
        ToolTip.SetTip(button, info.Text);
        Avalonia.Automation.AutomationProperties.SetName(button, (item.Installable ? "安装 " : "查看 ") + item.Name);
        return new GlassPanel { Child = Pages.Resources.ResourceBand(button), Padding = default, CornerRadius = new(8) };
    }

    private Control Browse(Release[] versions, Action<string> install)
    {
        var wrapper = Stack();
        InstallTransition(wrapper, -50);
        wrapper.Margin = new Thickness(24, 0, 24, 0);
        wrapper.Spacing = 0;
        var groups = Stack();
        groups.Spacing = 16;
        var backShift = new TranslateTransform();
        groups.RenderTransform = backShift;
        var returnToList = new Motion(groups, 1, .30, .95, amount =>
        {
            groups.Opacity = Motion.Unit(amount * 1.5);
            backShift.X = (amount - 1) * 32;
        });
        var query = Edit("搜索 Minecraft 版本");
        bool onlyInstallable = false;
        bool Matches(Release item, string term) => (!onlyInstallable || item.Installable) &&
            (item.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || item.Id.Contains(term, StringComparison.OrdinalIgnoreCase));
        var filter = new CheckBox { Content = LauncherText.Get("仅可安装"), IsChecked = false };
        Control bar = null!;
        bar = SearchBar(query, () =>
        {
            var term = query.Text?.Trim() ?? "";
            var exact = versions.FirstOrDefault(item => Matches(item, term) &&
                (item.Id.Equals(term, StringComparison.OrdinalIgnoreCase) || item.Name.Equals(term, StringComparison.OrdinalIgnoreCase)));
            if (exact != null) Choose(exact);
            else Render();
            return Task.CompletedTask;
        }, filter, live: true);
        filter.IsCheckedChanged += (_, _) => { onlyInstallable = filter.IsChecked == true; Render(); };
        bar.Margin = new Thickness(0, 0, 0, 12);
        bar.IsVisible = false;
        var searchShift = new TranslateTransform();
        bar.RenderTransform = searchShift;
        var revealSearch = new Motion(bar, 0, .26, .92, amount =>
        {
            bar.Opacity = Motion.Unit(amount);
            searchShift.Y = (amount - 1) * 9;
        });
        findVersion = () =>
        {
            bool opening = !bar.IsVisible;
            bar.IsVisible = true;
            if (opening)
            {
                bool animate = Data.Motion && Data.VisualMode != 2;
                if (animate) revealSearch.To(0, true);
                revealSearch.To(1, !animate);
            }
            viewer.Offset = default;
            query.Focus();
            query.SelectAll();
        };
        escapeAction = () =>
        {
            if (!bar.IsVisible || cancelSelection != null) return false;
            query.Text = "";
            filter.IsChecked = false;
            bar.IsVisible = false;
            return true;
        };
        wrapper.Children.Add(bar);
        wrapper.Children.Add(groups);
        void Choose(Release item)
        {
            if (cancelSelection != null) return;
            if (item.Installable) { install(item.Id); return; }
            var offset = viewer.Offset;
            void Back()
            {
                cancelSelection = null;
                wrapper.Children.Clear();
                wrapper.Children.Add(bar);
                wrapper.Children.Add(groups);
                InstallTransitionBack();
                viewer.Offset = offset;
            }
            cancelSelection = Back;
            wrapper.Children.Clear();
            viewer.Offset = default;
            var back = Symbol("M14,5 L7,12 14,19", "返回版本列表", Back);
            var title = Row(back, Block(item.Channel, 36), Text(item.Name, 22, true));
            var actions = new WrapPanel();
            foreach (var action in new[] { AsyncBtn("另存为", () => SaveJar(item, false)),
                AsyncBtn("下载服务端", () => SaveJar(item, true)),
                Btn("更新日志", () => Visit("https://zh.minecraft.wiki/w/Java版" + Uri.EscapeDataString(item.Name))) })
            {
                action.Margin = new Thickness(0, 0, 8, 4);
                actions.Children.Add(action);
            }
            var card = Card(title, Hint(item.Date), Text("此版本不支持自动安装。可以单独保存客户端或服务端文件。"), actions);
            InstallTransition(card, 50);
            wrapper.Children.Add(card);
        }
        void InstallTransitionBack()
        {
            bool animate = Data.Motion && Data.VisualMode != 2;
            if (animate) returnToList.To(0, true);
            returnToList.To(1, !animate);
        }
        void Render()
        {
            groups.Children.Clear();
            string term = query.Text?.Trim() ?? "";
            if (term.Length == 0)
            {
                var latest = Release.Pinned(versions.Where(item => Matches(item, term))).ToArray();
                var tiles = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
                foreach (var entry in latest) tiles.Children.Add(Latest(entry, Choose));
                bool? compact = null;
                tiles.SizeChanged += (_, e) =>
                {
                    if (latest.Length < 2 || compact == (e.NewSize.Width < 492)) return;
                    compact = e.NewSize.Width < 492;
                    tiles.ColumnDefinitions = new(compact.Value ? "*" : "*,*");
                    tiles.RowDefinitions = new(compact.Value ? "Auto,Auto" : "Auto");
                    Grid.SetRow(tiles.Children[1], compact.Value ? 1 : 0);
                    Grid.SetColumn(tiles.Children[1], compact.Value ? 0 : 1);
                };
                var search = Symbol("M15,9 A6,6 0 1 1 3,9 A6,6 0 1 1 15,9 M13,13 L21,21", "搜索版本 (Ctrl+F)", () => Pages.Layout.FindVersion());
                var directory = Symbol(Icon(Route.Instances), "更改游戏目录", () => Go(Route.Instances));
                var tools = Row(search, directory);
                foreach (var b in tools.Children) b.Height = b.Width = 27;
                var head = Pair(Badge(onlyInstallable ? "最新可安装版本" : "最新版本"), tools);
                var top = Stack(head, tiles);
                top.Spacing = 7;
                top.Margin = new Thickness(0, 0, 0, 6);
                if (latest.Length > 0) groups.Children.Add(top);
            }
            foreach (var channel in Enum.GetValues<Channel>())
            {
                var rows = versions.Where(item => item.Channel == channel && Matches(item, term)).ToArray();
                if (rows.Length == 0) continue;
                string label = channel switch
                {
                    Channel.Stable => "正式版", Channel.Preview => "预览版", Channel.Historic => "远古版", _ => "愚人节版"
                };
                groups.Children.Add(VersionGroup(label, rows, Choose, term != ""));
            }
            if (groups.Children.Count == 0) groups.Children.Add(Card(Hint("没有匹配的版本。")));
        }
        query.TextChanged += (_, _) => Render();
        Render();
        return wrapper;
    }
}
