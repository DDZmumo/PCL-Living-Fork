// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using SchematicKit;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class WorldViewer
    {
        private Grid? schematicOverlays;
        private bool? statisticsWide;

        private Motion CreateSidePanelMotion(bool schematic)
        {
            var shift = new TranslateTransform();
            var scale = new ScaleTransform();
            if (schematic)
            {
                // GlassSchematicPreview anchors its popover to the statistics command.
                sidePanel.RenderTransformOrigin = new RelativePoint(1, 0, RelativeUnit.Relative);
                sidePanel.RenderTransform = new TransformGroup { Children = { scale, shift } };
            }
            else sidePanel.RenderTransform = shift;
            return new Motion(sidePanel, 0, .22, 1, value =>
            {
                double progress = Motion.Unit(value);
                sidePanel.Opacity = progress;
                if (schematic)
                {
                    scale.ScaleX = scale.ScaleY = .97 + .03 * progress;
                    shift.Y = -8 * (1 - progress);
                }
                else shift.X = 8 * (1 - progress);
                if (!sideOpen && progress <= .001) sidePanel.IsVisible = false;
            });
        }

        // A projection has an orbit camera, a clipping plane and a block inventory.
        // Keep the map's coordinates, compass and dimension picker out of this view.
        private void BuildSchematicPanel(WorldPreviewSession source)
        {
            strip.Padding = new Thickness(10, 8);
            string file = Path.GetFileName(source.SchematicPath) ?? source.Title;
            title.Text = Path.GetFileNameWithoutExtension(file);
            ToolTip.SetTip(title, file);
            string extension = Path.GetExtension(file).TrimStart('.').ToUpperInvariant();
            if (extension.Length > 0) headerActions.Children.Add(SchematicChip(extension, true));
            if ((source.SchematicMetadata?.EnclosingSize ?? source.SchematicSize) is { Length: > 0 } size)
                headerActions.Children.Add(SchematicChip(size, false));
            var details = Identify(host.AsyncBtn("文件详情", async () =>
            {
                if (TopLevel.GetTopLevel(host.deck) is MainWindow owner)
                    await owner.ShowPanelAsync("投影详情", SchematicDetails(source, file, extension), "确定",
                        canCancel: false, cancellation: token);
            }), "Details");
            details.MinWidth = 76;
            details.MinHeight = 36;
            details.FontSize = 14;
            details.Padding = new Thickness(15, 0);
            ToolTip.SetTip(details, source.Description);
            headerActions.Children.Add(details);

            if (schematicOverlays == null) AttachSchematicOverlays();
            var smooth = LightingButton("SmoothLighting", "平滑光照", "平滑相邻方块的亮度和角落遮蔽",
                () => view = view with { SmoothLighting = !view.SmoothLighting });
            var shadows = LightingButton("DirectionalShadows", "方向阴影", "切换阳光投射的阴影",
                () => view = view with { DirectionalShadows = !view.DirectionalShadows });
            var reset = Identify(host.Symbol("M20,4 V10 H14 M19.5,10 A7,7 0 1 0 20,15", "重置视角（R）", () =>
            {
                ResetView();
                Schedule();
                viewport.Focus();
            }), "Reset");
            reset.Width = reset.Height = 36;
            commands.Children.Add(reset);
            materialsButton = Identify(host.Btn("方块统计", () =>
            {
                if (!TryDismissSchematicStatistics()) ShowSidePanel(true);
            }), "Materials");
            materialsButton.Margin = new Thickness(3, 0, 0, 0);
            StageButton(materialsButton);
            statisticsWide = null;
            FitPanel();
            ShowSidePanel(docked, snap: true);

            var syncLayers = BuildLayerBar(source);
            syncControls = () =>
            {
                SetLighting(smooth, view.SmoothLighting, "平滑光照", "平滑已关");
                SetLighting(shadows, view.DirectionalShadows, "方向阴影", "阴影已关");
                syncLayers();
            };

            Button LightingButton(string id, string label, string hint, Action toggle)
            {
                var button = Identify(host.Btn(label, () => { toggle(); Schedule(); }), id);
                ToolTip.SetTip(button, LauncherText.Get(hint));
                AutomationProperties.SetName(button, LauncherText.Get(label));
                if (host.ResourceMotion)
                    button.Transitions = new Transitions
                    {
                        new DoubleTransition
                        {
                            Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(160),
                            Easing = new CubicEaseOut()
                        }
                    };
                StageButton(button);
                return button;
            }

            void StageButton(Button button)
            {
                button.Background = Brushes.Transparent;
                button.BorderThickness = default;
                button.MinWidth = 76;
                button.MinHeight = 36;
                button.Padding = new Thickness(16, 0);
                button.FontSize = 14;
                commands.Children.Add(button);
            }

            static void SetLighting(Button button, bool enabled, string on, string off)
            {
                button.Content = LauncherText.Get(enabled ? on : off);
                button.Opacity = enabled ? 1 : .58;
                AutomationProperties.SetItemStatus(button, LauncherText.Get(enabled ? "已启用" : "已关闭"));
            }
        }

        private static Border SchematicChip(string text, bool accent)
        {
            var chip = Chip(text, 12, accent);
            chip.Padding = new Thickness(9, 3);
            chip.CornerRadius = new CornerRadius(10);
            if (!accent && chip.Child is TextBlock label) label.Classes.Add("muted");
            return chip;
        }

        private void AttachSchematicOverlays()
        {
            var instructions = LauncherText.Get("左键拖动旋转，右键拖动平移，滚轮缩放\nW/S 前后移动，A/D 横移，Q/E 升降，Shift 加速，R 复位");
            AutomationProperties.SetHelpText(viewport, instructions);
            var hint = Identify(SingleLine("左键旋转 · 右键平移 · 滚轮缩放", 12), "Hint");
            hint.Classes.Add("muted");
            var tip = Hud(hint);
            tip.HorizontalAlignment = HorizontalAlignment.Left;
            tip.VerticalAlignment = VerticalAlignment.Center;
            tip.Padding = new Thickness(12, 7);
            tip.ClipToBounds = true;
            ToolTip.SetTip(tip, instructions);
            stage.Children.Remove(commandPlate);
            stage.Children.Remove(footer);
            commandPlate.Margin = default;
            commandPlate.Padding = new Thickness(2);
            commands.ItemSpacing = 0;
            // Localized commands can exceed the available width, particularly
            // when the compact inventory button joins the two lighting toggles.
            var group = new Viewbox
            {
                Child = commandPlate, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
            };
            var toolbar = Pair(tip, group);
            toolbar.ColumnSpacing = 8;
            toolbar.VerticalAlignment = VerticalAlignment.Top;
            toolbar.Margin = new Thickness(14);
            toolbar.SizeChanged += (_, e) =>
            {
                group.MaxWidth = Math.Max(0, e.NewSize.Width - 60);
                hint.Text = LauncherText.Get(e.NewSize.Width < 505 ? "操作" : "左键旋转 · 右键平移 · 滚轮缩放");
            };
            footer.MaxWidth = 404;
            footer.Margin = new Thickness(14);
            footer.Padding = new Thickness(12, 7);
            footer.IsHitTestVisible = true;
            foreach (var plate in new[] { tip, commandPlate, footer })
            {
                plate.IsVisible = true;
            }
            schematicOverlays = new Grid { Children = { toolbar, footer }, Opacity = host.ResourceMotion ? 0 : 1 };
            stage.Children.Add(schematicOverlays);
            // The statistics card is a sibling of the stage. Pointer presses in it
            // never reach this handler, including when the list has captured a drag.
            stage.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!docked && sideOpen && e.Source is Visual target &&
                    !target.GetSelfAndVisualAncestors().Any(item => item == materialsButton))
                    ShowSidePanel(false);
            }, RoutingStrategies.Tunnel);
        }

        private void RevealSchematicOverlays()
        {
            if (schematicOverlays is not { Opacity: < 1 } overlay) return;
            if (host.ResourceMotion)
                overlay.Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = Visual.OpacityProperty, Delay = TimeSpan.FromMilliseconds(420),
                        Duration = TimeSpan.FromMilliseconds(320), Easing = new CubicEaseOut()
                    }
                };
            overlay.Opacity = 1;
        }

        private Action BuildLayerBar(WorldPreviewSession source)
        {
            var range = source.Height(view.Dimension);
            var toggle = Identify(new ToggleButton
            {
                Classes = { "switch" }, IsChecked = false, IsEnabled = range.Min < range.Max
            }, "LayerSwitch");
            AutomationProperties.SetName(toggle, LauncherText.Get("分层查看"));
            ToolTip.SetTip(toggle, LauncherText.Get(toggle.IsEnabled ? "分层查看" : "这个投影只有一层。"));
            var caption = SingleLine("分层", 13);
            caption.Margin = new Thickness(8, 0, 14, 0);
            var start = Row(toggle, caption);
            start.Spacing = 0;
            var slider = Identify(new Slider
            {
                Minimum = range.Min, Maximum = range.Max, Value = range.Max, IsEnabled = false,
                SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            }, "Layers");
            AutomationProperties.SetName(slider, LauncherText.Get("投影最高可见层"));
            AutomationProperties.SetHelpText(slider, LauncherText.Format("高度范围为 {0} 至 {1}。", range.Min, range.Max));
            host.Pages.Launch.SettingDragHint(slider, () => $"Y = {(int)slider.Value}");
            var level = Identify(SingleLine("全部层", 13, true), "LayerLabel");
            level.MinWidth = 58;
            level.Margin = new Thickness(12, 0, 0, 0);
            level.TextAlignment = TextAlignment.Right;
            var bar = Pair(Leading(start, slider, 0), level);
            bar.ColumnSpacing = 0;
            footer.Child = bar;
            bool syncing = false;
            toggle.IsCheckedChanged += (_, _) => Apply(false);
            slider.ValueChanged += (_, _) => Apply(true);
            void Apply(bool debounce)
            {
                if (syncing || loading || token.IsCancellationRequested) return;
                view = view with { Slice = toggle.IsChecked == true ? (int)slider.Value : null };
                Schedule(debounce: debounce);
            }
            return () =>
            {
                syncing = true;
                toggle.IsChecked = slider.IsEnabled = view.Slice.HasValue;
                if (view.Slice is int y) slider.Value = y;
                level.Text = view.Slice is int top ? $"Y = {top}" : LauncherText.Get("全部层");
                syncing = false;
            };
        }

        public bool TryDismissSchematicStatistics()
        {
            if (docked || !sideOpen || materialsButton == null) return false;
            ShowSidePanel(false);
            materialsButton.Focus();
            return true;
        }

        // Only rebuild the virtual list when crossing the docking breakpoint.
        // Camera changes and ordinary window resizes preserve the scroll position.
        private void UpdateSchematicStatistics(bool wide)
        {
            if (statisticsWide == wide || materialsButton == null || session is not { IsSchematic: true } source) return;
            statisticsWide = wide;
            long total = SchematicTotal(source);
            var heading = SingleLine("方块统计", 15, true);
            var header = Stack();
            header.Spacing = 0;
            ItemsControl rows;
            if (wide)
            {
                panelClose = null;
                var figures = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -8, 12) };
                figures.Children.Add(SchematicFigure(total.ToString("N0"), "方块"));
                figures.Children.Add(SchematicFigure(source.Palette.Count.ToString("N0"), "种类"));
                header.Children.Add(figures);
                if (source.SchematicMetadata?.Author is { Length: > 0 } author)
                {
                    var by = SingleLine(LauncherText.Get("作者：") + author, 12);
                    by.Classes.Add("muted");
                    by.Margin = new Thickness(2, 0, 2, 10);
                    ToolTip.SetTip(by, author);
                    header.Children.Add(by);
                }
                heading.Margin = new Thickness(4, 0, 4, 7);
                header.Children.Add(heading);
                rows = new ViewportList<SchematicMaterial>(RowFor) { ItemsSource = source.Palette };
            }
            else
            {
                panelClose = Identify(host.Symbol("M6,6 L18,18 M18,6 L6,18", "关闭方块统计",
                    () => TryDismissSchematicStatistics()), "ClosePanel");
                panelClose.Width = panelClose.Height = 30;
                var labels = Stack(heading, Hint(LauncherText.Format("{0:N0} 个方块 · {1:N0} 种", total, source.Palette.Count)));
                labels.Spacing = 0;
                var line = Pair(labels, panelClose);
                line.Margin = new Thickness(4, 0, 0, 8);
                header.Children.Add(line);
                rows = new ViewportList<SchematicMaterial[]>(pair =>
                {
                    var row = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8, Children = { RowFor(pair[0]) } };
                    if (pair.Length > 1)
                    {
                        var second = RowFor(pair[1]);
                        Grid.SetColumn(second, 1);
                        row.Children.Add(second);
                    }
                    return row;
                }) { ItemsSource = source.Palette.Chunk(2).ToArray() };
            }
            if (SchematicMissingNotice(source) is { } warning) header.Children.Add(warning);
            AutomationProperties.SetName(Identify(rows, "Statistics"), LauncherText.Get("方块统计"));
            var scroll = Scroll(rows);
            Grid.SetRow(scroll, 1);
            var layout = new Grid { RowDefinitions = new("Auto,*"), Children = { header, scroll } };
            sidePanel.CornerRadius = new CornerRadius(16);
            sidePanel.BorderThickness = new Thickness(wide ? 0 : .7);
            sidePanel.Padding = default;
            var inset = new Thickness(14, 14, 10, 10);
            if (wide)
            {
                sidePanel.Background = Brushes.Transparent;
                sidePanel.Child = new GlassPanel { Child = layout, CornerRadius = new(16), Padding = inset };
            }
            else
            {
                sidePanel.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassPopup"));
                sidePanel.Child = new Border { Child = layout, Padding = inset };
            }

            Control RowFor(SchematicMaterial item) => SchematicBlockRow(source, item);
        }

        // Match the renderer's fallback colour for blocks without usable textures.
        private sealed class BlockSwatch : Control
        {
            private static readonly Geometry Top = Geometry.Parse("M2,7 L12,2 L22,7 L12,12 Z");
            private static readonly Geometry Left = Geometry.Parse("M2,7 L12,12 V23 L2,18 Z");
            private static readonly Geometry Right = Geometry.Parse("M12,12 L22,7 V18 L12,23 Z");
            private readonly IBrush? top, left, right;

            public BlockSwatch(int? argb)
            {
                if (argb is not int value) return;
                var color = Color.FromUInt32(unchecked((uint)value));
                SolidColorBrush Shade(double factor) => new(Color.FromRgb(
                    (byte)(color.R * factor), (byte)(color.G * factor), (byte)(color.B * factor)));
                top = Shade(1);
                left = Shade(.85);
                right = Shade(.66);
            }

            public override void Render(DrawingContext context)
            {
                context.DrawGeometry(top, null, Top);
                context.DrawGeometry(left, null, Left);
                context.DrawGeometry(right, null, Right);
            }
        }

        // A Sponge header may count every cell, including air, in TotalBlocks.
        // The displayed total should agree with the inventory. Keep volume separate.
        private static long SchematicTotal(WorldPreviewSession source) =>
            source.SchematicMetadata is { Format: not SchematicFormat.Sponge, TotalBlocks: long total }
                ? total : source.Palette.Sum(item => (long)item.Count);

        private static Border SchematicFigure(string value, string caption, bool details = false)
        {
            var number = SingleLine(value, details ? 18 : 20, true);
            ToolTip.SetTip(number, value);
            var labels = Stack(number, Hint(caption));
            labels.Spacing = details ? 2 : 0;
            var tile = Surface(labels, "GlassField", details ? 12 : 10, details);
            tile.Padding = details ? new Thickness(14, 10, 12, 10) : new Thickness(12, 8);
            tile.Margin = new Thickness(0, 0, 8, 0);
            return tile;
        }

        private Control SchematicDetails(WorldPreviewSession source, string file, string extension)
        {
            var metadata = source.SchematicMetadata;
            string name = Path.GetFileNameWithoutExtension(file);
            string format = metadata?.Format switch
            {
                SchematicFormat.Litematic => "Litematica",
                SchematicFormat.Sponge => "Sponge Schematic",
                SchematicFormat.Structure => LauncherText.Get("原版结构"),
                SchematicFormat.Mcedit => "MCEdit Schematic",
                _ => LauncherText.Get("未知格式")
            };
            long length = source.SchematicLength;
            string bytes = length switch
            {
                < 1024 => $"{length} B",
                < 1024 * 1024 => $"{length / 1024d:0.#} KB",
                _ => $"{length / 1024d / 1024d:0.##} MB"
            };
            var badge = Surface(new Viewbox { Child = Text(extension, 11.5, true), StretchDirection = StretchDirection.DownOnly },
                "GlassField", 14);
            badge.Width = badge.Height = 52;
            badge.Padding = new Thickness(3);
            var titleLine = SingleLine(name, 18, true);
            ToolTip.SetTip(titleLine, name);
            var labels = Stack(titleLine, Hint($"{format} · {bytes}"));
            labels.Spacing = 3;
            var body = Stack(Leading(badge, labels, 14));
            body.Spacing = 12;
            if (!string.IsNullOrWhiteSpace(metadata?.Description))
                body.Children.Add(SchematicDescription(metadata.Description));
            var figures = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -8, 0) };
            if ((metadata?.EnclosingSize ?? source.SchematicSize) is { } size)
                figures.Children.Add(SchematicFigure(size, "尺寸", true));
            figures.Children.Add(SchematicFigure(SchematicTotal(source).ToString("N0"), "方块", true));
            if (metadata?.TotalVolume is long volume) figures.Children.Add(SchematicFigure(volume.ToString("N0"), "体积", true));
            if (metadata?.RegionCount is int regions) figures.Children.Add(SchematicFigure(regions.ToString("N0"), "区域", true));
            body.Children.Add(figures);
            var properties = Stack();
            properties.Spacing = 0;
            AddProperty("作者", metadata?.Author);
            if (!string.Equals(name, metadata?.Name?.Trim(), StringComparison.OrdinalIgnoreCase))
                AddProperty("原始名称", metadata?.Name?.Trim());
            AddProperty("原理图版本", metadata?.Version?.ToString());
            AddProperty("数据版本", metadata?.DataVersion?.ToString());
            AddProperty("创建时间", metadata?.CreatedTime?.ToLocalTime().ToString("yyyy/MM/dd HH:mm"));
            AddProperty("修改时间", metadata?.ModifiedTime?.ToLocalTime().ToString("yyyy/MM/dd HH:mm"));
            AddProperty("文件位置", source.SchematicPath);
            if (properties.Children.Count > 0)
            {
                var card = Surface(properties, "GlassField", 12);
                card.Padding = new Thickness(14, 2);
                body.Children.Add(card);
            }
            return body;

            void AddProperty(string key, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                if (properties.Children.Count > 0) properties.Children.Add(Divider());
                var label = Hint(key);
                label.Width = 92;
                label.FontSize = 13;
                label.VerticalAlignment = VerticalAlignment.Top;
                var content = MessageText(value);
                content.FontSize = 13;
                content.Margin = default;
                var row = Leading(label, content, 0);
                row.Margin = new Thickness(0, 8);
                properties.Children.Add(row);
            }
        }

        private Control SchematicDescription(string description)
        {
            var panel = Stack();
            var links = new HashSet<string>(StringComparer.Ordinal);
            var prose = Regex.Replace(description, @"https://[^\s<>""]+", match =>
            {
                var url = match.Value.TrimEnd('.', ',', ')', '，', '。');
                if (links.Count == 4 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Host.Length == 0 || uri.UserInfo.Length != 0 || !uri.IsWellFormedOriginalString()) return match.Value;
                links.Add(url);
                return "";
            }, RegexOptions.IgnoreCase);
            if (!string.IsNullOrWhiteSpace(prose)) panel.Children.Add(MessageText(prose.Trim()));
            foreach (var url in links)
            {
                var uri = new Uri(url);
                var link = host.Btn("↗ " + uri.Host + uri.AbsolutePath.TrimEnd('/'), () => host.Pages.Links.OpenInformationSite(url));
                StyleMarkupLink(link);
                ToolTip.SetTip(link, url);
                panel.Children.Add(link);
            }
            var card = Surface(panel, "GlassField", 12);
            card.Padding = new Thickness(14, 11, 14, 12);
            return card;
        }
    }
}
