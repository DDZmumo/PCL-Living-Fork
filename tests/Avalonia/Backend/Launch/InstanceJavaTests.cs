// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class InstanceJavaTests
{
    private readonly Instance game = new(Path.Combine(Path.GetTempPath(), "ava-java"), "Game", "1.21.1", null) { Java = 21 };
    private static JavaRuntime Runtime(string root, string version, string? arch = null) =>
        new(Path.Combine(root, "bin", DesktopTarget.Current.JavaFile), 21, arch ?? DesktopTarget.Current.JavaArch) { Version = version };

    [Fact]
    public void LegacyPinRemainsExplicitUntilTheUserChoosesAutomatic()
    {
        var selected = Runtime(game.Root, "21.0.1");
        var setting = new GameSettings { Java = selected.Path };
        Assert.Equal(3, setting.EffectiveJavaMode);
        Assert.Equal(selected.Path, setting.ResolveJava(game, "system", []));
        setting.JavaMode = 0;
        Assert.Equal("system", setting.ResolveJava(game, "system", []));
        setting.JavaMode = 3;
        setting.Java = "";
        Assert.Empty(setting.ResolveJava(game, "system", []));
    }

    [Fact]
    public void RangeHonorsPriorityArchitectureAndTheGamesRequiredMajor()
    {
        var old = Runtime(game.Root, "21.0.1");
        var preferred = Runtime(game.Folder, "21.0.5+11");
        var latest = Runtime(Path.Combine(game.Root, "jdk"), "21.0.7");
        var settings = new GameSettings { JavaMode = 1, JavaRange = "[21.0.4, 22)" };
        JavaRuntime[] candidates = [old, preferred with { Arch = "x86" }, preferred with { Major = 17 }, preferred, latest];
        Assert.Equal(preferred.Path, settings.ResolveJava(game, old.Path, candidates));
        Assert.False(GameSettings.JavaInRange(settings.JavaRange, old));
        settings.JavaRange = "[17, 21)";
        Assert.Empty(settings.ResolveJava(game, old.Path, candidates));
        settings.JavaRange = "invalid";
        Assert.Empty(settings.ResolveJava(game, old.Path, candidates));
    }

    [Fact]
    public void FolderModeCannotBorrowAnAdjacentInstancesJavaOrAnUnverifiedFallback()
    {
        var owned = Runtime(Path.Combine(game.Folder, "bundled"), "21.0.4");
        var sibling = Runtime(game.Folder + "-copy", "21.0.4");
        var settings = new GameSettings { JavaMode = 2, Java = sibling.Path };
        Assert.Empty(settings.ResolveJava(game, sibling.Path, [sibling]));
        Assert.Equal(owned.Path, settings.ResolveJava(game, sibling.Path, [sibling, owned]));
        Assert.False(GameSettings.InInstanceFolder(game, Path.Combine(game.Folder, "..", "other", "bin", DesktopTarget.Current.JavaFile)));
        Assert.Throws<IOException>(() => GameSettings.CheckInstanceJava(game, sibling.Path));
    }
}
