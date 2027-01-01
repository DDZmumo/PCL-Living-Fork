// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ShellTests
{
    [Fact]
    public void PageSwitchAndShutdownCancelOnlyTheOwnedDocument()
    {
        using var window = new CancellationTokenSource();
        using var first = new PageLifetime();
        using var other = new PageLifetime();
        first.Begin(window.Token);
        other.Begin(default);
        var calls = 0;
        for (var i = 0; i < 40; i++)
        {
            var token = first.Token;
            token.Register(() => calls++);
            first.Begin(window.Token);
            Assert.True(token.IsCancellationRequested);
            Assert.False(first.Token.IsCancellationRequested);
        }
        first.Token.Register(() => calls++);
        window.Cancel();
        first.Dispose();
        first.Dispose();
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(other.Token.IsCancellationRequested);
        Assert.Equal(41, calls);
    }

    [Fact]
    public void TabsDoNotBecomeHistory()
    {
        var shell = new ShellNavigation();
        shell.Visit(Route.Mod);
        shell.Visit(Route.Java);
        shell.Visit(Route.Appearance);
        Assert.Equal(Route.Home, shell.Previous);
        Assert.Equal(Route.Mod, shell.ForRail(1));
        Assert.Equal(Route.Launch, shell.ForRail(4));
        Assert.Equal(Route.Help, shell.ForRail(5));
    }

    [Fact]
    public void NestedBackRestoresOriginWithoutCycles()
    {
        var shell = new ShellNavigation();
        foreach (var route in new[] { Route.Shader, Route.Detail, Route.Instances, Route.Overview, Route.GameOptions })
            shell.Visit(route);
        Assert.Equal(Route.Instances, shell.Visit(shell.Previous));
        Assert.Equal(Route.Detail, shell.Visit(shell.Previous));
        Assert.Equal(Route.Shader, shell.Visit(shell.Previous));
        Assert.Equal(Route.Home, shell.Previous);
    }

    [Fact]
    public void ClosingAccountRestoresSubtab()
    {
        var shell = new ShellNavigation();
        shell.Visit(Route.Instances);
        shell.Visit(Route.Overview);
        shell.Visit(Route.Mods);
        shell.Visit(Route.Accounts);
        shell.Visit(Route.Skins);
        Assert.Equal(Route.Mods, shell.Visit(shell.Previous));
        Assert.Equal(Route.Instances, shell.Previous);
    }

    [Fact]
    public void EverySubtabHasOneOwner()
    {
        var pages = Group.All.SelectMany(g => g.Pages).Select(p => p.Page).Order().ToArray();
        Assert.Equal(Enum.GetValues<Route>().Except([Route.Home, Route.Detail, Route.JavaDownload]).Order(), pages);
        Assert.Same(Group.For(Route.Java), Group.For(Route.JavaDownload));
    }

    [Fact]
    public void JavaDownloadReturnsToRuntimeInventoryThroughTasks()
    {
        var shell = new ShellNavigation();
        shell.Visit(Route.Java);
        shell.Visit(Route.JavaDownload);
        Assert.True(ShellNavigation.HasBack(shell.Current));
        shell.Visit(Route.Tasks);
        Assert.Equal(Route.JavaDownload, shell.Visit(shell.Previous));
        Assert.Equal(Route.Java, shell.Visit(shell.Previous));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    [InlineData(3, false, true)]
    [InlineData(4, true, true)]
    public void NewReleaseIsolation(int setting, bool vanilla, bool fabric)
    {
        var data = new WorkspaceData { Isolation = setting };
        Assert.Equal(vanilla, data.IsolateNewGame(false));
        Assert.Equal(fabric, data.IsolateNewGame(true));
    }

    [Fact]
    public void PersonalSyncPreservesUnrelatedSettingsAndBacksUp()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Instance source = new(dir.FullName, "one", "1.20.1", null) { Isolated = true };
            Instance to = source with { Id = "two" };
            Directory.CreateDirectory(source.Data);
            Directory.CreateDirectory(to.Data);
            const string before = "key_key.jump:key.keyboard.space\r\nfov:0\r\ngamma:1\r\n";
            string path = Path.Combine(to.Data, "options.txt");
            File.WriteAllText(Path.Combine(source.Data, "options.txt"), "fov:1\nkey_key.jump:key.keyboard.x\ngamma:0\nshowSubtitles:true");
            File.WriteAllText(path, before);
            Assert.Equal(2, GameFiles.SyncPersonal(source, to));
            Assert.Equal(before, File.ReadAllText(path + ".pcllf-backup"));
            Assert.Equal("key_key.jump:key.keyboard.x\r\nfov:1\r\ngamma:1\r\n", File.ReadAllText(path));
            Assert.Equal(0, GameFiles.SyncPersonal(source, to));
            Assert.Throws<IOException>(() => GameFiles.SyncPersonal(source, source));
        }
        finally { dir.Delete(true); }
    }
}
