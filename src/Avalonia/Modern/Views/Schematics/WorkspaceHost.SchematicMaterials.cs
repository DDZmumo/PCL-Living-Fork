// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using SchematicKit;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class WorldViewer
    {
        private const int BlockIconSize = 24;
        private const int MaximumAttachedBlockIcons = 256;
        private int attachedBlockIcons;

        private static string FullBlockId(string name) => name.Contains(':') ? name : "minecraft:" + name;
        private static bool MissingMod(string id, SchematicBlockInfo info) =>
            info.IsModAbsent && !id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase);

        private Control SchematicBlockRow(WorldPreviewSession source, SchematicMaterial item)
        {
            var block = source.SchematicBlock(item.Name);
            string id = FullBlockId(item.Name);
            string display = block?.Name is { Length: > 0 } translation ? translation : BiomeKey.Short(id);
            var name = Identify(SingleLine("", 13), "BlockName." + id);
            name.Text = display;
            var count = Identify(Hint(item.Count.ToString("N0")), "BlockCount." + id);
            string tip = display == id ? id : display + "\n" + id;
            int? colour = source.MaterialColor(item.Name);
            if (block is { IsMissing: true })
            {
                bool absent = MissingMod(id, block);
                string tone = absent ? "DangerInk" : "WarningInk";
                name.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(tone));
                count.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(tone));
                string reason = absent ? "当前实例没有安装这个方块所属的模组。" : "没有找到可用的方块贴图。";
                tip += "\n" + LauncherText.Get(reason) + LauncherText.Get(colour.HasValue
                    ? "预览中使用近似色。" : "这个方块不会在预览中显示。");
            }
            ToolTip.SetTip(name, tip);
            var icon = BlockIcon(item.Name, id, block, colour);
            var line = Pair(Leading(icon, name, 8), count);
            line.Margin = new Thickness(4, 1, 5, 1);
            line.ColumnSpacing = 8;
            line.MinHeight = 28;
            var row = host.Pages.Resources.ResourceBand(line);
            ToolTip.SetTip(row, tip);
            AutomationProperties.SetName(row, $"{display} × {item.Count:N0}");
            AutomationProperties.SetHelpText(row, tip);
            return row;
        }

        // Archive access, decoding and icon projection all happen in OpenSchematic.
        // Only a virtualized row that is actually attached owns a native bitmap.
        // Detaching the old strip when crossing 620 DIP also returns these handles.
        private Control BlockIcon(string name, string id, SchematicBlockInfo? block, int? colour)
        {
            var fallback = new BlockSwatch(colour) { Width = BlockIconSize, Height = BlockIconSize };
            if (block?.IconPixels is not { Length: BlockIconSize * BlockIconSize }) return fallback;
            var icon = Identify(new Image
            {
                Width = BlockIconSize, Height = BlockIconSize, IsHitTestVisible = false
            }, "BlockIcon." + id);
            RenderOptions.SetBitmapInterpolationMode(icon, BitmapInterpolationMode.None);
            icon.AttachedToVisualTree += (_, _) =>
            {
                if (token.IsCancellationRequested || icon.Source != null || attachedBlockIcons >= MaximumAttachedBlockIcons ||
                    session?.SchematicBlock(name)?.IconPixels is not { Length: BlockIconSize * BlockIconSize } pixels) return;
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    icon.Source = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(),
                        new PixelSize(BlockIconSize, BlockIconSize), new Vector(96, 96), BlockIconSize * sizeof(int));
                    attachedBlockIcons++;
                    fallback.IsVisible = false;
                }
                finally { handle.Free(); }
            };
            icon.DetachedFromVisualTree += (_, _) =>
            {
                if (icon.Source is not Bitmap bitmap) return;
                icon.Source = null;
                bitmap.Dispose();
                attachedBlockIcons--;
                fallback.IsVisible = true;
            };
            return new Grid
            {
                Width = BlockIconSize, Height = BlockIconSize, VerticalAlignment = VerticalAlignment.Center,
                Children = { fallback, icon }
            };
        }

        private static Control? SchematicMissingNotice(WorldPreviewSession source)
        {
            int missing = 0, absent = 0, hidden = 0;
            var namespaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in source.Palette)
            {
                if (source.SchematicBlock(item.Name) is not { IsMissing: true } block) continue;
                missing++;
                if (!source.MaterialColor(item.Name).HasValue) hidden++;
                string id = FullBlockId(item.Name);
                if (!MissingMod(id, block)) continue;
                absent++;
                namespaces.Add(id[..id.IndexOf(':')]);
            }
            if (missing == 0) return null;
            var lines = new List<string>();
            if (absent > 0)
            {
                string mods = string.Join("、", namespaces.Take(5));
                if (namespaces.Count > 5) mods += LauncherText.Format(" 等 {0} 个", namespaces.Count);
                lines.Add(LauncherText.Format("当前实例缺少 {0} 种方块所属的模组（{1}）。", absent, mods));
            }
            if (missing > absent)
                lines.Add(LauncherText.Format("{0} 种方块没有可用的贴图。", missing - absent));
            if (missing > hidden)
                lines.Add(LauncherText.Get(source.HasSchematicTextures || hidden > 0
                    ? "部分方块使用近似色显示。" : "预览使用近似色显示。"));
            if (hidden > 0)
                lines.Add(LauncherText.Format("{0} 种方块无法显示。", hidden));
            string summary = string.Join("\n", lines);
            var label = Identify(Text(summary, 12.5), "MissingNotice");
            label.LineHeight = 18;
            label.MaxLines = 5;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Margin = new Thickness(10, 7);
            string ink = absent > 0 || hidden > 0 ? "DangerInk" : "WarningInk";
            label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(ink));
            var tint = Surface(new Border(), ink, 8, false);
            tint.Opacity = .1;
            var edge = new Border { CornerRadius = new(8), BorderThickness = new(.7), Opacity = .25 };
            edge.Bind(Border.BorderBrushProperty, new DynamicResourceExtension(ink));
            var notice = new Grid { Margin = new Thickness(0, 0, 0, 8), Children = { tint, edge, label } };
            ToolTip.SetTip(notice, summary);
            return notice;
        }

        private string EmptySchematicMessage(WorldPreviewSession source)
        {
            if (source.Palette.All(item => source.MaterialColor(item.Name) == null))
                return LauncherText.Get("这个投影没有可以显示的方块，请检查方块统计和实例资源。");
            return LauncherText.Get(view.Slice.HasValue
                ? "当前视角没有可见方块，请调整分层高度或重置视角。"
                : "当前视角没有可见方块，请重置视角。");
        }
    }
}
