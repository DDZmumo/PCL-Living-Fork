// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using PCLCS;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed class TrExtension(string source) : Avalonia.Markup.Xaml.MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => LauncherText.Get(source);
}

// Keep the stage, rail and running tasks alive while replacing the current document.
public sealed partial class WorkspaceHost : UserControl
{
    private GlassPanel Frost(bool arrow = false)
    {
        bool plain = Data.VisualMode == 2;
        return new GlassPanel
        {
            Backdrop = GlassBackdrop.Heading, Edge = false, IsHitTestVisible = false,
            CornerRadius = new CornerRadius(arrow ? plain ? 18 : 26 : plain ? 9 : 14),
            Margin = arrow ? new Thickness(plain ? 0 : -8) :
                plain ? new Thickness(-7, 0) : new Thickness(-14, -6, -16, -6),
            Effect = plain ? null : new BlurEffect { Radius = 10 }
        };
    }

    private Workbench vm = null!;
    private StackPanel body = null!;
    private CancellationTokenSource? document;
    private CancellationToken Token => document!.Token;
    private Grid? columns;
    private double sidebarWidth;
    private void UpdateWidth()
    {
        if (columns == null) return;
        double viewport = TopLevel.GetTopLevel(this) is MainWindow shell ? shell.WorkspaceViewportWidth : Bounds.Width + 86;
        var fraction = Math.Clamp((viewport - 900) / 60, 0, 1);
        // GlassLauncherView.WorkspaceLayout keeps the two outside gutters fixed.
        // Only the gap between columns and the secondary column itself interpolate.
        var gap = 16 + 8 * fraction;
        bool account = ShellNavigation.IsAccount(vm.Page);
        double normal = account ? 260 + 20 * fraction : 206 + 24 * fraction;
        if (account) columns.ColumnDefinitions[1].Width = new GridLength(gap);
        else columns.ColumnSpacing = gap;
        // The preview also permits small windows with the navigation rail expanded.
        double width = Math.Clamp(viewport - 86 - 25 - 68 - gap - (account ? 292 : 332),
            account ? 194 : 148, normal);
        if (width == sidebarWidth) return;
        sidebarWidth = width;
        columns.ColumnDefinitions[0].Width = new GridLength(width);
    }

    private ScrollViewer viewer = null!;
    private Grid documentHost = null!;
    private Func<bool>? escapeAction;
    private Action? cancelSelection;
    public bool ConsumeBack(bool escape)
    {
        if (BackFromWorldPreview()) return true;
        if (BackFromHelp()) return true;
        if (vm.Living && vm.IsHome && livingView?.Dismiss() == true) return true;
        if ((escape || vm.Page is Route.Login or Route.Skins) && escapeAction?.Invoke() == true) return true;
        if (cancelSelection == null) return false;
        cancelSelection();
        return true;
    }
    public void ToggleHidden()
    {
        Data.ShowHidden = !Data.ShowHidden;
        vm.Save();
        vm.Redraw();
    }
    private WorkspaceData Data => vm.Data;
    private void Go(Route target)
    {
        if (target == Route.Help && InHelpDetail) { helpTrail.Clear(); vm.Redraw(); }
        else vm.Go(target);
    }
    private void Add(params Control[] controls)
    {
        foreach (var control in controls)
        {
            bool bare = control is GlassPanel or StackPanel { Orientation: Orientation.Vertical };
            body.Children.Add(bare ? control : new GlassPanel { Child = control, Padding = new Thickness(14, 10) });
        }
    }

    public WorkspaceHost()
    {
        SizeChanged += (_, _) => UpdateWidth();
        DataContextChanged += (_, _) =>
        {
            if (vm != null) vm.PageUpdated -= RenderPage;
            if (DataContext is not Workbench model) return;
            vm = model;
            RestoreLocalAgent();
            vm.PageUpdated += RenderPage;
            RenderPage();
        };
    }

    private async Task Guard(Func<Task> action)
    {
        var token = document?.Token ?? default;
        try { await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            var cause = ex.GetBaseException();
            vm.Notify(Data.DebugDetails ? $"{cause.GetType().Name} · {cause.Message}" : cause.Message, GlassToastKind.Error);
        }
    }

    public void Refresh() => _ = Guard(async () =>
    {
        if (vm.Page == Route.Logs && exportingLogs) return;
        if (vm.Page == Route.Help) { helpCatalog = null; if (!InHelpDetail) { helpQuery = ""; helpExpanded = ["指南"]; } }
        cached.Remove(vm.Page);
        if (vm.Page is Route.Instances or Route.Home) await vm.RefreshAsync();
        else if (vm.Page is Route.Java or Route.GameJava)
        {
            var page = Token;
            await vm.DetectAsync();
            if (!page.IsCancellationRequested) vm.Redraw();
        }
        else vm.Redraw();
    });

    private static TextBlock Text(string? label, double size = 14, bool bold = false) =>
        new() { Text = label == null ? null : LauncherText.Get(label), TextWrapping = TextWrapping.Wrap, FontSize = size,
            VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };

    private static TextBlock Hint(string? label)
    {
        var t = Text(label, 12);
        t.Classes.Add("muted");
        return t;
    }

    private static StackPanel Stack(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.AddRange(children);
        return stack;
    }

    private static StackPanel Row(params Control[] children)
    {
        var row = Stack(children);
        row.Orientation = Orientation.Horizontal;
        row.Spacing = 6;
        return row;
    }

    private static Grid Pair(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static Border Sheet(Control content) => new() { Classes = { "sheet" }, Child = content };
    private static GlassPanel Card(params Control[] content) => new() { Padding = new Thickness(18, 15), Child = Stack(content) };
    private static StackPanel Caption(string name, string? description = null) =>
        string.IsNullOrEmpty(description) ? Stack(Text(name, 15, true)) : Stack(Text(name, 15, true), Hint(description));

    private Button Btn(string label, Action click, bool primary = false) =>
        AsyncBtn(label, () => { click(); return Task.CompletedTask; }, primary);

    private Button AsyncBtn(string label, Func<Task> click, bool primary = false) =>
        UI.Shared.ControlParts.Command(LauncherText.Get(label), () => Guard(click), primary);

    private Button Nav(string label, Route target) => Btn(label, () => Go(target));
    private Button Tab(string label, bool chosen, Action action)
    {
        var b = Btn(label, action);
        b.Classes.Remove("slim");
        b.Classes.Add("tab");
        if (chosen) b.Classes.Add("chosen");
        b.Content = SingleLine(label);
        ToolTip.SetTip(b, label);
        return b;
    }

    private static TextBox Edit(string placeholder, string? value = null) =>
        UI.Shared.ControlParts.Input(LauncherText.Get(placeholder), value);
    private void Enter(TextBox box, Func<Task> submit) => box.KeyDown += async (_, e) =>
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Guard(submit);
    };

    private CheckBox Check(string label, bool value, Action<bool> set)
    {
        var toggle = new CheckBox { Content = LauncherText.Get(label), IsChecked = value };
        toggle.IsCheckedChanged += (_, _) => { set(toggle.IsChecked == true); vm.Save(); };
        return toggle;
    }

    private static ScrollViewer Scroll(Control control) => new()
    {
        Content = control,
        AllowAutoHide = false,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
    };

    private async Task<string?> Pick(string title, params string[] patterns)
    {
        var token = Token;
        var list = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = title, FileTypeFilter = [new FilePickerFileType(title) { Patterns = patterns }]
        });
        token.ThrowIfCancellationRequested();
        return list.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task Copy(string value)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new IOException("剪贴板不可用。");
        await clipboard.SetTextAsync(value);
        vm.Notify("已复制到剪贴板。");
    }

    private static void Open(string path)
    {
        Directory.CreateDirectory(path);
        DesktopPaths.OpenFolder(path);
    }

    private static void Visit(string url) => DesktopPaths.Visit(url);

    public static Task<bool> ConfirmAsync(Window owner, string title, string message) => ConfirmAsync(owner, title, message, true);

    internal static async Task<bool> ConfirmDemoAsync(MainWindow owner)
    {
        var message = MessageText(LauncherText.Get("你必须先登录正版账号，才能进行离线登录！"));
        var purchase = new Button { Content = LauncherText.Get("购买正版") };
        var panel = Stack(message);
        using var decision = new CancellationTokenSource();
        purchase.Click += (_, _) =>
        {
            const string address = "https://www.xbox.com/zh-cn/games/store/minecraft-java-bedrock-edition-for-pc/9nxp44l49shj";
            try { Visit(address); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or NotSupportedException)
            {
                message.Text = LauncherText.Get("无法打开浏览器") + " · " + LauncherText.Get("请复制下方地址，在浏览器中打开。");
                if (panel.Children.Count == 1) panel.Children.Add(new TextBox { Text = address, IsReadOnly = true });
                return;
            }
            decision.Cancel();
        };
        // Keep the explicit choice identifiable to desktop accessibility tools.
        var oldTitle = owner.Title;
        var caption = LauncherText.Get("正版验证");
        try
        {
            owner.Title = caption;
            return await owner.ShowPanelAsync(caption, panel, "试玩", cancellation: decision.Token,
                extra: purchase, cancelLabel: "返回");
        }
        finally { if (owner.Title == caption) owner.Title = oldTitle; }
    }

    private static Task<bool> ConfirmAsync(Window owner, string title, string message, bool canCancel) =>
        owner is MainWindow main ? main.ShowMessageAsync(title, message, canCancel) : Task.FromResult(false);

    internal static SelectableTextBlock MessageText(string message) => new()
    {
        Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 0, 0, 6)
    };

    internal static GlassDialogCard MessageCard(string title, Control body, Panel actions, bool stretch = false)
    {
        var label = Text(title, 21, true);
        label.Margin = new Thickness(2, 0, 2, 15);
        var scroll = stretch ? body : Scroll(body);
        if (!stretch) scroll.Classes.Add("messageScroll");
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto") };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(actions, 2);
        actions.Margin = new Thickness(0, 12, 0, 0);
        foreach (var command in actions.Children.OfType<Button>())
        {
            command.Classes.Add("slim");
            command.MinWidth = 88;
            command.Padding = new Thickness(13, 0);
            command.Margin = new Thickness(8, 5, 0, 0);
        }
        layout.Children.AddRange([label, scroll, actions]);
        return new GlassDialogCard(layout);
    }

    private void RenderPage()
    {
        if (TopLevel.GetTopLevel(this) is { } root) GlassToolTips.Dismiss(root);
        ResetWorldPreview();
        scrollHome = null;
        if (backToTop != null) backToTop.IsVisible = false;
        if (vm.Page != Route.Help) helpTrail.Clear();
        if (vm.Page is not (Route.Java or Route.JavaDownload or Route.Tasks)) javaReturn = null;
        if (vm.Page != Route.Detail) captureProjectNote = null;
        if (!vm.IsHome) livingView?.Dismiss();
        document?.Cancel();
        document?.Dispose();
        document = CancellationTokenSource.CreateLinkedTokenSource(vm.Lifetime.Token);
        findVersion = null;
        columns = null;
        escapeAction = null;
        cancelSelection = null;
        if (vm.IsHome || ShellNavigation.IsAccount(vm.Page))
        {
            // The old scene can finish its exit animation without keeping a detached
            // workspace and all of its recycled row containers rooted until the next visit.
            body = null!;
            viewer = null!;
            documentHost = null!;
        }
        if (vm.IsHome) { Switch(null); return; }
        var group = vm.CurrentGroup;
        if (ShellNavigation.IsAccount(vm.Page)) { ShowAccountWorkspace(group); return; }
        var current = vm.Page switch { Route.Detail => vm.DetailOrigin, Route.JavaDownload => Route.Java, _ => vm.Page };
        var heading = vm.Page switch {
            Route.Help when InHelpDetail => helpTrail.Peek().Title,
            Route.Detail => vm.Detail?.Title ?? "资源详情",
            Route.JavaDownload => "下载 Java",
            Route.Instances => "版本选择",
            >= Route.Overview and <= Route.Clone => "版本设置 - " + vm.Selected?.Id,
            _ => group.Title
        };
        var tabs = Stack();
        tabs.UseLayoutRounding = false;
        tabs.VerticalAlignment = VerticalAlignment.Top;
        tabs.Spacing = 2;
        if (current == Route.Favorites) FavoriteTabs(tabs);
        else if (current == Route.Instances) FolderTabs(tabs);
        else if (vm.Page is >= Route.Overview and <= Route.Clone && vm.Selected is { HasDataDirectory: false })
            ManagedTabs(tabs);
        else if (current == Route.Tasks)
        {
            TaskSidebar(tabs);
        }
        else
        {
            string? label = null;
            foreach (var tab in group.Pages)
            {
                label = Section(tab.Page) ?? label;
                if (vm.IsPageHidden(tab.Page)) continue;
                if (label != null) tabs.Children.Add(SectionLabel(label, tabs.Children.Count == 0));
                label = null;
                var button = SideTab(tab.Label, tab.Page, current == tab.Page, () => Go(tab.Page));
                tabs.Children.Add(WithTabAction(tab.Page, button));
            }
        }
        var left = Sidebar(tabs, group);
        var grid = new Grid { ColumnDefinitions = new("176,*"), ColumnSpacing = 24 };
        columns = grid;
        sidebarWidth = 0;
        UpdateWidth();
        grid.Children.Add(left);
        // WPF reserves an 88 DIP heading from the frame edge. The host already
        // includes the 24 DIP top inset. Only the page, not its title, is centered.
        var pane = new Grid { RowDefinitions = new("64,*") };
        var title = Text(heading, 24, true);
        title.Classes.Add("pageTitle");
        title.FontFamily = new FontFamily("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI, PingFang SC, Noto Sans CJK SC");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxLines = 1;
        title.Height = 32;
        // Feather only the wallpaper sample. The text and the back button
        // remain sharp and contribute the same dimensions to the header.
        var backing = new Grid { VerticalAlignment = VerticalAlignment.Center, ZIndex = 1,
            Children = { Frost(false), title } };
        var headerRow = new Grid { Tag = heading, Height = 36, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 32, 0), ColumnDefinitions = new("Auto,*"), HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(backing, 1);
        headerRow.Children.Add(backing);
        if (InHelpDetail || ShellNavigation.HasBack(vm.Page))
        {
            var back = Symbol("M14,5 L7,12 14,19", "返回", () => { if (!BackFromWorldPreview() && !BackFromHelp()) vm.Back(); });
            // The feathered edge extends beyond the 36 DIP button. Keep both
            // overlays below the text, and the actual hit target above the frost.
            back.Width = back.Height = 36;
            back.Margin = new Thickness(0, 0, 4, 0);
            back.ZIndex = 2;
            Avalonia.Automation.AutomationProperties.SetAutomationId(back, "Page.Back");
            var backGlass = Frost(true);
            backGlass.Classes.Add("backFrost");
            headerRow.Children.Add(new Grid { Width = 36, Margin = back.Margin, IsHitTestVisible = false,
                Children = { backGlass } });
            headerRow.Children.Add(back);
        }
        pane.Children.Add(headerRow);
        body = Stack();
        body.Classes.Add("workspaceColumn");
        body.Spacing = 12;
        body.VerticalAlignment = VerticalAlignment.Top;
        body.Margin = new Thickness(0, 0, 0, 4);
        viewer = Scroll(body);
        bool fixedColumn = vm.Page switch
        {
            Route.Java or Route.GameJava => false,
            Route.Launch or Route.Sync or Route.DownloadSettings or Route.BackupSettings or Route.Appearance or Route.System or Route.Updates => true,
            >= Route.Overview and <= Route.Clone => true,
            _ => false
        };
        if (fixedColumn)
        {
            // Match GlassPageLayout.AlignSettingsColumn, including the scroll bar lane.
            var column = body;
            column.MaxWidth = 800;
            column.HorizontalAlignment = HorizontalAlignment.Left;
            column.Margin = new Thickness(0, 10, 0, 10);
            column.Spacing = 22;
            if (vm.Page is Route.GameOptions or Route.Launch or Route.GameAccount or Route.Sync)
                column.Margin = new Thickness(0, 12, 0, 16);
            if (vm.Page is Route.System or Route.DownloadSettings or Route.BackupSettings)
                column.Margin = new Thickness(0, 25, 0, 10);
            viewer.SizeChanged += (_, e) =>
            {
                if (e.NewSize.Width > 12) column.Width = Math.Min(800, e.NewSize.Width - 12);
            };
        }
        else if (vm.Page is Route.Java or Route.GameJava or Route.JavaDownload)
        {
            body.Margin = new Thickness(0, 6, 0, 13);
            body.Spacing = 14;
        }
        else if (vm.Page is Route.Language or Route.Experiments)
        {
            body.Margin = new Thickness(25, 16, 25, 20);
            body.Spacing = 22;
        }
        if (Data.VisualMode != 2) FadeScrollEdges(viewer);
        var scrollTo = SmoothScroll(viewer);
        scrollHome = () => scrollTo(default);
        viewer.ScrollChanged += (sender, _) =>
        {
            if (ReferenceEquals(sender, viewer) && backToTop != null) backToTop.IsVisible = !InWorldPreview && viewer.Offset.Y > 160;
        };
        documentHost = new Grid { MaxWidth = 920, Children = { viewer } };
        documentHost.Classes.Add("workspaceBody");
        Grid.SetRow(documentHost, 1);
        pane.Children.Add(documentHost);
        Grid.SetColumn(pane, 1);
        grid.Children.Add(pane);
        Switch(new Scene(grid, left, headerRow, documentHost, group, current));
        try
        {
            switch (vm.Page)
            {
                case Route.Instances: InstancesPage(); break;
                case Route.Install: InstallPage(); break;
                case Route.Mod or Route.Modpack or Route.Map or Route.ResourcePack or Route.Shader or Route.Datapack: SearchPage(); break;
                case Route.Favorites: FavoritesPage(); break;
                case Route.Detail: DetailPage(scrollTo); break;
                case Route.Tasks: TasksPage(); break;
                case Route.JavaDownload: Add(JavaDownloadSettings(vm.Selected?.Java ?? 17)); break;
                case Route.Link or Route.Join or Route.Component: RoomPage(); break;
                case >= Route.Overview and <= Route.Clone: InstancePage(); break;
                case >= Route.Launch and <= Route.Updates: SettingsPage(); break;
                case >= Route.Agent and <= Route.About: MorePage(); break;
            }
        }
        catch (Exception e) { Add(Card(Hint(e.GetBaseException().Message))); }
    }
}
