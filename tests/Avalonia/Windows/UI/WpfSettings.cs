// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckWpfSettings(Window window, Workbench vm, string profile)
    {
        var scene = Wallpaper.Scene(vm)!;
        vm.Home();
        vm.BackgroundPath = null;
        vm.Living = true;
        var commands = new[] { "livingNewChat", "livingHistory" };
        await Until(() => window.GetVisualDescendants().OfType<Button>().Count(b =>
            b.IsEffectivelyVisible && b.Bounds.Width > 0 && commands.Any(c => b.Classes.Contains(c))) == 2, "Living toolbar");
        await Task.Delay(450);
        window.UpdateLayout();
        double? previousCenter = null;
        foreach (var name in commands)
        {
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains(name));
            var glyph = (Avalonia.Controls.Shapes.Path)button.Content!;
            var shape = glyph.RenderedGeometry!.Bounds;
            var center = glyph.TranslatePoint(shape.Center, window)!.Value;
            var expected = button.TranslatePoint(new Avalonia.Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            Check(Math.Abs(center.X - expected.X) <= 1 && Math.Abs(center.Y - expected.Y) <= 1 &&
                (!previousCenter.HasValue || Math.Abs(previousCenter.Value - center.Y) <= .8),
                $"{name} ink {center} not centred at {expected}, previous Y {previousCenter}");
            previousCenter = center.Y;
        }
        Snapshot(window, "windows-living-toolbar");
        vm.Living = false;
        var dark = vm.Dark;
        for (int i = 0; i < 3; i++) vm.ThemeCommand.Execute(null);
        await Until(() => scene.ShowNight == !dark && scene.ResidentWallpapers == 1, "only current wallpaper retained");
        vm.ThemeCommand.Execute(null);
        await Until(() => scene.ShowNight == dark && scene.ResidentWallpapers == 1, "wallpaper released on reverse");
        Check(vm.Services.WpfSettings is { } reader && reader.Read(null) == null, "isolated profile must not see the local registry");
        var wpf = Directory.CreateDirectory(Path.Combine(profile, "source-app", "PCL")).FullName;
        var game = Path.Combine(profile, "source-app", "game");
        var version = Directory.CreateDirectory(Path.Combine(game, "versions", "1.21.1")).FullName;
        File.Copy(Path.Combine(profile, "game", "versions", "1.21.1", "1.21.1.json"),
            Path.Combine(version, "1.21.1.json"));
        string path = Path.Combine(wpf, "Setup.ini");
        var oldRoot = vm.Root;
        bool previous = vm.Data.ShowLog;
        var contents = $"LaunchFolderSelect:$game\\\r\nLaunchShowLog:{!previous}\r\nUiLauncherColorMode:{(dark ? 0 : 1)}\r\n";
        contents += "UiMode:Classic\r\nLoginMsRefreshToken:fixture-never-import\r\n";
        File.WriteAllText(path, contents);
        var world = Directory.CreateDirectory(Path.Combine(game, "saves", "长期存档")).FullName;
        var backup = Directory.CreateDirectory(Path.Combine(game, "backups")).FullName;
        File.WriteAllText(Path.Combine(world, "level.dat"), "isolated world");
        File.WriteAllText(Path.Combine(backup, "sample.zip"), "untouched backup");
        var source = Path.GetDirectoryName(game)!;
        Dictionary<string, string> Files() => Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(source, f), f => Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        var before = Files();
        var oldProfiles = vm.Data.Profiles.ToArray();
        var oldFavorites = vm.Data.Favorites.ToArray();
        vm.Go(Route.System);
        async Task Import(bool accept, bool changeSource = false)
        {
            var result = vm.ImportWpfAsync(path, false, vm.Lifetime.Token);
            var caption = PCLCS.LauncherText.Get(accept ? "确定" : "取消");
            Button? Choice() => window.GetVisualDescendants().OfType<Border>().LastOrDefault(b => b.Classes.Contains("messageCard"))?
                .GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Equals(b.Content, caption));
            await Until(() => result.IsCompleted || Choice() != null, "WPF read-only decision");
            Check(Choice() != null, "no WPF preview decision");
            if (changeSource) File.AppendAllText(path, "UiPanelOpacity:123\r\n");
            try
            {
                Choice()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(await result == (accept && !changeSource), "WPF import decision");
            }
            finally { if (changeSource) File.WriteAllText(path, contents); }
        }
        await Import(false);
        Check(vm.Root == oldRoot && vm.ShowLog == previous && vm.Dark == dark, "decline leaves selection and preferences untouched");
        await Import(true, changeSource: true);
        Check(vm.Root == oldRoot && vm.ShowLog == previous && vm.Dark == dark, "changed source requires review");
        await Import(true);
        await Import(true);
        var saved = Preferences.Load();
        var reloaded = WorkspaceData.Load();
        Check(vm.Root == game && vm.Selected?.Id == "1.21.1" && vm.ShowLog != previous && vm.Dark != dark &&
            saved.GameRoot == game && saved.Dark != dark && reloaded.ShowLog != previous && reloaded.WpfImportOffered &&
            reloaded.Selections.GetValueOrDefault(game) == "1.21.1", "import persists root, selection, theme and preferences");
        Check(before.OrderBy(k => k.Key).SequenceEqual(Files().OrderBy(k => k.Key)), "WPF files, saves and backups unchanged");
        Check(reloaded.Folders.Count(f => string.Equals(f, game, StringComparison.OrdinalIgnoreCase)) == 1 &&
            reloaded.Profiles.SequenceEqual(oldProfiles) && reloaded.Favorites.SequenceEqual(oldFavorites) &&
            !System.Text.Json.JsonSerializer.Serialize(reloaded).Contains("fixture-never-import"),
            "repeat import preserves preview profiles and favorites, omits secrets and duplicates");
        Console.WriteLine("PASS wallpaper release, WPF import cancellation, acceptance, selection and profile reload");
    }
}
