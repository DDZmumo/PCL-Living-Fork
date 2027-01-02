// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

// Only inspect the batch text and offline admission. Never execute an exported script.
public sealed class LaunchScriptExportTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("lf-batch-");
    public void Dispose() => temp.Delete(true);

    [Fact]
    public void CommandAcceptsOnlyAnExactModeAndDigest()
    {
        string hash = new('A', 64);
        string key = LaunchScriptExport.Ticket(LaunchAccess.Demo, hash);
        Assert.Equal((LaunchAccess.Demo, hash), LaunchScriptExport.Parse(key));
        var offline = LaunchScriptExport.Ticket(LaunchAccess.Proceed, hash);
        Assert.Equal((LaunchAccess.Proceed, hash), LaunchScriptExport.Parse(offline));
        foreach (string bad in new[] { hash, key + " ", key + "\n", key.ToLowerInvariant(), "file.bat",
            key + " & echo", key[1..], key[..^1], key[..^1] + "G", "", @"C:\game\profile.json" })
            Assert.ThrowsAny<IOException>(() => LaunchScriptExport.Parse(bad));
        Assert.ThrowsAny<IOException>(() => LaunchScriptExport.Ticket(LaunchAccess.Cancel, hash));
    }

    [Fact]
    public void CommandUsesOnlyTheAppHostAndFingerprint()
    {
        const string host = @"C:\LF 测试\PCLLF.Desktop.Windows.exe";
        var key = LaunchScriptExport.Ticket(LaunchAccess.Demo, new string('A', 64));
        string text = LaunchScriptExport.CommandLine(host, key);
        Assert.Equal($"\"{host}\" --launch-script {key}", text);
        Assert.DoesNotContain("%*", text);
        Assert.DoesNotContain("accessToken", text);
        Assert.DoesNotContain("java.exe", text);
        foreach (var bad in new[] { "x%PATH%", "x&echo", "x\r\n", "x!", "x^", "x\"", ".." })
            Assert.ThrowsAny<IOException>(() => LaunchScriptExport.CommandLine(host.Replace("LF 测试", bad), key));
        Assert.ThrowsAny<IOException>(() => LaunchScriptExport.CommandLine(host, key + " &echo"));
    }

    [Theory]
    [InlineData(DesktopFamily.Linux, "PCLLF.Linux", "sh")]
    [InlineData(DesktopFamily.MacOS, "PCLLF.Desktop.MacOS", "command")]
    public void UnixHostIsOneQuotedArgumentAndNeverAcceptsOtherInputs(DesktopFamily family, string name, string extension)
    {
        string ticket = LaunchScriptExport.Ticket(LaunchAccess.Demo, new string('C', 64));
        var script = new UnixLaunchScript(family);
        Assert.Equal(extension, script.Extension);
        string path = "/Applications/本机 ' $quoted & path/" + name;
        Assert.Equal("#!/bin/sh\nexec '/Applications/本机 '\\'' $quoted & path/" + name +
            "' --launch-script " + ticket + "\n", script.Render(path, ticket));
        foreach (string invalid in new[] { "./" + name, "/Apps/../" + name, "//host/" + name, "/Apps\n/" + name, path + ".exe" })
            Assert.Throws<IOException>(() => script.Render(invalid, ticket));
        Assert.Throws<IOException>(() => script.Render(path, ticket + " extra"));
    }

    [Fact]
    public async Task LocalScriptPermissionsAreOwnerOnlyAndNeverOverwriteOtherFiles()
    {
        if (OperatingSystem.IsWindows()) return;
        string path = Path.Combine(temp.FullName, "启动预览.sh");
        await LaunchScriptExport.WriteNewAsync(path, "first", default, "sh");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
        await Assert.ThrowsAnyAsync<IOException>(() => LaunchScriptExport.WriteNewAsync(path, "second", default, "sh"));
        await Assert.ThrowsAnyAsync<IOException>(() => LaunchScriptExport.WriteNewAsync(path + ".bat", "second", default, "command"));
        Assert.Equal("first", File.ReadAllText(path));
        Assert.Single(temp.GetFileSystemInfos());
    }

    [Fact]
    public async Task WritesOnceAndCancellationLeavesNoFiles()
    {
        string path = Path.Combine(temp.FullName, "local.bat");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LaunchScriptExport.WriteNewAsync(path, "first", new(true)));
        Assert.Empty(temp.GetFileSystemInfos());
        await LaunchScriptExport.WriteNewAsync(path, "first", default);
        await Assert.ThrowsAnyAsync<IOException>(() => LaunchScriptExport.WriteNewAsync(path, "different", default));
        Assert.Equal("first", File.ReadAllText(path));
        Assert.Single(temp.GetFileSystemInfos());
    }

    [Fact]
    public void CurrentChoiceAndAccessAreRequiredOnEveryRead()
    {
        var game = new Instance(temp.FullName, "世界 & 100%!", "1.20.1", null);
        var data = new WorkspaceData { ProfileName = "Alex", Profiles = [new("Alex")] };
        var local = data.For(game);
        data.Selections[game.Root] = game.Id;
        var preferences = new Preferences(game.Root, "test-java", false, "Alex");
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.CurrentUICulture =
            System.Globalization.CultureInfo.GetCultureInfo("en-US");
        string Read(LaunchAccess access) => LaunchScriptExport.OfflinePlayer(game, preferences, data, access).Name;
        Assert.Equal("Alex", Read(LaunchAccess.Demo));
        Assert.ThrowsAny<IOException>(() => Read(LaunchAccess.Proceed));
        data.HintBuy = true;
        Assert.Equal("Alex", Read(LaunchAccess.Proceed));
        foreach (var method in new[] { LoginMethod.External, LoginMethod.Microsoft })
        {
            local.LoginMethod = method;
            Assert.ThrowsAny<IOException>(() => Read(LaunchAccess.Demo));
        }
        local.LoginMethod = LoginMethod.Offline;
        local.Profile = "missing";
        Assert.ThrowsAny<IOException>(() => Read(LaunchAccess.Proceed));
        local.Profile = "Alex";
        data.Selections[game.Root] = "changed";
        Assert.ThrowsAny<IOException>(() => Read(LaunchAccess.Proceed));
    }
}
