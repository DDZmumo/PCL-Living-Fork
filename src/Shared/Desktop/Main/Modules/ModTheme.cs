using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Presentation.Foundation;
using PCLLF.Wpf.Glass;
namespace PCL;
internal static class ModTheme {
    private static event Action DecorationChanged;
    internal static void RefreshDecorations() => DecorationChanged?.Invoke();

    // Both shells link this source. Subscribe only while attached and merge a
    // burst of setting changes into one callback on the owning dispatcher.
    internal static void WatchDecoration(FrameworkElement element, Action<bool> update) {
        Window window = null;
        bool attached = false;
        int pending = 0;
        void Refresh() => update(attached && element.IsVisible && window?.WindowState != WindowState.Minimized &&
            ModMain.FrmMain?.IsBackgroundSleeping != true && ModMain.FrmMain?.GlassView?.IsClosing != true &&
            ModAnimation.AniControlEnabled == 0 &&
            PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation);
        void Queue() {
            if (element.Dispatcher.HasShutdownStarted || System.Threading.Interlocked.Exchange(ref pending, 1) != 0) return;
            element.Dispatcher.InvokeAsync(() => {
                System.Threading.Interlocked.Exchange(ref pending, 0);
                if (attached) Refresh();
            });
        }
        void Speed(object _) => Queue();
        void Accessibility(object _, System.ComponentModel.PropertyChangedEventArgs args) {
            if (args.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast)) Queue();
        }
        void State(object _, EventArgs args) => Refresh();
        void Detach(object _, EventArgs args) {
            if (!attached) return;
            attached = false;
            DecorationChanged -= Queue;
            Settings.Entries["SystemDebugAnim"].OnChanged -= Speed;
            SystemParameters.StaticPropertyChanged -= Accessibility;
            if (window != null) { window.Closed -= Detach; window.StateChanged -= State; }
            window = null;
            update(false);
        }
        element.Loaded += (_, _) => {
            if (attached) return;
            attached = true;
            window = Window.GetWindow(element);
            if (window != null) { window.Closed += Detach; window.StateChanged += State; }
            DecorationChanged += Queue;
            Settings.Entries["SystemDebugAnim"].OnChanged += Speed;
            SystemParameters.StaticPropertyChanged += Accessibility;
            Refresh();
        };
        element.Unloaded += Detach;
        element.IsVisibleChanged += (_, _) => { if (attached) Refresh(); };
    }
    // Never leave a Forever animation on a collapsed page or after the window
    // is closed. Retarget only when the effective activity actually changes.
    internal static void WatchPulse(FrameworkElement target, double low, double seconds, bool ease = true) {
        bool running = false;
        WatchDecoration(target, active => {
            if (running == active) return;
            running = active;
            if (!active) {
                target.BeginAnimation(UIElement.OpacityProperty, null);
                return;
            }
            var animation = new System.Windows.Media.Animation.DoubleAnimation(1, low, TimeSpan.FromSeconds(seconds)) {
                AutoReverse = true,
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
            };
            if (ease) animation.EasingFunction = new System.Windows.Media.Animation.SineEase {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut
            };
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(animation, 20);
            target.BeginAnimation(UIElement.OpacityProperty, animation);
        });
    }

    internal static void BindEffectPolicy(Window window, Action changed = null) {
        if (!UiEffects.Available) return;
        var entry = Settings.Entries["UiEffectsBackend"];
        bool closed = false;
        var session = new UiEffectSession(window, () => {
            RefreshDecorations();
            if (window is FormMain) GlassVideoWallpaper.RefreshEffectPolicy();
            changed?.Invoke();
        }, message => MeloongCore.Logger.Warn(message, MeloongCore.LogBehavior.None));
        void Apply(object value) => session.Request(value is int mode ? mode : 0);
        void OnLoaded(object sender, RoutedEventArgs args) {
            if (closed) return;
            window.Loaded -= OnLoaded;
            entry.OnChanged += Apply;
            Apply(Settings.Get<int>("UiEffectsBackend"));
        }
        if (window.IsLoaded) OnLoaded(window, null);
        else window.Loaded += OnLoaded;
        window.Closed += (_, _) => {
            closed = true;
            window.Loaded -= OnLoaded;
            entry.OnChanged -= Apply;
        };
    }
    private static readonly DependencyProperty BuiltInBackgroundProperty = LegacyThemePalette.BuiltInBackgroundProperty.AddOwner(typeof(ModTheme));
    private static readonly DependencyProperty BackgroundAssetProperty = LegacyThemePalette.BackgroundAssetProperty.AddOwner(typeof(ModTheme));
    internal static bool IsDarkTheme => LegacyThemePalette.IsDarkTheme;
    internal static string DefaultBackgroundResource() => LegacyThemePalette.DefaultBackgroundResource();
    internal static void UseDefaultBackground(Panel target) => ModSecret.PaletteService.UseDefaultBackground(target);
    internal static void MarkCustomBackground(Panel target) => LegacyThemePalette.MarkCustomBackground(target);
    internal static void RefreshDefaultBackground(Panel target) => ModSecret.PaletteService.RefreshDefaultBackground(target);
    internal static double BackgroundThemeOpacityFactor(UIElement target) => LegacyThemePalette.BackgroundThemeOpacityFactor(target);
    internal static SolidColorBrush ThemeBrush(string key) => LegacyThemePalette.Brush(key);
    internal static ModBase.MyColor ThemeColor(string key) => new(LegacyThemePalette.Brush(key));
    internal static void RefreshPanelOpacity() => ModSecret.PaletteService.RefreshPanelOpacity();
    internal static void PrepareThemeTones(bool value) => ModSecret.PaletteService.PrepareThemeTones(value);
    internal static void ApplyThemePalette() => ModSecret.PaletteService.ApplyThemePalette();
    internal static void WatchTheme(FrameworkElement element, Action refresh) => LegacyThemePalette.Watch(element, refresh);
    internal static void NotifyThemeChanged() => ModSecret.PaletteService.NotifyThemeChanged();
}
