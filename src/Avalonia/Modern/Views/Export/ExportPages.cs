// SPDX-License-Identifier: MPL-2.0
// Adapted from PageInstanceExport and GlassExportGroups for the desktop workspace.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class ExportPages : WorkspacePage
{
    internal ExportPages(WorkspacePages pages) : base(pages) { }

    private const double StepRailWidth = 48;
    private const double StepGap = 18;

    // Shared by export and clone, matching GlassStepCard's 48 DIP rail. The connector
    // spans the full measured content, including the gap below a collapsed section.
    internal static Grid ExportStep(int step, string title, Control? content, string? description = null, Control? extra = null)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,*") };
        grid.ColumnDefinitions[0].Width = new GridLength(StepRailWidth);
        if (step == 1) grid.Margin = new Thickness(0, 15, 0, 0);
        if (step != 3)
        {
            var line = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 34, 0, -2), Opacity = .35 };
            line.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Ink"));
            grid.Children.Add(line);
        }
        var number = Text(step.ToString(), 14, true);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        if (step == 1) number.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Contrast"));
        var badge = Surface(number, step == 1 ? "Action" : "Picked", 16);
        badge.Width = badge.Height = 32;
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Margin = new Thickness(0, 2, 0, 0);
        grid.Children.Add(badge);
        var heading = Text(title, 16, true);
        var stack = Lines(0, extra == null ? heading : Pair(heading, extra));
        if (!string.IsNullOrEmpty(description))
        {
            var note = Hint(description);
            note.FontSize = 12.5;
            note.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(note);
        }
        if (content != null)
        {
            content.Margin = new Thickness(0, 14, 0, 0);
            stack.Children.Add(content);
        }
        var radius = new CornerRadius(14);
        var card = new GlassPanel { CornerRadius = radius, Child = stack, Padding = new Thickness(21, 17, 21, 19) };
        var frame = new Grid { Margin = new Thickness(0, 0, 0, StepGap), Children = { card } };
        double restingEdge = step == 1 ? .35 : 0;
        var edge = new Border { CornerRadius = radius, BorderThickness = new Thickness(1),
            Opacity = restingEdge, IsHitTestVisible = false };
        edge.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Ink"));
        frame.Children.Add(edge);
        // Keep the first disc primary. Show which step currently owns keyboard
        // focus without moving any controls or displacing the connector.
        var focus = new Motion(frame, restingEdge, .22, 1, value => edge.Opacity = Motion.Unit(value));
        grid.PropertyChanged += (_, e) =>
        {
            if (e.Property != InputElement.IsKeyboardFocusWithinProperty) return;
            bool snap = grid.DataContext is not Workbench { Data.Motion: true, Data.VisualMode: not 2 };
            focus.To(grid.IsKeyboardFocusWithin ? .6 : restingEdge, snap);
        };
        Grid.SetColumn(frame, 1);
        grid.Children.Add(frame);
        AutomationProperties.SetName(grid, $"第 {step} 步 · {title}");
        return grid;
    }

    internal void ExportPage(Instance game)
    {
        var token = Token;
        // PanAllBack is centered at 830 DIP. The 800 DIP settings column and
        // footer align to its left, not to the center of the full settings pane.
        var viewport = documentHost;
        var column = body;
        viewport.MaxWidth = 830;
        viewport.RowDefinitions = new("*,Auto");
        body.Spacing = 0;
        // PageInstanceExport reserves 10 DIP above the list and 15 above step one.
        body.Margin = new Thickness(0, 10, 0, 0);
        var name = Edit(game.Id);
        var version = Edit("1.0.0");
        name.Height = version.Height = 38;
        name.Padding = version.Padding = new Thickness(12, 0);
        name.MaxLength = 128;
        version.MaxLength = 64;
        name.GotFocus += (_, _) =>
        {
            if (!string.IsNullOrEmpty(name.Text)) return;
            name.Text = game.Id;
            name.CaretIndex = game.Id.Length;
        };
        string PackName() => string.IsNullOrWhiteSpace(name.Text) ? game.Id : name.Text.Trim();
        string FileStem() => $"{PackName()} {version.Text?.Trim()}".Trim();
        AutomationProperties.SetName(name, "整合包名称");
        AutomationProperties.SetName(version, "整合包版本");
        byte[]? icon = null;
        var artwork = new Border { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
        Button clear = null!;
        clear = Symbol("M1,1 L11,11 M11,1 L1,11", "恢复实例图标", () => SetIcon(null));
        clear.Width = clear.Height = 24;
        clear.MinHeight = 0;
        clear.Margin = new Thickness(3);
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.VerticalAlignment = VerticalAlignment.Top;
        if (clear.Content is Control cross) cross.Width = cross.Height = 10;
        void SetIcon(byte[]? bytes)
        {
            icon = bytes;
            clear.IsVisible = icon != null;
            if (bytes == null) { artwork.Child = Pages.Instances.InstanceIcon(game, 64, token); return; }
            var picture = new Image { Width = 64, Height = 64, Stretch = Stretch.Uniform };
            ViewportImage.Load(picture, token, _ => Task.FromResult<byte[]?>(bytes));
            artwork.Child = picture;
        }
        SetIcon(null);
        var choose = AsyncBtn("选择图片", async () =>
        {
            if (await Pick("整合包图标", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } path) return;
            var png = await Task.Run(() => DecodeThumbnail(ExportCatalog.ReadBounded(path, 8 << 20)), token);
            token.ThrowIfCancellationRequested();
            SetIcon(png);
        });
        var chooseLabel = Text("选择图片", 12);
        chooseLabel.HorizontalAlignment = HorizontalAlignment.Center;
        choose.Content = Lines(6, artwork, chooseLabel);
        var press = new Motion(choose, 0, .16, 1, p => artwork.Opacity = chooseLabel.Opacity = 1 - .2 * p);
        choose.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.IsPressedProperty || e.Property == Control.IsEnabledProperty)
                press.To(choose.IsEnabled && choose.IsPressed ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
        };
        choose.CornerRadius = new(10);
        choose.Height = 108;
        choose.Width = 112;
        choose.Padding = default;
        choose.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Field"));
        ToolTip.SetTip(choose, "选择图片，仅用于本次导出。PNG、JPEG 或 WebP，最大 8 MB、2048 × 2048 像素。");
        AutomationProperties.SetName(choose, "整合包图标");
        var selector = Lines(6, Text("整合包图标"), new Grid { Children = { choose, clear } });
        selector.Width = 112;
        selector.HorizontalAlignment = HorizontalAlignment.Left;
        selector.VerticalAlignment = VerticalAlignment.Top;
        var fields = Lines(10, Lines(6, Text("整合包名称"), name), Lines(6, Text("整合包版本"), version));
        var identity = Leading(selector, fields, 18);
        identity.RowDefinitions = new("Auto,Auto");
        identity.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 268;
            Grid.SetColumn(fields, narrow ? 0 : 1);
            Grid.SetRow(fields, narrow ? 1 : 0);
            Grid.SetColumnSpan(fields, narrow ? 2 : 1);
            identity.RowSpacing = narrow ? 10 : 0;
        };
        var info = ExportStep(1, "整合包信息", identity, "设置整合包的名称和版本，不会修改当前实例。");
        // The WPF two-line identity form measures 232 DIP at all standard widths.
        // Keep it a minimum so wrapping or a stacked editor can grow the card.
        info.MinHeight = 232 + StepGap;
        var list = Lines(0);
        var privateFolder = Path.Combine(DesktopPaths.Data, "exports", "private");
        var createBackup = AsyncBtn("备份实例目录", async () =>
        {
            RequireIdle();
            if (!await vm.Confirm("创建私人备份", "此备份可能含有账号和个人数据。请仅保存在你信任的本地目录。\n" + privateFolder)) return;
            token.ThrowIfCancellationRequested();
            RequireIdle();
            if (game != vm.Selected) throw new IOException("实例已切换，请刷新后重试。");
            await vm.Job("私人备份 " + game.Id, (_, ct) => Backup(game.Folder, privateFolder, ct),
                access: JobAccess.Snapshot(game));
        });
        var openBackup = Btn("打开备份目录", () => Open(privateFolder));
        createBackup.Margin = new Thickness(0, 0, 6, 6);
        openBackup.Margin = new Thickness(0, 0, 0, 6);
        var backup = Card(Caption("私人备份", "单独备份整个实例目录，可能包含登录信息、配置和存档。请勿分享此 ZIP。"),
            Hint((game.Isolated ? "" : "不包含共用游戏目录。") + BackupLimits),
            new WrapPanel { Children = { createBackup, openBackup } });
        backup.Margin = new Thickness(StepRailWidth, 0, 0, 10);
        backup.Padding = new Thickness(21, 17, 21, 19);
        body.Children.AddRange([info, list, backup]);
        Cascade([info]);

        Func<Task>? submit = null;
        var start = AsyncBtn("开始导出", () => submit?.Invoke() ?? Task.CompletedTask, true);
        start.IsEnabled = false;
        var glyph = Glyph(Icon(Route.Export));
        glyph.Margin = default;
        var caption = Text("开始导出", 14, true);
        start.Content = Row(glyph, caption);
        start.Padding = new Thickness(14, 6);
        AutomationProperties.SetName(start, "开始导出");
        var preview = SingleLine("", 14, true);
        var details = SingleLine("正在检查可导出的游戏文件…", 12);
        details.Classes.Add("muted");
        var labels = Lines(3, preview, details);
        var actions = Pair(labels, start);
        actions.ColumnSpacing = 12;
        actions.RowDefinitions = new("Auto,Auto");
        var footer = new GlassPanel { CornerRadius = new(14), MinHeight = 58, Margin = new Thickness(StepRailWidth, 8, 12, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 10), Child = actions };
        void FitFooter()
        {
            if (column.Bounds.Width <= StepRailWidth || viewport.Bounds.Width <= 0) return;
            footer.Width = column.Bounds.Width - StepRailWidth;
            bool narrow = footer.Width < 300;
            Grid.SetColumnSpan(labels, narrow ? 2 : 1);
            Grid.SetColumn(start, narrow ? 0 : 1);
            Grid.SetRow(start, narrow ? 1 : 0);
            Grid.SetColumnSpan(start, narrow ? 2 : 1);
            start.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            actions.RowSpacing = narrow ? 6 : 0;
        }
        // The viewport keeps resizing after the left-aligned column reaches 800.
        column.SizeChanged += (_, _) => FitFooter();
        viewport.SizeChanged += (_, _) => FitFooter();
        Grid.SetRow(footer, 1);
        viewport.Children.Add(footer);
        var owner = vm;
        void UpdateAvailability()
        {
            bool idle = !owner.Running && !owner.Working;
            actions.IsEnabled = idle;
            createBackup.IsEnabled = idle;
            ToolTip.SetTip(footer, idle ? null : "请先退出游戏并等待任务结束。");
        }
        void BusyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!token.IsCancellationRequested && e.PropertyName is nameof(Workbench.Working) or nameof(Workbench.Running))
                UpdateAvailability();
        }
        owner.PropertyChanged += BusyChanged;
        token.Register(() => owner.PropertyChanged -= BusyChanged);
        UpdateAvailability();
        void UpdatePreview()
        {
            preview.Text = FileStem();
            ToolTip.SetTip(preview, preview.Text);
        }
        name.TextChanged += (_, _) => UpdatePreview();
        version.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        _ = LoadInto(list, async () =>
        {
            ExportCatalog catalog;
            details.Text = LauncherText.Get("正在检查可导出的游戏文件…");
            try { catalog = await Task.Run(() => ExportCatalog.Scan(game, token), token); }
            catch
            {
                if (!token.IsCancellationRequested) details.Text = LauncherText.Get("读取失败，请重试。");
                throw;
            }
            token.ThrowIfCancellationRequested();
            var items = catalog.Items;
            var selected = items.Where(x => x.Default).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            var summary = Hint("");
            var groups = Lines(0);
            var format = Combo(["MRPACK", "ZIP"]);
            var delivery = CreateDeliveryEditor(format);
            var hosted = new ToggleButton { Classes = { "switch" }, IsChecked = false };
            AutomationProperties.SetName(hosted, "仅从 Modrinth 下载资源文件");
            var compression = Combo(["标准压缩", "快速压缩"]);
            var reset = new Button { Content = LauncherText.Get("重置"), Classes = { "slim" }, IsVisible = false };
            reset.Click += (_, _) =>
            {
                selected.Clear();
                selected.UnionWith(items.Where(x => x.Default).Select(x => x.Key));
                BuildGroups();
            };
            void UpdateSummary()
            {
                var chosen = items.Where(x => selected.Contains(x.Key)).ToArray();
                var size = InstanceResourceDetailsRules.FormatSize(chosen.Sum(x => x.Size));
                summary.Text = $"已选 {chosen.Sum(x => x.Count):N0} 个文件  ·  原始大小 {size}" +
                    (chosen.Any(x => x.Personal) ? "  ·  包含个人内容" : "");
                details.Text = $"{format.SelectedItem}  ·  {delivery.Mode.SelectedItem}" +
                    (chosen.Any(x => x.Personal) ? "  ·  包含个人内容" : !game.Isolated ? "  ·  共用目录" : "");
                ToolTip.SetTip(details, summary.Text + (game.Isolated ? "" : "\n共用游戏目录，可能包含其他实例的模组和资源。"));
                reset.IsVisible = items.Any(x => x.Default != selected.Contains(x.Key));
            }
            void BuildGroups()
            {
                groups.Children.Clear();
                var gameLabel = Text("游戏与资源", 12, true);
                gameLabel.Margin = new Thickness(0, 0, 0, 4);
                groups.Children.Add(gameLabel);
                groups.Children.Add(ExportGroupRow(game, catalog, ExportGroup.GameSettings,
                    items.Where(x => x.Group == ExportGroup.GameSettings).ToArray(), selected, UpdateSummary, token));
                var sets = items.Where(x => x.Group != ExportGroup.GameSettings).GroupBy(x => x.Group switch
                {
                    ExportGroup.DisabledMods or ExportGroup.ModSettings or ExportGroup.PackData => ExportGroup.Mods,
                    ExportGroup.ShaderSettings => ExportGroup.ShaderPacks,
                    _ => x.Group
                });
                bool personal = false;
                foreach (var group in sets)
                {
                    if (!personal && group.First().Personal)
                    {
                        personal = true;
                        var heading = Text("个人内容", 12, true);
                        heading.Margin = new Thickness(0, 15, 0, 4);
                        groups.Children.Add(heading);
                    }
                    else groups.Children.Add(Divider());
                    groups.Children.Add(ExportGroupRow(game, catalog, group.Key, group.ToArray(), selected, UpdateSummary, token));
                }
                UpdateSummary();
            }
            BuildGroups();
            var contents = ExportStep(2, "导出内容列表", groups, extra: reset);
            delivery.Mode.SelectionChanged += (_, _) => UpdateSummary();
            format.SelectionChanged += (_, _) => UpdateSummary();
            var result = Stack();
            result.IsVisible = false;
            ExportOptions Options() => new(PackName(), string.IsNullOrWhiteSpace(version.Text) ? "1.0.0" : version.Text.Trim(), icon,
                hosted.IsChecked == true, compression.SelectedIndex == 1, delivery.Delivery, delivery.Rules());
            var read = AsyncBtn("读取配置", async () =>
            {
                if (await Pick("读取导出配置", "*.txt") is not { } path) return;
                var preset = await Task.Run(() => catalog.ReadConfiguration(path, token), token);
                token.ThrowIfCancellationRequested();
                name.Text = preset.Options.Name;
                version.Text = preset.Options.Version;
                format.SelectedIndex = preset.Zip ? 1 : 0;
                delivery.Load(preset.Options);
                hosted.IsChecked = preset.Options.Hosted;
                compression.SelectedIndex = preset.Options.Fast ? 1 : 0;
                selected.Clear();
                selected.UnionWith(preset.Selection);
                BuildGroups();
                vm.Notify($"已读取配置，匹配 {selected.Count} 项。请核对导出内容。");
            });
            var save = AsyncBtn("保存配置", async () =>
            {
                var preset = new ExportConfiguration(Options() with { IconPng = null }, format.SelectedIndex == 1, selected.ToArray());
                if (await SaveExportAs("export_config", "txt", "保存导出配置") is not { } path) return;
                token.ThrowIfCancellationRequested();
                await Task.Run(() => catalog.SaveConfiguration(path, preset, token), token);
                vm.Notify("已保存导出配置。");
            });
            submit = async () =>
            {
                RequireIdle();
                var options = Options();
                var stem = FileStem();
                if (options.Name.Length == 0 || options.Version.Length == 0) throw new IOException("请填写整合包名称和版本。");
                var selection = selected.ToArray();
                int personal = items.Count(item => item.Personal && selected.Contains(item.Key));
                bool bundle = options.Delivery != ExportDelivery.Content;
                var extension = bundle || format.SelectedIndex == 1 ? "zip" : "mrpack";
                if (bundle)
                {
                    var distribution = ExportCatalog.DistributionSummary() ??
                        throw new IOException("请使用与目标系统匹配的独立预览版。Mac 随包功能仅支持本地构建的未签名测试应用。");
                    if (!await vm.Confirm("附带启动器", distribution + "。请检查资源分发许可和选中的个人内容。完整解压后启动，数据保存在独立配置中。" +
                        (options.Policy == null ? "" : "\n\n" + PackPolicyText.Summary(ModpackPolicy.Parse(options.Policy))))) return;
                }
                if (personal != 0 && !await vm.Confirm("包含个人内容", $"已选择 {personal} 项个人内容，可能包含存档、截图或服务器地址。仍要导出吗？")) return;
                token.ThrowIfCancellationRequested();
                var path = await SaveExportAs(stem, extension, "导出整合包");
                token.ThrowIfCancellationRequested();
                if (path == null) return;
                RequireIdle();
                if (game != vm.Selected) throw new IOException("实例已切换，请刷新后重试。");
                Reveal(result, false, true);
                result.Children.Clear();
                await vm.Job("导出整合包 " + options.Name, (p, ct) => catalog.WriteAsync(path, options, selection, p, ct),
                    () =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            result.Children.Add(Pair(Hint(path), Btn("打开所在目录", () => Open(Path.GetDirectoryName(path)!))));
                            Reveal(result, true);
                        }
                        return Task.CompletedTask;
                    }, access: JobAccess.Snapshot(game));
            };
            var settings = ExportStep(3, "打包设置", ExportSettings(game, format, hosted, compression, summary,
                catalog.Excluded, read, save, result, delivery.Panel));
            start.IsEnabled = true;
            Cascade([contents, settings]);
            return [contents, settings];
        }, token, ExportStep(2, "导出内容列表", Pages.Logs.LogBusy("正在检查可导出的游戏文件…")));
    }

    internal async Task<string?> SaveExportAs(string name, string extension, string title)
    {
        var suggestion = new string(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c)
            .Take(100).ToArray()).Trim(' ', '.');
        var file = await TopLevel.GetTopLevel(deck)!.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = LauncherText.Get(title), SuggestedFileName = suggestion + "." + extension,
            DefaultExtension = extension, FileTypeChoices =
                [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }]
        });
        if (file == null) return null;
        var path = file.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
        if (!Path.HasExtension(path)) path += "." + extension;
        if (!path.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用所选文件格式的扩展名。");
        return path;
    }
}
