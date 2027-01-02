// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MeloongCore;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassShellIntegration {
    private (string Path, Task<BitmapSource> Decode, long RetryAfter, int MaxSide)? _wallpaperImage;
    private int WallpaperDecodeLimit => _performance ? 1280 : 1920;
    private readonly GlassSidebarPalette _sidebarPalette = new();
    private int _wallpaperChoice;
    private GlassSystemWallpaper? _systemWallpaper;
    private GlassSystemWallpaper.PollSchedule _systemWallpaperPoll;
    private (GlassSystemWallpaper.Snapshot Snapshot, GlassSystemWallpaper.WallpaperImage Image, Rect Viewport)? _systemWallpaperFrame;
    private bool _systemWallpaperReadPending;
    private ImageSource? _wallpaperSource;
    private long _nextWallpaperRefresh;
    private (int Mode, int Blur, bool Video)? _wallpaperOptions;
    private (string Path, bool Exists)? _wallpaperFileInPass;
    private bool _settingWallpaper;
    private static readonly bool IsWindows10 = OperatingSystem.IsWindowsVersionAtLeast(10) &&
        !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    private (int Radius, bool Video)? _appliedWallpaperBlur;
    private int _wallpaperOpacity = -1;

    internal static string ReadSelectedWallpaper() => Settings.Get<int>("UiBackgroundMode") == 0
        ? Settings.Get<string>("UiGlassWallpaperPath") ?? ""
        : "";

    private void PreloadSelectedVideoWallpaper() {
        try {
            string path = ReadSelectedWallpaper();
            if (!GlassVideoWallpaper.IsVideo(path)) return;
            GlassVideoWallpaper.SetPaused(true);
            _ = ReadWallpaper(path);
        }
        catch (Exception error) { UiEffectDiagnostics.Report(UiEffectFailure.PreloadVideo, error); }
    }

    private void SetWallpaperSelection(string path) {
        // Changing the mode can synchronously call RefreshWallpaper through the setting callback.
        // Publish the selection once, with both the path and mode in place.
        _settingWallpaper = true;
        try {
            Settings.Set("UiGlassWallpaperPath", path);
            if (path.Length > 0) Settings.Set("UiBackgroundMode", 0);
        } finally { _settingWallpaper = false; }
        RefreshWallpaper(true);
    }

    private void ClearWallpaper() {
        _wallpaperChoice++;
        SetWallpaperSelection("");
    }

    private GlassWallpaperStatus ReadWallpaperStatus() {
        string path = ReadSelectedWallpaper();
        if (string.IsNullOrWhiteSpace(path)) return new("未设置，使用默认背景", false);
        string file = Path.GetFileName(path);
        return new(WallpaperFileExists(path) ? file : "找不到文件 · " + file, true);
    }

    // The preview, wallpaper row, sidebar editor and fit controls all inspect the selection.
    // Share one filesystem query per shell pass. Explicit updates still recheck the path.
    private bool WallpaperFileExists(string path, bool force = false) {
        if (!force && _wallpaperFileInPass is { } cached && cached.Path == path) return cached.Exists;
        bool exists = File.Exists(path);
        if (_refreshing) _wallpaperFileInPass = (path, exists);
        return exists;
    }

    private async void ChooseWallpaper() {
        var picker = new OpenFileDialog { Title = LauncherText.Get("选择启动器壁纸"), Filter = "图片或视频|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.mp4;*.webm;*.wmv;*.mov;*.m4v;*.avi;*.mkv|图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp|视频|*.mp4;*.webm;*.wmv;*.mov;*.m4v;*.avi;*.mkv|所有文件|*.*", CheckFileExists = true };
        if (picker.ShowDialog(_owner) != true) return;
        int choice = ++_wallpaperChoice;
        string path = picker.FileName;
        try {
            if (GlassVideoWallpaper.IsVideo(path)) _ = ReadWallpaper(path);
            else {
                int limit = WallpaperDecodeLimit;
                var decode = Task.Run(() => DecodeWallpaperImage(path, limit));
                await decode;
                if (_disposed || choice != _wallpaperChoice) return;
                _wallpaperImage = (path, decode, long.MaxValue, limit);
            }
            SetWallpaperSelection(path);
        } catch (Exception error) {
            if (!_disposed && choice == _wallpaperChoice) Logger.Error($"无法读取选择的壁纸（0x{error.HResult:X8}）", LogBehavior.Toast);
        }
    }
    private ImageSource? ReadWallpaper(string path) {
        if (GlassVideoWallpaper.IsVideo(path))
            return GlassVideoWallpaper.Create(path, useSynchronizedFrames: true, viewportPixels: VideoViewportPixels()).ImageSource;
        bool retry = false;
        int limit = WallpaperDecodeLimit;
        if (_wallpaperImage is { } cached && cached.MaxSide == limit && string.Equals(cached.Path, path, StringComparison.OrdinalIgnoreCase)) {
            if (cached.Decode.IsCompletedSuccessfully) return cached.Decode.Result;
            if (Environment.TickCount64 < cached.RetryAfter) return null;
            retry = true;
        }
        var decode = Task.Run(() => DecodeWallpaperImage(path, limit));
        _wallpaperImage = (path, decode, long.MaxValue, limit);
        _ = RefreshAfterWallpaperDecode(decode, retry);
        return null;
    }
    private static BitmapSource DecodeWallpaperImage(string path, int limit) =>
        WallpaperImageDecoder.TryDecode(path, limit) ?? WallpaperImageDecoder.DecodeFallback(path, limit);

    private async Task RefreshAfterWallpaperDecode(Task<BitmapSource> decode, bool retry) {
        Exception? failure = null;
        try { await decode.ConfigureAwait(false); }
        catch (Exception error) { failure = error; }
        if (_owner.Dispatcher.HasShutdownStarted) return;
        _ = _owner.Dispatcher.InvokeAsync(() => {
            if (_disposed || _wallpaperImage is not { } cached || cached.Decode != decode) return;
            if (failure is not null) {
                // Let a temporarily locked or incomplete image recover without continuously decoding a broken file.
                _wallpaperImage = (cached.Path, decode, Environment.TickCount64 + (retry ? 10000 : 2000), cached.MaxSide);
                if (!retry) UiEffectDiagnostics.Report(UiEffectFailure.LoadWallpaper, failure);
                return;
            }
            RefreshWallpaper(force: true);
        }, DispatcherPriority.Background);
    }
    private Size VideoViewportPixels() {
        var viewport = View.FindName("WallpaperViewport") as FrameworkElement;
        var dpi = VisualTreeHelper.GetDpi(_owner);
        // The preload runs before WPF lays out the window. Use its saved size then, with enough room for a small resize.
        double width = viewport?.ActualWidth > 0 ? viewport.ActualWidth : Settings.Get<int>("WindowWidth");
        double height = viewport?.ActualHeight > 0 ? viewport.ActualHeight : Settings.Get<int>("WindowHeight");
        return new Size(RoundVideoDimension(width * dpi.DpiScaleX), RoundVideoDimension(height * dpi.DpiScaleY));
    }
    private static double RoundVideoDimension(double pixels) => Math.Ceiling(Math.Max(128, pixels) / 128) * 128;
    internal void RefreshWallpaper(bool force = false) {
        if (_disposed || _settingWallpaper || !_attached || !_owner.IsLoaded) return;
        if (!force && Environment.TickCount64 < _nextWallpaperRefresh) return;
        _nextWallpaperRefresh = Environment.TickCount64 + 1000;
        RefreshSystemWallpaper(force);
        string path = ReadSelectedWallpaper();
        bool hasSelection = !string.IsNullOrWhiteSpace(path);
        bool exists = hasSelection && WallpaperFileExists(path, force);
        bool selectedVideo = exists && GlassVideoWallpaper.IsVideo(path);
        if (!exists || selectedVideo) _wallpaperImage = null;
        var wallpaper = View.FindName("WallpaperImage") as Image;
        var wallpaperViewport = View.FindName("WallpaperViewport") as FrameworkElement;
        int fit = Settings.Get<int>("UiBackgroundSuit");
        int opacity = Settings.Get<int>("UiBackgroundOpacity");
        int blur = _performance ? 0 : Settings.Get<int>("UiBackgroundBlur");
        double width = Math.Max(1, wallpaperViewport?.ActualWidth > 0 ? wallpaperViewport.ActualWidth : wallpaper?.ActualWidth > 0 ? wallpaper.ActualWidth : View.ActualWidth);
        double height = Math.Max(1, wallpaperViewport?.ActualHeight > 0 ? wallpaperViewport.ActualHeight : wallpaper?.ActualHeight > 0 ? wallpaper.ActualHeight : View.ActualHeight);
        ImageSource? source = null;
        if (exists) {
            try { source = ReadWallpaper(path); }
            catch (Exception error) { UiEffectDiagnostics.Report(UiEffectFailure.LoadWallpaper, error); }
        }
        // Retain the last visible source while the selection is unavailable or decoding.
        // The regular fit, opacity and blur code below still applies to the visible source.
        if (hasSelection && source is null) source = _wallpaperSource;
        else if (!selectedVideo) GlassVideoWallpaper.Stop();
        bool video = source is not null && ReferenceEquals(source, GlassVideoWallpaper.Source);
        IReadOnlyList<Color> sidebarColors = _sidebarPalette.Read(source, video);
        if (video) GlassVideoWallpaper.SetFrostViewport(width, height, fit == 3, Math.Clamp(blur, 0, 40));
        var size = new Size(width, height);
        int mode = GlassBackdropSampling.WallpaperMode(source, fit, size, video);
        var options = (mode, blur, video);
        bool sameSource = ReferenceEquals(source, _wallpaperSource);
        if (sameSource && options == _wallpaperOptions) {
            View.SetWallpaperColors(sidebarColors);
            if (_wallpaperOpacity != opacity) {
                _wallpaperOpacity = opacity;
                if (wallpaper is not null) wallpaper.Opacity = Math.Clamp(opacity / 1000d, 0, 1);
                _modalEffects?.InvalidateBackdrop();
            }
            return;
        }
        _wallpaperSource = source;
        _wallpaperOptions = options;
        _wallpaperOpacity = opacity;
        ImageSource? displayed = source;
        if (wallpaper is not null) {
            displayed = GlassBackdropSampling.PlaceWallpaper(wallpaper, source, mode, size);
            wallpaper.Opacity = Math.Clamp(opacity / 1000d, 0, 1);
            int clampedBlur = source is null ? 0 : Math.Clamp(blur, 0, 40);
            if (_appliedWallpaperBlur != (clampedBlur, video)) {
                _appliedWallpaperBlur = (clampedBlur, video);
                wallpaper.Effect = clampedBlur <= 0 ? null : new BlurEffect { Radius = clampedBlur, RenderingBias = RenderingBias.Performance };
                wallpaper.CacheMode = clampedBlur <= 0 ? null : new BitmapCache { EnableClearType = false, RenderAtScale = video ? 0.35 : clampedBlur >= 12 ? 0.5 : 1 };
            }
        }
        // Fit and blur edits take effect on the next frame without clearing the existing video material.
        if (!video || !sameSource) {
            ImageSource? material = video ? GlassVideoWallpaper.FrostedSource : displayed;
            View.SetWallpaperDisplay(displayed, material, sidebarColors);
            GlassVideoWallpaper.AttachFrostHost(video ? wallpaper : null);
            _modalEffects?.SetVideoBackdrop(video ? wallpaper : null, video ? material : null);
            if (!video) _modalEffects?.InvalidateBackdrop();
        } else View.SetWallpaperColors(sidebarColors);
        UpdateAmbientWallpaper();
        // Wallpaper owns only the main panel; the detached rail keeps desktop Acrylic.
        UpdateBackdropState();
        RefreshRegions();
    }
    private void OnBackdropChanged(object? sender, EventArgs args) {
        if (_disposed) return;
        UpdateBackdropState();
        RefreshSystemWallpaper();
    }
    private void OnBackdropDiagnosticChanged(object? sender, EventArgs args) {
        if (!_disposed && sender is GlassWindowBackdrop backdrop)
            Logger.Info($"背景材质：{backdrop.Status}; {backdrop.DiagnosticMessage}");
    }
    private void UpdateBackdropState() {
        bool active = !_performance && _backdrop?.HasDesktopBackdrop == true;
        bool alphaFallback = !_performance && !IsWindows10 && _backdrop?.Status is GlassBackdropStatus.UnsupportedPlatform or
            GlassBackdropStatus.LayeredWindowUnsupported or GlassBackdropStatus.Recovering or GlassBackdropStatus.Failed;
        GlassMaterial.SetAlphaFallback(_root, alphaFallback);
        GlassMaterial.SetDesktopBackdropEnabled(_root, active);
        View.SetDesktopBackdropActive(active);
    }

    internal static bool ShouldUseSystemWallpaperFallback(bool isWindows10, GlassBackdropStatus status) => isWindows10 &&
        status is GlassBackdropStatus.UnsupportedPlatform or GlassBackdropStatus.LayeredWindowUnsupported or GlassBackdropStatus.Failed;

    private bool WantsSystemWallpaper => !_performance && _backdrop is { } backdrop && (ShouldUseSystemWallpaperFallback(IsWindows10, backdrop.Status) ||
        IsWindows10 && backdrop.Status == GlassBackdropStatus.Recovering && _systemWallpaperFrame is not null);

    private Rect SystemWallpaperViewport() => new(View.PointToScreen(new Point()), View.PointToScreen(new Point(View.ActualWidth, View.ActualHeight)));

    private void RefreshSystemWallpaper(bool force = false) {
        if (!WantsSystemWallpaper) {
            _systemWallpaper = null;
            _systemWallpaperPoll = default;
            ClearSystemWallpaper();
            return;
        }
        if (_systemWallpaperReadPending || !CanRenderWindow || _windowResizing || View.ActualWidth <= 0 || View.ActualHeight <= 0 ||
            PresentationSource.FromVisual(View) is null) return;
        if (!_systemWallpaperPoll.TryStart(SystemWallpaperViewport(), Environment.TickCount64, force)) return;
        nint handle = new WindowInteropHelper(_owner).Handle;
        if (GlassSystemWallpaper.GetMonitor(handle) is not { } monitor) { ClearSystemWallpaper(); return; }
        _systemWallpaperReadPending = true;
        _ = ReadSystemWallpaperAsync(_systemWallpaper ??= new(), handle, monitor);
    }

    private async Task ReadSystemWallpaperAsync(GlassSystemWallpaper reader, nint handle, GlassSystemWallpaper.Monitor monitor) {
        var result = await Task.Run(() => {
            var snapshot = GlassSystemWallpaper.Read(monitor);
            return (Snapshot: snapshot, Image: snapshot is { Path.Length: > 0 } value ? reader.GetImage(value) : null);
        }).ConfigureAwait(false);
        if (_owner.Dispatcher.HasShutdownStarted) return;
        await _owner.Dispatcher.InvokeAsync(() => {
            _systemWallpaperReadPending = false;
            if (_disposed || !ReferenceEquals(reader, _systemWallpaper) || !WantsSystemWallpaper || !CanRenderWindow || _windowResizing ||
                PresentationSource.FromVisual(View) is null || GlassSystemWallpaper.GetMonitor(handle) != monitor) return;
            if (result.Snapshot is not { } snapshot || result.Image is not { } image) {
                _systemWallpaper = null;
                ClearSystemWallpaper();
                return;
            }
            var viewport = SystemWallpaperViewport();
            if (viewport.IsEmpty || _systemWallpaperFrame == (snapshot, image, viewport)) return;
            if (GlassSystemWallpaper.Compose(snapshot, image, viewport) is not { } wallpaper) { ClearSystemWallpaper(); return; }
            if (_systemWallpaperFrame is null) Logger.Info("桌面磨砂不可用，已使用系统壁纸磨砂。");
            _systemWallpaperFrame = (snapshot, image, viewport);
            View.SetSystemWallpaperFallback(wallpaper);
            UpdateAmbientWallpaper();
        }, DispatcherPriority.Background);
    }

    private void ClearSystemWallpaper() {
        if (_systemWallpaperFrame is null) return;
        _systemWallpaperFrame = null;
        View.SetSystemWallpaperFallback(null);
        UpdateAmbientWallpaper();
    }

    private void UpdateAmbientWallpaper() {
        GlassMaterial.SetWallpaperSource(_root, View.ActiveWallpaperMaterial);
        GlassMaterial.SetWallpaperHost(_root, View.ActiveWallpaperHost);
    }

    private void UpdateVideoWallpaperActivity() {
        GlassVideoWallpaper.SetPaused(_closingVisuals || !CanRenderWindow || _owner.IsBackgroundSleeping);
    }
}
