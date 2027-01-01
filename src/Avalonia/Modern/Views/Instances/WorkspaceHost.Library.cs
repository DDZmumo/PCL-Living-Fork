// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private string instanceFilter = "";

    private async Task ChangeRoot(string path)
    {
        instanceFilter = "";
        await vm.ChangeFolderAsync(path);
    }

    internal MenuItem Menu(string title, string path, Func<Task> action)
    {
        var glyph = Glyph(path);
        glyph.Margin = default;
        glyph.Width = glyph.Height = 15;
        var item = new MenuItem { Header = LauncherText.Get(title), Icon = glyph };
        item.Click += async (_, _) => await Guard(action);
        return item;
    }

    private Action<bool>? dismissFolderMenu;
    private sealed record FolderCommand(string Label, string Icon, Func<Task> Run, bool Enabled = true);

    private void ShowFolderMenu(Button target, string name, List<FolderCommand> operations, Point? pointer)
    {
        if (TopLevel.GetTopLevel(target) is not Window window || !target.IsEffectivelyVisible ||
            target.TranslatePoint(default, deck) is not { } start || target.Bounds.Width <= 0) return;
        var row = new Rect(start, target.Bounds.Size);
        if (!row.Intersects(new Rect(deck.Bounds.Size))) return;
        dismissFolderMenu?.Invoke(false);
        var focusTarget = (target.Parent as Grid)?.Children.FirstOrDefault() as Button ?? target;
        var commands = Stack();
        commands.Spacing = 0;
        var menu = Surface(commands, "GlassPopup", 13);
        menu.Padding = new Thickness(6);
        menu.MinWidth = 174;
        menu.HorizontalAlignment = HorizontalAlignment.Left;
        menu.VerticalAlignment = VerticalAlignment.Top;
        menu.ZIndex = 100;
        KeyboardNavigation.SetTabNavigation(menu, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetAutomationId(menu, "Instances.FolderMenu");
        AutomationProperties.SetName(menu, name + " · " + LauncherText.Get("文件夹操作"));
        var lifetime = Token;
        foreach (var operation in operations)
        {
            if (operation == operations[^1])
            {
                var line = Divider();
                line.Margin = new Thickness(9, 4);
                commands.Children.Add(line);
            }
            var command = AsyncBtn(operation.Label, async () =>
            {
                if (menu.Parent != deck || lifetime.IsCancellationRequested) return;
                Close();
                if (target.IsAttachedToVisualTree()) await operation.Run();
            });
            command.Classes.Clear();
            command.Classes.Add("row");
            command.IsEnabled = operation.Enabled;
            command.MinHeight = 35;
            command.Padding = new Thickness(11, 5, 12, 5);
            command.Margin = new Thickness(0, 1);
            var icon = Glyph(operation.Icon);
            icon.Margin = default;
            command.Content = Leading(icon, SingleLine(operation.Label, 13.5));
            AutomationProperties.SetName(command, LauncherText.Get(operation.Label));
            commands.Children.Add(command);
        }
        // Both the pointer and gear are expressed in workspace DIPs, including during a page transition.
        deck.Children.Add(menu);
        menu.Measure(deck.Bounds.Size);
        var size = menu.DesiredSize;
        var anchor = pointer is { } point && row.Contains(point) ? pointer : null;
        double x = anchor?.X ?? row.Left, y = (anchor?.Y ?? row.Bottom) + 4;
        if (y + size.Height > deck.Bounds.Height - 8) y = (anchor?.Y ?? row.Top) - size.Height - 4;
        menu.Margin = new Thickness(Math.Clamp(x, 8, Math.Max(8, deck.Bounds.Width - size.Width - 8)),
            Math.Clamp(y, 8, Math.Max(8, deck.Bounds.Height - size.Height - 8)), 0, 0);
        dismissFolderMenu = Close;
        window.AddHandler(Control.PointerPressedEvent, Outside, RoutingStrategies.Tunnel, true);
        window.AddHandler(Control.PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel, true);
        window.AddHandler(Control.KeyDownEvent, Navigate, RoutingStrategies.Tunnel, true);
        window.Deactivated += Dismiss;
        deck.SizeChanged += Dismiss;
        target.DetachedFromVisualTree += Dismiss;
        if (window.IsActive) commands.Children[0].Focus();

        void Outside(object? sender, PointerPressedEventArgs e)
        {
            if (!new Rect(menu.Bounds.Size).Contains(e.GetPosition(menu))) Close();
        }
        void Wheel(object? sender, PointerWheelEventArgs e) => Close();
        void Navigate(object? sender, KeyEventArgs e)
        {
            if (menu.Parent != deck) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(true);
                return;
            }
            if (e.Handled || e.Key is not (Key.Up or Key.Down) || !menu.IsKeyboardFocusWithin) return;
            var options = commands.Children.OfType<Button>().Where(b => b.IsEnabled).ToArray();
            int current = Array.FindIndex(options, b => b.IsKeyboardFocusWithin);
            int offset = e.Key == Key.Up ? -1 : 1;
            options[(current + options.Length + offset) % options.Length].Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
        void Dismiss(object? sender, EventArgs e) => Close();
        void Close(bool restoreFocus = false)
        {
            if (menu.Parent != deck) return;
            dismissFolderMenu = null;
            window.RemoveHandler(Control.PointerPressedEvent, Outside);
            window.RemoveHandler(Control.PointerWheelChangedEvent, Wheel);
            window.RemoveHandler(Control.KeyDownEvent, Navigate);
            window.Deactivated -= Dismiss;
            deck.SizeChanged -= Dismiss;
            target.DetachedFromVisualTree -= Dismiss;
            deck.Children.Remove(menu);
            if (restoreFocus && window.IsActive && focusTarget.IsEffectivelyVisible &&
                focusTarget.IsAttachedToVisualTree()) focusTarget.Focus(NavigationMethod.Tab);
        }
    }

    private void FolderTabs(StackPanel tabs)
    {
        var lifetime = Token;
        lifetime.Register(() => dismissFolderMenu?.Invoke(false));
        tabs.Children.Add(SectionLabel("文件夹列表", true));
        foreach (var path in Data.Folders.Prepend(vm.Root).Where(Directory.Exists).Distinct())
        {
            string name = Data.FolderNames.GetValueOrDefault(path) ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var tab = Tab(name, path == vm.Root, () => _ = Guard(() => ChangeRoot(path)));
            ToolTip.SetTip(tab, path);
            var rename = Edit("文件夹名称", name);
            rename.IsVisible = false;
            rename.KeyDown += (_, e) =>
            {
                if (e.Key != Avalonia.Input.Key.Escape) return;
                e.Handled = true;
                rename.Text = name;
                rename.IsVisible = false;
                tab.Focus();
            };
            Enter(rename, () =>
            {
                var text = rename.Text?.Trim();
                if (string.IsNullOrEmpty(text)) throw new IOException("请输入文件夹名称。");
                Data.FolderNames[path] = text;
                vm.Save(); vm.Redraw();
                return Task.CompletedTask;
            });
            var remove = new FolderCommand("移出列表", Filled(WorkbenchIcons.DisableIcon), async () =>
            {
                if (!await vm.Confirm("移出列表", "仅从列表移除此目录，磁盘上的文件会保留。")) return;
                if (lifetime.IsCancellationRequested) return;
                var other = Data.Folders.FirstOrDefault(p => p != path && Directory.Exists(p));
                if (other == null) return;
                Data.Folders.Remove(path);
                Data.FolderNames.Remove(path);
                if (vm.Root == path) await ChangeRoot(other);
                else vm.Redraw();
                vm.Save();
            }, Data.Folders.Any(p => p != path && Directory.Exists(p)));
            var operations = new List<FolderCommand>
            {
                new("打开", Icon(Route.Instances), () => { vm.Services.Files.OpenFolder(path); return Task.CompletedTask; }),
                new("刷新", ReloadIcon, () => ChangeRoot(path)),
                new("重命名", Filled(LegacyBaseIcons.IconButtonEdit), () =>
                {
                    rename.IsVisible = true;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { rename.Focus(); rename.SelectAll(); });
                    return Task.CompletedTask;
                })
            };
            if (Data.FolderNames.ContainsKey(path))
                operations.Add(new("复原名称", Filled(LegacyBaseIcons.IconButtonReset), () =>
                {
                    Data.FolderNames.Remove(path);
                    vm.Save();
                    vm.Redraw();
                    return Task.CompletedTask;
                }));
            operations.Add(remove);
            Button gear = null!;
            gear = Symbol(Icon(Route.GameOptions), "文件夹操作", () =>
            {
                if (!lifetime.IsCancellationRequested) ShowFolderMenu(gear, name, operations, null);
            });
            var row = HoverAction(tab, gear);
            // Avoid overlaying a long path with the hover command, and expose it from the keyboard.
            tab.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            tab.Content = Leading(Glyph(Icon(Route.Instances)), SingleLine(name), 6);
            void UpdateGear()
            {
                gear.IsVisible = row.IsPointerOver || row.IsKeyboardFocusWithin;
                tab.Padding = new Thickness(11, 0, gear.IsVisible ? 34 : 5, 0);
            }
            row.PointerEntered += (_, _) => UpdateGear();
            row.PointerExited += (_, _) => UpdateGear();
            row.PropertyChanged += (_, e) =>
            {
                if (e.Property == InputElement.IsKeyboardFocusWithinProperty) UpdateGear();
            };
            row.ContextRequested += (_, e) =>
            {
                if (lifetime.IsCancellationRequested) return;
                e.Handled = true;
                ShowFolderMenu(tab, name, operations, e.TryGetPosition(deck, out var point) ? point : null);
            };
            tabs.Children.Add(row);
            tabs.Children.Add(rename);
        }
        tabs.Children.Add(SectionLabel("添加或导入"));
        var input = Edit("游戏目录的绝对路径");
        input.IsVisible = false;
        async Task Apply()
        {
            var next = input.Text?.Trim() ?? "";
            if (!Path.IsPathFullyQualified(next)) throw new IOException("请填写绝对路径。");
            Directory.CreateDirectory(Path.Combine(next, "versions"));
            await ChangeRoot(next);
        }
        Enter(input, Apply);
        tabs.Children.Add(SideTab("新建游戏文件夹", Route.Login, false, () =>
        {
            input.IsVisible = !input.IsVisible;
            if (input.IsVisible) input.Focus();
        }));
        tabs.Children.Add(input);
        tabs.Children.Add(SideTab("添加已有文件夹", Route.Instances, false, () => _ = vm.BrowseAsync()));
        tabs.Children.Add(SideTab("安装整合包", Route.Modpack, false, () => _ = Guard(async () =>
        {
            if (await Pick("安装整合包", "*.mrpack", "*.zip") is { } file)
                await ImportPack(vm.Root, Path.GetFileNameWithoutExtension(file), file);
        })));
    }

    private Task RescanHere()
    {
        vm.UpdateRecent();
        vm.Redraw();
        return Task.CompletedTask;
    }

    internal void RequireIdle()
    {
        if (vm.Running || vm.Working) throw new InvalidOperationException("请先退出游戏并等待任务结束。");
    }

    private void InstancePage()
    {
        if (vm.Selected is not { } game) { Add(Nav("选择实例", Route.Instances)); return; }
        if (vm.Page == Route.PackUpdate) { PackUpdatePage(game); return; }
        if (!game.HasDataDirectory) { ManagedPage(game); return; }
        var options = Data.For(game);
        switch (vm.Page)
        {
            case Route.Overview: OverviewPage(game, options); break;
            case Route.GameOptions:
                Pages.Settings.LaunchSettings(options);
                Add(Card(Caption("实例背景", options.Wallpaper ?? "跟随全局设置"),
                    Row(AsyncBtn("选择图片", async () =>
                    {
                        if (await Pick("选择背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } path) return;
                        await Wallpaper.ValidateImageAsync(path, Token);
                        options.Wallpaper = path;
                        vm.ApplyGamePreferences();
                        vm.Save();
                        vm.Redraw();
                    }), Btn("跟随全局设置", () => { options.Wallpaper = null; vm.ApplyGamePreferences(); vm.Save(); vm.Redraw(); }))));
                break;
            case Route.GameModify:
                ModifyPage(game);
                break;
            case Route.GameJava: JavaPage(options); break;
            case Route.Keybindings: KeybindingsPage(game); break;
            case Route.GamePersonal:
                Pages.Settings.SyncPage(game);
                break;
            case Route.GameAccount: InstanceAccountPage(game); break;
            case Route.Clone: ClonePage(game); break;
            case Route.Export: ExportPage(game); break;
            case Route.Mods: LocalModsPage(game); break;
            default: FilesPage(game); break;
        }
    }

    internal void FilesPage(Instance game)
    {
        if (!game.HasDataDirectory)
        {
            Add(Card(Caption("无法确认游戏目录", game.Problem), Nav("选择实例", Route.Instances)));
            return;
        }
        switch (vm.Page)
        {
            case Route.Backups: BackupsPage(game); break;
            case Route.Saves: SavedWorldsPage(game); break;
            case Route.Packs or Route.Shaders or Route.Screenshots or Route.InstanceSchematics or Route.Schematics:
                AssetLibraryPage(game, vm.Page); break;
            default: throw new InvalidOperationException("未知资源类型");
        }
    }
}
