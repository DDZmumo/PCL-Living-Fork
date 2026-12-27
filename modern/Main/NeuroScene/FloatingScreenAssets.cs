// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using K4os.Compression.LZ4;

namespace PCL;

internal sealed record FloatingScreenLayer(BitmapSource Image, double CenterX, double CenterY,
    double Width, double Height, double Depth, double Speed, double ShiftX, double ShiftY,
    bool IsTwins = false)
{
    // Keep the authored strip's projection when the viewport is very wide.
    // A cropped card may be far from the centre of its original strip.
    internal double AnchorLeft { get; init; } = CenterX - Width / 2;
    internal double AnchorRight { get; init; } = CenterX + Width / 2;
    internal double AnchorY { get; init; } = CenterY;
}

/// <summary>Only for the verified 3853784226 revision. Call on a worker after checking the package hash.</summary>
internal static class FloatingScreenAssets
{
    // WebWallGL clamps the camera vector at 60 scene pixels. Increase the
    // depth, not the input sensitivity, so motion continues across the window
    // rather than saturating near the center. Match both presenters.
    const double DepthGain = 6;
    internal const double CameraStrength = .25 / DepthGain;
    private const string VideoName = "3853784226-3C2B96E8-900p.mp4";
    private static string VideoSource => Path.Combine(NeuroSceneOptions.Assets, VideoName);
    internal static string CachedVideoPath => NeuroSceneOptions.Package is { } package && NeuroSceneOptions.Embedded(package)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PCL Living Fork", "NeuroScene", "Video", VideoName) : VideoSource;

    internal static FloatingScreenLayer[] Extract(byte[] package) => Extract(package, out _);

    internal static FloatingScreenLayer[] Extract(byte[] package, out int transportSize) =>
        ExtractScene(package, false, false, out transportSize, out _);

    internal static FloatingScreenLayer[] Extract(byte[] package, out int transportSize, out FloatingScreenLayer[]? backdrop) =>
        ExtractScene(package, false, true, out transportSize, out backdrop);

    internal static FloatingScreenLayer[] ExtractScene(byte[] package, bool compact, bool native,
        out int transportSize, out FloatingScreenLayer[]? backdrop)
    {
        backdrop = null;
        using var reader = new BinaryReader(new MemoryStream(package, writable: false));
        string Name() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        if (Name() != "PKGV0024") throw new InvalidDataException("不支持的场景包版本。");
        int count = reader.ReadInt32();
        var index = new Dictionary<string, (int Offset, int Size, int DirectoryPosition)>(StringComparer.Ordinal);
        const string videoEntry = "materials/壁纸背景.tex";
        for (int i = 0; i < count; i++) {
            string name = Name();
            int position = (int)reader.BaseStream.Position;
            index.Add(name, (reader.ReadInt32(), reader.ReadInt32(), position));
        }
        int start = (int)reader.BaseStream.Position;
        Span<byte> Entry(string key)
        {
            var entry = index[key];
            return package.AsSpan(start + entry.Offset, entry.Size);
        }
        ReadOnlySpan<byte> TextureOf(JsonNode obj)
        {
            var model = JsonNode.Parse(Entry(obj["image"]!.GetValue<string>()))!;
            var material = JsonNode.Parse(Entry(model["material"]!.GetValue<string>()))!;
            return Entry("materials/" + material["passes"]![0]!["textures"]![0]!.GetValue<string>() + ".tex");
        }

        var scene = JsonNode.Parse(Entry("scene.json"))!;
        var objects = scene["objects"]!.AsArray();
        scene["general"]!["cameraparallaxamount"] = .5;
        scene["general"]!["cameraparallaxmouseinfluence"] = CameraStrength * 2;
        double sceneHeight = scene["general"]!["orthogonalprojection"]!["height"]!.GetValue<double>();
        JsonNode? symbols = null, footprints = null;
        var layers = new List<FloatingScreenLayer>(16);
        for (int i = 0; i < objects.Count; i++) {
            var obj = objects[i]!;
            int id = obj["id"]!.GetValue<int>();
            var depth = Vector(obj, "parallaxDepth");
            double depthX = depth.X * DepthGain;
            obj["parallaxDepth"] = FormattableString.Invariant($"{depthX:F5} {depth.Y * DepthGain:F5}");
            if (id == 37) symbols = obj;
            if (id == 172) footprints = obj;
            if (id is not (108 or 128 or 129 or 31)) continue;
            var texture = TextureOf(obj);
            var origin = Vector(obj, "origin");
            var scale = Vector(obj, "scale");
            var size = Vector(obj, "size");
            double width = size.X * scale.X, height = size.Y * scale.Y;
            if (id == 31) {
                // Both chibis are one transparent PNG. Keep this layer free of shake.
                layers.Add(new FloatingScreenLayer(ReadPng(texture), origin.X, sceneHeight - origin.Y, width, height,
                    depthX, 0, 0, 0, IsTwins: true));
                objects.RemoveAt(i--);
                continue;
            }
            var pass = obj["effects"]![0]!["passes"]![0]!;
            var settings = pass["constantshadervalues"]!;
            var image = ReadTexture(texture, 4);
            var mask = ReadTexture(Entry("materials/" + pass["textures"]![1]!.GetValue<string>() + ".tex"), 8);
            double amplitude = settings["strength"]!.GetValue<double>();
            var pixels = Decode(image, mask, out var flow, out var occupied);

            // The original flow maps are almost uniform over each screen group.
            // The shader offsets UVs, so the corresponding content moves in the opposite direction.
            double shift = -0.996 * amplitude * amplitude;
            double speed = settings["speed"]!.GetValue<double>();
            double sx = width / image.Width, sy = height / image.Height;
            double left = origin.X - width / 2, top = sceneHeight - origin.Y - height / 2;
            // Keep the previous row anchors, but give each disconnected screen
            // a separate image for the entrance. Flow is still texture-relative.
            for (int y = 0; y < occupied.Length;) {
                if (!occupied[y]) { y++; continue; }
                int first = Math.Max(0, y - 1);
                while (y < occupied.Length && occupied[y]) y++;
                int rows = Math.Min(occupied.Length, y + 1) - first;
                foreach (var (bounds, card) in SplitScreens(pixels, image.Width, first, rows)) {
                    layers.Add(new FloatingScreenLayer(card,
                        left + sx * (bounds.X + bounds.Width * .5), top + sy * (bounds.Y + bounds.Height * .5),
                        sx * bounds.Width, sy * bounds.Height, depthX, speed, shift * width * flow.X, shift * height * flow.Y) {
                        AnchorLeft = left, AnchorRight = left + width, AnchorY = top + sy * (first + rows * .5)
                    });
                }
            }
            objects.RemoveAt(i--);
        }
        if (layers.Count < 4 || !layers[^1].IsTwins) throw new InvalidDataException("场景屏幕图层数量异常。");

        // Preserve the scene entry length until all reads at the original offsets finish.
        byte[] json = Encoding.UTF8.GetBytes(scene.ToJsonString());
        Span<byte> entryBytes = Entry("scene.json");
        if (json.Length > entryBytes.Length) throw new InvalidDataException("场景描述超出原始长度。");
        json.AsSpan().CopyTo(entryBytes);
        entryBytes[json.Length..].Fill((byte)' ');

        // The PKG directory uses offsets relative to the end of the directory.
        // Move the suffix only once, after all reads. Do not ship the unused
        // remainder of the original video to the WebView as a large zero fill.
        transportSize = package.Length;
        if (index.TryGetValue(videoEntry, out var video)) {
            int removed = compact ? 0 : SubstituteCachedVideo(Entry(videoEntry));
            if (compact || removed > 0) {
                // These two objects remain in scene.json for WebWallGL fallback.
                // Decode before compacting the package, while the offsets are valid.
                if (native && symbols != null && footprints != null) {
                    try {
                        if (compact) {
                            // The package digest was verified before parsing. No duplicate
                            // MP4 needs to be stored in the executable or read into memory.
                            var mp4 = Entry(videoEntry)[91..];
                            EnsureNativeVideo(mp4, SHA256.HashData(mp4));
                        }
                        backdrop = [
                            Backdrop(symbols, TextureOf(symbols), true, sceneHeight),
                            Backdrop(footprints, TextureOf(footprints), false, sceneHeight)
                        ];
                    } catch (Exception ex) when (ex is not (OutOfMemoryException or AccessViolationException)) {
                        backdrop = null;
                    }
                }
                if (removed == 0) return layers.ToArray();
                int end = video.Offset + video.Size;
                package.AsSpan(start + end).CopyTo(package.AsSpan(start + end - removed));
                BinaryPrimitives.WriteInt32LittleEndian(package.AsSpan(video.DirectoryPosition + 4), video.Size - removed);
                foreach (var entry in index.Values) {
                    if (entry.Offset >= end)
                        BinaryPrimitives.WriteInt32LittleEndian(package.AsSpan(entry.DirectoryPosition), entry.Offset - removed);
                }
                transportSize -= removed;
            }
        }
        return layers.ToArray();
    }

    static FloatingScreenLayer Backdrop(JsonNode obj, ReadOnlySpan<byte> tex, bool png, double sceneHeight)
    {
        BitmapSource source;
        if (png) {
            source = ReadPng(tex, halfSize: true);
        } else {
            var mip = ReadTexture(tex, 4);
            var data = Decode(mip, null, out _, out _);
            source = BitmapSource.Create(mip.Width, mip.Height, 96, 96, PixelFormats.Pbgra32, null, data, mip.Width * 4);
        }

        // Materialize the scaled, premultiplied pixels once. A TransformedBitmap
        // alone would keep the larger decoder, mip and stream alive with the scene.
        double factor = Math.Min(1600d / source.PixelWidth, 900d / source.PixelHeight);
        if (factor < 1) source = new TransformedBitmap(source, new ScaleTransform(factor, factor));
        int w = source.PixelWidth, h = source.PixelHeight;
        byte[] pixels = new byte[checked(w * h * 4)];
        source.CopyPixels(pixels, w * 4, 0);
        var art = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        art.Freeze();

        var origin = Vector(obj, "origin");
        var scale = Vector(obj, "scale");
        var size = Vector(obj, "size");
        // Depth was already amplified in the scene pass above.
        return new FloatingScreenLayer(art, origin.X, sceneHeight - origin.Y, size.X * scale.X, size.Y * scale.Y,
            Vector(obj, "parallaxDepth").X, 0, 0, 0);
    }

    // Label every nonzero alpha texel, including antialiased edges. Diagonally
    // connected pixels stay together, so touching or overlapping cards are one
    // animation unit. Crops alone are insufficient: two bounds in 108 overlap.
    static IEnumerable<(Int32Rect Bounds, BitmapSource Card)> SplitScreens(byte[] pixels, int width, int first, int rows)
    {
        var labels = new byte[width * rows];
        var pending = new Queue<int>();
        var regions = new List<Int32Rect>();
        int offset = first * width;
        for (int seed = 0; seed < labels.Length; seed++) {
            if (labels[seed] != 0 || pixels[(offset + seed) * 4 + 3] == 0) continue;
            byte label = checked((byte)(regions.Count + 1));
            labels[seed] = label;
            pending.Enqueue(seed);
            int left = width, top = rows, right = 0, bottom = 0;
            while (pending.TryDequeue(out int index)) {
                int y = index / width, x = index - y * width;
                // Retain a one-texel transparent guard for bilinear sampling,
                // but do not extend real edges beyond the source texture.
                int x0 = Math.Max(0, x - 1), x1 = Math.Min(width, x + 2);
                int y0 = Math.Max(0, y - 1), y1 = Math.Min(rows, y + 2);
                left = Math.Min(left, x0); right = Math.Max(right, x1);
                top = Math.Min(top, y0); bottom = Math.Max(bottom, y1);
                for (int row = y0; row < y1; row++) {
                    for (int i = row * width + x0; i < row * width + x1; i++) {
                        if (labels[i] != 0 || pixels[(offset + i) * 4 + 3] == 0) continue;
                        labels[i] = label;
                        pending.Enqueue(i);
                    }
                }
            }
            regions.Add(new Int32Rect(left, first + top, right - left, bottom - top));
        }
        for (int i = 0; i < regions.Count; i++) {
            var r = regions[i];
            int stride = r.Width * 4;
            var crop = new byte[stride * r.Height];
            for (int row = 0; row < r.Height; row++) {
                int src = (r.Y + row) * width + r.X;
                Buffer.BlockCopy(pixels, src * 4, crop, row * stride, stride);
                for (int col = 0; col < r.Width; col++) {
                    byte owner = labels[src - offset + col];
                    if (owner != 0 && owner != i + 1) Array.Clear(crop, row * stride + col * 4, 4);
                }
            }
            var card = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Pbgra32, null, crop, stride);
            card.Freeze();
            yield return (r, card);
        }
    }

    // Return the number of bytes reclaimed, keeping the original logical
    // texture dimensions. The decoder reads its resolution from the stream.
    private static int SubstituteCachedVideo(Span<byte> texture)
    {
        const int header = 91;
        if (texture.Length < 99 || !texture.StartsWith("TEXV0005\0TEXI0001\0"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(texture[87..]) != texture.Length - header ||
            !texture[95..].StartsWith("ftyp"u8)) return 0;
        string path = VideoSource;
        try {
            using var checksum = NeuroSceneOptions.OpenRead(path + ".sha256");
            if (checksum.Length != 64) return 0;
            Span<byte> expected = stackalloc byte[64];
            checksum.ReadExactly(expected);
            using var file = NeuroSceneOptions.OpenRead(path);
            if (file.Length < 1024 || file.Length > texture.Length - header) return 0;
            var video = new byte[(int)file.Length];
            file.ReadExactly(video);
            byte[] hash = SHA256.HashData(video);
            if (!video.AsSpan(4, 4).SequenceEqual("ftyp"u8) ||
                !string.Equals(Convert.ToHexString(hash), Encoding.ASCII.GetString(expected), StringComparison.OrdinalIgnoreCase)) return 0;
            BinaryPrimitives.WriteInt32LittleEndian(texture[87..], video.Length);
            video.AsSpan().CopyTo(texture[header..]);
            return texture.Length - header - video.Length;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Missing or concurrently replaced cache: keep the verified original.
            return 0;
        }
    }

    // Media Foundation needs a path. Cache only this silent proxy, off the
    // dispatcher, and re-use it on subsequent runs. The original scene stays
    // in the bundle, including when a read-only profile needs the WebGL fallback.
    private static void EnsureNativeVideo(ReadOnlySpan<byte> video, byte[] hash)
    {
        string path = CachedVideoPath;
        if (!Path.IsPathFullyQualified(path)) throw new IOException("无法定位本地壁纸缓存。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) {
            using var existing = File.OpenRead(path);
            if (existing.Length == video.Length && SHA256.HashData(existing).AsSpan().SequenceEqual(hash)) return;
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(video);
            File.Move(temporary, path, true);
        } finally {
            try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static BitmapSource ReadPng(ReadOnlySpan<byte> tex, bool halfSize = false)
    {
        if (tex.Length < 91 || !tex.StartsWith("TEXV0005\0TEXI0001\0"u8) || !tex[46..].StartsWith("TEXB0004\0"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[59..]) != 13 ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[79..]) != 0)
            throw new InvalidDataException("Unexpected PNG texture format.");
        var mip = tex[71..];
        if (halfSize) mip = mip[(20 + BinaryPrimitives.ReadInt32LittleEndian(mip[16..]))..];
        int size = BinaryPrimitives.ReadInt32LittleEndian(mip[16..]);
        if (size <= 0 || size > mip.Length - 20 || BinaryPrimitives.ReadInt32LittleEndian(mip[8..]) != 0)
            throw new InvalidDataException("Invalid PNG mip.");
        using var stream = new MemoryStream(mip.Slice(20, size).ToArray(), writable: false);
        var png = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var pixels = new FormatConvertedBitmap(png.Frames[0], PixelFormats.Pbgra32, null, 0);
        pixels.Freeze();
        return pixels;
    }

    private static (double X, double Y) Vector(JsonNode obj, string name)
    {
        var parts = obj[name]!.GetValue<string>().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    private readonly record struct Texture(byte[] Data, int Width, int Height, int Stride);

    private static Texture ReadTexture(ReadOnlySpan<byte> tex, int format)
    {
        if (!tex.StartsWith("TEXV0005\0TEXI0001\0"u8) || !tex[46..].StartsWith("TEXB0004\0"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(tex[18..]) != format)
            throw new InvalidDataException("不支持的屏幕纹理格式。");

        // At 0.4357 scene scale the authored half-size mip is still larger
        // than one texel per world pixel. It avoids decoding a 46 MB BGRA surface.
        int divisor = format == 4 ? 2 : 1;
        int width = (BinaryPrimitives.ReadInt32LittleEndian(tex[34..]) + divisor - 1) / divisor;
        int height = (BinaryPrimitives.ReadInt32LittleEndian(tex[38..]) + divisor - 1) / divisor;
        var mip = tex[71..];
        if (divisor == 2) mip = mip[(20 + BinaryPrimitives.ReadInt32LittleEndian(mip[16..]))..];
        int paddedWidth = BinaryPrimitives.ReadInt32LittleEndian(mip);
        int paddedHeight = BinaryPrimitives.ReadInt32LittleEndian(mip[4..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(mip[12..]);
        int packed = BinaryPrimitives.ReadInt32LittleEndian(mip[16..]);
        if (width <= 0 || height <= 0 || paddedWidth < width || paddedHeight < height ||
            BinaryPrimitives.ReadInt32LittleEndian(mip[8..]) != 1 ||
            length != paddedWidth * paddedHeight * (format == 4 ? 1 : 2))
            throw new InvalidDataException("屏幕纹理尺寸异常。");
        var data = new byte[length];
        if (LZ4Codec.Decode(mip.Slice(20, packed), data.AsSpan()) != length)
            throw new InvalidDataException("屏幕纹理解压失败。");
        return new Texture(data, width, height, paddedWidth);
    }

    // BC3 (DXT5) blocks are 4x4 pixels with a separate interpolated alpha
    // palette. Crop the padding and premultiply as we decode for WPF.
    private static byte[] Decode(Texture image, Texture? motion, out (double X, double Y) flow, out bool[] occupied)
    {
        var mask = motion.GetValueOrDefault();
        int w = image.Width, h = image.Height;
        occupied = new bool[h];
        byte[] pixels = new byte[w * h * 4];
        Span<byte> alpha = stackalloc byte[8];
        Span<byte> colors = stackalloc byte[12];
        long sumR = 0, sumG = 0, weight = 0;
        for (int y = 0; y < h; y += 4) {
            for (int x = 0; x < w; x += 4) {
                var block = image.Data.AsSpan(y * image.Stride + x * 4, 16);
                alpha[0] = block[0];
                alpha[1] = block[1];
                alpha[6] = 0;
                alpha[7] = 255;
                int n = alpha[0] > alpha[1] ? 7 : 5;
                for (int i = 1; i < n; i++)
                    alpha[i + 1] = (byte)(((n - i) * alpha[0] + i * alpha[1] + n / 2) / n);
                ulong opacityIndices = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
                if (alpha[0] == 0 && opacityIndices == 0) continue;
                for (int i = 0; i < 2; i++) {
                    int color = BinaryPrimitives.ReadUInt16LittleEndian(block[(8 + i * 2)..]);
                    colors[3 * i] = (byte)(((color & 31) * 255 + 15) / 31);
                    colors[3 * i + 1] = (byte)((((color >> 5) & 63) * 255 + 31) / 63);
                    colors[3 * i + 2] = (byte)(((color >> 11) * 255 + 15) / 31);
                }
                for (int i = 0; i < 3; i++) {
                    colors[6 + i] = (byte)((colors[i] * 2 + colors[i + 3] + 1) / 3);
                    colors[9 + i] = (byte)((colors[i] + 2 * colors[i + 3] + 1) / 3);
                }
                uint colorIndices = BinaryPrimitives.ReadUInt32LittleEndian(block[12..]);
                for (int i = 0; i < 16; i++, opacityIndices >>= 3, colorIndices >>= 2) {
                    int a = alpha[(int)(opacityIndices & 7)];
                    int px = x + (i & 3), py = y + (i >> 2);
                    if (a == 0 || px >= w || py >= h) continue;
                    int dest = (py * w + px) * 4, palette = 3 * (int)(colorIndices & 3);
                    for (int c = 0; c < 3; c++) pixels[dest + c] = (byte)((colors[palette + c] * a + 127) / 255);
                    pixels[dest + 3] = (byte)a;
                    occupied[py] = true;
                    weight += a;
                    if (!motion.HasValue) continue;
                    int mx = (2 * px + 1) * mask.Width / (2 * w);
                    int my = (2 * py + 1) * mask.Height / (2 * h);
                    int m = (my * mask.Stride + mx) * 2;
                    sumR += mask.Data[m] * a;
                    sumG += mask.Data[m + 1] * a;
                }
            }
        }
        if (weight == 0) throw new InvalidDataException("屏幕纹理为空。");
        flow = !motion.HasValue ? default : ((sumR / (255.0 * weight) - 0.498) * 2, (sumG / (255.0 * weight) - 0.498) * 2);
        return pixels;
    }
}
