// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // The caller owns the silent local queue. Neither the production media
    // folder nor mode/volume preferences are changed by these checks.
    private static void CheckNeuroMusicCapsule(FormMain window, GlassLauncherView view, Action<string> capture, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2",
            "Music playback requires the isolated automated preview.");
        var shell = Native.Get(window, "glassShell")!;
        var player = (GlassMusicPlayer)Native.Get(shell, "_music")!;
        var round = ((GlassFloatingAction)Native.Get(shell, "_musicButton")!).View;
        var bar = player.Bar;
        Button Command(string title) => Descendants<Button>(bar).Single(b => AutomationProperties.GetName(b) == title);
        static void Click(Button button) {
            Native.Check(button.IsVisible && button.IsEnabled, $"Unusable music control: {AutomationProperties.GetName(button)}.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        VisualAssetChecks.Pump(() => player.OnMusicPage && player.IsDocked && bar.IsVisible &&
            ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicDuration > TimeSpan.Zero &&
            Native.Get(player, "_turntable") != null, "the music page's playing capsule", 8000);
        var disc = (FrameworkElement)Native.Get(player, "_turntable")!;
        var rotation = (RotateTransform)Native.Get(disc, "_turn")!;
        var lyric = (TextBlock)Native.Get(player, "_place")!;
        var seek = (Grid)Native.Get(player, "_seek")!;
        var fill = (Border)Native.Get(player, "_seekFill")!;
        var playlist = Command("播放列表");
        var pause = Command("播放 / 暂停");
        bool motion = MotionPreferences.AllowsAnimation && !SystemParameters.HighContrast && !GlassPerformance.Enabled;
        int Callbacks() => (Native.Field(typeof(DecorationClock), "_tick").GetValue(null) as Delegate)?.GetInvocationList().Count(item => ReferenceEquals(item.Target, disc)) ?? 0;
        string current = ModMusic.MusicCurrentPath;
        VisualAssetChecks.Observe(500);
        Native.Check(disc.IsVisible && disc.ActualWidth > 0 && lyric.TextWrapping == TextWrapping.NoWrap &&
            !string.IsNullOrWhiteSpace(lyric.Text) && AutomationProperties.GetAutomationId(lyric) == "Neuro.Music.Lyric",
            "Missing disc or single-line lyric/status.");
        void CheckRotation()
        {
            if (!motion) { Native.Check(Callbacks() == 0, "Restricted mode animated the record."); return; }
            double initial = rotation.Angle;
            VisualAssetChecks.Pump(() => Callbacks() == 1 && rotation.Angle != initial, "active record rotation");
        }

        CheckRotation();
        capture("neuro-music-capsule");
        // Replay only the first-sample flag of the silent fixture. No second
        // player or external source is needed to observe the loading UI.
        var runtime = Native.Field(typeof(ModMusic), "Native").GetValue(null)!;
        var request = Native.Get(runtime, "playbackRequest")!;
        var pulse = Descendants<Border>(seek).Single(b => AutomationProperties.GetAutomationId(b) == "Neuro.Music.LoadingPulse");
        var slide = (TranslateTransform)pulse.OpacityMask.RelativeTransform;
        bool ready = (bool)Native.Get(request, "HasSamples")!;
        Native.Check(ready && !pulse.IsVisible && !slide.HasAnimatedProperties,
            "Ready music retained an active loading pulse.");
        try {
            Native.Set(request, "HasSamples", false);
            player.Refresh();
            window.UpdateLayout();
            Native.Check(pulse.IsVisible && pulse.ActualWidth > 0 && !fill.IsVisible &&
                lyric.Text.StartsWith("加载中 · 第 ", StringComparison.Ordinal) && Callbacks() == 0,
                $"Missing loading status, pulse or stopped record: {lyric.Text}");
            if (motion) {
                VisualAssetChecks.Pump(() => slide.HasAnimatedProperties && slide.X < -.25,
                    "pulse reaches the left of the progress track", sampleRendering: true);
                double from = slide.X;
                VisualAssetChecks.Pump(() => slide.X > from + .1 && slide.X is > -.12 and < .12,
                    "loading pulse moves right toward the middle of the track", sampleRendering: true);
                log($"Loading pulse moved right: {from:F2} to {slide.X:F2}.");
            } else Native.Check(!slide.HasAnimatedProperties, "Restricted mode animated the loading bar.");
            capture("neuro-music-loading");
        } finally {
            Native.Set(request, "HasSamples", ready);
            player.Refresh();
        }
        Native.Check(!pulse.IsVisible && !slide.HasAnimatedProperties && fill.IsVisible &&
            !lyric.Text.StartsWith("加载中", StringComparison.Ordinal),
            "The first sample did not restore progress and release the loading animation clock.");
        CheckRotation();
        log("PASS music loading: status, progress pulse, first sample, animation clock release.");
        Click(playlist);
        VisualAssetChecks.Pump(() => player.IsCardOpen && player.Card.IsVisible && player.Card.Opacity > .99,
            "the playlist surface opens");
        VisualAssetChecks.Observe(420);
        var queue = Descendants<ListBox>(player.Card).Single(item => AutomationProperties.GetAutomationId(item) == "Neuro.Music.Queue");
        var tracks = ModMusic.MusicTracks;
        Native.Check(queue.Items.Count == tracks.Count && queue.Items.Count > 0 && VirtualizingPanel.GetIsVirtualizing(queue) &&
            VirtualizingPanel.GetVirtualizationMode(queue) == VirtualizationMode.Recycling &&
            player.Card.TranslatePoint(new Point(0, player.Card.ActualHeight), bar).Y <= 0,
            "The playlist lost recycling, changed the queue, or covered the transport controls.");
        capture("neuro-music-playlist");
        int realized = Descendants<ListBoxItem>(queue).Count();
        if (tracks.Count >= 30) {
            Native.Check(realized > 0 && realized < tracks.Count, $"Queue materialized {realized}/{tracks.Count} rows.");
            foreach (int index in new[] { tracks.Count - 1, 0 }) {
                queue.ScrollIntoView(queue.Items[index]);
                VisualAssetChecks.Pump(() => queue.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem { IsVisible: true },
                    "the recycled queue row");
                var row = (ListBoxItem)queue.ItemContainerGenerator.ContainerFromIndex(index)!;
                var action = Descendants<Button>(row).Single();
                Native.Check(AutomationProperties.GetName(action) == Path.GetFileNameWithoutExtension(tracks[index]),
                    "A recycled music row kept the previous track title.");
            }
        }
        Click(playlist);
        VisualAssetChecks.Pump(() => !player.IsCardOpen && !player.Card.IsVisible, "the playlist surface closes");

        Click(pause);
        VisualAssetChecks.Pump(() => ModMusic.MusicState == ModMusic.MusicStates.Pause && Callbacks() == 0,
            "pause stops the decoration clock");
        double angle = rotation.Angle;
        // Exercise the same seek preview and release operations as a pointer
        // drag, without stealing capture or moving the user's system cursor.
        Native.Set(player, "_seeking", true);
        try {
            foreach (double fraction in new[] { .12, .45, .28 }) {
                Native.Call(player.GetType(), "ShowSeek", player, fraction);
                window.UpdateLayout();
                Native.Check(seek.ActualWidth > 0 && Math.Abs(fill.Width / seek.ActualWidth - fraction) < .005,
                    "The music seek preview did not follow the drag.");
            }
        } finally { Native.Set(player, "_seeking", false); }
        ModMusic.MusicSeek(.28);
        player.Refresh();
        VisualAssetChecks.Observe(260);
        var position = ModMusic.MusicPosition;
        Native.Check(ModMusic.MusicDuration.TotalSeconds > 0 && Math.Abs(position.TotalSeconds / ModMusic.MusicDuration.TotalSeconds - .28) < .03 &&
            rotation.Angle == angle && Callbacks() == 0, "Seek moved the paused record or did not reach the requested time.");
        var lyrics = Native.Get(disc, "_lyrics")!;
        string line = (string)Native.Call(lyrics.GetType(), "At", lyrics, position)!;
        if (!string.IsNullOrWhiteSpace(line)) Native.Check(lyric.Text == line, "Paused seek did not update the synced line.");
        capture("neuro-music-paused");
        Click(pause);
        VisualAssetChecks.Pump(() => ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicPosition > position,
            "resume silent playback");
        CheckRotation();

        Click(Command("收起"));
        VisualAssetChecks.Pump(() => !bar.IsVisible && round.IsVisible && round.IsEnabled && Callbacks() == 0,
            "music capsule collapses to its floating button");
        VisualAssetChecks.Observe(350);
        capture("neuro-music-minimised");
        Click(round);
        VisualAssetChecks.Pump(() => player.IsDocked && bar.IsVisible && !round.IsVisible, "reopen the docked player");
        CheckRotation();
        player.SetAnimationActive(false);
        try {
            Native.Check(Callbacks() == 0, "The hidden/background record retained its rendering subscription.");
        } finally { player.SetAnimationActive(motion); }
        CheckRotation();
        Native.Check(ModMusic.MusicCurrentPath == current && ModMusic.MusicState == ModMusic.MusicStates.Play &&
            !player.IsCardOpen, "The capsule changed tracks or failed to resume.");
        var close = Command("关闭播放器");
        Native.Check(AutomationProperties.GetAutomationId(close) == "Neuro.Music.ClosePlayer" &&
            close.TranslatePoint(new Point(), bar).X > bar.ActualWidth * .75 &&
            close.TranslatePoint(new Point(), bar).Y < seek.TranslatePoint(new Point(), bar).Y,
            "The player close control is not in the top-right corner.");
        Click(playlist);
        VisualAssetChecks.Pump(() => player.IsCardOpen && player.Card.IsVisible && player.Card.Opacity > .99,
            "playlist opened before closing the player");
        var hit = view.InputHitTest(close.TranslatePoint(new Point(close.ActualWidth / 2, close.ActualHeight / 2), view));
        Native.Check(hit == close || hit is DependencyObject target && close.IsAncestorOf(target),
            "The playlist intercepts the close control.");
        var release = (Task)Native.Get(runtime, "deviceReleased")!;
        Click(close);
        VisualAssetChecks.Pump(() => release.IsCompletedSuccessfully && !player.IsCardOpen && !player.Card.IsVisible &&
            !player.IsShown && !bar.IsVisible && !round.IsVisible && Callbacks() == 0, "close hides the player and releases audio");
        Native.Check(ModMusic.MusicState == ModMusic.MusicStates.Stop && ModMusic.MusicCurrentPath == "" &&
            ModMusic.MusicNAudio == null && ModMusic.MusicCacheBytes == 0 && queue.Items.Count == 0 &&
            ModMusic.MusicTracks.SequenceEqual(tracks), "Close should preserve the queue and discard playback resources.");
        capture("neuro-music-closed");
        ModMusic.MusicPlayTrack(current);
        VisualAssetChecks.Pump(() => player.IsDocked && bar.IsVisible && !player.IsCardOpen &&
            ModMusic.MusicCurrentPath == current && ModMusic.MusicNAudio != null &&
            ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicPosition > TimeSpan.Zero,
            "playing a song reopens the player after close", 8000);
        log("PASS player close: pointer hit, playlist dismissal, audio release, hidden dock and explicit restart.");
        log($"PASS music capsule: {realized}/{tracks.Count} queue rows realized, scrub preview + seek, pause/resume, collapse, reopen and clock teardown.");
    }
}
