// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed partial class ModPage
    {
        // Match GlassResourceEntrance without waking up off-screen containers. A single
        // compositor callback animates the first viewport and drops detached rows immediately.
        private readonly Dictionary<Control, (Pose Pose, double Start)> entering = [];
        private Motion? entrance;
        private bool entered;
        private void FinishEntrance()
        {
            entered = true;
            entrance?.To(1, true);
            entrance = null;
            entering.Clear();
        }

        private void EnterRow(Control row)
        {
            if (entered || !host.ResourceMotion || lifetime.IsCancellationRequested || scroll.Offset.Y > 0) return;
            int limit = scroll.Viewport.Height > 0 ? (int)Math.Ceiling(scroll.Viewport.Height / 44) + 1 : 16;
            if (entering.Count >= limit) return;
            var pose = new Pose(row);
            pose.Apply(0, 9, .985);
            entering[row] = (pose, Math.Min(.52, entering.Count * .043));
            if (entrance != null) return;
            entrance = new Motion(rows, 0, .41, 1, value =>
            {
                foreach (var (item, start) in entering.Values)
                {
                    double progress = Motion.Unit((value - start) / (1 - start));
                    item.Apply(progress, 9 * (1 - progress), .985 + .015 * progress);
                }
                if (value >= 1) { entered = true; entering.Clear(); }
            });
            entrance.To(1);
        }

        private void SelectAll()
        {
            if (selected.Count == visible.Length) { ClearSelection(); return; }
            selected.UnionWith(visible);
            RefreshSelection();
        }

        private void ClearSelection()
        {
            EndRange();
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

        private Action updateDock = null!;

        private void CreateSelectionDock()
        {
            var dock = new ResourceDock(host);
            var update = dock.Command("更新", Filled(UpdateIcon), () => ApplyUpdates(selected));
            var pin = dock.Command("锁定", Filled(LockIcon), () => Lock(selected.ToArray(), true));
            var release = dock.Command("解锁", Filled(UnlockIcon), () => Lock(selected.ToArray(), false));
            var enable = dock.Command("启用", Filled(LegacyBaseIcons.IconButtonCheck), () => Toggle(selected.ToArray(), true));
            var disable = dock.Command("禁用", Filled(WorkbenchIcons.DisableIcon), () => Toggle(selected.ToArray(), false));
            ToolTip.SetTip(pin, "锁定后将跳过更新，仍可启用或禁用。");
            dock.Finish(() => Remove(selected.ToArray()), ClearSelection);
            updateDock = () =>
            {
                if (selected.Count != 0)
                {
                    enable.IsEnabled = selected.Any(path => !LocalMods.Enabled(path));
                    disable.IsEnabled = selected.Any(LocalMods.Enabled);
                    update.IsVisible = ShowUpdates;
                    update.IsEnabled = selected.Any(CanUpdate);
                    pin.IsVisible = selected.Any(path => !Locked(path));
                    release.IsVisible = selected.Any(Locked);
                }
                host.cancelSelection = selected.Count > 0 ? ClearSelection : null;
                dock.Show(selected.Count);
            };
        }

        private void RefreshSelection()
        {
            if (lifetime.IsCancellationRequested) return;
            foreach (var refresh in realized.Values.ToArray()) refresh();
            updateDock();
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
            var check = ResourceCheck(file);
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
            body.Padding = new Thickness(16, 2, 6, 2);
            body.Content = description;
            AutomationProperties.SetName(body, file);
            var highlight = Surface(new Border(), "Picked", 8, false);
            highlight.IsHitTestVisible = false;

            void Relations() => host.ShowLocalModRelations(game, path);
            Task Locate()
            {
                LocalMods.Validate(game, path);
                return DesktopPaths.RevealFileAsync(path);
            }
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
                    host.Menu("定位文件", Filled(LegacyBaseIcons.IconButtonOpen), Locate),
                    host.Menu(state, toggleIcon, () => Toggle([path], !enabled)), pin,
                    host.Menu("复制路径", "M8,8 H20 V21 H8 Z M4,16 V3 H16", () => host.Copy(path)),
                    host.Menu("移除", Filled(LegacyBaseIcons.IconButtonDelete), () => Remove([path]))
                }
            };
            var row = new Grid { Height = 44, Background = Brushes.Transparent, ContextMenu = menu };
            var more = host.Symbol(Filled("M2,9 H6 V13 H2 Z M9,9 H13 V13 H9 Z M16,9 H20 V13 H16 Z"),
                "更多操作", () => menu.Open(row));
            var quick = Row();
            quick.Spacing = 0;
            quick.IsVisible = false;
            var actions = Row(update, more, quick);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            actions.Spacing = 0;
            update.Width = update.Height = more.Width = more.Height = 26;
            var line = Leading(check, new Grid { Children = { body, actions } }, 0);
            // Buttons overlay the end of the text. Never remeasure a long title when the pointer
            // enters the row or focus moves from the checkbox into the action strip.
            var fade = new LinearGradientBrush
            {
                GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Colors.Transparent, 1) }
            };
            void Mask()
            {
                double covered = (quick.IsVisible ? 156 : 0) + (update.IsVisible ? 26 : 0) + (more.IsVisible ? 26 : 0);
                if (covered == 0) { labels.OpacityMask = null; return; }
                double end = labels.Bounds.Width - covered + 2;
                if (end <= 0) { labels.OpacityMask = Brushes.Transparent; return; }
                fade.StartPoint = new RelativePoint(Math.Max(0, end - 12), 0, RelativeUnit.Absolute);
                fade.EndPoint = new RelativePoint(end, 0, RelativeUnit.Absolute);
                labels.OpacityMask = fade;
            }
            labels.SizeChanged += (_, _) => Mask();
            var hoverBand = Surface(new Border(), "Hover", 8, false);
            hoverBand.IsHitTestVisible = false;
            hoverBand.Opacity = 0;
            var hover = new Motion(row, 0, .21, .95, t => hoverBand.Opacity = Motion.Unit(t) * .75);
            var selection = new Motion(row, 0, .23, .92, t => highlight.Opacity = Motion.Unit(t));
            bool? selectedBefore = null;
            bool shortcuts = false;
            var shift = new TranslateTransform();
            quick.RenderTransform = shift;
            var reveal = new Motion(row, 0, .21, .93, t =>
            {
                quick.Opacity = Motion.Unit(t);
                shift.X = 6 * (1 - t);
                if (t <= 0 && !shortcuts) { quick.IsVisible = false; Mask(); }
            });
            reveal.To(0, true);
            var divider = ResourceDivider();
            divider.IsVisible = path != visible.LastOrDefault();
            row.Children.AddRange([highlight, hoverBand, line, divider]);
            row.AddHandler(InputElement.PointerPressedEvent, (_, e) => range = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                RoutingStrategies.Tunnel);
            check.AddHandler(InputElement.PointerPressedEvent, (_, e) => BeginRange(path, e), RoutingStrategies.Tunnel);
            body.AddHandler(InputElement.PointerPressedEvent, (_, e) => BeginRange(path, e), RoutingStrategies.Tunnel);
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
                bool compact = row.Bounds.Width < 366;
                more.IsVisible = compact;
                hover.To(show ? 1 : 0, !host.ResourceMotion || !show && hoverBand.Opacity == 0);
                if (show && !compact && quickLock == null)
                {
                    quickLock = host.Symbol(Filled(UnlockIcon), "锁定更新", () => _ = host.Guard(() => Lock([path], !Locked(path))));
                    quick.Children.AddRange([quickLock,
                        host.Symbol(Filled(LegacyBaseIcons.IconButtonInfo), "模组信息", () => _ = host.Guard(Details)),
                        host.Symbol(graphIcon, "依赖关系", Relations),
                        host.Symbol(Filled(LegacyBaseIcons.IconButtonOpen), "定位文件", () => _ = host.Guard(Locate)),
                        host.Symbol(toggleIcon, state, () => _ = host.Guard(() => Toggle([path], !enabled))),
                        host.Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "移除", () => _ = host.Guard(() => Remove([path])))]);
                    foreach (var item in quick.Children) item.Width = item.Height = 26;
                    UpdateLock();
                }
                if (shortcuts != (show && !compact))
                {
                    shortcuts = show && !compact;
                    if (shortcuts) quick.IsVisible = true;
                    quick.IsHitTestVisible = shortcuts;
                    quick.IsEnabled = shortcuts;
                    reveal.To(shortcuts ? 1 : 0, !host.ResourceMotion || compact);
                }
                Mask();
            }
            Hover(false);
            row.PointerEntered += (_, _) => Hover(true);
            row.PointerExited += (_, _) => Hover(row.IsKeyboardFocusWithin);
            row.PropertyChanged += (_, e) =>
            {
                if (e.Property == InputElement.IsKeyboardFocusWithinProperty) Hover(row.IsPointerOver || row.IsKeyboardFocusWithin);
            };
            row.SizeChanged += (_, e) =>
            {
                chips.MaxWidth = Math.Clamp(e.NewSize.Width * .35, 55, 240);
                subtitle.MaxWidth = Math.Max(60, e.NewSize.Width * .34);
                Hover(row.IsPointerOver || row.IsKeyboardFocusWithin);
            };

            LocalModInfo? loaded = null;
            (bool Duplicate, string? Update)? badges = null;
            void Refresh()
            {
                updating = true;
                check.IsChecked = selected.Contains(path);
                bool chosen = check.IsChecked == true;
                if (chosen != selectedBefore)
                {
                    selection.To(chosen ? 1 : 0, selectedBefore == null || !host.ResourceMotion);
                    selectedBefore = chosen;
                }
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
                Mask();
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
            row.AttachedToVisualTree += (_, _) =>
            {
                realized[path] = Refresh;
                selectedBefore = null;
                Refresh();
                EnterRow(row);
            };
            row.DetachedFromVisualTree += (_, _) =>
            {
                if (entering.Remove(row, out var item)) item.Pose.Apply(1, 0);
                if (realized.GetValueOrDefault(path) == (Action)Refresh) realized.Remove(path);
                if (menu.IsOpen) menu.Close();
                shortcuts = false;
                hover.To(0, true);
                reveal.To(0, true);
            };
            Refresh();
            return row;
        }
    }
}
