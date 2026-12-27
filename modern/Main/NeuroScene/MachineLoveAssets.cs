// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Adapts the verified Workshop 3523482736 package in memory before WebWallGL opens it.</summary>
internal static class MachineLoveAssets
{
    // The legacy WebWallGL camera clamps the longer input axis to 60 scene pixels.
    // Reach that limit only at the edge so the full pointer range remains useful.
    internal const double CameraStrength = 60d / 1920;
    const int TextureWidth = 100, TextureHeight = 40;

    internal static FloatingScreenLayer[] Extract(byte[] package)
    {
        using var reader = new BinaryReader(new MemoryStream(package, writable: false));
        string Name() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        if (Name() != "PKGV0024") throw new InvalidDataException("不支持的 Machine Love 场景版本。");
        int count = reader.ReadInt32();
        (int Offset, int Size) scene = default, ribbon = default;
        for (int i = 0; i < count; i++) {
            string name = Name();
            var entry = (reader.ReadInt32(), reader.ReadInt32());
            if (name == "scene.json") scene = entry;
            if (name == "materials/particle/彩带.tex") ribbon = entry;
        }
        if (scene.Size <= 0 || ribbon.Size <= 0) throw new InvalidDataException("Machine Love 场景缺少图层或彩带纹理。");
        int start = (int)reader.BaseStream.Position;
        var layers = ReadRibbons(package.AsSpan(start + ribbon.Offset, ribbon.Size));
        ConfigureScene(package.AsSpan(start + scene.Offset, scene.Size));
        return layers;
    }

    static void ConfigureScene(Span<byte> entry)
    {
        var scene = JsonNode.Parse(entry)!;
        var camera = scene["general"]!;
        camera["cameraparallax"] = true;
        camera["cameraparallaxamount"] = .5;
        camera["cameraparallaxmouseinfluence"] = CameraStrength * 2;

        var objects = scene["objects"]!.AsArray();
        for (int i = objects.Count - 1; i >= 0; i--) {
            var layer = objects[i]!;
            switch (layer["id"]!.GetValue<int>()) {
                case 16:
                    // Positive depth moves against the cursor. At depth .5 the
                    // 15 x 8.44 px travel stays within a 19.2 x 10.8 px margin.
                    layer["scale"] = "1.02 1.02 1";
                    layer["parallaxDepth"] = "0.5 0.5";
                    break;
                case 64:
                    // Only the cyan emitter crosses the launcher rim. WPF owns it.
                    objects.RemoveAt(i);
                    break;
                case 94:
                    layer["parallaxDepth"] = "0.82 0.82";
                    break;
                case 116:
                    layer["parallaxDepth"] = "1.05 1.05";
                    break;
            }
        }

        // Leave the original MP4, both particle presets and every PKG offset intact.
        byte[] json = Encoding.UTF8.GetBytes(scene.ToJsonString());
        if (json.Length > entry.Length) throw new InvalidDataException("Machine Love 场景描述超出原始长度。");
        json.AsSpan().CopyTo(entry);
        entry[json.Length..].Fill((byte)' ');
    }

    static FloatingScreenLayer[] ReadRibbons(ReadOnlySpan<byte> tex)
    {
        // Uncompressed RGBA8. Only the full-resolution first mip is needed.
        const int bytes = TextureWidth * TextureHeight * 4;
        if (tex.Length < 91 + bytes || !tex.StartsWith("TEXV0005\0TEXI0001\0"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[18..]) != 0 || !tex[46..].StartsWith("TEXB0004\0"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[71..]) != TextureWidth ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[75..]) != TextureHeight ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[79..]) != 0 ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[87..]) != bytes)
            throw new InvalidDataException("不支持的 Machine Love 彩带纹理格式。");
        var source = tex.Slice(91, bytes);

        // Pre-project the ten pieces at different tilts rather than rotating
        // visuals independently of the sharp and frosted wallpaper samples.
        ReadOnlySpan<(int Angle, double Facing, double Skew)> poses = [
            (-52, .80, .13), (21, .48, -.20), (-13, .91, .10), (43, .74, -.22), (-33, .52, -.16),
            (5, .75, .18), (55, .82, .08), (-41, .63, .24), (31, .91, .07), (-21, .67, -.14)
        ];
        // Keep the original cyan density. The extra pieces come in left/right
        // pairs, with a few accents sampled from the composition's palette.
        ReadOnlySpan<(int Length, int Pose, int Tint)> edge = [
            (48, 3, 0x40F4DB), (53, 0, 0x86CFFF), (55, 2, 0xFF96BA), (46, 8, 0x48FADA),
            (44, 5, 0xFFDE79), (56, 7, 0xFF9FBF), (54, 9, 0x85CAFF), (42, 4, 0xFFE380),
            (47, 6, 0x35F8E8), (56, 1, 0x31F3D3), (51, 5, 0xFF9DBB), (45, 2, 0x92CBFF)
        ];
        var layers = new FloatingScreenLayer[poses.Length + edge.Length];
        for (int i = 0; i < poses.Length; i++) {
            var (angle, facing, skew) = poses[i];
            double t = (double)i / (poses.Length - 1);
            int length = 40 + 2 * i, side = length + 8;
            var tint = Color.FromRgb((byte)Math.Round(36 + 8 * t), 255, (byte)Math.Round(213 + 33 * t));
            var image = Project(source, side, length, angle, facing, skew, tint);
            layers[i] = new FloatingScreenLayer(image, 0, 0, side, side, 1.15 + .75 * t, .7 + .5 * t, 0, 0);
        }
        for (int j = 0; j < edge.Length; j++) {
            var (length, pose, rgb) = edge[j];
            var (angle, facing, skew) = poses[pose];
            var tint = Color.FromRgb((byte)(rgb >> 16), (byte)((rgb >> 8) & 255), (byte)(rgb & 255));
            int side = length + 8, band = j / 2 % 3;
            var image = Project(source, side, length, angle, facing, skew, tint);
            double speed = band switch { 0 => .865, 1 => 1.137, _ => .749 };
            layers[poses.Length + j] = new FloatingScreenLayer(image, 0, 0, side, side, .74 + .09 * band, speed, 0, 0);
        }
        return layers;
    }

    static BitmapSource Project(ReadOnlySpan<byte> source, int side, int length, int angle, double facing, double skew, Color tint)
    {
        // The original sprite is white. Apply the emitter colour
        // and sample its alpha on a 2x grid, including subpixel edge coverage.
        int width = side * 2;
        byte[] pixels = new byte[width * width * 4];
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        double height = length * facing * TextureHeight / TextureWidth;
        for (int y = 0; y < width; y++) {
            double dy = (y + .5 - side) * .5;
            for (int x = 0; x < width; x++) {
                double dx = (x + .5 - side) * .5;
                double v = dy * cos - dx * sin;
                double u = dx * cos + dy * sin - skew * v;
                double edge = Math.Min(length * .5 - Math.Abs(u), height * .5 - Math.Abs(v));
                if (edge <= -.25) continue;
                int sx = Math.Clamp((int)((u / length + .5) * TextureWidth), 0, TextureWidth - 1);
                int sy = Math.Clamp((int)((v / height + .5) * TextureHeight), 0, TextureHeight - 1);
                int alpha = (int)Math.Round(source[(sy * TextureWidth + sx) * 4 + 3] * Math.Min(1, edge * 2 + .5));
                int p = (y * width + x) * 4;
                pixels[p] = (byte)((tint.B * alpha + 127) / 255);
                pixels[p + 1] = (byte)((tint.G * alpha + 127) / 255);
                pixels[p + 2] = (byte)((tint.R * alpha + 127) / 255);
                pixels[p + 3] = (byte)alpha;
            }
        }
        var image = BitmapSource.Create(width, width, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }
}
