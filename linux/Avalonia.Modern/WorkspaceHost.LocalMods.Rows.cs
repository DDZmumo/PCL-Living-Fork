// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using SkiaSharp;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    // Process only the bounded preview on the existing icon worker. The source archive
    // and the shared fallback bitmap stay untouched, including on virtualized rebinds.
    private static byte[] GrayThumbnail(byte[] thumbnail)
    {
        using var image = SKBitmap.Decode(thumbnail) ?? throw new InvalidDataException("无法读取资源缩略图。");
        var pixels = image.Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            var color = pixels[i];
            byte value = (byte)((77 * color.Red + 150 * color.Green + 29 * color.Blue) >> 8);
            pixels[i] = new SKColor(value, value, value, color.Alpha);
        }
        image.Pixels = pixels;
        using var result = image.Encode(SKEncodedImageFormat.Png, 100);
        return result.ToArray();
    }

    private static Border ResourceLockBadge(bool enabled = true) => new()
    {
        IsHitTestVisible = false, Width = 15, Height = 15, CornerRadius = new CornerRadius(8),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = enabled ? VerticalAlignment.Bottom : VerticalAlignment.Top,
        BorderThickness = new Thickness(.8), BorderBrush = new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)),
        Background = new SolidColorBrush(Color.FromArgb(235, 40, 40, 40)),
        Child = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(LockIcon), Fill = Brushes.White,
            Width = 8, Height = 9.5, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
    };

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
            SelectVisible();
        }

        private void SelectVisible()
        {
            EndRange();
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
                        if (data == null) return null;
                        var thumbnail = DecodeThumbnail(data);
                        return mod.Locked ? GrayThumbnail(thumbnail) : thumbnail;
                    }, ct);
                }
                finally { host.iconSlots.Release(); }
            });
            return image;
        }

        private static Border DisabledBadge()
        {
            var minus = new Border { Width = 10, Height = 2, CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            minus.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassPopup"));
            var badge = new Border { Child = minus, Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, -5, -3), BorderThickness = new Thickness(1), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            badge.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Muted"));
            badge.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("GlassPopup"));
            return badge;
        }

        private Control RenderRow(string path)
        {
            string file = Path.GetFileName(path);
            string name = Path.GetFileNameWithoutExtension(ModFileNames.EnabledPath(file));
            bool enabled = LocalMods.Enabled(path), updating = false, range = false;
            var check = ResourceCheck(file);
            var title = SingleLine(file, 14, true);
            title.LineHeight = 19;
            if (!enabled) title.TextDecorations = TextDecorations.Strikethrough;
            var subtitle = SingleLine(name, 12);
            subtitle.Classes.Add("muted");
            subtitle.LineHeight = 16;
            subtitle.IsVisible = false;
            var update = host.Symbol(Filled(UpdateIcon), "更新", () => _ = host.Guard(() => ApplyUpdates([path])));
            update.Width = update.Height = 21;
            update.Padding = new Thickness(3);
            update.Margin = new Thickness(2, 0, 0, 0);
            if (update.Content is Control arrow) arrow.Width = arrow.Height = 15;
            update.Opacity = .4;
            update.IsVisible = false;
            ToolTip.SetShowDelay(update, 100);
            update.Click += (_, e) => e.Handled = true;
            var chips = Row();
            chips.Spacing = 5;
            chips.Margin = new Thickness(8, 0, 0, 0);
            chips.ClipToBounds = true;
            var titleMarkers = Row(update, chips);
            titleMarkers.Spacing = 0;
            var heading = Pair(title, titleMarkers);
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.ColumnSpacing = 0;
            heading.MinHeight = 21;
            var labels = Stack(heading, subtitle);
            labels.Spacing = 0;
            var icon = new Border { Width = 32, Height = 32, Child = Artwork(null) };
            var art = new Grid { Width = 32, Height = 32, Children = { icon } };
            Border? lockedBadge = null;
            if (!enabled)
            {
                art.Children.Add(DisabledBadge());
                title.Classes.Add("muted");
            }
            var body = ResourceBody(file, art, labels);
            body.Click += (_, e) =>
            {
                if (e.Source == body) check.IsChecked = check.IsChecked != true;
            };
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
                if (lifetime.IsCancellationRequested || TopLevel.GetTopLevel(host) is not Window owner) return;
                LocalMods.Validate(game, path);
                var current = info.GetValueOrDefault(path);
                string source = LauncherText.Format("文件：{0}（{1}）", file,
                    InstanceResourceDetailsRules.FormatSize(new FileInfo(path).Length));
                string? version = current?.Version is { Length: > 0 } installed
                    ? LauncherText.Format("版本：{0}", installed) : null;
                string? available = CanUpdate(path) ? UpdateDescription(updates[path]) : null;
                string content = string.Join("\n", new[] { source, available ?? version, current?.Loader, current?.Description, current?.Problem }
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
                await ConfirmAsync(owner, title.Text ?? file, content.Length > 440 ? content[..440] + "…" : content, false);
            }
            void OpenDetails(object? sender, ContextRequestedEventArgs e)
            {
                // A pointer context request opens local details. The keyboard menu key
                // retains access to the complete action list, including copying the path.
                if (!e.TryGetPosition(body, out _)) return;
                e.Handled = true;
                _ = host.Guard(Details);
            }
            body.ContextRequested += OpenDetails;
            check.ContextRequested += OpenDetails;
            string state = enabled ? "禁用" : "启用";
            string toggleIcon = Filled(enabled ? WorkbenchIcons.DisableIcon : LegacyBaseIcons.IconButtonCheck);
            string graphIcon = Filled(LegacyBaseIcons.IconButtonList);
            var pin = host.Menu("锁定更新", Filled(LockIcon), () => Lock([path], !Locked(path)));
            var installUpdate = host.Menu("更新", Filled(UpdateIcon), () => ApplyUpdates([path]));
            var menu = new ContextMenu
            {
                Classes = { "folderMenu" },
                ItemsSource = new[]
                {
                    installUpdate, pin,
                    host.Menu("详情", Filled(LegacyBaseIcons.IconButtonInfo), Details),
                    host.Menu("查看模组依赖关系", graphIcon, () => { Relations(); return Task.CompletedTask; }),
                    host.Menu("打开文件位置", Filled(LegacyBaseIcons.IconButtonOpen), Locate),
                    host.Menu(state, toggleIcon, () => Toggle([path], !enabled)),
                    host.Menu("复制路径", Filled(WorkbenchIcons.Copy), () => host.Copy(path)),
                    host.Menu("删除", Filled(LegacyBaseIcons.IconButtonDelete), () => Remove([path]))
                }
            };
            var row = new Grid { Height = 44, Background = Brushes.Transparent, ContextMenu = menu };
            const double actionPitch = 26;
            Button ActionButton(string geometry, string hint, Action click)
            {
                var button = host.Symbol(geometry, LauncherText.Get(hint), click);
                button.Width = actionPitch - 1;
                button.Height = 30;
                button.Margin = new Thickness(.5, 0);
                if (button.Content is Control glyph) glyph.Width = glyph.Height = 15;
                return button;
            }
            var more = ActionButton(Filled("M0,2 A2,2 0 1 0 4,2 A2,2 0 1 0 0,2 M7,2 A2,2 0 1 0 11,2 A2,2 0 1 0 7,2 M14,2 A2,2 0 1 0 18,2 A2,2 0 1 0 14,2"),
                "更多操作", () => menu.Open(row));
            var quick = Row();
            quick.Spacing = 0;
            quick.IsVisible = false;
            var actions = Row(more, quick);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            actions.Spacing = 0;
            var line = Leading(check, new Grid { Children = { body, actions } }, 0);
            // Buttons overlay the end of the text. Never remeasure a long title when the pointer
            // enters the row or focus moves from the checkbox into the action strip.
            var fade = new LinearGradientBrush
            {
                GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Colors.Transparent, 1) }
            };
            void Mask()
            {
                double covered = (quick.IsVisible ? quick.Children.Count : more.IsVisible ? 1 : 0) * actionPitch;
                if (covered == 0) { labels.OpacityMask = null; return; }
                double end = labels.Bounds.Width - covered + 2;
                if (end <= 0) { labels.OpacityMask = Brushes.Transparent; return; }
                fade.StartPoint = new RelativePoint(Math.Max(0, end - 12), 0, RelativeUnit.Absolute);
                fade.EndPoint = new RelativePoint(end, 0, RelativeUnit.Absolute);
                labels.OpacityMask = fade;
            }
            void FitChips()
            {
                double width = labels.Bounds.Width;
                chips.IsVisible = width >= 180 && chips.Children.Count > 0;
                if (!chips.IsVisible) return;
                // A horizontal StackPanel measures its children at infinite width. Constrain
                // each chip so the last one can ellipsize instead of clipping through a glyph.
                double room = width - 100 - chips.Margin.Left - (update.IsVisible ? update.Width + update.Margin.Left : 0);
                foreach (var chip in chips.Children)
                {
                    chip.IsVisible = room >= 34;
                    if (!chip.IsVisible) continue;
                    chip.MaxWidth = room;
                    chip.Measure(Size.Infinity);
                    room -= chip.DesiredSize.Width + chips.Spacing;
                }
            }
            labels.SizeChanged += (_, _) => { FitChips(); Mask(); };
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
            body.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (e.Source is Visual hit && (hit == update || update.IsVisualAncestorOf(hit))) return;
                BeginRange(path, e);
            }, RoutingStrategies.Tunnel);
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
                if (menu.IsOpen) return;
                hover.To(show ? 1 : 0, !host.ResourceMotion || !show && hoverBand.Opacity == 0);
                if (show && quickLock == null)
                {
                    quickLock = ActionButton(Filled(UnlockIcon), "锁定更新", () => _ = host.Guard(() => Lock([path], !Locked(path))));
                    quick.Children.AddRange([quickLock,
                        ActionButton(Filled(LegacyBaseIcons.IconButtonInfo), "详情", () => _ = host.Guard(Details)),
                        ActionButton(graphIcon, "查看模组依赖关系", Relations),
                        ActionButton(Filled(LegacyBaseIcons.IconButtonOpen), "打开文件位置", () => _ = host.Guard(Locate)),
                        ActionButton(toggleIcon, state, () => _ = host.Guard(() => Toggle([path], !enabled))),
                        ActionButton(Filled(LegacyBaseIcons.IconButtonDelete), "删除", () => _ = host.Guard(() => Remove([path])))]);
                    UpdateLock();
                }
                // Reserve the selector and artwork plus 100 DIP of the mod title.
                bool compact = row.Bounds.Width < 84 + 100 + quick.Children.Count * actionPitch;
                more.IsVisible = show && compact;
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
            menu.Closed += (_, _) => Hover(row.IsPointerOver || row.IsKeyboardFocusWithin);
            row.PointerEntered += (_, _) => Hover(true);
            row.PointerExited += (_, _) => Hover(row.IsKeyboardFocusWithin);
            row.PropertyChanged += (_, e) =>
            {
                if (e.Property == InputElement.IsKeyboardFocusWithinProperty) Hover(row.IsPointerOver || row.IsKeyboardFocusWithin);
            };
            row.SizeChanged += (_, _) => Hover(row.IsPointerOver || row.IsKeyboardFocusWithin);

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
                    subtitle.IsVisible = mod.Ids.Length != 0 || mod.Description != null;
                    title.Text = subtitle.IsVisible ? mod.Title.ReplaceLineEndings(" ") : file;
                    subtitle.Text = mod.Description is { Length: > 0 } text ? name + " · " + text.ReplaceLineEndings(" ") : name;
                    AutomationProperties.SetName(body, title.Text);
                    AutomationProperties.SetName(check, LauncherText.Get("选择 ") + title.Text);
                    if (!string.IsNullOrWhiteSpace(mod.Icon)) icon.Child = Artwork(mod);
                }
                bool locked = Locked(path);
                if (locked && lockedBadge == null) art.Children.Add(lockedBadge = ResourceLockBadge(enabled));
                if (lockedBadge != null) lockedBadge.IsVisible = locked;
                pin.Header = LauncherText.Get(locked ? "解除更新锁定" : "锁定更新");
                pin.Icon = Mark(locked ? LockIcon : UnlockIcon);
                pin.IsEnabled = mod is { Problem: null };
                UpdateLock();
                update.IsVisible = installUpdate.IsVisible = candidate != null;
                if (candidate != null)
                {
                    string comparison = UpdateDescription(updates[path]);
                    ToolTip.SetTip(update, comparison + "\n" + LauncherText.Get("点击以更新。"));
                    AutomationProperties.SetHelpText(update, comparison);
                }
                chips.Children.Clear();
                void Badge(string text, bool accent = false, string? ink = null)
                {
                    var tag = Chip(text.ReplaceLineEndings(" "), 11, accent);
                    if (tag.Child is TextBlock label)
                    {
                        label.MaxWidth = 170;
                        if (ink != null) label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(ink));
                    }
                    tag.CornerRadius = new CornerRadius(10);
                    tag.Padding = new Thickness(7, 1, 7, 2);
                    ToolTip.SetTip(tag, text);
                    chips.Children.Add(tag);
                }
                if (mod?.Version is { Length: > 0 } version) Badge(version, ink: "Muted");
                string? updateState = locked ? LauncherText.Get("已锁定更新") : candidate != null ? LauncherText.Get("可更新") : null;
                if (updateState != null) Badge(updateState, !locked);
                string? stateLabel = !enabled ? LauncherText.Get("已禁用") : mod?.Incompatible == true
                    ? LauncherText.Format("不适用于 {0}", game.Fabric != null ? "Fabric" : game.Loader) : null;
                if (stateLabel != null) Badge(stateLabel, ink: enabled ? "WarningInk" : "Muted");
                if (mod?.Problem != null) Badge("读取失败", ink: "WarningInk");
                if (markers.Item1) Badge("重复");
                FitChips();
                string status = string.Join(" · ", new[] { stateLabel, updateState }.Where(t => t != null));
                AutomationProperties.SetItemStatus(body, status);
                string ids = mod == null ? "" : string.Join(", ", mod.Ids);
                ToolTip.SetTip(body, string.Join("\n", new[] { title.Text, status, ids, mod?.Loader, mod?.Version, mod?.Description, file, mod?.Problem }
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
