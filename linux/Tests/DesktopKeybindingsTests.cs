// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopKeybindingsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("keys-").FullName;
    private readonly Instance game;
    private string Options => Path.Combine(game.Data, "options.txt");

    public DesktopKeybindingsTests()
    {
        game = new(root, "sample", "1.20.1", null) { Isolated = true };
        Directory.CreateDirectory(game.Folder);
        File.WriteAllText(Path.Combine(game.Folder, "sample.json"),
            """{"id":"1.20.1","libraries":[],"pcllfIsolated":true,"arguments":{"jvm":[]}}""");
        File.WriteAllText(Path.Combine(root, "options.txt"), "key_key.jump:key.keyboard.r");
    }

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void DefaultsAreVisibleButCannotCreateAnOptionsFile()
    {
        var keys = DesktopKeybindings.Read(game, default);
        var jump = Assert.Single(keys.View("  跳跃 ", false).Blocks).Members.Single();
        Assert.False(jump.Saved);
        Assert.Equal("key.keyboard.space", keys.Default(jump));
        var change = keys.Prepare(jump, "key.keyboard.w");
        Assert.Contains(change.Conflicts, e => e.Key == "key_key.forward");
        Assert.Throws<IOException>(() => keys.Save(change, default));
        Assert.False(File.Exists(Options));
    }

    [Fact]
    public void SearchUsesTheJarNameAndActiveLanguageAndPreservesFullGroupCount()
    {
        File.WriteAllText(Options, "lang:zh_cn\nkey_key.example:key.keyboard.space\nkey_key.mine:key.keyboard.space");
        var mods = Directory.CreateDirectory(Path.Combine(game.Data, "mods")).FullName;
        using (var zip = ZipFile.Open(Path.Combine(mods, "fixture.jar"), ZipArchiveMode.Create))
        {
            void Write(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(text);
            }
            Write("fabric.mod.json", """{"name":"测试模组"}""");
            Write("assets/sample/lang/en_us.json", """{"key.example":"Test"}""");
            Write("assets/sample/lang/zh_cn.json", """{"key.example":"切换模式"}""");
        }
        var keys = DesktopKeybindings.Read(game, default);
        var group = Assert.Single(keys.View("FIXTURE.JAR", true).Blocks);
        Assert.True(group.IsGroup);
        Assert.Equal(3, group.TotalCount);
        Assert.Equal("切换模式", Assert.Single(group.Members).Name);
        Assert.Equal(1, keys.View("测试模组", false).MatchingCount);
        Assert.Equal(3, keys.View("空格", true).ConflictCount);
        Assert.Null(keys.Default(group.Members[0]));
    }

    [Fact]
    public void SavingPreservesModifiersBomDuplicatesBackupAndSharedOptions()
    {
        File.WriteAllText(Options, "key_key.jump:key.keyboard.a\r\nkey_key.jump:key.keyboard.b:SHIFT\r\n" +
            "key_key.other:key.mouse.4:SHIFT\r\nlang:zh_cn\r\n", new UTF8Encoding(true));
        var original = File.ReadAllBytes(Options);
        var keys = DesktopKeybindings.Read(game, default);
        var jump = keys.Entries.Single(item => item.Key == "key_key.jump");
        var change = keys.Prepare(jump, "key.mouse.4");
        Assert.Equal("key_key.other", Assert.Single(change.Conflicts).Key);
        keys.Save(change, default);
        Assert.Equal(original, File.ReadAllBytes(Options + ".pcl-backup"));
        Assert.True(File.ReadAllBytes(Options).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.StartsWith("key_key.jump:key.mouse.4:SHIFT\r\nkey_key.jump:key.mouse.4:SHIFT\r\n", File.ReadAllText(Options));
        Assert.Equal("key_key.jump:key.keyboard.r", File.ReadAllText(Path.Combine(root, "options.txt")));
        keys = DesktopKeybindings.Read(game, default);
        var clear = keys.Prepare(keys.Entries.Single(item => item.Key == "key_key.jump"), "key.keyboard.unknown");
        Assert.Empty(clear.Conflicts);
        keys.Save(clear, default);
        Assert.Contains("key_key.jump:key.keyboard.unknown\r\n", File.ReadAllText(Options));
    }

    [Fact]
    public void RestoringVanillaDefaultsRemovesThePreviousModifier()
    {
        File.WriteAllText(Options, "key_key.jump:key.keyboard.r:SHIFT\n");
        var keys = DesktopKeybindings.Read(game, default);
        var jump = keys.Entries.Single(e => e.Key == "key_key.jump");
        keys.Save(keys.Prepare(jump, keys.Default(jump)!, restoreDefault: true), default);
        Assert.Equal("key_key.jump:key.keyboard.space\n", File.ReadAllText(Options));
    }

    [Fact]
    public void ReadAndSaveRejectStaleBusyAndCanceledOperations()
    {
        File.WriteAllText(Options, "lang:zh_cn\n");
        var keys = DesktopKeybindings.Read(game, default);
        var change = keys.Prepare(keys.Entries.First(), "key.keyboard.z");
        Assert.Throws<OperationCanceledException>(() => keys.Save(change, new CancellationToken(true)));
        Assert.Throws<IOException>(() => keys.Save(change, default, () => true));
        Assert.Throws<IOException>(() => DesktopKeybindings.Read(game with { ManagedId = Guid.NewGuid() }, default));
        Assert.Throws<IOException>(() => DesktopKeybindings.Read(game with { Problem = "invalid" }, default));
        Assert.Throws<IOException>(() => DesktopKeybindings.Read(game with { Isolated = false }, default));
        Assert.Throws<IOException>(() => keys.Prepare(keys.Entries.First(), "key.keyboard.z\nkey_injected:key.mouse.left"));
        File.AppendAllText(Options, "key_key.other:key.keyboard.z\n");
        Assert.Throws<IOException>(() => keys.Save(change, default));
        Assert.False(File.Exists(Options + ".pcl-backup"));
        Assert.Equal("lang:zh_cn\nkey_key.other:key.keyboard.z\n", File.ReadAllText(Options));
    }

    [Fact]
    public void IsolationSwitchAfterConfirmationDoesNotModifyEitherDirectory()
    {
        File.WriteAllText(Options, "lang:zh_cn\n");
        var keys = DesktopKeybindings.Read(game, default);
        var change = keys.Prepare(keys.Entries.First(), "key.keyboard.z");
        Directory.CreateDirectory(Path.Combine(game.Folder, "PCL"));
        File.WriteAllText(Path.Combine(game.Folder, "PCL", "Setup.ini"), "VersionArgumentIndieV2:False");
        Assert.Throws<IOException>(() => keys.Save(change, default));
        Assert.Equal("lang:zh_cn\n", File.ReadAllText(Options));
        Assert.Equal("key_key.jump:key.keyboard.r", File.ReadAllText(Path.Combine(root, "options.txt")));
    }
}
