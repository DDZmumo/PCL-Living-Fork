// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using SchematicKit;
using Xunit;

namespace PCLLF.Modern.Tests;

// BlockLanguage is a process-wide host setting.
[CollectionDefinition(nameof(SchematicLanguageCollection), DisableParallelization = true)]
public sealed class SchematicLanguageCollection { }

[Collection(nameof(SchematicLanguageCollection))]
public sealed class SchematicAssetIndexTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("pcllf-asset-index-");
    public void Dispose() => root.Delete(true);

    private string Archive(string name, params (string Path, string Text)[] entries)
    {
        string path = Path.Combine(root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var stream = archive.CreateEntry("assets/" + entry, CompressionLevel.NoCompression).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
        return path;
    }

    private string KubeFile(string entry, string text)
    {
        string path = Path.Combine(root.FullName, "kubejs", "assets", entry);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ActivePacksOverrideKubeJsThenModsThenVanillaForAllThreeAssetKinds()
    {
        const string state = "minecraft/blockstates/stone.json";
        const string model = "minecraft/models/block/stone.json";
        const string texture = "minecraft/textures/block/stone.png";
        static string Json(string origin) => $$"""{"origin":"{{origin}}"}""";
        string Layer(string path, string origin) =>
            Archive(path, (state, Json(origin)), (model, Json(origin)), (texture, origin));
        static void Check(SchematicAssets assets, string expected)
        {
            Assert.Equal(expected, assets.GetBlockState("minecraft:stone")?.GetProperty("origin").GetString());
            Assert.Equal(expected, assets.GetModel("block/stone")?.GetProperty("origin").GetString());
            Assert.True(assets.TryGetTextureEntry("block/stone", out var entry));
            // Test the selected entry bytes here. WorldSchematicMaterialTests exercises the PNG decoder.
            using var reader = new StreamReader(entry.Open());
            Assert.Equal(expected, reader.ReadToEnd());
        }

        string jar = Layer("client.jar", "client");
        string mods = root.CreateSubdirectory("mods").FullName;
        Layer("mods/override.jar", "mod");
        using (var original = new SchematicAssets(jar, null, default, [])) Check(original, "client");
        using (var legacy = new SchematicAssets(jar, mods, default)) Check(legacy, "client");
        using (var mod = new SchematicAssets(jar, mods, default, [])) Check(mod, "mod");
        KubeFile(state, Json("kube"));
        KubeFile(model, Json("kube"));
        KubeFile(texture, "kube");
        string a = Layer("resourcepacks/a.zip", "A");
        string b = Layer("resourcepacks/b.zip", "B");
        using (var inactive = new SchematicAssets(jar, mods, default, [])) Check(inactive, "kube");
        using (var ab = new SchematicAssets(jar, mods, default, [a, b])) Check(ab, "B");
        using (var ba = new SchematicAssets(jar, mods, default, [b, a])) Check(ba, "A");
    }

    [Fact]
    public void LocalesMergeByKeyBeforeEnglishFallbackAcrossVanillaAndModNamespaces()
    {
        string jar = Archive("versions/Test/Test.jar",
            ("minecraft/lang/en_us.json", """{"block.minecraft.sand":"Sand","block.minecraft.dirt":"Dirt"}"""),
            ("minecraft/lang/zh_cn.json", """{"block.minecraft.dirt":"泥土"}"""));
        string mods = root.CreateSubdirectory("mods").FullName;
        Archive("mods/decor.jar",
            ("decor/lang/zh_cn.json", """{"block.decor.ore":"矿石","block.decor.tile":"砖"}"""),
            ("decor/lang/en_us.json", """{"block.decor.panel":"Panel"}"""));
        KubeFile("decor/lang/zh_cn.json", """{"block.decor.tile":"地砖","block.decor.ore":"原矿"}""");
        string a = Archive("a.zip",
            ("minecraft/lang/zh_cn.json", """{"block.minecraft.stone":"石头","block.minecraft.glass":"玻璃"}"""),
            ("decor/lang/zh_cn.json", """{"block.decor.tile":"白砖"}"""));
        string b = Archive("b.zip",
            ("minecraft/lang/zh_cn.json", """{"block.minecraft.stone":"岩石"}"""),
            ("minecraft/lang/en_us.json", """{"block.minecraft.stone":"Rock","block.minecraft.dirt":"Pack dirt"}"""),
            ("decor/lang/zh_cn.json", """{"block.decor.tile":"青砖"}"""),
            ("decor/lang/en_us.json", """{"block.decor.tile":"Tile","block.decor.ore":"Ore"}"""));
        using var assets = new SchematicAssets(jar, mods, default, [a, b]);
        string Name(string id) => BlockNames.Get(id, jar, assets);
        var original = SchematicOptions.BlockLanguage;
        try
        {
            SchematicOptions.BlockLanguage = "zh_cn";
            Assert.Equal("岩石", Name("minecraft:stone"));
            Assert.Equal("玻璃", Name("glass"));
            Assert.Equal("泥土", Name("dirt"));
            Assert.Equal("Sand", Name("sand"));
            Assert.Equal("青砖", Name("decor:tile"));
            Assert.Equal("原矿", Name("decor:ore"));
            Assert.Equal("Panel", Name("decor:panel"));
            SchematicOptions.BlockLanguage = "en_us";
            Assert.Equal("Rock", Name("stone"));
            Assert.Equal("Pack dirt", Name("dirt"));
            Assert.Equal("Tile", Name("decor:tile"));
            SchematicOptions.BlockLanguage = "zh_cn";
            Assert.Equal("岩石", Name("stone"));
        }
        finally { SchematicOptions.BlockLanguage = original; }
    }

    [Fact]
    public void IndexedVanillaNamesFillPackGapsAndFollowTheSelectedLanguage()
    {
        string jar = Archive("versions/Test/Test.jar",
            ("minecraft/lang/en_us.json", """{"block.minecraft.sand":"Sand","block.minecraft.stone":"Stone"}"""));
        string pack = Archive("active.zip",
            ("minecraft/lang/zh_cn.json", """{"block.minecraft.stone":"包内石头"}"""));
        File.WriteAllText(Path.ChangeExtension(jar, ".json"), """{"assetIndex":{"id":"test"}}""");
        string indexes = root.CreateSubdirectory("assets/indexes").FullName;
        string objects = root.CreateSubdirectory("assets/objects/aa").FullName;
        string hash = new('a', 40);
        File.WriteAllText(Path.Combine(indexes, "test.json"),
            """{"objects":{"minecraft/lang/zh_cn.json":{"hash":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}}""");
        File.WriteAllText(Path.Combine(objects, hash), """{"block.minecraft.sand":"沙子","block.minecraft.stone":"石头"}""");
        var original = SchematicOptions.BlockLanguage;
        try
        {
            using var assets = new SchematicAssets(jar, null, default, [pack]);
            SchematicOptions.BlockLanguage = "zh_cn";
            Assert.Equal("包内石头", BlockNames.Get("stone", jar, assets));
            Assert.Equal("沙子", BlockNames.Get("sand", jar, assets));
            Assert.Equal("石头", BlockNames.Get("stone", jar));
            SchematicOptions.BlockLanguage = "en_us";
            Assert.Equal("Stone", BlockNames.Get("stone", jar));
            Assert.Equal("Sand", BlockNames.Get("sand", jar, assets));
        }
        finally { SchematicOptions.BlockLanguage = original; }
    }

    [Fact]
    public void ReopeningSamePathsReadsReplacementsEvenWithMatchingLengthAndTimestamp()
    {
        var stamp = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string value in new[] { "one", "two" })
        {
            string jar = Archive("versions/Test/Test.jar",
                ("minecraft/lang/en_us.json", $$"""{"block.minecraft.sand":"{{value}}"}"""));
            string pack = Archive("pack.zip",
                ("minecraft/lang/en_us.json", $$"""{"block.minecraft.stone":"{{value}}"}"""));
            File.SetLastWriteTimeUtc(jar, stamp);
            File.SetLastWriteTimeUtc(pack, stamp);
            using var assets = new SchematicAssets(jar, null, default, [pack]);
            Assert.Equal(value, BlockNames.Get("sand", jar, assets));
            Assert.Equal(value, BlockNames.Get("stone", jar, assets));
        }
    }

    [Fact]
    public void StandaloneNameLookupInvalidatesTheCachedJarOnReplacement()
    {
        string jar = Archive("versions/Test/Test.jar", ("minecraft/lang/en_us.json", """{"block.minecraft.sand":"Old"}"""));
        File.SetLastWriteTimeUtc(jar, DateTime.UnixEpoch.AddYears(50));
        Assert.Equal("Old", BlockNames.Get("sand", jar));
        Archive("versions/Test/Test.jar", ("minecraft/lang/en_us.json", """{"block.minecraft.sand":"New"}"""));
        File.SetLastWriteTimeUtc(jar, DateTime.UnixEpoch.AddYears(51));
        Assert.Equal("New", BlockNames.Get("sand", jar));
    }

    [Fact]
    public void OversizedModelCannotShadowAValidModel()
    {
        const string model = "minecraft/models/block/stone.json";
        string jar = Archive("client.jar", (model, """{"origin":"client"}"""));
        string pack = Archive("bad.zip", (model, """{"origin":"pack"}""".PadRight(1024 * 1024 + 1)));
        using var assets = new SchematicAssets(jar, null, default, [pack]);
        Assert.Equal("client", assets.GetModel("block/stone")?.GetProperty("origin").GetString());
    }

    [Fact]
    public void UnsafePathsAndArchiveLinksAreIgnoredEvenWithoutFilesystemSymlinkPrivileges()
    {
        string valid = Archive("enabled.zip", ("test/models/block/ok.json", "{}"),
            ("test/models/block/linked.json", "{}"), ("test/models/../hidden.json", "{}"));
        using (var archive = ZipFile.Open(valid, ZipArchiveMode.Update))
            archive.GetEntry("assets/test/models/block/linked.json")!.ExternalAttributes = unchecked((int)0xA1FF0000);
        string other = Archive("other.zip", ("other/models/block/ignored.json", "{}"));
        string disguised = Archive("renamed.jar", ("jar/models/block/ignored.json", "{}"));
        string traversed = Path.Combine(root.CreateSubdirectory("sub").FullName, "..", "other.zip");
        using var assets = new SchematicAssets(null, null, default,
            [valid, traversed, Path.GetFileName(other), disguised]);
        Assert.NotNull(assets.GetModel("test:block/ok"));
        Assert.Null(assets.GetModel("test:block/linked"));
        Assert.Null(assets.GetModel("test:../hidden"));
        Assert.False(assets.HasNamespace("other"));
        Assert.False(assets.HasNamespace("jar"));
    }

    [Fact]
    public void LinkedFilesAndParentDirectoriesAreIgnored()
    {
        string external = root.CreateSubdirectory("external").FullName;
        string jar = Archive("external/client.jar", ("client/models/block/fixture.json", "{}"));
        string pack = Archive("external/pack.zip", ("pack/models/block/fixture.json", "{}"));
        Archive("external/mods/mod.jar", ("mod/models/block/fixture.json", "{}"));
        File.WriteAllText(Path.Combine(root.CreateSubdirectory("external/assets/kube/models/block").FullName, "fixture.json"), "{}");
        string clientLink = Path.Combine(root.FullName, "client.jar");
        string packLink = Path.Combine(root.FullName, "pack.zip");
        string mods = Path.Combine(root.FullName, "mods");
        string parent = Path.Combine(root.FullName, "linked");
        try
        {
            File.CreateSymbolicLink(clientLink, jar);
            File.CreateSymbolicLink(packLink, pack);
            Directory.CreateSymbolicLink(mods, Path.Combine(external, "mods"));
            Directory.CreateSymbolicLink(Path.Combine(root.FullName, "kubejs"), external);
            Directory.CreateSymbolicLink(parent, external);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
        {
            // Creating symlinks can require extra privileges on Windows.
            return;
        }
        using var assets = new SchematicAssets(clientLink, mods, default, [packLink, Path.Combine(parent, "pack.zip")]);
        foreach (string scope in new[] { "client", "pack", "mod", "kube" })
            Assert.Null(assets.GetModel(scope + ":block/fixture"));
    }
}
