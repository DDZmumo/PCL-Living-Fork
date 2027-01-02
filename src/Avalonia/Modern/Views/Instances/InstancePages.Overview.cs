// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class InstancePages : WorkspacePage
{
    private static readonly (string Label, string? Id)[] BlockChoices =
    [
        ("自动", null), ("圆石", "CobbleStone"), ("命令方块", "CommandBlock"), ("金块", "GoldBlock"),
        ("草方块", "Grass"), ("土径", "GrassPath"), ("铁砧", "Anvil"), ("红石块", "RedstoneBlock"),
        ("红石灯（开）", "RedstoneLampOn"), ("红石灯（关）", "RedstoneLampOff"), ("鸡蛋", "Egg"),
        ("布料（Fabric）", "Fabric"), ("狐狸（NeoForge）", "NeoForge")
    ];

    private static byte[]? DecodeUserIcon(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = LauncherWorkspace.OpenRegularFile(path);
        if (stream.Length is < 1 or > 4194304) throw new IOException("图标文件不能超过 4 MiB。");
        var raw = new byte[stream.Length];
        stream.ReadExactly(raw);
        token.ThrowIfCancellationRequested();
        return DecodeThumbnail(raw);
    }


    private async Task<string?> InstanceTextDialog(string title, string initial, int limit, CancellationToken page,
        string? prompt = null, string? placeholder = null)
    {
        if (TopLevel.GetTopLevel(deck) is not MainWindow owner) return null;
        var field = Edit(placeholder ?? title, initial);
        Avalonia.Automation.AutomationProperties.SetName(field, LauncherText.Get(placeholder ?? title));
        field.MaxLength = limit;
        Control body = prompt == null ? field : Stack(Text(prompt), field);
        bool accepted = await owner.ShowPanelAsync(title, body, "确定", focus: field, cancellation: page);
        return accepted && !page.IsCancellationRequested ? (field.Text ?? "").Trim() : null;
    }

    internal async Task RenameInstanceAsync(Instance game, string newName)
    {
        var page = Token;
        Pages.Worlds.CheckSelection(game, page);
        var id = Leaf(newName.Trim());
        if (id == game.Id) return;
        if (!await vm.Confirm("重命名实例", $"将「{game.Id}」改为「{id}」并同步重命名版本文件？")) return;
        Pages.Worlds.CheckSelection(game, page);
        var target = Child(game.Root, "versions/" + id);
        if (Data.Games.ContainsKey(target) && target != game.Folder)
            throw new IOException("目标名称已有独立设置，请使用其他名称。");
        var refresh = vm.AfterInstall(game.Root, id);
        var settings = Data.For(game);
        await vm.Job("重命名 " + game.Id, (_, ct) =>
        {
            InstanceMaintenance.Rename(game, id, ct);
            return Task.CompletedTask;
        }, async () =>
        {
            Data.Games.Remove(game.Folder);
            Data.Games[target] = settings;
            if (Data.Selections.GetValueOrDefault(game.Root) == game.Id) Data.Selections[game.Root] = id;
            await refresh();
            vm.TrySave();
        }, retryable: false, access: JobAccess.Copy(game, id));
    }

    private static void FrostFeedback(Button button, Control frost)
    {
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsPointerOverProperty || e.Property == InputElement.IsKeyboardFocusWithinProperty)
                frost.Opacity = button.IsPointerOver || button.IsKeyboardFocusWithin ? .82 : 1;
        };
    }

    private void OverviewPage(Instance game, GameSettings options)
    {
        var page = Token;
        var heading = Text(game.Id, 20, true);
        var logo = new Border { Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Center,
            Clip = new RectangleGeometry(new Rect(0, 0, 56, 56), 12, 12), Child = InstanceIcon(game, 56, page) };
        var detail = Hint("");
        detail.FontSize = 13;
        detail.Margin = new Thickness(0, 4, 0, 0);
        var tags = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void UpdateHeader()
        {
            string info = string.IsNullOrWhiteSpace(options.Notes)
                ? $"正式版 {game.Version}" + (!game.HasLoader && game.OptiFine == null ? "" : ", " + game.Loader)
                : options.Notes;
            var parts = info.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            tags.Children.Clear();
            tags.IsVisible = parts.Length > 0 && parts.All(p => p.Length <= 32 && p.Any(char.IsDigit));
            detail.Text = info;
            detail.IsVisible = !tags.IsVisible;
            if (!tags.IsVisible) return;
            foreach (var part in parts)
            {
                var tag = Chip(part, 12, tags.Children.Count == 0);
                if (tags.Children.Count > 0) ((TextBlock)tag.Child!).Classes.Add("muted");
                tag.Padding = new Thickness(9, 3);
                tag.CornerRadius = new CornerRadius(10);
                tag.Margin = new Thickness(0, 0, 6, 0);
                tags.Children.Add(tag);
            }
        }
        UpdateHeader();
        var header = Leading(logo, Lines(0, heading, detail, tags), 18);
        header.MinHeight = 64;
        var tiles = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -10, 0) };
        var meters = new List<(TextBlock Value, string Folder, Func<string, bool> Filter)>();
        void Count(string label, Route route, string folder, Func<string, bool> filter)
        {
            var value = SingleLine("—", 22, true);
            var button = Nav(label, route);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 0, 10, 0);
            button.Padding = new Thickness(14, 8);
            button.Height = 72;
            button.MinWidth = 0;
            var glyph = Glyph(Icon(route));
            glyph.Height = glyph.Width = 14;
            glyph.Margin = default;
            glyph.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new DynamicResourceExtension("Muted"));
            var caption = SingleLine(label, 12);
            caption.Classes.Add("muted");
            var line = Leading(glyph, caption, 6);
            line.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(button, "打开" + label);
            Avalonia.Automation.AutomationProperties.SetName(button, label);
            var field = Stack(value, line);
            field.Spacing = 2;
            button.Content = field;
            button.SizeChanged += (_, e) =>
            {
                bool compact = e.NewSize.Width < 81;
                button.Padding = compact ? new Thickness(4, 6) : new Thickness(Math.Clamp((e.NewSize.Width - 62) / 2, 8, 14), 8);
                button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                glyph.IsVisible = !compact;
                line.ColumnSpacing = compact ? 0 : 6;
                caption.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                value.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            };
            tiles.Children.Add(button);
            meters.Add((value, folder, filter));
        }
        static bool Pack(string p) => Directory.Exists(p) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        Count("Mod", Route.Mods, "mods", p => File.Exists(p) && (p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
            p.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));
        Count("资源包", Route.Packs, "resourcepacks", Pack);
        Count("光影包", Route.Shaders, "shaderpacks", Pack);
        Count("存档", Route.Saves, "saves", Directory.Exists);
        Count("截图", Route.Screenshots, "screenshots", p => File.Exists(p) &&
            Path.GetExtension(p).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg");
        var block = Stack(header, tiles);
        block.Spacing = 20;
        var hero = new GlassPanel { CornerRadius = new(16), Padding = new Thickness(22.8, 20.8), Child = block };
        Add(hero);
        _ = Guard(async () =>
        {
            var counts = await Task.Run(() => meters.Select(item =>
            {
                page.ThrowIfCancellationRequested();
                try
                {
                    var dir = DataFolder(game, item.Folder);
                    if (!Directory.Exists(dir)) return "0";
                    int count = 0;
                    foreach (var file in Directory.EnumerateFileSystemEntries(dir))
                    {
                        page.ThrowIfCancellationRequested();
                        if (!Path.GetFileName(file).StartsWith('.') && new FileInfo(file).LinkTarget == null && item.Filter(file)) count++;
                    }
                    return count.ToString();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return "—"; }
            }).ToArray(), page);
            page.ThrowIfCancellationRequested();
            if (!ReferenceEquals(vm.Selected, game)) return;
            for (int i = 0; i < counts.Length; i++) meters[i].Value.Text = counts[i];
        });
        var shortcuts = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -10, 0) };
        void Shortcut(string label, Route route, string? folder)
        {
            var button = Btn(label, () =>
            {
                page.ThrowIfCancellationRequested();
                if (!ReferenceEquals(vm.Selected, game)) throw new IOException("实例已切换。");
                if (folder == null) vm.Services.Files.OpenFolder(game.Folder);
                else Open(DataFolder(game, folder));
            });
            var mark = Glyph(Icon(route));
            mark.Width = mark.Height = 20;
            mark.Margin = default;
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            var caption = SingleLine(label, 13);
            caption.TextAlignment = TextAlignment.Center;
            var content = Stack(mark, caption);
            content.Spacing = 8;
            button.Height = 78;
            button.MinWidth = 0;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.VerticalContentAlignment = VerticalAlignment.Stretch;
            button.Padding = button.BorderThickness = default;
            button.Margin = new Thickness(0, 0, 10, 0);
            var frost = new GlassPanel { CornerRadius = new(8), IsHitTestVisible = false };
            button.Content = new Grid { Children = { frost, new Border { Child = content, Padding = new Thickness(10, 8) } } };
            ToolTip.SetTip(button, label);
            Avalonia.Automation.AutomationProperties.SetName(button, label);
            FrostFeedback(button, frost);
            shortcuts.Children.Add(button);
        }
        Shortcut("版本文件夹", Route.Instances, null);
        Shortcut("存档文件夹", Route.Saves, "saves");
        if (game.HasLoader) Shortcut("Mod 文件夹", Route.Mods, "mods");
        Shortcut("截图文件夹", Route.Screenshots, "screenshots");
        var links = Stack(Badge("快捷方式"), shortcuts);
        links.Spacing = 8;
        Add(links);
        void GroupBox(string label, params Control[] controls)
        {
            var section = SectionBox(label, controls);
            section.Margin = default;
            Add(section);
        }

        var iconLabels = BlockChoices.Select(c=>c.Label).ToList();
        iconLabels.Insert(1, "自定义...");
        int iconIndex = Array.FindIndex(BlockChoices, c => c.Id != null && options.DisplayIcon == "Blocks/" + c.Id + ".png");
        var choice = Combo(iconLabels);
        choice.SelectedIndex = options.DisplayIcon?.StartsWith("local:", StringComparison.Ordinal) == true ? 1 :
            iconIndex > 0 ? iconIndex + 1 : 0;
        var savedIcon = choice.SelectedIndex;
        Button editIcon = null!;
        Grid iconPicker = null!;
        editIcon = Symbol(Filled(LegacyBaseIcons.IconButtonEdit), "更换图标", () => _ = Guard(Custom));
        editIcon.IsVisible = savedIcon == 1;
        iconPicker = Pair(choice, editIcon);
        iconPicker.ColumnSpacing = editIcon.IsVisible ? 8 : 0;
        async Task Custom()
        {
            if (await Pick("选择实例图标", "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp") is not { } source) return;
            var bytes = await Task.Run(() => DecodeUserIcon(source, page), page);
            if (bytes == null) return;
            page.ThrowIfCancellationRequested();
            var root = Child(DesktopPaths.Data, "instance-icons");
            Directory.CreateDirectory(root);
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var path = Child(root, key + ".png");
            if (!File.Exists(path))
            {
                string temp = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    await File.WriteAllBytesAsync(temp, bytes, page);
                    File.Move(temp, path);
                }
                finally { File.Delete(temp); }
            }
            SetIcon("local:" + key);
        }
        void SetIcon(string? value)
        {
            if (page.IsCancellationRequested || !ReferenceEquals(game, vm.Selected)) return;
            var old = options.DisplayIcon;
            options.DisplayIcon = value;
            if (!vm.TrySave()) { options.DisplayIcon = old; return; }
            savedIcon = choice.SelectedIndex;
            editIcon.IsVisible = savedIcon == 1;
            iconPicker.ColumnSpacing = editIcon.IsVisible ? 8 : 0;
            logo.Child = InstanceIcon(game, 56, page);
            vm.RefreshInstanceIcon();
        }
        choice.SelectionChanged += (_, _) =>
        {
            int index = choice.SelectedIndex;
            if (index < 0 || index == savedIcon) return;
            _ = Guard(async () =>
            {
                try
                {
                    if (index == 1) await Custom();
                    else SetIcon(index == 0 ? null : "Blocks/" + BlockChoices[index - 1].Id + ".png");
                }
                finally { if (!page.IsCancellationRequested) choice.SelectedIndex = savedIcon; }
            });
        };
        var groups = Combo(["自动", "从版本列表中隐藏", "可安装 Mod 的版本", "常规版本", "不常用版本", "愚人节版本"]);
        var selected = groups.SelectedIndex = options.Hidden ? 1 : Math.Clamp(options.DisplayGroup, 0, 5);
        groups.SelectionChanged += (_, _) =>
        {
            int index = groups.SelectedIndex;
            if (index < 0 || index == selected) return;
            _ = Guard(async () =>
            {
                groups.IsEnabled = false;
                try
                {
                    if (index == 1 && !await vm.Confirm("从版本列表中隐藏", "在实例列表按 F11 可再次查看隐藏的版本。确定隐藏吗？")) return;
                    page.ThrowIfCancellationRequested();
                    var original = (options.Hidden, options.DisplayGroup);
                    options.Hidden = index == 1;
                    options.DisplayGroup = index;
                    if (vm.TrySave()) selected = index;
                    else (options.Hidden, options.DisplayGroup) = original;
                }
                finally { groups.SelectedIndex = selected; groups.IsEnabled = true; }
            });
        };
        var rename = AsyncBtn("重命名", async () =>
        {
            if (await InstanceTextDialog("重命名版本", game.Id, 100, page) is { } next) await RenameInstanceAsync(game, next);
        });
        var description = AsyncBtn("修改描述", async () =>
        {
            if (await InstanceTextDialog("修改版本描述", options.Notes, 300, page,
                "修改版本的描述文本，留空则使用 PCL 的默认描述。", "默认描述") is not { } next) return;
            var old = options.Notes;
            options.Notes = next;
            if (vm.TrySave()) UpdateHeader();
            else options.Notes = old;
        });
        var starCaption = Text(options.Pinned ? "从收藏夹中移除" : "加入收藏夹", 13.5);
        var star = Btn("", () =>
        {
            options.Pinned = !options.Pinned;
            if (vm.TrySave()) starCaption.Text = LauncherText.Get(options.Pinned ? "从收藏夹中移除" : "加入收藏夹");
            else options.Pinned = !options.Pinned;
        });
        star.Content = starCaption;
        var edit = Row(rename, description, star);
        edit.Spacing = 8;
        foreach (var b in edit.Children.OfType<Button>()) SizeCommand(b);
        void SizeCommand(Button button)
        {
            button.MinWidth = 88;
            button.FontSize = 13.5;
            button.Padding = new Thickness(14, 0);
        }
        var editRow = Setting("名称与描述", "修改版本名会重命名版本文件夹。", edit);
        edit.MaxWidth = double.PositiveInfinity;
        editRow.ColumnDefinitions[1].Width = GridLength.Auto;
        editRow.SizeChanged += (_,e) =>
        {
            bool vertical = e.NewSize.Width < 540;
            edit.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            edit.Spacing = vertical ? 4 : 8;
        };
        GroupBox("个性化",
            Setting("图标", "在版本列表和主页上显示的图标。", iconPicker),
            Setting("分类", "版本在列表中归入哪一组，也可以隐藏它。", groups), editRow);
        var repair = AsyncBtn("开始补全", () =>
        {
            Pages.Worlds.CheckSelection(game, page);
            return vm.Job("补全 " + game.Id, (p, ct) => GameFilePreparation.PrepareAsync(game, Data.Parallelism, p, ct, verify: true, javaSource: vm.Services.Java), access: JobAccess.Update(game));
        });
        repair.Classes.Add("toolWarning");
        SizeCommand(repair);
        var export = AsyncBtn("导出", () => Pages.Launch.ExportLaunchScriptAsync(game));
        SizeCommand(export);
        export.IsEnabled = vm.LaunchScripts != null && !PackGuard.Locked(PackFeature.Export);
        GroupBox("管理",
            Setting("补全文件", "校验依赖文件，重新下载缺失的文件和资源索引。游戏缺少音效时可以试试。", repair),
            Setting("导出启动脚本", vm.LaunchScripts is { } scripts ? $"生成 .{scripts.Extension} 脚本，不打开启动器窗口也能启动这个版本。" : "当前宿主不支持导出脚本。", export));
        var remove = AsyncBtn("删除", () => TrashInstance(game));
        remove.IsEnabled = !PackGuard.Locked(PackFeature.Delete);
        SizeCommand(remove);
        remove.Classes.Add("toolDanger");
        var warningPanel = new Border { CornerRadius = new(12), BorderThickness = new(1),
            BorderBrush = new SolidColorBrush(Color.Parse(vm.Dark ? "#3CFF6961" : "#36D70015")),
            Background = new SolidColorBrush(Color.Parse(vm.Dark ? "#1EFF453A" : "#14FF3B30")),
            Padding = new Thickness(16, 2),
            Child = Setting("删除版本", "版本文件夹中的资源、配置和独立存档会一并移入回收站。", remove) };
        var dangerTitle = Badge("危险操作");
        ((TextBlock)dangerTitle.Child!).Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        var danger = Stack(dangerTitle, warningPanel);
        danger.Spacing = 8;
        Add(danger);
    }

    internal Control GameDirectorySection(Instance game)
    {
        var page = Token;
        var pick = Combo(["开启", "不启用"]);
        int selected = pick.SelectedIndex = game.Isolated ? 0 : 1;
        pick.SelectionChanged += (_, _) =>
        {
            int next = pick.SelectedIndex;
            if (next < 0 || next == selected) return;
            _ = Guard(async () =>
            {
                pick.IsEnabled = false;
                try
                {
                    Pages.Worlds.CheckSelection(game, page);
                    string directory = game.Isolated ? game.Root : game.Folder;
                    if (!await vm.Confirm("更改版本隔离", $"「{game.Id}」将改用以下目录：\n{directory}\n\n不会移动已有存档、模组或配置。切换后显示的内容可能不同。")) return;
                    Pages.Worlds.CheckSelection(game, page);
                    await vm.Job("更改版本隔离", (_, ct) =>
                    {
                        InstanceMaintenance.SetIsolation(game, !game.Isolated, ct);
                        return Task.CompletedTask;
                    }, vm.RefreshAsync, retryable: false, access: new JobAccess(InstanceOperation.Update, game.Folder, game.Root));
                }
                finally
                {
                    if (!page.IsCancellationRequested) { pick.SelectedIndex = selected; pick.IsEnabled = true; }
                }
            });
        };
        var row = Setting("版本隔离", "开启后，此版本使用独立的存档、Mod 和配置文件夹。", pick);
        ToolTip.SetTip(pick, game.Data);
        return row;
    }
}
