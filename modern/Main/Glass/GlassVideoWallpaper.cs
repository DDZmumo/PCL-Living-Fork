// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable annotations
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCL;

/// <summary>
/// Owns the selected muted video and the playback implementation used by the current shell.
/// </summary>
internal static class GlassVideoWallpaper
{
    private static readonly string[] Extensions = { ".mp4", ".webm", ".wmv", ".mov", ".m4v", ".avi", ".mkv" };
    private static MediaPlayer? _player;
    private static VideoWallpaperPlayback? _synchronized;
    private static LiveVideoFrost? _mediaFrost;
    private static bool _requestedSynchronized, _still;
    private static Size _viewportPixels;
    private static DispatcherTimer? _firstFrameWatch;
    private static string? _path;
    // Effective pause: held while the window cannot render (_held), or frozen by performance mode once a frame shows.
    private static bool _paused, _held, _frozen;
    private static DispatcherTimer? _freezeWatch;

    internal static bool IsVideo(string? path) => !string.IsNullOrEmpty(path) && Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The brush of the video currently playing (null when no video background is active).</summary>
    internal static ImageBrush? Brush { get; private set; }

    /// <summary>The live video frame source of the active video background.</summary>
    internal static ImageSource? Source => Brush?.ImageSource;
    internal static ImageSource? FrostedSource => _mediaFrost?.Source ?? _synchronized?.FrostedSource;

#if PCLLF_CLASSIC
    internal static ImageSource? PairedFrost => _synchronized is { } decoder && ReferenceEquals(Source, decoder.Source)
        ? decoder.FrostedSource : null;
#endif

    private static void RefreshHost()
    {
#if PCLLF_CLASSIC
        // The first real size determines automatic placement and the tile rectangle.
        if (ModMain.FrmMain is { IsLoaded: true } owner && ReferenceEquals(owner.ImgBack.Background, Brush))
            owner.UpdateBackgroundAndTitleBar();
#else
        ModMain.FrmMain?.RefreshGlassShell();
#endif
    }

    /// <summary>Starts <paramref name="path"/> as the background video (stopping the previous one) and returns its brush.</summary>
    internal static ImageBrush Create(string path, bool useSynchronizedFrames = false, Size viewportPixels = default)
    {
        bool same = Brush is not null && string.Equals(_path, path, StringComparison.OrdinalIgnoreCase);
        if (same && (!useSynchronizedFrames || _requestedSynchronized)) return Brush!;
        if (!same) Stop();
        _path = path;
        if (useSynchronizedFrames) {
            _requestedSynchronized = true;
            _viewportPixels = viewportPixels;
            _synchronized = new VideoWallpaperPlayback(path, Application.Current.Dispatcher, _paused,
                OnSynchronizedPlaybackFailed, viewportPixels);
            SetWindowActivity(ModMain.FrmMain?.IsActive ?? true, ModWatcher.HasRunningMinecraft);
            _highContrast = SystemParameters.HighContrast;
            _synchronized.SetFrostNeeded(!_highContrast && !_frozen);
            _synchronized.RefreshComposition(ModMain.FrmMain);
            _synchronized.FirstFramePresented += OnFirstFramePresented;
            Brush ??= new ImageBrush(_synchronized.Source);
            WatchFirstFrame();
        } else Brush = new ImageBrush(StartMediaPlayer(path));
        return Brush;
    }

    private static bool _highContrast;
    private static (double Width, double Height, bool Stretch, double Blur) _lastViewport;
    internal static void RefreshEffectPolicy() {
        _synchronized?.RefreshComposition(ModMain.FrmMain);
        var view = _lastViewport;
        _mediaFrost?.SetViewport(view.Width, view.Height, view.Stretch, view.Blur, ModMain.FrmMain);
    }

    internal static void SetFrostViewport(double width, double height, bool stretch, double blur) {
        _lastViewport = (width, height, stretch, blur);
        _synchronized?.SetFrostViewport(width, height, stretch, blur);
        // Refreshing the viewport must not reset the consumer's demand on every layout tick.
        if (_highContrast != SystemParameters.HighContrast) {
            _highContrast = SystemParameters.HighContrast;
            _synchronized?.SetFrostNeeded(!_highContrast && !_frozen);
        }
        _mediaFrost?.SetViewport(width, height, stretch, blur, ModMain.FrmMain);
    }

    internal static void AttachFrostHost(System.Windows.Controls.Image? image) => _mediaFrost?.Attach(image);

    internal static void SetProfile(PCLCS.VisualProfile profile)
    {
        SetFrozen(profile == PCLCS.VisualProfile.Performance);
        SetWindowActivity(ModMain.FrmMain?.IsActive ?? true, ModWatcher.HasRunningMinecraft);
    }

    internal static void SetWindowActivity(bool focused, bool playing)
    {
        _synchronized?.SetWindowActivity(focused, playing, RenderCapability.Tier == 0 ||
            RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly ||
            (ModMain.FrmMain is { } window && UiEffects.IsCpu(window)),
            PCLLF.Wpf.Motion.MotionPreferences.Profile);
    }

    internal static void SetNavigationActive(bool active) => _synchronized?.SetNavigationActive(active);

    private static void OnFirstFramePresented(object? sender, EventArgs args) {
        if (sender is not VideoWallpaperPlayback playback || !ReferenceEquals(playback, _synchronized) || Brush is null) return;
        playback.FirstFramePresented -= OnFirstFramePresented;
        StopFirstFrameWatch();
        bool changed = _still || _player != null;
        _still = false;
        if (_player is { } temporary) {
            _player = null;
            _mediaFrost?.Dispose();
            _mediaFrost = null;
            _lastViewport = default;
            temporary.Close();
        }
        if (changed) Brush.ImageSource = playback.Source;
#if PCLLF_CLASSIC
        RefreshHost();
#else
        if (changed) RefreshHost();
#endif
        // A frozen wallpaper stops on the frame it has just shown.
        ApplyPause();
    }

    private static void OnSynchronizedPlaybackFailed(VideoWallpaperPlayback playback, Exception error) {
        if (!ReferenceEquals(_synchronized, playback) || Brush is null || _path is not { } path) return;
        StopFirstFrameWatch();
        _synchronized = null;
        playback.FirstFramePresented -= OnFirstFramePresented;
        playback.Dispose();
        UiEffectDiagnostics.Report(UiEffectFailure.Reader, error);
        if (_player is not null) return;
        try {
            _still = false;
            Brush.ImageSource = StartMediaPlayer(path);
            RefreshHost();
        } catch (Exception fallbackError) { UiEffectDiagnostics.Report(UiEffectFailure.Player, fallbackError); }
    }

    private static void WatchFirstFrame() {
        StopFirstFrameWatch();
        if (_paused || _player is not null || _synchronized is not { } playback || playback.Source.Width > 0) return;
        var watch = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2.5) };
        _firstFrameWatch = watch;
        watch.Tick += (_, _) =>
        {
            if (!ReferenceEquals(_firstFrameWatch, watch)) return;
            StopFirstFrameWatch();
            if (_paused || !ReferenceEquals(_synchronized, playback) || playback.Source.Width > 0 || _path is not { } path || Brush is null) return;
            try {
                Brush.ImageSource = StartMediaPlayer(path);
                RefreshHost();
            } catch (Exception error) { UiEffectDiagnostics.Report(UiEffectFailure.FirstFrame, error); }
        };
        watch.Start();
    }

    private static void StopFirstFrameWatch() {
        _firstFrameWatch?.Stop();
        _firstFrameWatch = null;
    }

    private static ImageSource StartMediaPlayer(string path) {
        var player = new MediaPlayer { IsMuted = true, Volume = 0 };
        // A 16:9 placeholder until the video reports its own size.
        var drawing = new VideoDrawing { Player = player, Rect = new Rect(0, 0, 1920, 1080) };
        player.MediaOpened += (_, _) =>
        {
            if (player.NaturalVideoWidth > 0 && player.NaturalVideoHeight > 0) {
                int w = player.NaturalVideoWidth, h = player.NaturalVideoHeight;
                double scale = Math.Min(1d, Math.Min(1920d / Math.Max(w, h), 1080d / Math.Min(w, h)));
                drawing.Rect = new Rect(0, 0, w * scale, h * scale);
                if (ReferenceEquals(player, _player)) RefreshEffectPolicy();
            }
            if (_frozen) WatchFreeze();
        };
        player.MediaEnded += (_, _) => { if (ReferenceEquals(player, _player)) { player.Position = TimeSpan.Zero; if (!_paused) player.Play(); } };
        player.MediaFailed += (_, args) => UiEffectDiagnostics.Report(UiEffectFailure.Player, args.ErrorException);
        player.Open(new Uri(Path.GetFullPath(path)));
        if (!_paused) player.Play();
        _player = player;
        var source = new DrawingImage(drawing);
        _mediaFrost = new LiveVideoFrost(source);
        _mediaFrost.Pause(_paused);
        return source;
    }

    /// <summary>Stops and releases the background video.</summary>
    internal static void Stop()
    {
        bool hadVideo = Brush != null || _synchronized != null || _player != null;
        StopFirstFrameWatch();
        StopFreezeWatch();
        // The next video has no frame yet: unless the window is held, it plays until it shows one (even when frozen).
        _paused = _held;
        if (_synchronized is not null) _synchronized.FirstFramePresented -= OnFirstFramePresented;
        _synchronized?.Dispose();
        _synchronized = null;
        _mediaFrost?.Dispose();
        _player?.Close();
        _player = null;
        _mediaFrost = null;
        _lastViewport = default;
        _requestedSynchronized = _still = false;
        _path = null;
        Brush = null;
        // Stop is also called by every static-wallpaper refresh. Reclaim once,
        // only when an actual video was removed and its visual has been replaced.
        if (hadVideo) PCLCS.PageMemoryScope.ScheduleTrim();
    }

    // Stop() also runs when replacing an image in a sleeping window. Only disposal
    // of the window may forget the hold and the old shell's frozen-frame policy.
    internal static void ReleaseWindow()
    {
        try { Stop(); }
        finally { _paused = _held = _frozen = false; }
    }

    /// <summary>Holds the displayed video frame or resumes playback.</summary>
    internal static void SetPaused(bool paused)
    {
        _held = paused;
        ApplyPause();
    }

    internal static void ReleasePausedDecoder() => _synchronized?.ReleasePausedDecoder();

    /// <summary>
    /// Performance mode: the wallpaper becomes a still picture. It stops on the frame it shows; a video that has not
    /// shown one yet plays until it has, so it is never left blank.
    /// </summary>
    internal static void SetFrozen(bool frozen)
    {
        if (_frozen == frozen) return;
        _frozen = frozen;
        _synchronized?.SetFrostNeeded(!SystemParameters.HighContrast && !frozen);
        if (frozen) WatchFreeze(); else StopFreezeWatch();
        if (!frozen && _still && _path is { } path) {
            _requestedSynchronized = false;
            _paused = _held;
            Create(path, useSynchronizedFrames: true, viewportPixels: _viewportPixels);
        }
        ApplyPause();
    }

    private static bool HasFrame => _player is { } player ? player.NaturalVideoWidth > 0 && player.Position > TimeSpan.Zero
        : _synchronized?.Source is { Width: > 0 };

    // The compatible player reports no "first frame": once it has opened, give it a moment to draw, then stop.
    private static void WatchFreeze()
    {
        StopFreezeWatch();
        if (_player is null) return;
        var watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
        _freezeWatch = watch;
        watch.Tick += (_, _) => {
            if (!ReferenceEquals(_freezeWatch, watch)) return;
            if (!_frozen) { StopFreezeWatch(); return; }
            ApplyPause();
            if (_paused || _player is null) StopFreezeWatch();
        };
        watch.Start();
    }

    private static void StopFreezeWatch()
    {
        _freezeWatch?.Stop();
        _freezeWatch = null;
    }

    private static void ApplyPause()
    {
        // Keep only the displayed bitmap in performance mode. Pausing alone holds the
        // Media Foundation reader, its native decoder and all queued video frames.
        if (_frozen && _synchronized is { Source: DrawingImage { Drawing: ImageDrawing { ImageSource: { } frame } } } playback &&
            _player is null && Brush != null) {
            _synchronized = null;
            _still = true;
            Brush.ImageSource = frame;
            playback.FirstFramePresented -= OnFirstFramePresented;
            playback.Dispose();
            RefreshHost();
        }
        bool paused = _held || _frozen && (_still || HasFrame);
        if (_paused == paused) return;
        _paused = paused;
        _synchronized?.SetPaused(paused);
        _mediaFrost?.Pause(paused);
        WatchFirstFrame();
        if (_player is null) return;
        if (paused) _player.Pause(); else _player.Play();
    }
}
