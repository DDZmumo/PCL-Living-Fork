// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.UI.Shared;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void CheckCloneSelection(Instance game, CancellationToken page)
    {
        page.ThrowIfCancellationRequested();
        RequireIdle();
        if (vm.Root != game.Root || !ReferenceEquals(vm.Selected, game))
            throw new IOException("实例已切换，请重新选择。");
    }

    private async Task RefreshClonePage(Instance game, CancellationToken page)
    {
        if (vm.Root != game.Root) return;
        await vm.RefreshAsync();
        // Catalog refresh preserves a still-selected editor. Its displayed history or preview is now stale.
        if (!page.IsCancellationRequested && ReferenceEquals(vm.Selected, game)) vm.Redraw();
    }

    private static Grid CloneSetting(string title, string? description, Control editor)
    {
        var labels = Stack(Text(title, 14));
        labels.Spacing = 3;
        if (!string.IsNullOrEmpty(description)) labels.Children.Add(Hint(description));
        editor.HorizontalAlignment = HorizontalAlignment.Right;
        editor.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(editor, LauncherText.Get(title));
        var row = Pair(labels, editor);
        row.ColumnSpacing = 20;
        row.Margin = new Thickness(0, 11);
        row.MinHeight = 58;
        if (editor is TextBox or ComboBox)
        {
            editor.Width = 220;
            row.SizeChanged += (_, e) => editor.Width = Math.Clamp(e.NewSize.Width * .48, 96, 220);
        }
        return row;
    }

    private static ToggleButton CloneSwitch(string label)
    {
        var toggle = new ToggleButton { Classes = { "switch" }, IsChecked = false };
        Avalonia.Automation.AutomationProperties.SetName(toggle, LauncherText.Get(label));
        return toggle;
    }

    private static void SizeCloneCommand(Button command)
    {
        command.HorizontalAlignment = HorizontalAlignment.Left;
        command.MinWidth = 88;
        command.MinHeight = 34;
        command.FontSize = 13.5;
        command.Padding = new Thickness(14, 0);
    }

    private void ClonePage(Instance game)
    {
        var service = new CloneService();
        var page = Token;
        var owner = vm;
        Button? migrate = null;
        var catalog = vm.Versions;
        var name = Edit("副本名称", game.Id[..Math.Min(game.Id.Length, 85)] + " - 测试");
        name.MaxLength = 100;
        var saves = CloneSwitch("复制存档");
        var screens = CloneSwitch("复制截图");
        var servers = CloneSwitch("复制服务器列表");
        var warning = Hint("");
        warning.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        warning.Margin = new Thickness(0, 6, 0, 0);
        var create = AsyncBtn("创建测试副本", Create, true);
        SizeCloneCommand(create);
        create.Margin = new Thickness(0, 12, 0, 0);
        var current = Hint("当前版本：" + game.Id);
        current.FontSize = 12.5;
        current.Margin = new Thickness(0, 0, 0, 8);
        var fields = Stack(current,
            CloneSetting("副本名称", "副本会作为一个新版本出现在版本列表中。", name), Divider(),
            CloneSetting("复制存档", "用副本测试当前世界。副本中的世界进度不会自动迁移回原版本。", saves), Divider(),
            CloneSetting("复制截图", null, screens), Divider(),
            CloneSetting("复制服务器列表", "只复制 servers.dat 和 servers.dat_old，不复制账号登录资料。", servers),
            warning, create);
        fields.Spacing = 0;
        var origin = Stack();
        origin.Spacing = 12;
        var originPlate = Surface(origin, "Field", 10);
        originPlate.Padding = new Thickness(14, 12);
        originPlate.BorderThickness = new Thickness(.7);
        originPlate.IsVisible = false;
        body.Spacing = 0;
        body.Margin = new Thickness(0, 25, 0, 10);
        body.Children.Add(ExportStep(1, "创建测试副本", fields,
            "游戏本体、加载器、Mod、配置、按键、资源包和光影包会复制到独立目录。"));
        body.Children.Add(ExportStep(2, "在副本中测试", null,
            "在版本列表中选择副本并启动。可以放心升级 Mod、更换加载器或调整配置。"));
        body.Children.Add(ExportStep(3, "迁移回原版本", originPlate,
            "在测试副本的这个页面中预览变更：Mod、配置和游戏组件的差异会先列出，迁移前会保存原环境的还原点。"));

        void RefreshCommands()
        {
            var idle = !owner.Working && !owner.Running && ReferenceEquals(owner.Selected, game);
            create.IsEnabled = idle && !warning.IsVisible;
            if (migrate != null) migrate.IsEnabled = idle;
        }
        void OnBusyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!page.IsCancellationRequested && e.PropertyName is nameof(Workbench.Working) or nameof(Workbench.Running))
                RefreshCommands();
        }
        owner.PropertyChanged += OnBusyChanged;
        page.Register(() => owner.PropertyChanged -= OnBusyChanged);
        void ValidateName()
        {
            try
            {
                CloneService.Destination(game, name.Text ?? "");
                warning.Text = "";
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                warning.Text = e.Message == "同名实例已存在，请更改版本名称。"
                    ? "同名版本已存在，请使用新的测试版本名称。" : e.Message;
            }
            warning.IsVisible = !string.IsNullOrEmpty(warning.Text);
            RefreshCommands();
        }
        name.TextChanged += (_, _) => ValidateName();
        ValidateName();
        Enter(name, Create);
        async Task Create()
        {
            CheckCloneSelection(game, page);
            var id = name.Text ?? "";
            CloneService.Destination(game, id);
            var options = new CloneOptions(saves.IsChecked == true, screens.IsChecked == true, servers.IsChecked == true);
            var complete = vm.AfterInstall(game.Root, id);
            var source = Data.For(game);
            var preferences = new GameSettings
            {
                Java = source.Java, Memory = source.Memory, Fullscreen = source.Fullscreen,
                JavaMode = source.JavaMode, JavaRange = source.JavaRange,
                AutomaticMemory = source.AutomaticMemory, GarbageCollector = source.GarbageCollector
            };
            await vm.Job("创建测试副本 · " + id, (progress, token) =>
            {
                service.Create(game, id, options, token, progress);
                return Task.CompletedTask;
            }, async () =>
            {
                Data.Games[Path.Combine(game.Root, "versions", id)] = preferences;
                vm.Save();
                await complete();
            }, retryable: false, access: JobAccess.Copy(game, id));
        }

        _ = Guard(async () =>
        {
            Instance? source;
            try { source = await Task.Run(() => service.Original(game, catalog), page); }
            catch (Exception e) when (!page.IsCancellationRequested)
            {
                var issue = Text("副本来源记录不可用，无法自动迁移。请在资源管理器中检查版本目录。");
                ToolTip.SetTip(issue, e.Message);
                var unavailable = new Button { Content = LauncherText.Get("预览迁移到原版本"), IsEnabled = false,
                    Classes = { "slim", "primary" } };
                SizeCloneCommand(unavailable);
                origin.Children.AddRange([issue, unavailable]);
                originPlate.IsVisible = true;
                return;
            }
            if (source == null || page.IsCancellationRequested) return;
            var preview = Stack();
            preview.IsVisible = false;
            var inspect = AsyncBtn("预览迁移到原版本", async () =>
            {
                CheckCloneSelection(game, page);
                preview.Children.Clear();
                preview.IsVisible = false;
                ClonePreview? result = null;
                await vm.Job("预览测试副本变更", (progress, token) =>
                {
                    progress.Report(new(0, 0, "正在比较原环境和测试副本"));
                    result = service.Preview(game, source, token);
                    return Task.CompletedTask;
                }, retryable: false, access: CloneService.PairAccess(game, source));
                if (page.IsCancellationRequested || result == null) return;
                preview.IsVisible = true;
                preview.Children.Add(Hint(result.Changes.Count == 0 ? "测试副本与原环境没有可迁移的变化。" :
                    $"Minecraft {source.Version} → {game.Version} · 共 {result.Changes.Count} 项变更"));
                if (result.Changes.Count == 0) return;
                preview.Children.Add(new ViewportList<string>(path => Hint(path), 4) { ItemsSource = result.Changes });
                preview.Children.Add(AsyncBtn("保存还原点并迁移", async () =>
                {
                    CheckCloneSelection(game, page);
                    var shared = source.Isolated ? "" : "原版本使用共用游戏目录，变更会影响同目录的其他实例。\n";
                    if (!await vm.Confirm("迁移测试环境", $"将「{game.Id}」的 {result.Changes.Count} 项变更迁移到「{source.Id}」？\n" +
                        shared + "迁移前会保存原环境还原点。原存档、截图和服务器列表将保留。")) return;
                    CheckCloneSelection(game, page);
                    await vm.Job("迁移测试环境 · " + source.Id, (progress, token) =>
                    {
                        service.Apply(result, token, progress);
                        return Task.CompletedTask;
                    }, () => RefreshClonePage(game, page),
                        retryable: false, access: result.Access);
                }, true));
            }, true);
            originPlate.IsVisible = true;
            migrate = inspect;
            RefreshCommands();
            SizeCloneCommand(inspect);
            origin.Children.Add(Text("来源版本：" + source.Id + "\n迁移会先展示模组、配置和游戏组件的变化，并保存原环境还原点。原存档、截图和服务器列表保持当前内容。"));
            origin.Children.Add(inspect);
            origin.Children.Add(preview);
        });
    }
}
