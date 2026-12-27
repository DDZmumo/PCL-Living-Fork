// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "IsChild")]
    private static extern bool IsRendererChild(nint parent, nint child);

    // Use the real game watcher notification and the same offscreen window as
    // the rest of the scene replay. No game, account or external app is started.
    private static void CheckNeuroSleep(FormMain window, GlassLauncherView view, GlassSurface card, Image image,
        Action<string> checkFloating, Action checkControlsFrost, Action<string> log)
    {
        var watcher = Native.Field(typeof(ModWatcher), "Host").GetValue(null)!;
        var notify = (Action<bool>)Native.Get(watcher, "WriteHasRunningMinecraft")!;
        var shell = (GlassShellIntegration)Native.Get(window, "glassShell")!;
        object? Player() => Native.Get(shell, "_scenePlayer");
        var previous = ModWatcher.HasRunningMinecraft;
        Native.Check(!previous && !window.IsActive && !window.IsBackgroundSleeping, $"Expected an inactive offscreen preview. game={previous}, active={window.IsActive}, sleeping={window.IsBackgroundSleeping}.");
        var original = Player()!;
        var renderer = (HwndSource?)Native.Get(original, "surface");
        var decoder = Native.Get(original, "native") as VideoWallpaperPlayback;
        void CheckRenderer(object current)
        {
            if (decoder != null) {
                Native.Check(Native.Get(current, "native") is VideoWallpaperPlayback &&
                    Native.Get(current, "surface") == null && Native.Get(current, "controller") == null &&
                    ((Array)Native.Get(current, "slots")!).Cast<object?>().All(slot => slot == null),
                    "Native playback must not start WebView2 or allocate a shared buffer.");
            } else {
                Native.Check(Native.Get(current, "surface") is HwndSource { IsDisposed: false } child &&
                    IsRendererChild(new WindowInteropHelper(window).Handle, child.Handle) &&
                    Native.Get(current, "controller") != null,
                    "The WebGL fallback must use a child renderer.");
            }
        }
        CheckRenderer(original);
        if (Environment.GetEnvironmentVariable("PCLLF_REQUIRE_NATIVE_SCENE") == "1")
            Native.Check(decoder != null, "Verified 900p cache unexpectedly fell back to WebGL.");
        var source = image.Source;
        var material = card.WallpaperSource;
        var page = view.PageContentHost.Content;
        var artwork = (Panel)VisualTreeHelper.GetParent(NeuroSceneOptions.FloatingContent!);
        bool blank = false;
        void WatchFrame(object? sender, EventArgs e) => blank |= image.Source == null || card.WallpaperSource == null;
        CompositionTarget.Rendering += WatchFrame;
        try {
            notify(true);
            VisualAssetChecks.Pump(() => window.IsBackgroundSleeping, "brief game sleep");
            int held = NeuroSceneOptions.Frames;
            notify(false);
            VisualAssetChecks.Pump(() => !window.IsBackgroundSleeping && NeuroSceneOptions.Frames > held + 2,
                "cancel brief game sleep");
            Native.Check(ReferenceEquals(Player(), original) && renderer?.IsDisposed != true && ReferenceEquals(decoder, Native.Get(original, "native")),
                "A short focus change unnecessarily restarted WebWallGL.");

            notify(true);
            VisualAssetChecks.Pump(() => window.IsBackgroundSleeping && !NeuroSceneOptions.FloatingVisible, "scene paused");
            // A continuous Rendering subscription requests new frames even
            // while the workbench is asleep. Let the game-idle dispatcher run,
            // then resume frame-by-frame sampling before the first wake event.
            CompositionTarget.Rendering -= WatchFrame;
            try {
                // Frequent Background-priority polling itself can starve the
                // lower priority game-idle timer. Leave it a quiet interval.
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(2450));
                while ((Player() != null || (long)Native.Get(window, "_lastGameReclaim")! == 0) &&
                       timeout.ElapsedMilliseconds < 12000)
                    VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(350));
                Native.Check(Player() == null && (long)Native.Get(window, "_lastGameReclaim")! > 0,
                    "The game-only scene release did not complete.");
            } catch {
                var timer = Native.Get(window, "_gameMemoryTimer") as System.Windows.Threading.DispatcherTimer;
                log($"Game reclaim state: released={Player() == null}, timer={timer?.IsEnabled}, delay={timer?.Interval}, " +
                    $"active={window.IsActive}, asleep={window.IsBackgroundSleeping}, game={ModWatcher.HasRunningMinecraft}, " +
                    $"last={Native.Get(window, "_lastGameReclaim")}, any active window={System.Windows.Application.Current.Windows.OfType<Window>().Any(w => w.IsActive)}.");
                throw;
            }
            shell.RefreshWallpaper(force: true);
            Native.Check(Player() == null && renderer?.IsDisposed != false && Native.Get(original, "controller") == null &&
                Native.Get(original, "native") == null && (decoder == null || (bool)Native.Get(decoder, "_disposed")!) &&
                ((Array)Native.Get(original, "slots")!).Cast<object?>().All(slot => slot == null) &&
                NeuroSceneOptions.Pointer == null && NeuroSceneOptions.FloatingContent == null && artwork.Children.Count == 0,
                "A renderer, shared buffer or floating layer survived deep sleep.");
            Native.Check(ReferenceEquals(source, image.Source) && ReferenceEquals(material, card.WallpaperSource),
                "The game cleanup discarded the visible wallpaper or frost.");

            CompositionTarget.Rendering += WatchFrame;
            notify(false);
            VisualAssetChecks.Pump(() => !window.IsBackgroundSleeping && Player() != null, "scene wake");
            var replacement = Player()!;
            // An immediate preference refresh must reuse the in-flight renderer.
            shell.RefreshWallpaper(force: true);
            VisualAssetChecks.Pump(() => NeuroSceneOptions.Error.Length != 0 ||
                NeuroSceneOptions.Frames >= 4 && NeuroSceneOptions.FloatingVisible && !ReferenceEquals(image.Source, source),
                "WebWallGL replacement frames", 30000);
            Native.Check(NeuroSceneOptions.Error.Length == 0, NeuroSceneOptions.Error);
            Native.Check(!blank && ReferenceEquals(page, view.PageContentHost.Content) &&
                !ReferenceEquals(original, replacement) && ReferenceEquals(Player(), replacement) &&
                !ReferenceEquals(decoder ?? (object?)renderer, Native.Get(replacement, "native") ?? Native.Get(replacement, "surface")) &&
                artwork.Children.Count == 1 &&
                ReferenceEquals(artwork.Children[0], NeuroSceneOptions.FloatingContent) &&
                card.WallpaperSource != null && !ReferenceEquals(material, card.WallpaperSource),
                "Wake lost a frame or page, duplicated the renderer, or left the previous frost attached.");
            CheckRenderer(replacement);
            checkFloating("after game sleep");
            checkControlsFrost();
            CheckLiveFrost(card, image, log);
            log($"PASS brief game sleep retained the renderer. Deep sleep released {(decoder == null ? "WebWallGL" : "native video")} and restored one live scene with frost.");
        } finally {
            CompositionTarget.Rendering -= WatchFrame;
            notify(previous);
        }
    }
}
