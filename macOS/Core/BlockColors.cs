// SPDX-License-Identifier: MPL-2.0
// LF fallback material colors for worlds without a local texture.

namespace PCLLF.Mac.Rendering;

/// <summary>
///     没有客户端贴图时的方块近似色（从启动器自带的地图配色移植）。
///     只按方块 ID 里的关键词粗略分色，够 3D 预览在缺少 JAR 时区分材质。
/// </summary>
internal static class BlockColors
{
    private static readonly uint Default = Rgb(128, 128, 128);

    private static uint Rgb(uint r,uint g,uint b) => (r << 16) | (g << 8) | b;
    public static uint Get(string? blockName)
    {
        if (string.IsNullOrEmpty(blockName)) return Default;

        var block = blockName;
        if (block.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) block = block[10..];
        var cut = block.IndexOfAny(['[', '{']);
        if (cut >= 0) block = block[..cut];

        // 楼梯、台阶、栅栏等变体沿用基础材质的颜色
        var baseName = StripShapeSuffix(block);
        if (IsWood(baseName)) return Rgb(150, 110, 66);

        if (block.Contains("lava", StringComparison.OrdinalIgnoreCase)) return Rgb(220, 100, 20);
        if (block.Contains("water", StringComparison.OrdinalIgnoreCase)) return Rgb(44, 98, 190);
        if (block.Contains("grass", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("moss", StringComparison.OrdinalIgnoreCase)) return Rgb(92, 148, 68);
        if (block.Contains("leaves", StringComparison.OrdinalIgnoreCase)) return Rgb(60, 118, 48);
        if (block.Contains("sand", StringComparison.OrdinalIgnoreCase)) return Rgb(214, 199, 148);
        if (block.Contains("gravel", StringComparison.OrdinalIgnoreCase)) return Rgb(130, 124, 114);
        if (block.Contains("snow", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("ice", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("powder", StringComparison.OrdinalIgnoreCase)) return Rgb(232, 240, 245);
        if (block.Contains("stone", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("cobble", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("deepslate", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("andesite", StringComparison.OrdinalIgnoreCase)) return Rgb(120, 120, 120);
        if (block.Contains("dirt", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("mud", StringComparison.OrdinalIgnoreCase)) return Rgb(118, 84, 52);
        if (block.Contains("wood", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("plank", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("log", StringComparison.OrdinalIgnoreCase)) return Rgb(150, 110, 66);
        if (block.Contains("terracotta", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("concrete", StringComparison.OrdinalIgnoreCase)) return Rgb(160, 120, 100);
        if (block.Contains("netherrack", StringComparison.OrdinalIgnoreCase)) return Rgb(110, 50, 50);
        if (block.Contains("end_stone", StringComparison.OrdinalIgnoreCase)) return Rgb(210, 208, 160);
        if (block.Contains("glass", StringComparison.OrdinalIgnoreCase)) return Rgb(170, 200, 210);
        if (block.Contains("wool", StringComparison.OrdinalIgnoreCase)) return Rgb(220, 220, 220);
        if (block.Contains("brick", StringComparison.OrdinalIgnoreCase)) return Rgb(150, 84, 70);
        if (block.Contains("quartz", StringComparison.OrdinalIgnoreCase)) return Rgb(232, 228, 220);
        if (block.Contains("copper", StringComparison.OrdinalIgnoreCase)) return Rgb(184, 116, 84);
        if (block.Contains("gold", StringComparison.OrdinalIgnoreCase)) return Rgb(240, 200, 60);
        if (block.Contains("iron", StringComparison.OrdinalIgnoreCase)) return Rgb(200, 200, 200);
        return Default;
    }

    private static readonly string[] ShapeSuffixes =
    [
        "_fence_gate", "_pressure_plate", "_trapdoor", "_stairs", "_slab", "_wall",
        "_fence", "_door", "_button", "_carpet", "_pane"
    ];

    private static readonly HashSet<string> Woods = new(StringComparer.OrdinalIgnoreCase)
    {
        "oak", "spruce", "birch", "jungle", "acacia", "dark_oak", "mangrove", "cherry", "pale_oak",
        "bamboo", "crimson", "warped"
    };

    private static string StripShapeSuffix(string id)
    {
        foreach (var suffix in ShapeSuffixes)
            if (id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return id[..^suffix.Length];
        return id;
    }

    private static bool IsWood(string name)
    {
        if (Woods.Contains(name)) return true;
        return name.Contains("wood", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("plank", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("log", StringComparison.OrdinalIgnoreCase);
    }
}
