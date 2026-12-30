// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private StackPanel InstallSelection(Release[] catalog, string id, Instance? source, string root,
        bool requestLoader, Action back, Border bottom, CancellationToken token)
    {
        var release = catalog.First(v => v.Id == id && v.Installable);
        var icon = Block(Channel.Stable, 32);
        var name = Edit("版本名称", "");
        name.MaxLength = 70;
        AutomationProperties.SetName(name, "版本名称");
        var previous = Symbol("M20,12 H4 M11,5 L4,12 11,19", "返回版本列表", back);
        previous.IsVisible = source == null;
        var location = Symbol(Icon(Route.Instances), "更改游戏目录", () => Go(Route.Instances));
        var settings = Symbol(Icon(Route.DownloadSettings), "下载设置", () => Go(Route.DownloadSettings));
        var nameCard = Card(Pair(Leading(Row(previous, icon), name), Row(location, settings)));
        var issue = Hint("");
        issue.Classes.Remove("muted");
        issue.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        issue.TextWrapping = TextWrapping.Wrap;
        var notice = Card(issue);
        var path = SingleLine(root, 12);
        path.Classes.Add("muted");
        ToolTip.SetTip(path, root);
        var info = Text("Minecraft " + id, 14, true);
        var meta = Card(Pair(info, path));
        var warning = Card(Hint("如果不安装 Fabric API，大多数 Mod 都会无法使用！"));
        var form = Stack(nameCard, notice, meta, warning);
        string? loader = null;
        CatalogFile? api = null;
        string lastSuggestion = "";
        int revision = 0;
        bool choosingDefault = false;
        var fabricValue = Hint("");
        var apiValue = Hint("");
        var fabricPanel = Stack();
        var apiPanel = Stack();
        var compatibility = Hint("");
        Button clearLoader = null!, clearApi = null!;
        GlassPanel apiCard = null!;
        clearLoader = Symbol("M5,5 L19,19 M19,5 L5,19", "清除 Fabric", ResetComponents);
        clearApi = Symbol("M5,5 L19,19 M19,5 L5,19", "清除 Fabric API", () => { api = null; Update(); });
        form.Children.Add(Component("Fabric", fabricValue, clearLoader, fabricPanel, () => LoadLoaders(false)));
        apiCard = Component("Fabric API", apiValue, clearApi, apiPanel, LoadApi);
        form.Children.Add(apiCard);
        if (source != null)
        {
            var versions = Combo(catalog.Where(x => x.Installable).Select(x => x.Id), id);
            versions.SelectionChanged += (_, _) =>
            {
                if (versions.SelectedItem is not string version || version == release.Id) return;
                release = catalog.First(v => v.Id == version);
                info.Text = "Minecraft " + version;
                ResetComponents();
            };
            form.Children.Insert(4, Card(Caption("安装为新实例", "保留原实例 " + source.Id + " 的存档与模组。"), versions));
        }
        compatibility.TextWrapping = TextWrapping.Wrap;
        form.Children.Add(compatibility);
        var caption = source == null ? "开始下载" : "安装为新实例";
        var start = AsyncBtn(caption, Start, true);
        var save = Glyph(Filled(LegacyBaseIcons.IconButtonSave));
        save.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new DynamicResourceExtension("Contrast"));
        save.Width = save.Height = 16;
        save.Margin = default;
        start.Content = Row(save, Text(caption, 14, true));
        start.Padding = new Thickness(24, 9);
        start.MinHeight = 42;
        start.CornerRadius = new CornerRadius(21);
        AutomationProperties.SetName(start, caption);
        bottom.Child = start;
        name.TextChanged += (_, _) => Validate();
        Enter(name, () => bottom.IsEnabled ? Start() : Task.CompletedTask);
        ResetComponents();
        if (requestLoader || source?.Fabric != null) _ = LoadLoaders(true);
        return form;

        GlassPanel Component(string label, TextBlock value, Button clear, StackPanel options, Func<Task> load)
        {
            options.IsVisible = false;
            var button = AsyncBtn(label, async () =>
            {
                if (options.IsVisible) { options.IsVisible = false; return; }
                if (options.Children.Count == 0) await load();
                else options.IsVisible = true;
            });
            button.Classes.Clear();
            button.Classes.Add("row");
            button.Height = 48;
            button.Padding = new Thickness(10, 0);
            var title = Leading(new Image { Source = Asset("Fabric"), Width = 30, Height = 30 }, Text(label, 15, true));
            var arrow = Glyph("M5,9 L12,16 19,9");
            arrow.Width = arrow.Height = 13;
            button.Content = Pair(title, Row(value, arrow));
            AutomationProperties.SetName(button, label);
            options.Margin = new Thickness(12, 0, 12, 8);
            var card = Card(Pair(button, clear), options);
            card.Padding = new Thickness(8, 6);
            return card;
        }

        void Validate()
        {
            try
            {
                Downloads.NewTarget(root, name.Text ?? "");
                notice.IsVisible = false;
                bottom.IsEnabled = !choosingDefault && form.IsEnabled;
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                issue.Text = error.Message;
                notice.IsVisible = true;
                bottom.IsEnabled = false;
            }
        }

        void Update()
        {
            string next = release.Id + (loader == null ? "" : "-Fabric " + loader);
            if (next == source?.Id) next += "-2";
            if (lastSuggestion.Length == 0 || name.Text == lastSuggestion) name.Text = next;
            lastSuggestion = next;
            icon.Source = Asset(loader == null ? "Grass" : "Fabric");
            fabricValue.Text = loader ?? "未选择";
            apiValue.Text = api?.Version ?? (loader == null ? "请先选择 Fabric" : "未选择");
            clearLoader.IsVisible = loader != null || choosingDefault;
            clearApi.IsVisible = api != null;
            apiCard.IsEnabled = loader != null;
            warning.IsVisible = loader != null && api == null;
            compatibility.Text = api != null
                ? "Fabric API 将与游戏一同安装到新的隔离实例。"
                : "当前支持原版、Fabric 和 Fabric API。其他加载器尚未接入。";
            Validate();
        }

        void ResetComponents()
        {
            revision++;
            choosingDefault = false;
            loader = null;
            api = null;
            fabricPanel.Children.Clear();
            apiPanel.Children.Clear();
            fabricPanel.IsVisible = apiPanel.IsVisible = false;
            Update();
        }

        async Task LoadLoaders(bool autoPick)
        {
            int request = ++revision;
            choosingDefault = autoPick;
            Update();
            fabricPanel.IsVisible = true;
            var panel = Stack();
            fabricPanel.Children.Clear();
            fabricPanel.Children.Add(panel);
            await LoadInto(panel, async () =>
            {
                var versions = await Downloads.Loaders(release.Id, token);
                if (token.IsCancellationRequested || request != revision) return [];
                if (versions.Length == 0) throw new IOException("没有适用的 Fabric 版本。");
                var choices = Combo(versions, loader ?? source?.Fabric);
                void Choose()
                {
                    if (token.IsCancellationRequested || choices.SelectedItem is not string selected) return;
                    choosingDefault = false;
                    loader = selected;
                    fabricPanel.IsVisible = false;
                    Update();
                }
                if (autoPick) Choose();
                return [Pair(choices, Btn("选择", Choose))];
            }, token);
        }

        async Task LoadApi()
        {
            var request = revision;
            apiPanel.IsVisible = true;
            await LoadInto(apiPanel, async () =>
            {
                var files = await Catalog.Files("fabric-api", release.Id, true, token);
                if (token.IsCancellationRequested || request != revision) return [];
                if (files.Length == 0) throw new IOException("没有适配此版本的 Fabric API。");
                var choices = Combo(files.Select(f => f.Version), api?.Version);
                return [Pair(choices, Btn("选择", () =>
                {
                    if (token.IsCancellationRequested || request != revision || choices.SelectedIndex < 0) return;
                    api = files[choices.SelectedIndex];
                    apiPanel.IsVisible = false;
                    Update();
                }))];
            }, token);
        }

        async Task Start()
        {
            Validate();
            if (!bottom.IsEnabled || token.IsCancellationRequested || vm.Root != root) return;
            RequireIdle();
            var target = name.Text!;
            var selected = release;
            var fabric = loader;
            var component = api;
            var workers = Data.Parallelism;
            bool isolated = component != null || source != null || Data.IsolateNewGame(fabric != null);
            bottom.IsEnabled = form.IsEnabled = false;
            try
            {
                await vm.Job("安装 " + target, (progress, ct) =>
                    Downloads.Install(root, target, selected.Id, fabric, workers, progress, ct,
                        isolated: isolated, selected: selected, fabricApi: component),
                    vm.AfterInstall(root, target), access: JobAccess.Install(root, target));
            }
            finally
            {
                if (!token.IsCancellationRequested) { form.IsEnabled = true; Validate(); }
            }
        }
    }
}
