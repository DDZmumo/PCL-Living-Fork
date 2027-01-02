// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using PCLLF.Desktop.Backend;
using SkiaSharp;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // No changes to the executable Java fixture. This second game contains only
    // test metadata and locally generated assets, mirroring SchematicPreviewChecks.
    private sealed class SchematicTextures
    {
        public string Root { get; }
        public string Version { get; }
        private readonly string jar;
        private string pack = "", schematic = "", options = "";

        public SchematicTextures(Instance original)
        {
            // PreparePreviewFiles has already checked this disposable game and its parent.
            Root = LibraryFiles.Child(Path.GetDirectoryName(original.Root)!, "texture-game");
            Version = Directory.CreateDirectory(LibraryFiles.Child(Root, "versions/1.21.1")).FullName;
            File.Copy(LibraryFiles.Child(original.Folder, "1.21.1.json"), LibraryFiles.Child(Version, "1.21.1.json"));
            jar = LibraryFiles.Child(Version, "1.21.1.jar");
            using var archive = ZipFile.Open(jar, ZipArchiveMode.Create);
            Text(archive, "assets/minecraft/lang/en_us.json",
                """{"block.minecraft.stone":"Fixture stone","block.minecraft.sand":"Fixture sand"}""");
            Text(archive, "assets/minecraft/blockstates/stone.json", """
                {"variants":{"":{"model":"minecraft:block/stone"}}}
                """);
            Text(archive, "assets/minecraft/models/block/stone.json", """
                {"textures":{"top":"minecraft:block/stone","bottom":"minecraft:block/base","side":"minecraft:block/edge"},
                 "elements":[{"from":[0,0,0],"to":[16,16,16],"faces":{
                  "up":{"texture":"#top"},"down":{"texture":"#bottom"},
                  "east":{"texture":"#side"},"west":{"texture":"#side"},
                  "north":{"texture":"#side"},"south":{"texture":"#side"}}}]}
                """);
            Tile(archive, "stone", new(232, 38, 30));
            Tile(archive, "edge", new(24, 224, 58));
            Tile(archive, "base", new(240, 190, 40));
            Tile(archive, "sand", new(25, 45, 235));
        }

        public void Install(Instance original, Instance selected)
        {
            Check(selected.Folder == Version && selected.HasDataDirectory, "select the texture-only game");
            schematic = LibraryFiles.Child(selected.Data, "schematics/Atlas.schem");
            pack = LibraryFiles.Child(selected.Data, "resourcepacks/Palette.zip");
            options = LibraryFiles.Child(selected.Data, "options.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(schematic)!);
            Directory.CreateDirectory(Path.GetDirectoryName(pack)!);
            File.Copy(LibraryFiles.Child(original.Data, "schematics/Atlas.schem"), schematic);
            using var archive = ZipFile.Open(pack, ZipArchiveMode.Create);
            Text(archive, "pack.mcmeta", """{"pack":{"pack_format":34,"description":"Local test palette"}}""");
            Text(archive, "assets/minecraft/lang/en_us.json", """{"block.minecraft.stone":"Pack stone"}""");
            Tile(archive, "stone", new(218, 26, 207));
        }

        public void EnablePack()
        {
            using var file = new FileStream(options, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write("""resourcePacks:["vanilla","file/Palette.zip"]"""u8);
        }

        public void CheckReleased()
        {
            foreach (var file in new[] { jar, pack, schematic })
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                Check(stream.Length > 0, "preview truncated " + file);
            }
            Check(Directory.EnumerateFiles(Path.GetDirectoryName(schematic)!).Single() == schematic,
                "preview wrote a sidecar beside the schematic");
        }

        private static void Text(ZipArchive archive, string name, string text)
        {
            using var entry = archive.CreateEntry(name).Open();
            entry.Write(Encoding.UTF8.GetBytes(text));
        }

        private static void Tile(ZipArchive archive, string name, SKColor color)
        {
            using var entry = archive.CreateEntry($"assets/minecraft/textures/block/{name}.png").Open();
            using var bitmap = new SKBitmap(16, 16);
            bitmap.Erase(color);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            entry.Write(png.ToArray());
        }

        private static SKBitmap Decode(Image image)
        {
            using var png = new MemoryStream();
            ((Bitmap)image.Source!).Save(png, new PngBitmapEncoderOptions());
            png.Position = 0;
            return SKBitmap.Decode(png) ?? throw new InvalidOperationException("Missing texture pixels");
        }

        public static void CheckPixels(Image scene, Image stone, Image sand, bool packed)
        {
            static bool Red(SKColor c) => c.Red > 145 && c.Blue < 70 && c.Green < 75;
            static bool Purple(SKColor c) => c.Red > 145 && c.Blue > 130 && c.Green < 75;
            static bool Green(SKColor c) => c.Green > 95 && c.Red < 50 && c.Blue < 85;
            static bool Blue(SKColor c) => c.Blue > 120 && c.Red < 55 && c.Green < 75;
            bool Top(SKColor c) => packed ? Purple(c) : Red(c);
            using var icon = Decode(stone);
            Check(icon.Width == 24 && icon.Height == 24 && icon.GetPixel(0, 0).Alpha == 0,
                "stone icon size and transparent corner");
            var left = icon.GetPixel(6, 12);
            var right = icon.GetPixel(18, 12);
            Check(Top(icon.GetPixel(12, 6)) && Green(left) && Green(right) && left.Green > right.Green,
                $"textured and independently shaded icon faces: {icon.GetPixel(12, 6)}, {left}, {right}");
            using var other = Decode(sand);
            Check(Blue(other.GetPixel(12, 6)), "JAR-only sand material lost under the active pack");
            using var rendered = Decode(scene);
            var pixels = rendered.Pixels;
            Check(pixels.Count(Top) > 100 && pixels.Count(Green) > 100 && pixels.Count(Blue) > 100 &&
                !pixels.Any(c => packed ? Red(c) : Purple(c)), $"wrong 3D surface colors (pack enabled: {packed})");
        }
    }
}
