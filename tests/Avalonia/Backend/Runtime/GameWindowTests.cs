// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class GameWindowTests
{
    [Theory]
    [InlineData("GLFW30", "Minecraft 1.20.1")]
    [InlineData("SDL_app", "Minecraft")]
    [InlineData("LWJGL", "My custom title")]
    [InlineData("SunAwtFrame", "minecraft Beta 1.7.3")]
    public void SelectsOnlyVisibleWindowsOwnedByTheTrackedProcess(string windowClass, string caption)
    {
        Assert.True(GameWindowPolicy.IsGameWindow(42, 42, true, windowClass, caption));
        Assert.False(GameWindowPolicy.IsGameWindow(42, 41, true, windowClass, caption));
        Assert.False(GameWindowPolicy.IsGameWindow(42, 42, false, windowClass, caption));
    }

    [Theory]
    [InlineData("ConsoleWindowClass", "Minecraft")]
    [InlineData("GLFW30", "")]
    [InlineData("GLFW30", "   ")]
    [InlineData("SDL_app", "SDL_app")]
    [InlineData("GLFW30", "PopupMessageWindow")]
    [InlineData("GLFW30", "GLFW helper")]
    [InlineData("LWJGL", "Minecraft Hidden Utility Window")]
    [InlineData("GLFW30", "FML early loading screen")]
    [InlineData("GLFW30", "Quilt Loader 0.24")]
    [InlineData("SunAwtFrame", "Java Control Panel")]
    [InlineData("SunAwtFrame", "Minecraft Console")]
    [InlineData("SunAwtFrame", "Minecraft Launcher")]
    public void RejectsToolWindowsAndLoaderSplashes(string windowClass, string caption) =>
        Assert.False(GameWindowPolicy.IsGameWindow(42, 42, true, windowClass, caption));

    [Theory]
    [InlineData(@"C:\jdk\bin\java.exe", @"c:\JDK\BIN\JAVA.EXE", true)]
    [InlineData(@"C:\Program Files\jdk\bin\javaw.exe", @"C:\Program Files\jdk\bin\javaw.exe", true)]
    [InlineData(@"C:\jdk\bin\java.exe", @"C:\jdk\bin\javaw.exe", false)]
    [InlineData(@"C:\jdk\bin\java.exe", @"D:\jdk\bin\java.exe", false)]
    [InlineData(@"C:\jdk\bin\java.exe", @"C:\other\bin\java.exe", false)]
    [InlineData(@"C:\jdk\bin\notjava.exe", @"C:\jdk\bin\notjava.exe", false)]
    [InlineData(@"C:\jdk\bin\java.exe.bak", @"C:\jdk\bin\java.exe.bak", false)]
    [InlineData(@"jdk\bin\java.exe", @"jdk\bin\java.exe", false)]
    [InlineData(@"C:javaw.exe", @"C:javaw.exe", false)]
    [InlineData("java.exe", "java.exe", false)]
    public void RequiresTheSameAbsoluteJavaExecutable(string expected, string actual, bool matches) =>
        Assert.Equal(matches, GameWindowPolicy.MatchesJavaImage(expected, actual));

    [Fact]
    public void TitleUsesTheProvidedTimeAndKeepsUnrelatedPlaceholders()
    {
        var now = new DateTime(2026, 3, 7, 4, 5, 6);
        Assert.Equal("游戏 2026/3/7 04:05:06 · 04:05:06 {other}",
            GameWindowPolicy.FormatTitle("游戏 {date} {time} · {time} {other}", now));
    }

    [Fact]
    public void TitleSupportFollowsTheTargetPlatform()
    {
        Assert.False(DesktopCapabilities.Default.SupportsGameTitle);
        Assert.False(DesktopCapabilities.CanAddressX11(true, ":0", true));
        Assert.False(DesktopCapabilities.CanAddressX11(false, null, true));
        Assert.False(DesktopCapabilities.CanAddressX11(false, ":1", false));
        Assert.True(DesktopCapabilities.CanAddressX11(false, ":1", true));
    }
}
