// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;
using LoadState = PCL.ModBase.LoadState;

namespace PCLLF.Native.Facade.Tests;

internal static class InstanceLoadingChecks
{
    internal static void Run(FormMain window, GlassLauncherView view, string root, Action<int> preview)
    {
        var loader = ModMinecraft.McInstanceListLoader;
        var originalState = loader.State;
        var folders = ModMinecraft.McFolderList;
        var selection = Native.State(typeof(ModMinecraft), "_McFolderSelected");
        var selected = selection.GetValue(null);
        var instances = ModMinecraft.McInstanceList;
        var errors = new List<string>();
        string game = Directory.CreateDirectory(Path.Combine(root, "instance-loading")).FullName + Path.DirectorySeparatorChar;
        var folder = Directory.CreateDirectory(Path.Combine(game, "versions", "Test")).FullName;
        var instance = new ModMinecraft.McInstance(folder) {
            Version = new McVersion("1.21.4", true), State = ModMinecraft.McInstance.McInstanceState.Original,
            IsLoaded = true, Info = "Minecraft 1.21.4", Logo = "pack://application:,,,/images/Blocks/Grass.png"
        };
        // The normal test needs no audio device. An opt-in replay exercises both orders
        // with actual silent PCM playback in the disposable facade child.
        string? order = Environment.GetEnvironmentVariable("PCLLF_INSTANCE_PLAYBACK");
        bool audio = order is "closed-first" or "playing-first";
        if (audio)
            Native.Check(ModMusic.MusicState == ModMusic.MusicStates.Stop && ModMusic.MusicNAudio == null,
                "Expected isolated audio.");
        try {
            ModMinecraft.McFolderList = [new() { Name = "Fixture", Location = game }];
            selection.SetValue(null, game);
            ModMinecraft.McInstanceList = new() { [ModMinecraft.McInstanceCardType.OriginalLike] = [instance] };
            if (audio) {
                string wav = Path.Combine(game, "silence.wav");
                using (var writer = new BinaryWriter(File.Open(wav, FileMode.CreateNew))) {
                    const int bytes = 32000 * 60;
                    writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16);
                    writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
                    writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
                    writer.BaseStream.SetLength(44 + bytes);
                }
                foreach (bool playing in new[] { order == "playing-first", order != "playing-first" }) {
                    if (playing)
                        Native.Check(ModMusic.MusicPlayQueue([wav], wav), "Could not start the silent instance fixture.");
                    else
                        ClosePlayer();
                    window.RefreshGlassShell();
                    if (playing)
                        VisualAssetChecks.Pump(() => ModMusic.MusicNAudio != null && ModMusic.MusicPosition > TimeSpan.Zero,
                            "fixture playback");
                    Visit(playing ? "playing" : "closed");
                    Native.Check(!playing || ModMusic.MusicState == ModMusic.MusicStates.Play, "Loading interrupted music playback.");
                }
            } else Visit("closed");
            CheckCachedAndSuperseded();
        } finally {
            Navigate(FormMain.PageType.Launch);
            if (audio) ClosePlayer();
            loader.State = originalState;
            ModMinecraft.McInstanceList = instances;
            selection.SetValue(null, selected);
            ModMinecraft.McFolderList = folders;
        }
        Native.Check(errors.Count == 0, string.Join(" / ", errors));

        static void ClosePlayer() {
            ModMusic.MusicClosePlayer();
            // The theme retires its decoder asynchronously when the music dock closes.
            var runtime = Native.State(typeof(ModMusic), "Native").GetValue(null)!;
            var released = (Task)Native.Get(runtime, "deviceReleased")!;
            VisualAssetChecks.Pump(() => ModMusic.MusicNAudio == null && ModMusic.MusicState == ModMusic.MusicStates.Stop &&
                released.IsCompleted, "release fixture playback device");
        }

        void Navigate(FormMain.PageType target) {
            window.PageChange(target);
            preview((int)target);
            window.RefreshGlassShell();
        }

        void CheckCachedAndSuperseded() {
            // No Loading event precedes a cache hit. Do not expose an uninitialized empty-state card.
            using var page = new GlassInstanceSelectionPage(window);
            var groups = (StackPanel)Native.Get(page, "_groups")!;
            var status = (FrameworkElement)Native.Get(page, "_status")!;
            var empty = (FrameworkElement)((FrameworkElement)Native.Get(page, "_empty")!).Parent;
            var toolbar = (FrameworkElement)Native.Get(page, "_toolbar")!;
            Native.Check(new[] { toolbar, page.Scroll, empty }.All(element => element.Visibility == Visibility.Collapsed),
                "A fresh instance page exposed empty controls before the cached result.");
            Native.Set(page, "_active", true);
            Native.Set(page, "_loadData", true);
            Native.Call(page.GetType(), "Regenerate", page);
            Native.Check(page.IsReading && status.Visibility == Visibility.Visible, "Missing feedback for a queued cache hit.");
            loader.State = LoadState.Loading;
            VisualAssetChecks.Drain();
            Native.Check(page.IsReading && groups.Children.Count == 0, "A stale callback overwrote a new scan.");
            ModMinecraft.McInstanceList = new();
            loader.State = LoadState.Finished;
            VisualAssetChecks.Drain();
            Native.Check(empty.Visibility == Visibility.Visible && status.Visibility == Visibility.Collapsed && !page.IsReading,
                "The empty snapshot did not replace loading feedback.");
            loader.State = LoadState.Loading;
            ModMinecraft.McInstanceList = new() { [ModMinecraft.McInstanceCardType.OriginalLike] = [instance] };
            loader.State = LoadState.Finished;
            page.Leave();
            VisualAssetChecks.Drain();
            Native.Check(!page.IsReading && groups.Children.Count == 0, "A queued result rendered after navigating away.");
        }

        void Visit(string mode) {
            loader.State = LoadState.Loading;
            Navigate(FormMain.PageType.InstanceSelect);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassInstanceSelectionPage { IsVisible: true },
                "mount instance list", sampleRendering: true);
            var page = (GlassInstanceSelectionPage)view.PageContentHost.Content;
            var groups = (StackPanel)Native.Get(page, "_groups")!;
            var status = (FrameworkElement)Native.Get(page, "_status")!;
            var empty = (FrameworkElement)((FrameworkElement)Native.Get(page, "_empty")!).Parent;
            var retry = (FrameworkElement)Native.Get(page, "_retry")!;
            // The shell preview skips disk scans. Feed the real page an isolated loader snapshot.
            Native.Set(page, "_loadData", true);
            Native.Call(page.GetType(), "Regenerate", page);
            VisualAssetChecks.Pump(() => !view.IsTransitioning && status.IsVisible, "instance loading feedback", sampleRendering: true);
            window.RefreshGlassShell();
            var shell = Native.Get(window, "glassShell")!;
            var button = Native.Get(shell, "_musicButton")!;
            if (mode == "playing")
                Native.Check(Native.Get(button, "_animateRingHead") is false && page.IsReading,
                    "Decorative music motion continued while the list was loading.");
            bool Rows() => page.Scroll.IsVisible && groups.Children.Count > 0 && groups.ActualHeight > 0;
            bool Blank() => page.IsVisible && !status.IsVisible && !empty.IsVisible && !Rows();
            foreach (var state in new[] { LoadState.Waiting, LoadState.Canceled, LoadState.Failed, LoadState.Loading }) {
                loader.State = state;
                if (!status.IsVisible || retry.IsVisible != (state is LoadState.Canceled or LoadState.Failed))
                    errors.Add($"{mode}: bad feedback for {state}");
            }

            int turns = 0, blankFrames = 0;
            bool done = false;
            DispatcherOperation? pending = null;
            void Sample(object? sender, EventArgs args) { if (Blank()) blankFrames++; }
            void Input() {
                if (Rows() || ++turns >= 128) { done = true; return; }
                pending = page.Dispatcher.InvokeAsync(Input, DispatcherPriority.Input);
            }
            var watch = Stopwatch.StartNew();
            CompositionTarget.Rendering += Sample;
            try {
                loader.State = LoadState.Finished;
                if (Blank()) errors.Add($"{mode}: status hidden before rows ready");
                pending = page.Dispatcher.InvokeAsync(Input, DispatcherPriority.Input);
                VisualAssetChecks.Pump(() => done && Rows(), "render instance under input load", sampleRendering: true);
            } finally {
                CompositionTarget.Rendering -= Sample;
                pending?.Abort();
            }
            Console.WriteLine($"Instance {mode}: render={watch.ElapsedMilliseconds} ms, input turns={turns}, blank frames={blankFrames}.");
            if (turns >= 128 || blankFrames != 0 || status.IsVisible) errors.Add($"{mode}: turns={turns}, blank={blankFrames}");
            if (mode == "playing") {
                // First layout can start the staggered column entrance. The ring must wait for that too.
                VisualAssetChecks.Pump(() => !view.IsTransitioning && !page.IsReading, "finish instance entrance", sampleRendering: true);
                window.RefreshGlassShell();
                Native.Check(Native.Get(button, "_animateRingHead") is true,
                    "Music progress animation did not resume after the instance entrance.");
            }
            Native.Check(GlassFeedbackChecks.Visuals(groups).OfType<FrameworkElement>().Any(e => e.IsVisible && ReferenceEquals(e.Tag, instance)),
                "Fixture instance missing from the rendered list.");
            Navigate(FormMain.PageType.Launch);
            VisualAssetChecks.Pump(() => !view.IsTransitioning && !page.IsVisible, "return home", sampleRendering: true);
        }
    }
}
