// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using PCLLF.UI.Shared;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckRailPlacement(Window window, Workbench vm)
    {
        var stage = window.FindControl<Grid>("Stage")!;
        var rail = window.FindControl<Grid>("Rail")!;
        var toggle = window.FindControl<Button>("RailToggleButton")!;
        var area = (window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary)!.WorkingArea;
        var saved = (window.Position, window.Width, vm.Expanded, vm.Data.Motion);
        async Task Layout() => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        static int Right(Control control) => control.PointToScreen(new Point(control.Bounds.Width, 0)).X;
        try
        {
            vm.Data.Motion = false;
            vm.Expanded = false;
            await Layout();
            var dpi = window.RenderScaling;
            int travel = (int)Math.Round(104 * dpi);
            // Center a normal window with space for the rail on both sides where possible.
            window.Width = Math.Clamp(Math.Floor(area.Width / dpi) - 212, window.MinWidth, 980);
            await Layout();
            var initial = PixelSize.FromSize(window.ClientSize, dpi);
            window.Position = new PixelPoint(area.X + Math.Max(0, (area.Width - initial.Width) / 2), saved.Position.Y);
            await Layout();
            var origin = window.Position;
            var body = stage.PointToScreen(default);
            int right = Right(stage), railRight = Right(rail);
            int room = Math.Clamp(origin.X - area.X, 0, travel);
            void CheckAnchor()
            {
                Check(Math.Abs(window.Position.X - (origin.X - room)) <= 1 && window.Position.Y == origin.Y &&
                    Math.Abs(Right(stage) - right) <= 1, "expand towards the left without moving the right edge");
                if (room == travel)
                {
                    var start = stage.PointToScreen(default);
                    Check(Math.Abs(start.X - body.X) <= 1 && start.Y == body.Y && Math.Abs(Right(rail) - railRight) <= 1,
                        $"rail displaced the body in screen pixels: {body} -> {start}, rail right {railRight} -> {Right(rail)}");
                }
                Check(vm.LauncherSize() == (initial.Width, initial.Height), "rail allowance entered the game resolution");
            }
            vm.Expanded = true;
            await Layout();
            CheckAnchor();
            Check(Math.Abs(rail.Bounds.Width - 168) * dpi <= 1, "expand rail without animation");
            Snapshot(window, "windows-rail-left");
            vm.Expanded = false;
            await Layout();
            Check(window.Position == origin && PixelSize.FromSize(window.ClientSize, dpi) == initial,
                "fold restores normal bounds without animation");

            vm.Data.Motion = true;
            vm.Expanded = true;
            await Task.Delay(65);
            await Layout();
            CheckAnchor();
            vm.Expanded = false;
            vm.Expanded = true;
            await Layout();
            CheckAnchor();
            vm.Expanded = false;
            await Until(() => window.Position == origin && Math.Abs(rail.Width - 64) * dpi <= .51 &&
                PixelSize.FromSize(window.ClientSize, dpi) == initial, "fold after a rapid rail reversal");
            await Layout();
            Check(stage.PointToScreen(default) == body && Right(stage) == right, "rapid rail reversal shifted the body");

            vm.Data.Motion = false;
            vm.Expanded = true;
            await Layout();
            window.Hide();
            vm.Expanded = false;
            window.Show();
            await Layout();
            Check(window.Position == origin && PixelSize.FromSize(window.ClientSize, dpi) == initial &&
                stage.PointToScreen(default) == body, "hidden fold returns the rail allowance exactly once on restore");

            window.Position = new PixelPoint(area.X, origin.Y);
            await Layout();
            vm.Expanded = true;
            await Layout();
            Check(window.Position.X >= area.X && toggle.IsEffectivelyEnabled && toggle.PointToScreen(default).X >= area.X &&
                Right(toggle) <= area.Right && vm.LauncherSize() == (initial.Width, initial.Height),
                "rail remains usable against the left work-area edge");
            Console.WriteLine($"PASS rail placement, reversal and boundary at {dpi:P0}, left allowance {room}/{travel}px");
        }
        finally
        {
            vm.Data.Motion = false;
            vm.Expanded = false;
            window.Width = saved.Width;
            window.Position = saved.Position;
            await Layout();
            vm.Expanded = saved.Expanded;
            vm.Data.Motion = saved.Motion;
        }
    }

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
        var home = Named<Border>("HomeCard");
        void CheckHomeWidth()
        {
            var width = window.ClientSize.Width - (vm.Expanded ? 104 : 0);
            var expected = 260 + 20 * Math.Clamp((width - 900) / 60, 0, 1);
            var launch = Named<Button>("LaunchButton");
            var tolerance = 1.5 / window.RenderScaling;
            Check(Math.Abs(home.Bounds.Width - expected) <= tolerance &&
                Math.Abs(launch.Bounds.Width - (width < 960 ? 180 : 190)) <= tolerance,
                $"home at {width:F1} DIP, expanded={vm.Expanded}: card {home.Bounds.Width:F1}, launch {launch.Bounds.Width:F1}");
        }
        var key = "offline:" + vm.Player;
        string? previousPicture = vm.Data.AccountPictures.GetValueOrDefault(key);
        var root = Path.Combine(vm.Selected!.Data, "saves");
        var newest = Path.Combine(root, "new-save");
        var picture = Path.Combine(newest, "icon.png");
        try
        {
            var size = PixelSize.FromSize(window.ClientSize, window.RenderScaling);
            Check(vm.LauncherSize() == (size.Width, size.Height), "match game resolution in physical pixels");
            CheckHomeWidth();
            await CheckRailPlacement(window, vm);
            await CheckMonitorTransfer(window, vm);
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
            CheckHomeWidth();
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
            var center = identity.TranslatePoint(new Point(identity.Bounds.Width / 2, 0), home);
            Check(center.HasValue && Math.Abs(center.Value.X - home.Bounds.Width / 2) < 2, "center launch identity");
            var percent = Named<TextBlock>("LaunchPercentText");
            var cancel = Named<Button>("CancelLaunchButton");
            Check(Named<Grid>("HomeIdentityBackdrop").IsEffectivelyVisible && identity.Bounds.Height is > 0 and <= 100 &&
                center!.Value.Y + identity.Bounds.Height < percent.TranslatePoint(default, home)!.Value.Y &&
                percent.Bounds.Height > 0 && cancel.IsEffectivelyVisible && cancel.Bounds.Height > 0 &&
                cancel.TranslatePoint(new Point(0, cancel.Bounds.Height), home)!.Value.Y <= home.Bounds.Height,
                "account artwork stays in the header above launch progress and the stop button");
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
