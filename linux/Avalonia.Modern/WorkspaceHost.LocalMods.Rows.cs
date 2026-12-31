// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed partial class ModPage
    {
        private void SetClearance()
        {
            if (!lifetime.IsCancellationRequested)
                host.body.Margin = new Thickness(0, 0, 0, dock.IsVisible ? dock.Bounds.Height + 18 : 4);
        }

        private void SelectAll()
        {
            selected.UnionWith(visible);
            RefreshSelection();
        }

        private void ClearSelection()
        {
            selected.Clear();
            anchor = null;
            RefreshSelection();
        }

        private void Select(string path, bool value, bool range)
        {
            int start = range && anchor != null ? Array.IndexOf(visible, anchor) : -1;
            int end = Array.IndexOf(visible, path);
            if (end < 0 || lifetime.IsCancellationRequested) return;
            if (start < 0) { start = end; anchor = path; }
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
            {
                if (value) selected.Add(visible[i]);
                else selected.Remove(visible[i]);
            }
            RefreshSelection();
        }

        private void RefreshSelection()
        {
            foreach (var refresh in realized.Values.ToArray()) refresh();
            dock.IsVisible = selected.Count != 0;
            host.cancelSelection = dock.IsVisible ? ClearSelection : null;
            SetClearance();
            if (!dock.IsVisible) return;
            string[] paths = selected.ToArray();
            var buttons = new WrapPanel();
            var count = SingleLine($"已选 {paths.Length} 项", 13, true);
            var enable = host.AsyncBtn("启用", () => Toggle(paths, true));
            var disable = host.AsyncBtn("禁用", () => Toggle(paths, false));
            var update = host.AsyncBtn("更新", () => ApplyUpdates(paths), true);
            var pin = host.AsyncBtn("锁定", () => Lock(paths, true));
            var release = host.AsyncBtn("解锁", () => Lock(paths, false));
            enable.IsVisible = paths.Any(path => !LocalMods.Enabled(path));
            disable.IsVisible = paths.Any(LocalMods.Enabled);
            update.IsVisible = ShowUpdates && paths.Any(CanUpdate);
            pin.IsVisible = paths.Any(path => !Locked(path));
            release.IsVisible = paths.Any(Locked);
            ToolTip.SetTip(pin, "锁定后将跳过更新，仍可启用或禁用。");
            AddCommands(buttons, count, enable, disable, update, pin, release,
                host.AsyncBtn("移除", () => Remove(paths)), host.Btn("取消", ClearSelection));
            dock.Child = buttons;
        }

        private Image Artwork(LocalModInfo? mod)
        {
            var image = new Image { Width = 32, Height = 32, Source = Asset("NoIcon"), Stretch = Stretch.Uniform,
                Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7) };
            if (mod == null || string.IsNullOrWhiteSpace(mod.Icon)) return image;
            ViewportImage.Load(image, lifetime, async ct =>
            {
                await host.iconSlots.WaitAsync(ct);
                try
                {
                    return await Task.Run(() =>
                    {
                        var data = LocalMods.ReadIcon(game, mod, ct);
                        ct.ThrowIfCancellationRequested();
                        return data == null ? null : DecodeThumbnail(data);
                    }, ct);
                }
                finally { host.iconSlots.Release(); }
            });
            return image;
        }

        private Control RenderRow(string path)
        {
            string file = Path.GetFileName(path);
            bool enabled = LocalMods.Enabled(path), updating = false, range = false;
            var check = new CheckBox { Width = 30, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, "选择 " + file);
            var title = SingleLine(file, 14, true);
            title.LineHeight = 19;
            if (!enabled) title.TextDecorations = TextDecorations.Strikethrough;
            var subtitle = SingleLine(file, 12);
            subtitle.Classes.Add("muted");
            var summary = SingleLine("", 12);
            summary.Classes.Add("muted");
            subtitle.LineHeight = summary.LineHeight = 16;
            var detail = Leading(subtitle, summary, 0);
            detail.IsVisible = false;
            var chips = Row();
            chips.Spacing = 4;
            chips.ClipToBounds = true;
            var heading = Pair(title, chips);
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.ColumnSpacing = 6;
            var labels = Stack(heading, detail);
            labels.Spacing = 0;
            var icon = new Border { Width = 32, Height = 32, Child = Artwork(null) };
            var art = new Grid { Width = 32, Height = 32, Children = { icon } };
            if (!enabled)
            {
                var disabled = Surface(Mark(WorkbenchIcons.DisableIcon, 16), "Sheet", 10, false);
                disabled.Width = disabled.Height = 19;
                disabled.Margin = new Thickness(0, 0, -5, -2);
                disabled.HorizontalAlignment = HorizontalAlignment.Right;
                disabled.VerticalAlignment = VerticalAlignment.Bottom;
                art.Children.Add(disabled);
                title.Classes.Add("muted");
            }
            var description = Leading(art, labels);
            var body = host.Btn(file, () => check.IsChecked = check.IsChecked != true);
            body.Classes.Clear();
            body.Classes.Add("row");
            body.Height = 44;
            body.Padding = new Thickness(9, 2, 6, 2);
            body.Content = description;
            AutomationProperties.SetName(body, file);
            var highlight = Surface(new Border(), "Picked", 8, false);
            highlight.IsHitTestVisible = false;

            void Relations() => host.ShowLocalModRelations(game, path);
            void OpenFolder() => Open(LocalMods.Folder(game));
            async Task Details()
            {
                if (TopLevel.GetTopLevel(host) is not Window owner) return;
                var current = info.GetValueOrDefault(path);
                string metadata = string.Join(" · ", new[] { current?.Loader, current?.Version }
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
                string content = string.Join("\n", new[] { metadata, current?.Description, current?.Problem, file }
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
                await ConfirmAsync(owner, title.Text ?? file, content.Length > 440 ? content[..440] + "…" : content, false);
            }
            string state = enabled ? "禁用" : "启用";
            string toggleIcon = Filled(enabled ? WorkbenchIcons.DisableIcon : LegacyBaseIcons.IconButtonCheck);
            string graphIcon = Filled(LegacyBaseIcons.IconButtonList);
            var update = host.Symbol(Filled(UpdateIcon), "更新", () => _ = host.Guard(() => ApplyUpdates([path])));
            var pin = host.Menu("锁定更新", Filled(LockIcon), () => Lock([path], !Locked(path)));
            var menu = new ContextMenu
            {
                Classes = { "folderMenu" },
                ItemsSource = new[]
                {
                    host.Menu("模组信息", Filled(LegacyBaseIcons.IconButtonInfo), Details),
                    host.Menu("依赖关系", graphIcon, () => { Relations(); return Task.CompletedTask; }),
                    host.Menu("打开文件夹", Filled(LegacyBaseIcons.IconButtonOpen), () => { OpenFolder(); return Task.CompletedTask; }),
                    host.Menu(state, toggleIcon, () => Toggle([path], !enabled)), pin,
                    host.Menu("复制路径", "M8,8 H20 V21 H8 Z M4,16 V3 H16", () => host.Copy(path)),
                    host.Menu("移除", Filled(LegacyBaseIcons.IconButtonDelete), () => Remove([path]))
                }
            };
            var row = new Grid { Height = 44, Background = Brushes.Transparent, ContextMenu = menu };
            var more = host.Symbol(Filled("M2,9 H6 V13 H2 Z M9,9 H13 V13 H9 Z M16,9 H20 V13 H16 Z"),
                "更多操作", () => menu.Open(row));
            var actions = Row(update, more);
            actions.Spacing = 0;
            foreach (var button in actions.Children) button.Width = button.Height = 26;
            var line = Leading(check, Pair(body, actions), 0);
            var divider = Divider();
            divider.VerticalAlignment = VerticalAlignment.Bottom;
            divider.Margin = new Thickness(20, 0, 11, 0);
            divider.Opacity = .55;
            divider.IsHitTestVisible = false;
            divider.IsVisible = path != visible.LastOrDefault();
            row.Children.AddRange([highlight, line, divider]);
            check.Margin = new Thickness(5, 0, 0, 0);
            row.AddHandler(InputElement.PointerPressedEvent, (_, e) => range = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                RoutingStrategies.Tunnel);
            check.IsCheckedChanged += (_, _) =>
            {
                if (!updating) Select(path, check.IsChecked == true, range);
                range = false;
            };
            Button? quickLock = null;
            void UpdateLock()
            {
                if (quickLock == null) return;
                quickLock.Content = Mark(Locked(path) ? LockIcon : UnlockIcon, 15);
                quickLock.IsEnabled = pin.IsEnabled;
                ToolTip.SetTip(quickLock, pin.Header);
                AutomationProperties.SetName(quickLock, pin.Header?.ToString() ?? "");
            }
            void Hover(bool show)
            {
                bool compact = row.Bounds.Width < 470;
                more.IsVisible = compact;
                if (show && !compact && quickLock == null)
                {
                    quickLock = host.Symbol(Filled(UnlockIcon), "锁定更新", () => _ = host.Guard(() => Lock([path], !Locked(path))));
                    actions.Children.AddRange([quickLock,
                        host.Symbol(Filled(LegacyBaseIcons.IconButtonInfo), "模组信息", () => _ = host.Guard(Details)),
                        host.Symbol(graphIcon, "依赖关系", Relations),
                        host.Symbol(Filled(LegacyBaseIcons.IconButtonOpen), "打开文件夹", OpenFolder),
                        host.Symbol(toggleIcon, state, () => _ = host.Guard(() => Toggle([path], !enabled))),
                        host.Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "移除", () => _ = host.Guard(() => Remove([path])))]);
                    foreach (var item in actions.Children.Skip(2)) item.Width = item.Height = 26;
                    UpdateLock();
                }
                foreach (var item in actions.Children.Skip(2)) item.IsVisible = show && !compact;
            }
            Hover(false);
            row.PointerEntered += (_, _) => Hover(true);
            row.PointerExited += (_, _) => Hover(false);
            row.SizeChanged += (_, e) =>
            {
                chips.MaxWidth = Math.Clamp(e.NewSize.Width * .35, 55, 240);
                subtitle.MaxWidth = Math.Max(60, e.NewSize.Width * .34);
                Hover(row.IsPointerOver);
            };

            LocalModInfo? loaded = null;
            (bool Duplicate, string? Update)? badges = null;
            void Refresh()
            {
                updating = true;
                check.IsChecked = selected.Contains(path);
                highlight.IsVisible = check.IsChecked == true;
                updating = false;
                var mod = info.GetValueOrDefault(path);
                var candidate = CanUpdate(path) ? updates[path].Version : null;
                var markers = (duplicates.Contains(path), candidate);
                if (ReferenceEquals(loaded, mod) && badges == markers) return;
                badges = markers;
                if (mod != null && !ReferenceEquals(loaded, mod))
                {
                    loaded = mod;
                    detail.IsVisible = mod.Ids.Length != 0 || mod.Description != null;
                    title.Text = detail.IsVisible ? mod.Title : file;
                    summary.Text = mod.Description is { Length: > 0 } text ? " · " + text : "";
                    AutomationProperties.SetName(body, title.Text);
                    if (!string.IsNullOrWhiteSpace(mod.Icon)) icon.Child = Artwork(mod);
                }
                pin.Header = LauncherText.Get(Locked(path) ? "解锁更新" : "锁定更新");
                pin.IsEnabled = mod is { Problem: null };
                UpdateLock();
                update.IsVisible = candidate != null;
                ToolTip.SetTip(update, "更新到 " + candidate);
                chips.Children.Clear();
                void Badge(string text, bool accent = false)
                {
                    var tag = Chip(text, 11, accent);
                    tag.MaxWidth = 118;
                    tag.CornerRadius = new CornerRadius(10);
                    tag.Padding = new Thickness(7, 1, 7, 2);
                    chips.Children.Add(tag);
                }
                if (mod?.Version is { Length: > 0 } version) Badge(version);
                if (candidate != null) Badge("可更新", true);
                if (!enabled) Badge("已禁用");
                if (mod?.Problem != null) Badge("读取失败", true);
                if (Locked(path)) Badge("已锁定");
                if (markers.Item1) Badge("重复");
                if (mod?.Incompatible == true) Badge("加载器不符", true);
                chips.IsVisible = chips.Children.Count > 0;
                string ids = mod == null ? "" : string.Join(", ", mod.Ids);
                ToolTip.SetTip(body, string.Join("\n", new[] { title.Text, ids, mod?.Loader, mod?.Version, mod?.Description, file, mod?.Problem }
                    .Where(text => !string.IsNullOrEmpty(text)).Distinct()));
            }
            row.AttachedToVisualTree += (_, _) => { realized[path] = Refresh; Refresh(); };
            row.DetachedFromVisualTree += (_, _) =>
            {
                if (realized.GetValueOrDefault(path) == (Action)Refresh) realized.Remove(path);
                if (menu.IsOpen) menu.Close();
            };
            Refresh();
            return row;
        }
    }
}
