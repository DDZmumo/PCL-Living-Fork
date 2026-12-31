// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using PCLLF.Modern;
using PCLLF.UI.Shared;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckShell(Window window, Workbench vm)
    {
        T Named<T>(string name) where T : Control => window.FindControl<T>(name)
            ?? throw new InvalidOperationException("Missing shell control " + name);
        var motion = vm.Data.Motion;
        var skip = vm.Data.SkipWindowAnimations;
        var expanded = vm.Expanded;
        var recent = vm.Data.RecentWorlds;
        var status = vm.Status;
        var card = Named<Border>("AccountCardSurface");
        var button = Named<Button>("RecentWorldButton");
        var identity = Named<Button>("HomeIdentity");
        var key = "offline:" + vm.Player;
        string? previousPicture = vm.Data.AccountPictures.GetValueOrDefault(key);
        var root = Path.Combine(vm.Selected!.Data, "saves");
        var newest = Path.Combine(root, "new-save");
        var picture = Path.Combine(newest, "icon.png");
        try
        {
            var size = PixelSize.FromSize(window.ClientSize, window.RenderScaling);
            Check(vm.LauncherSize() == (size.Width, size.Height), "match game resolution in physical pixels");
            vm.Data.Motion = false;
            vm.Expanded = true;
            vm.Data.RecentWorlds = true;
            const string select = "UiHiddenFunctionSelect";
            bool added = vm.Data.HiddenFeatures.Add(select);
            try
            {
                vm.Redraw();
                Check(!Named<Button>("SelectInstanceButton").IsVisible && !Named<Button>("InstanceSettingsButton").IsVisible,
                    "hide both instance entry points together");
            }
            finally
            {
                if (added) vm.Data.HiddenFeatures.Remove(select);
                vm.Redraw();
            }
            WriteWorld(newest, "海边 · 最新", 1_735_689_600_000);
            WriteWorld(Path.Combine(root, "copied-later"), "更早游玩", 1_650_000_000_000);
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "broken")).FullName, "level.dat"), "invalid");
            using (var image = new RenderTargetBitmap(new PixelSize(64, 64)))
            {
                image.Render(Named<Border>("PrimaryIcon"));
                image.Save(picture, new PngBitmapEncoderOptions());
            }
            vm.Data.AccountPictures[key] = picture;
            vm.Redraw();
            vm.UpdateRecent();
            await Until(() => Named<Image>("AccountCardImage").Source != null && Named<Image>("RecentWorldImage").Source != null,
                "load card picture and world icon");
            window.UpdateLayout();
            Check(vm.RecentWorld == "new-save" && vm.RecentLabel == "海边 · 最新" && !vm.CanResume && button.IsVisible,
                "choose by LastPlayed, display LevelName and require authentication for quick play");
            Check(card.Height == 116 && Named<TextBlock>("AccountUuidText").Text is { Length: 12 } &&
                Named<TextBlock>("AccountMethodText").Text == vm.AccountMethod, "expanded account card and abbreviated UUID");
            Snapshot(window, "windows-home-expanded");
            vm.OptionsOpen = true;
            window.UpdateLayout();
            Check(Named<Border>("OptionsFlyout").IsVisible, "open launch options");
            Snapshot(window, "windows-home-options");
            vm.OptionsOpen = false;
            vm.Running = vm.Launching = true;
            vm.LaunchStep = 3;
            vm.Status = "正在初始化游戏窗口…";
            window.UpdateLayout();
            Check(Named<Grid>("LaunchProgress").IsVisible && !identity.IsHitTestVisible && !identity.Focusable &&
                Named<StackPanel>("HomeEyebrow").Opacity == 1 && !button.IsVisible, "launching with a read-only identity plate");
            var center = identity.TranslatePoint(new Point(identity.Bounds.Width / 2, 0), Named<Border>("HomeCard"));
            Check(center.HasValue && Math.Abs(center.Value.X - Named<Border>("HomeCard").Bounds.Width / 2) < 2, "center launch identity");
            Snapshot(window, "windows-home-launch");
            vm.Running = vm.Launching = false;
            vm.LaunchStep = 0;
            vm.Expanded = false;
            Check(card.Height == 64 && identity.IsHitTestVisible && !Named<Grid>("LaunchProgress").IsVisible, "fold profile and restore home");
            File.WriteAllText(picture, "invalid");
            vm.UpdateRecent();
            await Until(() => Named<Image>("RecentWorldImage").Source == null && button.IsVisible, "malformed world art falls back");
            vm.Data.RecentWorlds = false;
            vm.UpdateRecent();
            Check(!button.IsVisible && vm.RecentWorld == null, "disable recent worlds without stale content");
            vm.Data.Motion = true;
            vm.Data.SkipWindowAnimations = false;
            int attempts = 0;
            void Intercept(object? sender, WindowClosingEventArgs e)
            {
                if (++attempts > 1) e.Cancel = true;
            }
            window.Closing += Intercept;
            try
            {
                window.Close();
                await Until(() => attempts >= 2 && window.IsHitTestVisible, "veto second close after animation");
                Check(window.IsVisible && Named<Grid>("WindowBody").Opacity == 1, "cancelled close restores shell");
                var stage = Named<Grid>("Stage");
                var detached = new Border();
                stage.Children.Add(detached);
                int staleFrames = 0;
                new Motion(detached, 0, .45, .8, _ => staleFrames++).To(1);
                stage.Children.Remove(detached);
                var rendered = new List<double>();
                var transition = new Motion(stage, 0, .45, .8, rendered.Add);
                transition.To(1);
                window.Hide();
                Check(rendered.SequenceEqual(new[] { 1d }) && staleFrames == 0,
                    "hiding completes a pending attached transition but drops detached callbacks");
                transition.To(.5);
                Check(rendered.SequenceEqual(new[] { 1d, .5 }), "a transition started while hidden finishes immediately");
                window.Close();
                Check(window.IsVisible && window.IsHitTestVisible, "cancelled close restores a hidden window");
                await Task.Delay(100);
                Check(rendered.Count == 2 && staleFrames == 0, "showing the window does not replay retired frames");
            }
            finally { window.Closing -= Intercept; }
            Console.WriteLine("PASS shell scale, profile, recent save, launch plate, close veto and hidden window recovery");
        }
        finally
        {
            vm.Data.Motion = false;
            vm.Expanded = expanded;
            vm.Data.SkipWindowAnimations = skip;
            vm.Status = status;
            if (previousPicture == null) vm.Data.AccountPictures.Remove(key);
            else vm.Data.AccountPictures[key] = previousPicture;
            vm.Redraw();
            // Only remove the individual files made in this test's isolated temporary profile.
            File.Delete(picture);
            foreach (string folder in new[] { "new-save", "copied-later", "broken" })
                File.Delete(Path.Combine(root, folder, "level.dat"));
            vm.Data.RecentWorlds = recent;
            vm.UpdateRecent();
            vm.Data.Motion = motion;
        }
    }

    private static void WriteWorld(string folder, string title, long timestamp)
    {
        using var file = File.Create(Path.Combine(Directory.CreateDirectory(folder).FullName, "level.dat"));
        using var gzip = new GZipStream(file, CompressionMode.Compress);
        gzip.Write([10, 0, 0, 10, 0, 4]);
        gzip.Write("Data"u8);
        gzip.Write([8, 0, 9]);
        gzip.Write("LevelName"u8);
        var utf8 = Encoding.UTF8.GetBytes(title);
        gzip.Write([0, checked((byte)utf8.Length)]);
        gzip.Write(utf8);
        gzip.Write([4, 0, 10]);
        gzip.Write("LastPlayed"u8);
        Span<byte> value = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(value, timestamp);
        gzip.Write(value);
        gzip.Write([0, 0]);
    }
}
