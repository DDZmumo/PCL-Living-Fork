// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassShellIntegration
{
    NeuroCompanions? _companions;
    bool _companionsUnavailable;

    void UpdateCompanions()
    {
        if (_disposed || !NeuroSceneOptions.Enabled || _companionsUnavailable) return;
        bool show = CanRenderWindow && !_closingVisuals && !_owner.IsBackgroundSleeping &&
            !SystemParameters.HighContrast && !View.HoldsBackdrop && (!View.IsSplashing || View.RevealingWorkspace) &&
            !View.IsAccountWorkspaceOpen && !OnboardingActive && _homePage is { ShowingAgent: false } &&
            _owner.PageCurrent.Page == FormMain.PageType.Launch && Settings.Get<bool>("UiNeuroCompanions");
        if (show && _companions == null) {
            if (!System.IO.Directory.Exists(System.IO.Path.Combine(NeuroSceneOptions.Assets, "Companions"))) {
                _companionsUnavailable = true;
                return;
            }
            _companions = new NeuroCompanions(View);
            _homePage!.ModeChanged += UpdateCompanions;
        }
        _companions?.Update(show, _lastActiveModal == null && !View.IsSplashing,
            !_performance && PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation, View.CompanionLaunchActive);
    }

    NeuroSceneHost? _sceneHost;
    NeuroScenePlayer? _scenePlayer;
    bool _sceneUnavailable, _sceneRetired, _nativeVideoFailed;
    int _failedPreset = -1;

    void NeuroPresetChanged(object value)
    {
        // A setting can be reset from a worker or several times in the same
        // dispatcher turn. Read the final stored value when we actually switch.
        if (_owner.Dispatcher.HasShutdownStarted) return;
        _owner.Dispatcher.InvokeAsync(() => {
            if (_disposed || _closingVisuals) return;
            if (_sceneUnavailable) _failedPreset = -1;
            _sceneUnavailable = false;
            RefreshWallpaper(force: true);
            RefreshPersonalization();
        });
    }

    void NeuroCardSideChanged(object value)
    {
        if (_owner.Dispatcher.HasShutdownStarted) return;
        _owner.Dispatcher.InvokeAsync(() => {
            if (_disposed || _closingVisuals) return;
            // A side change only affects the layout. Do not restart a playing video.
            if (!string.IsNullOrWhiteSpace(ReadSelectedWallpaper()))
                ApplySceneLayout(Settings.Get<int>(Settings.NeuroCardSideKey) == 1);
            RefreshPersonalization();
        });
    }

    void ApplySceneLayout(bool cardOnLeft)
    {
        if (NeuroSceneOptions.CardOnLeft == cardOnLeft) return;
        NeuroSceneOptions.CardOnLeft = cardOnLeft;
        View.RefreshNeuroLayout();
        if (_companions != null)
            _owner.Dispatcher.InvokeAsync(_companions.RefreshLane, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    bool SceneShouldPause => _closingVisuals || !CanRenderWindow || _owner.IsBackgroundSleeping || SystemParameters.HighContrast;

    // Retain the final sharp/frost pair during game sleep or prolonged minimization.
    // A brief minimize does not disrupt the decoder or playback position.
    internal void ReleasePausedScene()
    {
        if (_disposed || _closingVisuals || !_owner.IsBackgroundSleeping || _scenePlayer is not { IsPaused: true } player)
            return;
        _sceneRetired = true;
        _scenePlayer = null;
        player.Dispose();
    }

    bool RefreshSceneWallpaper(string path)
    {
        if (_sceneRetired && !SceneShouldPause) _sceneRetired = false;
        bool custom = !string.IsNullOrWhiteSpace(path);
        if (!NeuroSceneOptions.Enabled || _sceneUnavailable || custom) {
            _scenePlayer?.Dispose();
            _scenePlayer = null;
            if (NeuroSceneOptions.Enabled) ApplySceneLayout(custom && Settings.Get<int>(Settings.NeuroCardSideKey) == 1);
            return false;
        }
        // The ordinary wallpaper fallback clears an empty path. Keep the last
        // sharp/frosted pair until the replacement has a complete frame to show.
        bool retained = _wallpaperOptions == "WebWallGL" && _wallpaperSource != null;
        if (_sceneRetired) return retained;
        int requested = Settings.Get<int>(Settings.NeuroPresetKey) == 1 ? 1 : 0;
        int preset = requested == _failedPreset ? 1 - requested : requested;
        if (_scenePlayer != null && _scenePlayer.Preset != preset) {
            // Keep only the already presented bitmap pair until the first new
            // frame arrives. Two scene renderers must never own the window.
            _scenePlayer.Dispose();
            _scenePlayer = null;
        }
        var image = (Image)View.FindName("WallpaperImage");
        if (_scenePlayer == null) {
            // The retained sharp/frost pair stays valid while the single
            // renderer is replaced. Never run a custom video and WebGL together.
            if (GlassVideoWallpaper.Source != null) GlassVideoWallpaper.Stop();
            try {
                _scenePlayer = new NeuroScenePlayer(_owner, image, (FrameworkElement)View.FindName("WallpaperViewport"),
                    CanFloatScreens, SceneChanged, preset,
                    enterCards: !retained || NeuroSceneOptions.Switching || preset != NeuroSceneOptions.CurrentPreset,
                    allowNative: !_nativeVideoFailed, retireHidden: ReleasePausedScene);
                _scenePlayer.Start();
            } catch (Exception ex) {
                NeuroSceneOptions.Error = ex.Message;
                SceneChanged();
                return false;
            }
        }
        UpdateSceneActivity();
        if (_scenePlayer is not { HasPicture: true } scene) return retained;
        var frame = scene.Output;
        if (ReferenceEquals(frame.Source, _wallpaperSource)) return true;
        // A locked profile may still request a file that failed validation.
        // Keep the working fallback until the requested scene really loads.
        if (requested == scene.Preset) _failedPreset = -1;
        NeuroSceneOptions.CurrentPreset = scene.Preset;
        ApplySceneLayout(scene.Preset == 1);
        GlassVideoWallpaper.Stop();
        _wallpaperSource = frame.Source;
        _wallpaperImage = null;
        _wallpaperOptions = "WebWallGL";
        _wallpaperOpacity = 1000;
        _appliedWallpaperBlur = null;
        ApplyWallpaperOpacity(image);
        image.Effect = null;
        image.CacheMode = null;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;
        image.Stretch = System.Windows.Media.Stretch.UniformToFill;
        View.SetWallpaperDisplay(frame.Source, frame.FrostedSource, GlassSidebarPalette.Sample(frame.Source));
        _modalEffects?.SetVideoBackdrop(image, frame.FrostedSource);
        UpdateAmbientWallpaper();
        UpdateBackdropState();
        RefreshRegions();
        return true;
    }

    void SceneChanged()
    {
        if (_disposed) return;
        if (NeuroSceneOptions.Error.Length != 0) {
            if (_scenePlayer is { UsesNativeVideo: true } && !_nativeVideoFailed) {
                _nativeVideoFailed = true;
                MeloongCore.Logger.Warn("原生背景解码不可用，回退 WebWallGL：" + NeuroSceneOptions.Error, MeloongCore.LogBehavior.None);
                _scenePlayer.Dispose();
                _scenePlayer = null;
                RefreshWallpaper(true);
                return;
            }
            MeloongCore.Logger.Warn("无法加载 NeuroTheme 场景：" + NeuroSceneOptions.Error, MeloongCore.LogBehavior.None);
            int failed = _scenePlayer?.Preset ?? 0;
            _scenePlayer?.Dispose();
            _scenePlayer = null;
            string? other = failed == 1 ? NeuroSceneOptions.Package : NeuroSceneOptions.MachinePackage;
            if (_failedPreset < 0 && System.IO.File.Exists(other)) {
                _failedPreset = failed;
                if (Settings.Get<int>(Settings.NeuroPresetKey) == failed)
                    Settings.Set(Settings.NeuroPresetKey, 1 - failed);
                RefreshPersonalization();
                ModMain.Hint("所选壁纸不可用，已切换到另一个预设。", ModMain.HintType.Red);
            } else {
                _sceneUnavailable = true;
                ModMain.Hint("无法加载动态壁纸，请检查创意工坊文件。", ModMain.HintType.Red);
            }
        }
        RefreshWallpaper(true);
    }

    // Dialogs own input inside the body. The non-interactive artwork is
    // already clipped around that surface and can continue animating.
    bool CanFloatScreens() => NeuroSceneOptions.WallpaperPhase != "Loading" && !_disposed && !_closingVisuals && CanRenderWindow && !_owner.IsBackgroundSleeping &&
        !SystemParameters.HighContrast && !OnboardingActive && (!View.IsSplashing || View.RevealingWorkspace);

    void UpdateSceneActivity()
    {
        // UpdateGameActivity refreshes the shell after this call. Bypass the
        // normal one-second preference poll, re-reading any wallpaper change.
        if (_sceneRetired && !SceneShouldPause) _nextWallpaperRefresh = 0;
        _scenePlayer?.SetResizing(_windowResizing);
        _scenePlayer?.SetPaused(SceneShouldPause || (_performance && _scenePlayer.HasPicture));
        _scenePlayer?.UpdateScreens();
    }
}
