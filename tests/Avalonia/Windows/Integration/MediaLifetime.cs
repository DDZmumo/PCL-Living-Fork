// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private sealed class TestVideo : IVideoWallpaper, IDisposable
    {
        public bool Available { get; set; } = true;
        internal int Active, Overlaps, Opens, Fps, Size;
        internal readonly ManualResetEventSlim CloseFirst = new();
        internal readonly ManualResetEventSlim Draining = new();

        public void Run(string path, int edge, int fps, ManualResetEventSlim visible,
            Action<nint, int, int> present, CancellationToken token)
        {
            if (Interlocked.Increment(ref Active) != 1) Interlocked.Increment(ref Overlaps);
            Interlocked.Increment(ref Opens);
            Fps = fps;
            Size = edge;
            var frame = Marshal.AllocHGlobal(32 * 16 * 4);
            try
            {
                if (path == "broken.mp4") throw new IOException("fixture");
                Marshal.Copy(new byte[32 * 16 * 4], 0, frame, 32 * 16 * 4);
                do
                {
                    visible.Wait(token);
                    present(frame, 32, 16);
                } while (!token.WaitHandle.WaitOne(25));
            }
            finally
            {
                if (path == "first.mp4")
                {
                    Draining.Set();
                    CloseFirst.Wait(TimeSpan.FromSeconds(10));
                }
                Marshal.FreeHGlobal(frame);
                Interlocked.Decrement(ref Active);
            }
        }
        public void Dispose() { CloseFirst.Dispose(); Draining.Dispose(); }
    }

    private static async Task CheckMediaLifetime(MainWindow window, Workbench vm)
    {
        using var video = new TestVideo();
        var services = new DesktopHostServices { Video = video };
        var model = new Workbench(new DesktopRuntime(new(vm.Root, "", vm.Dark), new(), services: services),
            new PCLLF.Modern.Desktop(window, services.Files));
        int frames = 0, failures = 0;
        bool frost = false;
        using var playback = new MediaWallpaper(window, model, (sharp, blurred) =>
        {
            if (sharp == null) failures++;
            else { frames++; frost = blurred != null; }
        });
        void Switch(string path, int mode)
        {
            model.Data.VisualMode = mode;
            model.BackgroundPath = path;
            Check(playback.Refresh(), "start isolated video " + path);
        }
        try
        {
            Switch("first.mp4", 1);
            await Until(() => frames > 0, "first video");
            Check(video.Fps == 30 && video.Size == 1280 && frost, "balanced video");
            for (int i = 0; i < 10; i++) Switch($"next-{i}.mp4", 0);
            await Until(() => video.Draining.IsSet, "canceled decoder draining");
            int before = frames;
            Check(video.Active == 1 && video.Opens == 1, "one decoder until cleanup");
            video.CloseFirst.Set();
            await Until(() => frames > before, "latest video");
            Check(video.Opens == 2 && video.Size == 1920 && video.Fps == 60 && frost, "latest high quality video only");
            for (int i = 0; i < 3; i++)
            {
                playback.SetSleeping(true);
                playback.ReleasePausedResources(false);
                playback.ReleasePausedResources(false);
                before = frames;
                await Until(() => video.Active == 0, "game released video decoder");
                Check(frames == before, "no late frames");
                playback.SetSleeping(false);
                await Until(() => frames > before, "resume wallpaper after game");
                Check(video.Opens == i + 3, "one resumed decoder");
            }
            playback.SetSleeping(true);
            playback.ReleasePausedResources(true);
            await Until(() => video.Active == 0, "hidden wallpaper released");
            playback.SetSleeping(false);
            before = frames;
            Switch("poster.mp4", 2);
            await Until(() => frames > before && video.Active == 0, "single poster frame");
            Check(!frost && frames == before + 1 && video.Size == 960 && video.Fps == 1, "poster without blur");
            Switch("broken.mp4", 1);
            await Until(() => failures == 1 && video.Active == 0, "static fallback on decoder failure");
            video.Available = false;
            Check(!playback.Refresh() && video.Active == 0, "missing desktop media service");
            video.Available = true;
            Switch("exit.mp4", 1);
            await Until(() => video.Active == 1, "playing at exit");
            playback.Dispose();
            await Until(() => video.Active == 0, "no decoder at close");
            Check(video.Overlaps == 0 && !playback.Refresh(), "no concurrent or post-close decoder");
            Console.WriteLine($"PASS isolated video, rapid sources, 3 resumes, poster, fallback and exit ({video.Opens} decoders, 0 overlaps)");
        }
        finally
        {
            video.CloseFirst.Set();
            playback.Dispose();
            model.Shutdown();
            await Until(() => video.Active == 0, "release test video");
        }
    }
}
