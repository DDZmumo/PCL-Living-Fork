// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
#if WINDOWS
using System.Windows;
using System.Windows.Media;
#else
using Color = SchematicKit.ModelColor;
using Point = SchematicKit.ModelUv;
#endif

namespace SchematicKit;

// Both viewers select, tint and scale the same tiles. Only the decoder and
// the WPF mesh atlas itself depend on the platform.
public sealed partial class TextureAtlas
{
    /// <summary>贴图集内单格的边长（原版 16×16 放大后）。</summary>
    public const int TileSize = 64;

    // Model UVs use a 0–16 grid even for high-resolution images.
    internal static Point NormalizeModelUv(Point uv) => new(Normalize(uv.X), Normalize(uv.Y));
    private static double Normalize(double value) => double.IsFinite(value) ? Math.Clamp(value / 16, 0, 1) : 0;

    /// <summary>方块实体（没有方块模型）常用的替代贴图：床用羊毛、箱子用木板、告示牌用对应木材。</summary>
    private static string? SpecialTexture(string name)
    {
        if (name.EndsWith("_bed", StringComparison.Ordinal))
            return "block/" + name[..^4] + "_wool";
        if (name.EndsWith("_wall_banner", StringComparison.Ordinal))
            return "block/" + name[..^12] + "_wool";
        if (name.EndsWith("_banner", StringComparison.Ordinal))
            return "block/" + name[..^7] + "_wool";
        if (name is "chest" or "trapped_chest")
            return "block/oak_planks";
        if (name.EndsWith("copper_chest", StringComparison.Ordinal))
        {
            string copper = name.Replace("waxed_", "", StringComparison.Ordinal)[..^6];
            return "block/" + (copper == "copper" ? "copper_block" : copper);
        }
        if (name == "decorated_pot") return "block/terracotta";
        if (name == "ender_chest")
            return "block/obsidian";
        if (name.EndsWith("_wall_hanging_sign", StringComparison.Ordinal))
            return "block/" + name[..^18] + "_planks";
        if (name.EndsWith("_hanging_sign", StringComparison.Ordinal))
            return "block/" + name[..^13] + "_planks";
        if (name.EndsWith("_wall_sign", StringComparison.Ordinal))
            return "block/" + name[..^10] + "_planks";
        if (name.EndsWith("_sign", StringComparison.Ordinal))
            return "block/" + name[..^5] + "_planks";
        if (name.Contains("chain", StringComparison.Ordinal))
            return "block/iron_chain";
        return null;
    }

    /// <summary>生成候选贴图名，楼梯、台阶等会顺带尝试基础材质。</summary>
    internal static List<string> Candidates(string name)
    {
        var (scope, path) = SchematicAssets.SplitId(name);
        if (scope != "minecraft") return [SchematicAssets.WithNamespace(scope, "block/" + path), name];
        switch (name)
        {
            case "water":
            case "water_cauldron":
                return ["block/water_still", "block/water_flow"];
            case "lava":
            case "lava_cauldron":
                return ["block/lava_still", "block/lava_flow"];
        }

        var list = new List<string>();
        var special = SpecialTexture(name);
        if (special is not null) list.Add(special);
        list.Add("block/" + name);
        foreach (var suffix in ShapeSuffixes)
        {
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var baseName = name[..^suffix.Length];
            Add(baseName);
            Add(baseName + "s");
            if (WoodPlanks.TryGetValue(baseName, out var planks)) Add(planks);
            break;
        }

        return list;

        void Add(string value)
        {
            if (string.IsNullOrEmpty(value) || list.Contains("block/" + value)) return;
            list.Add("block/" + value);
        }
    }

    /// <summary>按后缀优先级在候选贴图名中查找存在的贴图。</summary>
    internal static string? Find(SchematicAssets assets, List<string> candidates, string[] suffixes)
    {
        foreach (var candidate in candidates)
        foreach (var suffix in suffixes)
        {
            var key = candidate + suffix;
            if (assets.TryGetTextureEntry(key, out _)) return key;
        }

        return null;
    }

    internal static Color? TintFor(string texture)
    {
        if (texture.Contains(':')) return null;
        // 没有游戏内实时红石信号和生物群系颜色时，给灰度底图一个可辨认的预览色。
        if (texture is "block/redstone_dust_dot" or "block/redstone_dust_line0" or "block/redstone_dust_line1")
            return Color.FromRgb(0xC8, 0x20, 0x12);
        if (texture == "block/leaf_litter") return Color.FromRgb(0xB5, 0x85, 0x46);
        if (texture.StartsWith("block/grass_block_top") || texture == "block/grass_top")
            return Color.FromRgb(0x91, 0xBD, 0x59);
        if (texture == "block/spruce_leaves") return Color.FromRgb(0x61, 0x99, 0x61);
        if (texture == "block/birch_leaves") return Color.FromRgb(0x80, 0xA7, 0x55);
        if (texture is "block/oak_leaves" or "block/dark_oak_leaves" or "block/acacia_leaves" or
            "block/jungle_leaves" or "block/mangrove_leaves" or "block/vine" or "block/lily_pad")
            return Color.FromRgb(0x48, 0xB5, 0x18);
        if (texture.StartsWith("block/water"))
            return Color.FromRgb(0x3F, 0x76, 0xE4);
        return null;
    }

    /// <summary>原版木板贴图名，供楼梯、台阶等复用材质的方块使用。</summary>
    private static readonly Dictionary<string, string> WoodPlanks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["oak"] = "oak_planks",
        ["spruce"] = "spruce_planks",
        ["birch"] = "birch_planks",
        ["jungle"] = "jungle_planks",
        ["acacia"] = "acacia_planks",
        ["dark_oak"] = "dark_oak_planks",
        ["mangrove"] = "mangrove_planks",
        ["cherry"] = "cherry_planks",
        ["pale_oak"] = "pale_oak_planks",
        ["bamboo"] = "bamboo_planks",
        ["crimson"] = "crimson_planks",
        ["warped"] = "warped_planks"
    };

    /// <summary>台阶、楼梯等非完整方块的后缀，去掉后复用基础材质。</summary>
    private static readonly string[] ShapeSuffixes =
    [
        "_fence_gate", "_pressure_plate", "_trapdoor", "_stairs", "_slab", "_wall",
        "_fence", "_door", "_button", "_carpet", "_pane"
    ];

    /// <summary>解码贴图；动画贴图只取第一帧，随后缩放到贴图集格大小。</summary>
    internal static (byte[] Pixels, int Width, int Height)? DecodeTile(ZipArchiveEntry entry, Color? tint, int size = TileSize)
    {
        try
        {
            using var buffer = SchematicAssets.ReadEntry(entry, 2 * 1024 * 1024);
            if (ReadPixels(buffer) is not { } tile) return null;
            var (pixels, width, height) = tile;

            if (tint is { } color)
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = (byte)(pixels[i] * color.B / 255);
                    pixels[i + 1] = (byte)(pixels[i + 1] * color.G / 255);
                    pixels[i + 2] = (byte)(pixels[i + 2] * color.R / 255);
                }

            return (width==size && height==size ? pixels : Resize(pixels, width, height, size), width, height);
        }
        catch (Exception ex)
        {
            SchematicOptions.Log(ex, $"解码贴图失败（{entry.FullName}）");
            return null;
        }
    }

    /// <summary>最近邻缩放到贴图集格大小，保持像素风。</summary>
    private static byte[] Resize(byte[] source, int sourceWidth, int sourceHeight, int size)
    {
        var target = new byte[size * size * 4];
        var targetStride = size * 4;
        for (var y = 0; y < size; y++)
        {
            var sourceRow = (int)((long)y * sourceHeight / size) * sourceWidth;
            var targetRow = y * targetStride;
            for (var x = 0; x < size; x++)
            {
                var sourceIndex = (sourceRow + (int)((long)x * sourceWidth / size)) * 4;
                var targetIndex = targetRow + x * 4;
                target[targetIndex] = source[sourceIndex];
                target[targetIndex + 1] = source[sourceIndex + 1];
                target[targetIndex + 2] = source[sourceIndex + 2];
                target[targetIndex + 3] = source[sourceIndex + 3];
            }
        }

        return target;
    }
}
