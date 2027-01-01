// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;

namespace SchematicKit;

/// <summary>Legacy block shapes for a palette entry that has no model. Matches
/// SchematicViewer3D.TryAddShaped in prototype mode, without a WPF mesh or atlas.</summary>
internal static class PortableBlockShapes
{
    internal static bool RayOpaque(string id, string? properties, BlockModel? model)
    {
        id = TrimId(id);
        return (model?.IsFullCube ?? IsFullBlock(id, properties)) && IsOpaque(id);
    }

    internal static RayTriangle[] RayFallback(WorldBlock state, VoxelTexture top, VoxelTexture bottom, VoxelTexture side)
    {
        string id = TrimId(state.Name);
        // Empty triangles select the renderer's cube path. Full-depth snow keeps its
        // original six model faces even though it also occludes neighboring blocks.
        if (id is "water" or "lava" or "bubble_column" || id != "snow" && IsFullBlock(id, state.Properties)) return [];

        if (IsPlant(id) && PartialSize(id) is null)
        {
            var leaves = new RayTriangle[4];
            Quad(leaves, new(0, 1, .5f), new(1, 1, .5f), new(1, 0, .5f), new(0, 0, .5f), side);
            Quad(leaves.AsSpan(2), new(.5f, 1, 0), new(.5f, 1, 1), new(.5f, 0, 1), new(.5f, 0, 0), side);
            return leaves;
        }

        var boxes = new List<Cuboid>(2);
        int rotation = AddBoxes(boxes, id, state.Properties);
        if (boxes.Count == 0) return [];
        var triangles = new RayTriangle[boxes.Count * 12];
        var (sin, cos) = Math.SinCos(-rotation * (Math.PI / 8));
        Vector3 Point(double x, double y, double z)
        {
            if (rotation == 0) return new((float)x, (float)y, (float)z);
            return new((float)(.5 + (x - .5) * cos + (z - .5) * sin), (float)y,
                (float)(.5 - (x - .5) * sin + (z - .5) * cos));
        }

        for (int i = 0; i < boxes.Count; i++)
        {
            var (x0, y0, z0, x1, y1, z1) = boxes[i];
            var a = Point(x0, y1, z0);
            var b = Point(x1, y1, z0);
            var c = Point(x1, y1, z1);
            var d = Point(x0, y1, z1);
            var e = Point(x0, y0, z0);
            var f = Point(x1, y0, z0);
            var g = Point(x1, y0, z1);
            var h = Point(x0, y0, z1);
            var faces = triangles.AsSpan(i * 12, 12);
            Quad(faces, d, c, g, h, side);
            Quad(faces[2..], b, a, e, f, side);
            Quad(faces[4..], c, b, f, g, side);
            Quad(faces[6..], a, d, h, e, side);
            Quad(faces[8..], a, b, c, d, top);
            Quad(faces[10..], h, g, f, e, bottom);
        }
        return triangles;
    }

    private static void Quad(Span<RayTriangle> result, Vector3 a, Vector3 b, Vector3 c, Vector3 d, VoxelTexture texture)
    {
        result[0] = new(a, b, c, Vector2.Zero, Vector2.UnitX, Vector2.One, texture);
        result[1] = new(a, c, d, Vector2.Zero, Vector2.One, Vector2.UnitY, texture);
    }

    private readonly record struct Cuboid(double X0, double Y0, double Z0, double X1, double Y1, double Z1);

    // Coordinates are local to one block. Standing signs, banners and heads rotate
    // together with their supports, in sixteenths of a turn about the block center.
    private static int AddBoxes(List<Cuboid> boxes, string id, string? props)
    {
        string? Read(string key) => Prop(props, key);
        int Rotation() => ParseInt(Read("rotation"), 0) & 15;
        bool Open() => string.Equals(Read("open"), "true", StringComparison.OrdinalIgnoreCase);
        void Box(double x0, double y0, double z0, double x1, double y1, double z1) =>
            boxes.Add(new(x0, y0, z0, x1, y1, z1));
        void Panel(int dx, int dz, double thickness, double bottom = 0, double height = 1)
        {
            double inset = 1 - thickness;
            Box(dx < 0 ? inset : 0, bottom, dz < 0 ? inset : 0,
                dx > 0 ? thickness : 1, bottom + height, dz > 0 ? thickness : 1);
        }

        if (id.EndsWith("_sign", StringComparison.Ordinal))
        {
            bool wall = id.Contains("_wall_", StringComparison.Ordinal);
            bool hanging = id.EndsWith("_hanging_sign", StringComparison.Ordinal);
            var (fx, fz) = FacingVector(Read("facing"));
            if (wall && !hanging)
            {
                Panel(fx, fz, 1d / 12, .25, .5);
                return 0;
            }
            if (hanging)
            {
                Box(.0625, 0, .4375, .9375, .625, .5625);
                if (wall) Box(0, .875, .375, 1, 1, .625);
                for (int i = 0; i < 2; i++)
                {
                    double left = .15625 + i * .625;
                    Box(left, .625, .46875, left + .0625, 1, .53125);
                }
            }
            else
            {
                Box(.46, 0, .46, .54, .5, .54);
                Box(0, .5, .46, 1, 1, .54);
            }
            return wall ? (fx == 0 ? 0 : 4) : Rotation();
        }
        if (id.EndsWith("_bed", StringComparison.Ordinal))
            Box(0, 0, 0, 1, .5625, 1);
        else if (id.EndsWith("_banner", StringComparison.Ordinal))
        {
            if (id.EndsWith("_wall_banner", StringComparison.Ordinal))
            {
                var (fx, fz) = FacingVector(Read("facing"));
                Panel(fx, fz, .0625);
            }
            else
            {
                Box(.46, 0, .46, .54, 1, .54);
                Box(.1875, .1875, .54, .8125, 1, .575);
                return Rotation();
            }
        }
        else if (IsSkull(id))
        {
            bool wall = id.Contains("_wall_", StringComparison.Ordinal);
            var (fx, fz) = FacingVector(Read("facing"));
            double left = .25 - (wall ? fx * .25 : 0), back = .25 - (wall ? fz * .25 : 0);
            double bottom = wall ? .25 : 0;
            Box(left, bottom, back, left + .5, bottom + .5, back + .5);
            return wall ? 0 : Rotation();
        }
        else if (id is "chest" or "trapped_chest" or "ender_chest" || id.EndsWith("copper_chest", StringComparison.Ordinal))
        {
            int side = Read("type") switch { "left" => 1, "right" => -1, _ => 0 };
            var (fx, fz) = FacingVector(Read("facing"));
            int dx = -fz * side, dz = fx * side;
            Box(dx < 0 ? 0 : .0625, 0, dz < 0 ? 0 : .0625, dx > 0 ? 1 : .9375, .875, dz > 0 ? 1 : .9375);
        }
        else if (id == "decorated_pot")
        {
            Box(.0625, 0, .0625, .9375, .8125, .9375);
            Box(.3125, .8125, .3125, .6875, 1, .6875);
        }
        else if (id is "chain" or "iron_chain" or "copper_chain" or "exposed_copper_chain" or "weathered_copper_chain"
            or "oxidized_copper_chain")
        {
            var axis = Read("axis");
            double x = axis == "x" ? 0 : .4375, y = axis is "x" or "z" ? .4375 : 0, z = axis == "z" ? 0 : .4375;
            Box(x, y, z, 1 - x, 1 - y, 1 - z);
        }
        else if (id == "snow")
            Box(0, 0, 0, 1, Math.Clamp(ParseInt(Read("layers"), 1), 1, 8) * .125, 1);
        else if (id.EndsWith("_slab", StringComparison.Ordinal))
        {
            double y = string.Equals(Read("type") ?? Read("half"), "top", StringComparison.OrdinalIgnoreCase) ? .5 : 0;
            Box(0, y, 0, 1, y + .5, 1);
        }
        else if (id.EndsWith("_stairs", StringComparison.Ordinal))
        {
            bool top = Read("half") == "top";
            var (fx, fz) = FacingVector(Read("facing"));
            string? shape = Read("shape");
            double baseY = top ? .5 : 0, stepY = top ? 0 : .5;
            Box(0, baseY, 0, 1, baseY + .5, 1);
            int side = shape is "inner_left" or "outer_left" ? 1 : -1;
            int sx = fz * side, sz = -fx * side;
            void Step(int dx, int dz) => Box(dx > 0 ? .5 : 0, stepY, dz > 0 ? .5 : 0,
                dx < 0 ? .5 : 1, stepY + .5, dz < 0 ? .5 : 1);
            if (shape is "outer_left" or "outer_right") Step(fx + sx, fz + sz);
            else
            {
                Step(fx, fz);
                if (shape is "inner_left" or "inner_right") Step(sx - fx, sz - fz);
            }
        }
        else if (id.EndsWith("_fence_gate", StringComparison.Ordinal))
        {
            bool alongX = FacingVector(Read("facing")).Dz != 0;
            void Gate(double start, double end)
            {
                if (alongX) Box(start, 0, .4375, end, 1, .5625);
                else Box(.4375, 0, start, .5625, 1, end);
            }
            Gate(0, .125);
            Gate(.875, 1);
            if (!Open()) Gate(.125, .875);
        }
        else if (id.EndsWith("_fence", StringComparison.Ordinal) || id.EndsWith("_wall", StringComparison.Ordinal) ||
                 id.EndsWith("_pane", StringComparison.Ordinal) || id == "iron_bars")
        {
            bool fence = id.EndsWith("_fence", StringComparison.Ordinal);
            bool wall = id.EndsWith("_wall", StringComparison.Ordinal);
            double post = fence ? .125 : wall ? .25 : .0625;
            bool hasPost = !wall || Read("up") != "false";
            if (hasPost) Box(.5 - post, 0, .5 - post, .5 + post, 1, .5 + post);
            Connect("east", 1, 0);
            Connect("west", -1, 0);
            Connect("south", 0, 1);
            Connect("north", 0, -1);

            void Connect(string direction, int dx, int dz)
            {
                // A palette prototype has no neighbor lookup. Only explicit state adds arms.
                string? state = Read(direction);
                if (state is null or "none" or "false") return;
                double half = wall ? .1875 : .0625;
                double inset = hasPost ? post : 0;
                double left = dx < 0 ? 0 : .5 + (dx > 0 ? inset : -half);
                double right = dx > 0 ? 1 : .5 - (dx < 0 ? inset : -half);
                double back = dz < 0 ? 0 : .5 + (dz > 0 ? inset : -half);
                double front = dz > 0 ? 1 : .5 - (dz < 0 ? inset : -half);
                if (fence)
                {
                    Box(left, .375, back, right, .5625, front);
                    Box(left, .75, back, right, .9375, front);
                }
                else Box(left, 0, back, right, wall && state != "tall" ? .875 : 1, front);
            }
        }
        else if (id.EndsWith("_trapdoor", StringComparison.Ordinal) && !Open())
        {
            double y = string.Equals(Read("half"), "top", StringComparison.OrdinalIgnoreCase) ? .8125 : 0;
            Box(0, y, 0, 1, y + .1875, 1);
        }
        else if (id.EndsWith("_trapdoor", StringComparison.Ordinal) || id.EndsWith("_door", StringComparison.Ordinal) || id == "ladder")
        {
            var (fx, fz) = FacingVector(Read("facing"));
            if (id.EndsWith("_door", StringComparison.Ordinal) && Open())
                (fx, fz) = Read("hinge") == "right" ? (fz, -fx) : (-fz, fx);
            Panel(fx, fz, id == "ladder" ? .0625 : .1875);
        }
        else if (id.EndsWith("_pressure_plate", StringComparison.Ordinal) || id.EndsWith("_button", StringComparison.Ordinal))
        {
            string? face = Read("face")?.ToLowerInvariant();
            if (face == "wall")
            {
                var (fx, fz) = FacingVector(Read("facing"));
                Panel(-fx, -fz, .0625);
            }
            else
            {
                double y = face == "ceiling" ? .9375 : 0;
                Box(0, y, 0, 1, y + .0625, 1);
            }
        }
        else if (id.EndsWith("_carpet", StringComparison.Ordinal) ||
                 id is "rail" or "powered_rail" or "detector_rail" or "activator_rail" or "lily_pad")
            Box(0, 0, 0, 1, .0625, 1);
        else if (id is "torch" or "wall_torch" or "soul_torch" or "soul_wall_torch" or "redstone_torch" or "redstone_wall_torch")
            Box(.4375, 0, .4375, .5625, .625, .5625);
        else if (PartialSize(id) is { } partial)
        {
            double inset = (1 - partial.Width) / 2;
            Box(inset, 0, inset, 1 - inset, partial.Height, 1 - inset);
        }
        return 0;
    }

    private static bool IsOpaque(string id)
    {
        if (id.Contains("glass", StringComparison.Ordinal)) return false;
        if (id.EndsWith("leaves", StringComparison.Ordinal)) return false;
        return id switch
        {
            "water" or "lava" or "ice" or "frosted_ice" or "slime_block" or "honey_block" or "barrier"
                or "light" or "structure_void" or "tinted_glass" or "cobweb" or "bamboo_sapling" => false,
            _ => true
        };
    }

    /// <summary>不到一整格高的常见方块，返回（水平宽度，高度）。</summary>
    private static (double Width, double Height)? PartialSize(string id)
    {
        if (id.StartsWith("potted_", StringComparison.Ordinal)) return (0.375d, 0.375d);
        if (id == "cake" || id.EndsWith("_candle_cake", StringComparison.Ordinal)) return (1d, 0.5d);
        if (id == "candle" || id.EndsWith("_candle", StringComparison.Ordinal)) return (0.125d, 0.375d);

        return id switch
        {
            "anvil" or "chipped_anvil" or "damaged_anvil" => (1d, 0.625d),
            "flower_pot" => (0.375d, 0.375d),
            "end_rod" => (0.25d, 1d),
            "sea_pickle" => (0.375d, 0.375d),
            "turtle_egg" or "sniffer_egg" => (0.4375d, 0.4375d),
            "dragon_egg" => (0.875d, 0.875d),
            "enchanting_table" => (1d, 0.75d),
            "ender_chest" or "chest" or "trapped_chest" or "barrel" => (1d, 0.875d),
            "grindstone" => (1d, 0.75d),
            "stonecutter" => (1d, 0.5625d),
            "hopper" => (1d, 0.625d),
            "brewing_stand" => (1d, 0.75d),
            "cauldron" or "water_cauldron" or "lava_cauldron" or "powder_snow_cauldron" => (1d, 0.9375d),
            "composter" => (1d, 0.875d),
            "daylight_detector" => (1d, 0.375d),
            "campfire" or "soul_campfire" => (1d, 0.4375d),
            "lectern" => (1d, 0.875d),
            "lantern" or "soul_lantern" or "copper_lantern" => (0.375d, 0.4375d),
            "chain" => (0.125d, 1d),
            _ => null
        };
    }

    private static readonly HashSet<string> PlantIds = new(StringComparer.Ordinal)
    {
        "short_grass", "grass", "fern", "large_fern", "dead_bush", "short_dry_grass", "tall_dry_grass",
        "sugar_cane", "kelp", "kelp_plant", "seagrass", "tall_seagrass", "sweet_berry_bush", "nether_wart",
        "cocoa", "wheat", "carrots", "potatoes", "beetroots", "torchflower", "torchflower_crop",
        "pitcher_plant", "pitcher_crop", "melon_stem", "pumpkin_stem", "bamboo", "bamboo_sapling",
        "brown_mushroom", "red_mushroom", "crimson_fungus", "warped_fungus", "crimson_roots", "warped_roots",
        "nether_sprouts", "spore_blossom", "big_dripleaf", "big_dripleaf_stem", "small_dripleaf",
        "chorus_flower", "chorus_plant", "pink_petals", "wildflowers", "leaf_litter", "bush", "firefly_bush",
        "dandelion", "poppy", "blue_orchid", "allium", "azure_bluet", "red_tulip", "orange_tulip",
        "white_tulip", "pink_tulip", "oxeye_daisy", "cornflower", "lily_of_the_valley", "wither_rose",
        "sunflower", "lilac", "rose_bush", "peony", "vine", "glow_lichen", "cactus_flower"
    };

    private static bool IsPlant(string id) =>
        PlantIds.Contains(id) || id.EndsWith("_sapling", StringComparison.Ordinal);

    private static bool IsSkull(string id) => id.EndsWith("_skull", StringComparison.Ordinal) ||
        id != "piston_head" && id.EndsWith("_head", StringComparison.Ordinal);

    /// <summary>判断方块是否占据完整 1×1×1 空间，用于决定能否剔除相邻面。</summary>
    private static bool IsFullBlock(string id, string? props)
    {
        if (id == "snow") return Math.Clamp(ParseInt(Prop(props, "layers"), 1), 1, 8) >= 8;
        if (id.EndsWith("_slab", StringComparison.Ordinal))
            return string.Equals(Prop(props, "type") ?? Prop(props, "half"), "double",
                StringComparison.OrdinalIgnoreCase);
        if (id == "lily_pad" || IsPlant(id) || PartialSize(id) is not null ||
            id.EndsWith("_sign", StringComparison.Ordinal) || id.EndsWith("_bed", StringComparison.Ordinal) ||
            id.EndsWith("_chain", StringComparison.Ordinal) || id.EndsWith("_banner", StringComparison.Ordinal) ||
            id.EndsWith("copper_chest", StringComparison.Ordinal) || IsSkull(id) || id == "decorated_pot") return false;

        return !(id.EndsWith("_stairs", StringComparison.Ordinal) ||
                 id.EndsWith("_fence_gate", StringComparison.Ordinal) ||
                 id.EndsWith("_fence", StringComparison.Ordinal) ||
                 id.EndsWith("_wall", StringComparison.Ordinal) ||
                 id.EndsWith("_pane", StringComparison.Ordinal) ||
                 id == "iron_bars" ||
                 id.EndsWith("_trapdoor", StringComparison.Ordinal) ||
                 id.EndsWith("_door", StringComparison.Ordinal) ||
                 id.EndsWith("_carpet", StringComparison.Ordinal) ||
                 id.EndsWith("_pressure_plate", StringComparison.Ordinal) ||
                 id.EndsWith("_button", StringComparison.Ordinal) ||
                 id is "rail" or "powered_rail" or "detector_rail" or "activator_rail" ||
                 id is "torch" or "wall_torch" or "soul_torch" or "soul_wall_torch" or "redstone_torch"
                     or "redstone_wall_torch" ||
                 id == "ladder");
    }

    private static string TrimId(string name)
    {
        var id = name.Trim();
        if (id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) id = id[10..];
        var cut = id.IndexOfAny(['[', '{']);
        if (cut >= 0) id = id[..cut];
        return id.ToLowerInvariant();
    }

    private static string? Prop(string? properties, string key)
    {
        var text = properties.AsSpan();
        foreach (var range in text.Split(','))
        {
            var part = text[range];
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                return part[(eq + 1)..].Trim().ToString();
        }
        return null;
    }

    private static int ParseInt(string? value, int fallback) => int.TryParse(value, out var result) ? result : fallback;

    private static (int Dx, int Dz) FacingVector(string? facing) => facing?.ToLowerInvariant() switch
    {
        "north" => (0, -1),
        "south" => (0, 1),
        "west" => (-1, 0),
        "east" => (1, 0),
        _ => (0, 1)
    };
}
