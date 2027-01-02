// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class MacSettingsImportTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("PCLLF Mac 迁移 ");
    private string Workspace => Path.Combine(root.FullName, "workspace.json");
    private string Export => Path.Combine(root.FullName, "settings.json");
    private const string Settings = """
        {"format":"PCLLF-macOS","schema":1,"values":{"language":"en","width":1280,"height":720,
          "noticeLevel":"仅显示重要通知","pictureOpacity":0.22,"checkDependencies":false,"showRecent":false,
          "skipWindowMotion":true,"showModBanner":false,"defaultIsolation":"moddedOrSnapshots","transfers":null}}
        """;

    public void Dispose() => root.Delete(true);

    [Fact]
    public void PreflightIsReadOnlyAndRollbackAfterRestartPreservesLaterEdits()
    {
        File.WriteAllText(Export, Settings);
        var data = WorkspaceData.Load(Workspace);
        data.WindowWidth = 1200;
        data.WindowTitle = "保留";
        var preview = MacSettingsImport.Preview(data, Export);
        Assert.False(File.Exists(Workspace));
        Assert.Equal("zh-CN", data.Language);
        Assert.Equal(1, preview.Preserved);
        Assert.Contains("游戏窗口高度", preview.Names);
        preview.Commit(data);
        Assert.Throws<InvalidOperationException>(() => preview.Commit(data));
        var reloaded = WorkspaceData.Load(Workspace);
        Assert.True(reloaded.HasMacImport);
        Assert.Throws<InvalidOperationException>(() => MacSettingsImport.Preview(reloaded, Export));
        Assert.Equal(1200, reloaded.WindowWidth);
        Assert.Equal(720, reloaded.WindowHeight);
        Assert.Equal("en-US", reloaded.Language);
        Assert.False(reloaded.CheckMods);
        Assert.False(reloaded.RecentWorlds);
        Assert.Equal(220, reloaded.BackgroundOpacity);
        Assert.Equal(1, reloaded.AnnouncementPreference);
        Assert.Equal(3, reloaded.Isolation);
        reloaded.WindowHeight = 900;
        reloaded.Wallpaper = "我的壁纸";
        var undo = MacSettingsImport.Rollback(reloaded);
        Assert.Equal(1, undo.Preserved);
        undo.Commit(reloaded);
        var result = WorkspaceData.Load(Workspace);
        Assert.False(result.HasMacImport);
        Assert.Equal("zh-CN", result.Language);
        Assert.Equal(900, result.WindowHeight);
        Assert.Equal("保留", result.WindowTitle);
        Assert.Equal("我的壁纸", result.Wallpaper);
        Assert.True(result.CheckMods);
        Assert.Equal(Settings, File.ReadAllText(Export));
        Assert.Throws<InvalidDataException>(() => MacSettingsImport.Rollback(result));
        Assert.Equal(2, MacSettingsImport.Preview(result, Export).Preserved);
    }

    [Fact]
    public void RawWorkbenchNeverTransfersOldIdentitiesPermissionsAndPrivatePaths()
    {
        string source = Path.Combine(root.FullName, "workbench-v1.json");
        const string original = """
            {"gameRoot":"/PRIVATE/minecraft","theme":"深色","effects":false,"visualPreset":2,
             "defaultJava":"/PRIVATE/bin/java","playerID":"PRIVATE","assistant":{"key":"PRIVATE"},
             "assistantEndpoint":"PRIVATE","checkDependencies":false,"openLog":true,
             "installVerifiedDependencies":true,"expanded":true,"wallpaper":"/PRIVATE/image.jpg",
             "verificationSites":[{"name":"PRIVATE"}],"microsoftClientID":"PRIVATE"}
            """;
        File.WriteAllText(source, original);
        var data = WorkspaceData.Load(Workspace);
        MacSettingsImport.Preview(data, source).Commit(data);
        Assert.False(data.Motion);
        Assert.True(data.Expanded);
        Assert.True(data.ShowLog);
        Assert.Equal(2, data.VisualMode);
        Assert.False(data.AutoFill);
        Assert.Empty(data.Folders);
        Assert.Empty(data.LoginSites);
        Assert.DoesNotContain("PRIVATE", File.ReadAllText(Workspace));
        Assert.Equal(original, File.ReadAllText(source));
    }

    [Fact]
    public void ChangesSinceReviewAndFailedAtomicWriteLeaveTheOriginalIntact()
    {
        File.WriteAllText(Export, Settings);
        var data = WorkspaceData.Load(Workspace);
        var review = MacSettingsImport.Preview(data, Export);
        File.AppendAllText(Export, " ");
        Assert.Throws<IOException>(() => review.Commit(data));
        review = MacSettingsImport.Preview(data, Export);
        data.WindowHeight = 900;
        Assert.Throws<InvalidOperationException>(() => review.Commit(data));
        review = MacSettingsImport.Preview(data, Export);
        File.WriteAllText(Workspace, "{}");
        Assert.Throws<IOException>(() => review.Commit(data));
        Assert.False(data.HasMacImport);
        Assert.Equal("zh-CN", data.Language);
        Assert.Equal(900, data.WindowHeight);
        Assert.Equal("{}", File.ReadAllText(Workspace));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"format":"PCLLF-macOS","schema":2,"values":{"effects":false}}""")]
    [InlineData("""{"format":"PCLLF-macOS","schema":true,"values":{"effects":false}}""")]
    [InlineData("""{"format":"PCLLF-macOS","schema":1,"values":{"width":-1}}""")]
    [InlineData("""{"format":"PCLLF-macOS","schema":1,"values":{"transparency":"1.5"}}""")]
    [InlineData("""{"format":"PCLLF-macOS","schema":1,"values":{"effects":true,"effects":false}}""")]
    [InlineData("""{"theme":"浅色","gameRoot":"","effects":true}""")]
    public void OtherFormatsAndInvalidFieldsAreRejected(string text)
    {
        File.WriteAllText(Export, text);
        Assert.Throws<InvalidDataException>(() => MacSettingsImport.Preview(WorkspaceData.Load(Workspace), Export));
        Assert.False(File.Exists(Workspace));
    }

    [Fact]
    public void RejectsOversizedAndLinkedInputAndSwappedParent()
    {
        var data = WorkspaceData.Load(Workspace);
        File.WriteAllText(Export, new string(' ', 131072));
        Assert.Throws<InvalidDataException>(() => MacSettingsImport.Preview(data, Export));
        if (OperatingSystem.IsWindows()) return;
        var sub = Directory.CreateDirectory(Path.Combine(root.FullName, "实验版"));
        var file = Path.Combine(sub.FullName, "export.json");
        File.WriteAllText(file, Settings);
        var alias = Path.Combine(root.FullName, "alias.json");
        File.CreateSymbolicLink(alias, file);
        Assert.Throws<InvalidDataException>(() => MacSettingsImport.Preview(data, alias));
        var review = MacSettingsImport.Preview(data, file);
        Directory.Move(sub.FullName, sub.FullName + "-old");
        Directory.CreateDirectory(sub.FullName);
        File.WriteAllText(file, Settings);
        Assert.Throws<IOException>(() => review.Commit(data));
        Assert.False(File.Exists(Workspace));
    }
}
