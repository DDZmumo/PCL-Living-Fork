// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroInstanceMusic(FormMain window, GlassLauncherView view,
        Action<string> capture, Action<string> log, Action<double, double> size)
    {
        string output = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        Program.ValidateRoot(Directory.GetParent(output)!.FullName);
        string song = ModMusic.MusicCurrentPath;
        Native.Check(window.GlassPreviewState != null && Path.GetFileName(output) == "output" &&
            song.StartsWith(Path.Combine(output, "PCL", "Musics") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            ModMusic.MusicState == ModMusic.MusicStates.Play, "Expected isolated silent music playback.");

        string game = Path.Combine(output, "instance-music-fixture") + Path.DirectorySeparatorChar;
        string folder = Directory.CreateDirectory(Path.Combine(game, "versions", "MusicFixture")).FullName;
        var selection = Native.State(typeof(ModMinecraft), "_McFolderSelected");
        var oldFolder = selection.GetValue(null);
        var oldFolders = ModMinecraft.McFolderList;
        var oldInstances = ModMinecraft.McInstanceList;
        var oldContext = LauncherInstanceContext.Instance;
        var loader = ModMinecraft.McInstanceListLoader;
        var oldState = loader.State;
        var failures = new List<string>();
        try {
            // A page created after the scan must not expose a blank "no versions"
            // plate or a search box before it receives its first snapshot.
            using (var initial = new GlassInstanceSelectionPage(window)) {
                Native.Check(initial.Scroll.Visibility == Visibility.Collapsed &&
                    ((FrameworkElement)Native.Get(initial, "_toolbar")!).Visibility == Visibility.Collapsed &&
                    ((FrameworkElement)((FrameworkElement)Native.Get(initial, "_empty")!).Parent).Visibility == Visibility.Collapsed,
                    "Uninitialized instance selection content was visible.");
            }
            ModMinecraft.McFolderList = [new() { Name = "音乐实例测试", Location = game }];
            selection.SetValue(null, game);
            var instance = new ModMinecraft.McInstance(folder) {
                Version = new McVersion("1.21.4", true), State = ModMinecraft.McInstance.McInstanceState.Original,
                IsLoaded = true, Info = "Minecraft 1.21.4", Logo = "pack://application:,,,/images/Blocks/Grass.png"
            };
            size(1312, 860);
            bool closedFirst = Environment.GetEnvironmentVariable("PCLLF_NEURO_CLOSED_FIRST") == "1";
            if (!closedFirst) Visit("playing", instance);
            ModMusic.MusicClosePlayer();
            Refresh(window);
            VisualAssetChecks.Pump(() => !view.MusicDock.IsVisible, "dismiss the music dock");
            Visit("closed", instance);
            if (closedFirst) {
                ModMusic.MusicPlayTrack(song);
                Refresh(window);
                VisualAssetChecks.Pump(() => ModMusic.MusicState == ModMusic.MusicStates.Play &&
                    ModMusic.MusicPosition > TimeSpan.Zero && view.MusicDock.IsVisible, "resume before warm instance switch");
                Visit("playing", instance);
            }
        } finally {
            window.PageChange(FormMain.PageType.Launch);
            Refresh(window);
            LauncherInstanceContext.Instance = oldContext;
            loader.State = oldState;
            ModMinecraft.McInstanceList = oldInstances;
            selection.SetValue(null, oldFolder);
            ModMinecraft.McFolderList = oldFolders;
            if (ModMusic.MusicCurrentPath != song) ModMusic.MusicPlayTrack(song);
            Refresh(window);
        }
        VisualAssetChecks.Pump(() => ModMusic.MusicCurrentPath == song && ModMusic.MusicNAudio != null &&
            ModMusic.MusicState == ModMusic.MusicStates.Play && ModMusic.MusicPosition > TimeSpan.Zero,
            "restore silent playback after instance navigation");
        Native.Check(failures.Count == 0, string.Join(" / ", failures));
        log("PASS instance list, loading feedback and settings with the music player active and closed.");

        void Visit(string mode, ModMinecraft.McInstance instance)
        {
            loader.State = ModBase.LoadState.Loading;
            var timer = Stopwatch.StartNew();
            window.PageChange(FormMain.PageType.InstanceSelect);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassInstanceSelectionPage { IsVisible: true },
                "mount actual instance list", sampleRendering: true);
            var page = (GlassInstanceSelectionPage)view.PageContentHost.Content;
            var groups = (StackPanel)Native.Get(page, "_groups")!;
            var status = (FrameworkElement)Native.Get(page, "_status")!;
            var empty = (FrameworkElement)((FrameworkElement)Native.Get(page, "_empty")!).Parent;
            // The preview purposely skips Loaded(), which would initiate a folder scan.
            // Exercise the production render path against the isolated snapshot instead.
            Native.Set(page, "_loadData", true);
            Native.Call(page.GetType(), "Regenerate", page);
            VisualAssetChecks.Pump(() => !view.IsTransitioning && status.IsVisible, "instance loading feedback", sampleRendering: true);
            long mounted = timer.ElapsedMilliseconds;
            bool Rows() => page.Scroll.IsVisible && groups.Children.Count > 0 && groups.ActualHeight > 0;
            bool Blank() => page.IsVisible && !status.IsVisible && !empty.IsVisible && !Rows();
            int blankFrames = 0;
            void Sample(object? sender, EventArgs args) { if (Blank()) blankFrames++; }
            foreach (var state in new[] { ModBase.LoadState.Waiting, ModBase.LoadState.Canceled, ModBase.LoadState.Loading }) {
                loader.State = state;
                if (Blank()) failures.Add($"{mode}: no feedback for {state}");
            }

            // Simulate continued input without touching the desktop pointer.
            // A background-only render cannot get ahead of this bounded queue.
            int turns = 0;
            bool done = false, delayed = false;
            DispatcherOperation? pending = null;
            void Input() {
                if (Rows()) { done = true; return; }
                if (++turns >= 128 || timer.ElapsedMilliseconds > 750) { delayed = done = true; return; }
                pending = page.Dispatcher.InvokeAsync(Input, DispatcherPriority.Input);
            }
            timer.Restart();
            CompositionTarget.Rendering += Sample;
            try {
                // A reactivated shell can rescan the temporary empty game
                // directory between visits. Publish the scan result on *each*
                // completion, just as the production loader does.
                ModMinecraft.McInstanceList = new() { [ModMinecraft.McInstanceCardType.OriginalLike] = [instance] };
                loader.State = ModBase.LoadState.Finished;
                pending = page.Dispatcher.InvokeAsync(Input, DispatcherPriority.Input);
                VisualAssetChecks.Pump(() => done && Rows() || timer.ElapsedMilliseconds > 1600,
                    "render the fixture instance while input is pending", sampleRendering: true);
                Native.Check(done && Rows(), $"Instance {mode} did not settle: loader={loader.State}, " +
                    $"pending={Native.Get(page, "_render")}, active={Native.Get(page, "_active")}, " +
                    $"loadData={Native.Get(page, "_loadData")}, status={status.Visibility}, empty={empty.Visibility}, " +
                    $"scroll={page.Scroll.Visibility}/{page.Scroll.IsVisible}, groups={groups.Children.Count}/{groups.ActualHeight}, " +
                    $"items={ModMinecraft.McInstanceList.Count}, turns={turns}, blank={blankFrames}.");
            } finally {
                CompositionTarget.Rendering -= Sample;
                pending?.Abort();
            }
            log($"Instance {mode}: mount={mounted} ms, render={timer.ElapsedMilliseconds} ms, input turns={turns}, blank frames={blankFrames}.");
            if (delayed || blankFrames != 0) failures.Add($"{mode}: input turns={turns}, blank frames={blankFrames}");
            VisualAssetChecks.Pump(() => Descendants<FrameworkElement>(groups).Any(e => e.IsVisible && ReferenceEquals(e.Tag, instance)),
                "the real instance tile is visible", sampleRendering: true);
            capture("neuro-instance-" + mode);
            CheckInstanceFolderMenu(view, capture, log);

            LauncherInstanceContext.Instance = instance;
            window.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceResourcePacks);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassLocalResourcesPage { IsVisible: true } &&
                !view.IsTransitioning, "enter instance management", sampleRendering: true);
            window.PageChange(FormMain.PageType.Launch);
            Refresh(window);
            VisualAssetChecks.Pump(() => !view.IsTransitioning && Part<Button>(view, "LaunchButton").IsVisible,
                "return home from instance management", sampleRendering: true);
        }
    }
}
