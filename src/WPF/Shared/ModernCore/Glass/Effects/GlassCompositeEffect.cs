// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

// Inherit the request from the actual window. Never read or compile a user-supplied shader.
public static partial class UiEffects {
    internal static bool RenderFailure(Exception error) => error is NotSupportedException or OutOfMemoryException
        or System.Runtime.InteropServices.ExternalException or InvalidOperationException or ArgumentException;

    // Classic cards keep the foreground and themed shadow as separate siblings.
    // This layer has only the shared wallpaper slice and its opaque base.
    public static bool UpdateCardPlane(FrameworkElement plane, SolidColorBrush? fill, double opacity, CornerRadius corners) {
        if (plane.Effect is not (null or GlassCompositeEffect)) return false;
        try {
            if (fill is { IsFrozen: true } && Supports(plane, UiShader.Glass) && plane.IsLoaded && plane.IsVisible &&
                plane.ActualWidth >= 64 && plane.ActualHeight >= 48 && GlassCompositeEffect.Shader.Value != null) {
                var dpi = VisualTreeHelper.GetDpi(plane);
                if (dpi.DpiScaleX == dpi.DpiScaleY) {
                    var effect = plane.Effect as GlassCompositeEffect ?? new GlassCompositeEffect();
                    effect.SetGeometry(plane.RenderSize, dpi.DpiScaleX, corners, 0, 0);
                    effect.SetInk(GlassCompositeEffect.Premultiply(fill, opacity), null, GlassTone.Neutral);
                    if (plane.Effect != effect) plane.Effect = effect;
                    return true;
                }
            }
        } catch (Exception error) when (RenderFailure(error)) {
            UiEffectSession.Fail(plane, UiEffectFailure.Glass, error);
        }
        if (plane.Effect is GlassCompositeEffect) plane.Effect = null;
        return false;
    }

    // Scale and position stay on the actual visual for hit testing. Only the
    // transient depth filter and directional alpha mask move to the shader.
    public static void MotionOpacity(FrameworkElement target, double opacity, double sweep = 0) {
        double amount = Math.Clamp(opacity, 0, 1);
        if (amount is > 0 and < 1 && target.Effect is null or MotionFadeEffect &&
            target.IsVisible && Supports(target, UiShader.Motion) && MotionFadeEffect.Shader.Value != null) {
            try {
                var effect = target.Effect as MotionFadeEffect ?? new MotionFadeEffect();
                effect.Update(target, amount, sweep);
                if (!ReferenceEquals(target.Effect, effect)) target.Effect = effect;
                if (target.Opacity != amount) target.Opacity = amount;
                return;
            } catch (Exception error) when (RenderFailure(error)) {
                UiEffectSession.Fail(target, UiEffectFailure.Motion, error);
            }
        }
        EndMotion(target, amount);
    }

    public static void EndMotion(FrameworkElement target, double amount) {
        if (target.Effect is MotionFadeEffect) target.Effect = null;
        if (target.Opacity != amount) target.Opacity = amount;
    }

    public static bool BubbleMask(FrameworkElement target, double elapsed, double spread, double grow, bool closing, bool dark) {
        if (target.Effect is null or BubbleDissolveEffect && elapsed >= 0 && target.IsVisible &&
            target.ActualWidth > 0 && target.ActualHeight > 0 && Supports(target, UiShader.Bubbles) &&
            BubbleDissolveEffect.Shader.Value != null) {
            try {
                var effect = target.Effect as BubbleDissolveEffect ?? new BubbleDissolveEffect();
                effect.Update(target.RenderSize, elapsed, spread, grow, closing, dark);
                if (!ReferenceEquals(target.Effect, effect)) target.Effect = effect;
                return true;
            } catch (Exception error) when (RenderFailure(error)) {
                UiEffectSession.Fail(target, UiEffectFailure.Bubbles, error);
            }
        }
        ReleaseBubbleMask(target);
        return false;
    }

    public static void ReleaseBubbleMask(FrameworkElement target) {
        if (target.Effect is BubbleDissolveEffect) target.Effect = null;
    }

    public static bool UpdateTide(FrameworkElement target, double height, double level, double phase) {
        if (target.Effect is null or TideEffect && target.IsVisible && target.IsLoaded &&
            MotionPreferences.AllowsAnimation && Supports(target, UiShader.Tide) && TideEffect.Shader.Value != null) {
            try {
                var effect = target.Effect as TideEffect ?? new TideEffect();
                effect.Update(height, level, phase, VisualTreeHelper.GetDpi(target).DpiScaleY);
                if (!ReferenceEquals(target.Effect, effect)) target.Effect = effect;
                return true;
            } catch (Exception error) when (RenderFailure(error)) {
                UiEffectSession.Fail(target, UiEffectFailure.Tide, error);
            }
        }
        ReleaseTide(target);
        return false;
    }

    public static void ReleaseTide(FrameworkElement target) {
        if (target.Effect is TideEffect) target.Effect = null;
    }

    public static bool UpdateClassicWater(FrameworkElement target, Size size, double front, double back, double time, bool dark) {
        if (target.Effect is null or ClassicWaterEffect && target.IsVisible && target.IsLoaded &&
            size.Width > 0 && size.Height > 0 && MotionPreferences.AllowsAnimation &&
            Supports(target, UiShader.ClassicWater) && ClassicWaterEffect.Shader.Value != null) {
            try {
                var effect = target.Effect as ClassicWaterEffect ?? new ClassicWaterEffect();
                effect.Update(size, front, back, time, dark, VisualTreeHelper.GetDpi(target).DpiScaleY);
                if (!ReferenceEquals(target.Effect, effect)) target.Effect = effect;
                return true;
            } catch (Exception error) when (RenderFailure(error)) {
                UiEffectSession.Fail(target, UiEffectFailure.ClassicWater, error);
            }
        }
        ReleaseClassicWater(target);
        return false;
    }

    public static void ReleaseClassicWater(FrameworkElement target) {
        if (target.Effect is ClassicWaterEffect) target.Effect = null;
    }

    public static void RemoveGlow(FrameworkElement target) {
        if (target.Effect is not GlowEffect prior) return;
        prior.Detach();
        target.Effect = null;
    }

    public static bool UpdateGlow(FrameworkElement target, Color a, Color b, AnimationClock x1, AnimationClock y1,
        AnimationClock x2, AnimationClock y2) {
        GlowEffect? effect;
        try { effect = GlowEffect.Configure(target, a, b, x1, y1, x2, y2); }
        catch (Exception error) when (RenderFailure(error)) {
            UiEffectSession.Fail(target, UiEffectFailure.Glow, error);
            effect = null;
        }
        if (effect == null && target.Effect is GlowEffect old) old.Detach();
        if (effect != target.Effect) target.Effect = effect;
        return effect != null;
    }
    public static Visibility OptionVisibility => Available ? Visibility.Visible : Visibility.Collapsed;
    public static readonly DependencyProperty BackendProperty = DependencyProperty.RegisterAttached(
        "Backend", typeof(int), typeof(UiEffects), new FrameworkPropertyMetadata(0,
            FrameworkPropertyMetadataOptions.Inherits, PolicyChanged));
    internal static readonly DependencyProperty DisabledShadersProperty = DependencyProperty.RegisterAttached(
        "DisabledShaders", typeof(UiShader), typeof(UiEffects), new FrameworkPropertyMetadata(UiShader.None,
            FrameworkPropertyMetadataOptions.Inherits, PolicyChanged));

    public static void ObserveCardPolicy(Type cardType, PropertyChangedCallback changed) {
        if (!Available) return;
        BackendProperty.OverrideMetadata(cardType, new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.Inherits, changed));
        DisabledShadersProperty.OverrideMetadata(cardType,
            new FrameworkPropertyMetadata(UiShader.None, FrameworkPropertyMetadataOptions.Inherits, changed));
    }

    private static void PolicyChanged(DependencyObject element, DependencyPropertyChangedEventArgs args) {
        var changed = args.Property == DisabledShadersProperty ? (UiShader)args.OldValue ^ (UiShader)args.NewValue : UiShader.All;
        if (DevComposition.StaticRequested && (changed & UiShader.Blur) != 0 && element is GlassSurface backdrop)
            backdrop.InvalidateMaterial();
        else if ((changed & (UiShader.Glass | UiShader.Rail)) != 0 && element is GlassSurface surface)
            surface.InvalidateMaterialPaint(includeBackdrop: true);
        if ((changed & UiShader.Blur) != 0 && DevComposition.ModalRequested && element is FrameworkElement target &&
            target.GetValue(ModalBlurProperty) is BlurEffect original)
            UpdateModalBlur(target, original);
        else if ((changed & UiShader.Blur) != 0 && element is Image { Source: not null } snapshot &&
            snapshot.GetValue(SnapshotBlurProperty) is BlurEffect blur)
            UpdateSnapshot(snapshot, blur);
        else if (element is FrameworkElement { Effect: SpectrumBarsEffect effect } bands && !Supports(bands, effect.Kind)) {
            bands.Effect = null;
            bands.InvalidateVisual();
        }
    }

    internal static bool Supports(DependencyObject owner, UiShader shader) =>
        CanUseShader(owner) && ((UiShader)owner.GetValue(DisabledShadersProperty) & shader) == 0 && RequireShader(owner, shader);

    public static int GetBackend(DependencyObject element) => (int)element.GetValue(BackendProperty);
    public static void SetBackend(DependencyObject element, int value) => element.SetValue(BackendProperty, value is 1 or 2 ? value : 0);
    public static bool Available { get; } = typeof(UiEffects).Assembly.GetManifestResourceInfo("PCLLF.Shaders.GlassComposite.ps") != null;
    public static bool IsCpu(DependencyObject owner) => ForceCpu || GetBackend(owner) == 2;
    public static bool CanUseShader(DependencyObject owner) => Available && !ForceCpu && GetBackend(owner) == 1 &&
        !MotionPreferences.Suppressed && !SystemParameters.HighContrast && HardwareEligible;
    // Only the live background participates. Private reports and video use
    // their existing still/paired textures. Never apply an effect to the dialog.
    private static readonly DependencyProperty ModalBlurProperty = DependencyProperty.RegisterAttached(
        "ModalBlur", typeof(BlurEffect), typeof(UiEffects));
    private sealed record ModalPass(FrameworkElement Layer, SceneBlurEffect Shader);
    private static readonly DependencyProperty ModalPassProperty = DependencyProperty.RegisterAttached(
        "ModalPass", typeof(ModalPass), typeof(UiEffects));

    // Temporarily release the inner pass for an unfiltered crash-report snapshot too.
    public static void ReleaseModalPass(FrameworkElement target) {
        if (target.GetValue(ModalPassProperty) is not ModalPass pass) return;
        target.ClearValue(ModalPassProperty);
        if (ReferenceEquals(pass.Layer.Effect, pass.Shader)) pass.Layer.ClearValue(UIElement.EffectProperty);
    }

    public static void AttachModalBlur(FrameworkElement target, BlurEffect original) {
        if (!DevComposition.ModalRequested) { target.Effect = original; return; }
        target.SetValue(ModalBlurProperty, original);
        UpdateModalBlur(target, original);
    }

    public static void RefreshModalBlur(FrameworkElement target) {
        if (DevComposition.ModalRequested && target.GetValue(ModalBlurProperty) is BlurEffect original)
            UpdateModalBlur(target, original);
    }

    private static void UpdateModalBlur(FrameworkElement target, BlurEffect original) {
        SceneBlurEffect? shader = null;
        if (Supports(target, UiShader.Blur) && target.IsLoaded && target.IsVisible) {
            var size = target.RenderSize;
            var dpi = VisualTreeHelper.GetDpi(target);
            try {
                // BodyFrame and its content root are separate compositor layers. Use the
                // existing pair without reparenting the live UI or capturing the window.
                if (target is Border { Child: Grid layer } && layer is { IsLoaded: true, IsVisible: true } &&
                    layer.ActualWidth > 0 && layer.ActualHeight > 0 && size.Width > 0 && size.Height > 0) {
                    var first = target.GetValue(ModalPassProperty) as ModalPass;
                    if (first != null && (first.Layer != layer || first.Shader != layer.Effect)) {
                        ReleaseModalPass(target);
                        first = null;
                    }
                    if (first == null && layer.Effect == null && layer.ReadLocalValue(UIElement.EffectProperty) == DependencyProperty.UnsetValue) {
                        first = new ModalPass(layer, new SceneBlurEffect());
                        target.SetValue(ModalPassProperty, first);
                        layer.Effect = first.Shader;
                    }
                    if (first != null) {
                        first.Shader.SetAxis(layer.RenderSize, dpi, original.Radius, horizontal: true);
                        shader = target.Effect as SceneBlurEffect ?? new SceneBlurEffect();
                        shader.SetAxis(size, dpi, original.Radius, horizontal: false);
                    }
                } else {
                    ReleaseModalPass(target);
                    shader = SceneBlurEffect.ConfigurePlane(target.Effect, original.Radius,
                        size.Width, size.Height, size.Width * dpi.DpiScaleX, size.Height * dpi.DpiScaleY);
                }
            } catch (Exception error) when (RenderFailure(error)) {
                shader = null;
                UiEffectSession.Fail(target, UiEffectFailure.Frost, error);
            }
        }
        if (shader == null) ReleaseModalPass(target);
        Effect next = shader == null ? original : shader;
        if (target.Effect != next) target.Effect = next;
    }

    public static void DetachModalBlur(FrameworkElement target, Effect? previous) {
        ReleaseModalPass(target);
        if (DevComposition.ModalRequested) target.ClearValue(ModalBlurProperty);
        target.Effect = previous;
    }

    private static readonly DependencyProperty SnapshotBlurProperty = DependencyProperty.RegisterAttached(
        "SnapshotBlur", typeof(BlurEffect), typeof(UiEffects));

    public static void UpdateSnapshot(Image image, BlurEffect original) {
        if (image.Source == null) return;
        if (image.GetValue(SnapshotBlurProperty) != original) image.SetValue(SnapshotBlurProperty, original);
        bool cpu = IsCpu(image);
        SceneSnapshot.Update(image, cpu, 6);
        if (cpu) {
            if (image.Effect != null) image.Effect = null;
            return;
        }
        SceneBlurEffect? shader;
        try { shader = SceneBlurEffect.Configure(image, original.Radius); }
        catch (Exception error) when (RenderFailure(error)) {
            UiEffectSession.Fail(image, UiEffectFailure.Snapshot, error);
            shader = null;
        }
        Effect next = shader == null ? original : shader;
        if (!ReferenceEquals(image.Effect, next)) image.Effect = next;
    }

    public static void ReleaseSnapshot(Image image) {
        SceneSnapshot.Release(image);
        image.ClearValue(SnapshotBlurProperty);
        image.Source = null;
        image.Effect = null;
    }

    public static bool UpdateBars(FrameworkElement target, double[] levels, double presence, Color color, double height, double width) {
        SpectrumBarsEffect? shader;
        try { shader = SpectrumBarsEffect.Configure(target, levels, presence, color, height, width); }
        catch (Exception error) when (RenderFailure(error)) {
            UiEffectSession.Fail(target, UiEffectFailure.Bars, error);
            shader = null;
        }
        if (target.Effect != shader) target.Effect = shader;
        return shader != null;
    }

    public static bool UpdateLine(FrameworkElement target, Point[] points, double presence, Color color,
        double height, double amplitude) {
        SpectrumBarsEffect? shader;
        try { shader = SpectrumBarsEffect.ConfigureLine(target, points, presence, color, height, amplitude); }
        catch (Exception error) when (RenderFailure(error)) {
            UiEffectSession.Fail(target, UiEffectFailure.Line, error);
            shader = null;
        }
        if (target.Effect != shader) target.Effect = shader;
        return shader != null;
    }

    internal static PixelShader? Load(string name, string expected) {
        if (ForceCpu) return null;
        try {
            using var stream = typeof(UiEffects).Assembly.GetManifestResourceStream("PCLLF.Shaders." + name + ".ps");
            if (stream == null || stream.Length is <= 0 or > 65536 ||
                Convert.ToHexString(SHA256.HashData(stream)) != expected) return null;
            stream.Position = 0;
            var shader = new PixelShader();
            shader.SetStreamSource(stream);
            shader.Freeze();
            return shader;
        } catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or
            NotSupportedException or OutOfMemoryException or CryptographicException or System.Runtime.InteropServices.COMException) { return null; }
    }
}

// One full-size pass for the two wave fronts, the depth gradient and three ripples.
// Text, particles and input are siblings and are never sampled by the shader.
internal sealed class ClassicWaterEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("ClassicWater",
        "D81DCCB11DFAB0FF6FDF3DC0D511D59A892CC6B71505BCB1D6F756F507CF52DE"));
    private static readonly DependencyProperty Input = RegisterPixelShaderSamplerProperty("Input", typeof(ClassicWaterEffect), 0);
    private static DependencyProperty Constant(string name, int index) => DependencyProperty.Register(name, typeof(Point4D),
        typeof(ClassicWaterEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(index)));
    private static readonly DependencyProperty Axis = Constant("Axis", 0), Levels = Constant("Levels", 1),
        Drift = Constant("Drift", 2), Ink = Constant("Ink", 3), Phase = Constant("Phase", 4), Strength = Constant("Strength", 5);
    private (Size Size, double Dpi, bool Dark) _layout;

    internal ClassicWaterEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(Input);
        UpdateShaderValue(Axis);
        UpdateShaderValue(Levels);
        UpdateShaderValue(Drift);
        UpdateShaderValue(Ink);
        UpdateShaderValue(Phase);
        UpdateShaderValue(Strength);
    }

    internal void Update(Size size, double front, double back, double time, bool dark, double dpi) {
        double w = size.Width, h = size.Height, bubble = Math.Min(w, h) * .052;
        if (_layout != (size, dpi, dark)) {
            _layout = (size, dpi, dark);
            double unit = 1 / (Math.Sqrt(w*w + h*h) * bubble);
            SetValue(Axis, new Point4D(w*w*unit, h*h*unit, -w*h*unit, w*h*unit));
            SetValue(Ink, new Point4D(dark ? .12 : .085, dark ? .055 : .04, 0, .5 + .6*dpi));
        }
        double depth = front / bubble, speed = time * 2.4 / (2 * Math.PI);
        SetValue(Levels, new Point4D(depth, back / bubble, 1 / Math.Max(depth, .001), bubble*dpi));
        SetValue(Drift, new Point4D(13*time/(1.05*bubble), -9*time/(1.3*bubble), .26*time, .19*time));
        SetValue(Phase, new Point4D(.9*speed, -.6*speed + 1.9/(2*Math.PI), .45*speed + 3.8/(2*Math.PI), 0));
        double alpha = dark ? .16 : .12;
        double Ripple(double distance) => alpha * Math.Clamp((depth - distance - 1) * .5, 0, 1);
        SetValue(Strength, new Point4D(Ripple(1.9), .62*Ripple(3.9), .38*Ripple(6.8), 0));
    }
}

internal sealed class TideEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("Tide",
        "75D1A3F5B14750ECFBC4DC59DAD873F288CCBD62B3AAB092913E6AD27C1B0A5F"));
    private static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(TideEffect), 0);
    private static readonly DependencyProperty WaterProperty = DependencyProperty.Register("Water", typeof(Point4D),
        typeof(TideEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(0)));
    private static readonly DependencyProperty ScaleProperty = DependencyProperty.Register("Scale", typeof(double),
        typeof(TideEffect), new UIPropertyMetadata(1d, PixelShaderConstantCallback(1)));
    private double _scale = 1;

    internal TideEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(WaterProperty);
        UpdateShaderValue(ScaleProperty);
    }

    internal void Update(double height, double level, double phase, double scale) {
        // Reduce phase before converting to float to keep long downloads smooth.
        double turns = phase / (2 * Math.PI);
        SetValue(WaterProperty, new Point4D(height, level, turns % 1, turns * 1.7 % 1));
        if (_scale != scale) SetValue(ScaleProperty, _scale = scale);
    }
}

internal sealed class MotionFadeEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("MotionFade",
        "D246688529DF3381D7751E78053F9C905CE1E5BD99BAC0B855DD0EAD991B9F61"));
    private static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(MotionFadeEffect), 0);
    private static readonly DependencyProperty StateProperty = DependencyProperty.Register("State", typeof(Point4D),
        typeof(MotionFadeEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(0)));

    internal MotionFadeEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(StateProperty);
    }

    internal void Update(FrameworkElement layer, double opacity, double sweep) {
        var dpi = VisualTreeHelper.GetDpi(layer);
        SetValue(StateProperty, new Point4D(opacity, sweep, 1 / Math.Max(1, layer.ActualWidth * dpi.DpiScaleX),
            1 / Math.Max(1, layer.ActualHeight * dpi.DpiScaleY)));
    }
}

internal sealed class BubbleDissolveEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("BubbleDissolve",
        "3FCCB0B42A9E208368053874DA598AFB4399A06F6D27485DD6017F6970B15F05"));
    private static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(BubbleDissolveEffect), 0);
    private static readonly DependencyProperty GridProperty = DependencyProperty.Register("Grid", typeof(Point4D),
        typeof(BubbleDissolveEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(0)));
    private static readonly DependencyProperty WaveProperty = DependencyProperty.Register("Wave", typeof(Point4D),
        typeof(BubbleDissolveEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(1)));

    internal BubbleDissolveEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(GridProperty);
        UpdateShaderValue(WaveProperty);
    }

    internal void Update(Size size, double elapsed, double spread, double grow, bool closing, bool dark) {
        double pitch = Math.Max(size.Width, size.Height) / 6.5;
        double x = size.Width / pitch, y = size.Height / pitch;
        SetValue(GridProperty, new Point4D(x, y, pitch, 2 / Math.Sqrt(x*x + y*y)));
        SetValue(WaveProperty, new Point4D(elapsed / grow, (closing ? -spread : spread) / grow,
            closing ? spread / grow : 0, dark ? .96 : .08));
    }
}

internal sealed class GlowEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("AmbientGlow",
        "4AB9436885123E41F78F4A0A2A58A5AECA0AC4EDE6649EE23D0600A2B4394572"));
    private static readonly DependencyProperty Input = RegisterPixelShaderSamplerProperty("Input", typeof(GlowEffect), 0);
    private static DependencyProperty Constant(string name, int slot, object initial) => DependencyProperty.Register(name,
        initial.GetType(), typeof(GlowEffect), new UIPropertyMetadata(initial, PixelShaderConstantCallback(slot)));
    private static readonly DependencyProperty A = Constant("FirstColor", 0, new Point4D());
    private static readonly DependencyProperty B = Constant("SecondColor", 1, new Point4D());
    private static readonly DependencyProperty[] Offsets = [Constant("X1", 2, 0d), Constant("Y1", 3, 0d),
        Constant("X2", 4, 0d), Constant("Y2", 5, 0d)];
    public GlowEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(Input);
        UpdateShaderValue(A);
        UpdateShaderValue(B);
        foreach (var offset in Offsets) UpdateShaderValue(offset);
    }
    internal static GlowEffect? Configure(FrameworkElement element, Color a, Color b, AnimationClock x1,
        AnimationClock y1, AnimationClock x2, AnimationClock y2) {
        if (!UiEffects.Supports(element, UiShader.Glow) || !MotionPreferences.AllowsAnimation || Shader.Value == null) return null;
        if (element.Effect is not GlowEffect result) {
            result = new GlowEffect();
            result.ApplyAnimationClock(Offsets[0], x1);
            result.ApplyAnimationClock(Offsets[1], y1);
            result.ApplyAnimationClock(Offsets[2], x2);
            result.ApplyAnimationClock(Offsets[3], y2);
        }
        static Point4D ColorVector(Color c) {
            double a = c.A/255d;
            return new(c.R*a/255, c.G*a/255, c.B*a/255, a);
        }
        result.SetValue(A, ColorVector(a));
        result.SetValue(B, ColorVector(b));
        return result;
    }
    internal void Detach() {
        foreach (var offset in Offsets) ApplyAnimationClock(offset, null);
    }
}

// The rail and account card share a fixed-size paint plane. Resizing the
// reveal changes one constant and never rasterizes their interactive children.
internal sealed class RailRevealEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("RailReveal",
        "86ADE58DBCFACDF2F2F128C17CFCD9BF02B4A4FA78269DC758808361C81CB3C4"));
    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(RailRevealEffect), 0);
    private static DependencyProperty Constant(string name, int index) =>
        DependencyProperty.Register(name, typeof(Point4D), typeof(RailRevealEffect),
            new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(index)));
    private static readonly DependencyProperty BoundsProperty = Constant("Bounds", 0);
    private static readonly DependencyProperty ShapeProperty = Constant("Shape", 1);
    private static readonly DependencyProperty RimProperty = Constant("Rim", 2);

    public RailRevealEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(BoundsProperty);
        UpdateShaderValue(ShapeProperty);
        UpdateShaderValue(RimProperty);
    }

    internal void Resize(Size layout, Size visible, double scale) =>
        SetValue(BoundsProperty, new Point4D(layout.Width * scale, layout.Height * scale,
            visible.Width * scale, visible.Height * scale));

    internal void SetOutline(double radius, double stroke, SolidColorBrush? brush) {
        SetValue(ShapeProperty, new Point4D(radius, stroke, 0, 0));
        SetValue(RimProperty, GlassCompositeEffect.Premultiply(brush, 1));
    }

    internal static RailRevealEffect? Configure(GlassSurface owner, Size layout, Size visible, RailRevealEffect? previous) {
        if (!DevComposition.RailRequested || !UiEffects.Supports(owner, UiShader.Rail) ||
            !owner.IsLoaded || !owner.IsVisible || owner.PaintsWallpaper ||
            owner.HighlightOpacity != 0 || owner.Background is not SolidColorBrush ||
            owner.BorderBrush is not (null or SolidColorBrush) || visible.Width < 1 || visible.Height < 1 ||
            owner.CornerRadius != new CornerRadius(owner.CornerRadius.TopLeft) ||
            owner.BorderThickness != new Thickness(owner.BorderThickness.Left)) return null;
        var dpi = VisualTreeHelper.GetDpi(owner);
        if (dpi.DpiScaleX != dpi.DpiScaleY || Shader.Value == null) return null;
        var effect = previous ?? new RailRevealEffect();
        effect.Resize(layout, visible, dpi.DpiScaleX);
        effect.SetOutline(owner.CornerRadius.TopLeft * dpi.DpiScaleX,
            owner.BorderThickness.Left * dpi.DpiScaleX, owner.BorderBrush as SolidColorBrush);
        return effect;
    }
}

internal sealed class SceneBlurEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("SceneBlur",
        "85CEEB39B38011E6C728D950B60712BF391123013295820175F6E02151F975C8"));
    private static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(SceneBlurEffect), 0, SamplingMode.Bilinear);
    private static DependencyProperty Constant(string name, int index) => DependencyProperty.Register(name, typeof(Point4D),
        typeof(SceneBlurEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(index)));
    private static readonly DependencyProperty BoundsProperty = Constant("Bounds", 0);
    private static readonly DependencyProperty FirstProperty = Constant("FirstPair", 1);
    private static readonly DependencyProperty LastProperty = Constant("LastPair", 2);
    private static readonly DependencyProperty WeightsProperty = Constant("Weights", 3);
    public SceneBlurEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(BoundsProperty);
        UpdateShaderValue(FirstProperty);
        UpdateShaderValue(LastProperty);
        UpdateShaderValue(WeightsProperty);
    }
    internal void SetAxis(Size size, DpiScale dpi, double radius, bool horizontal) {
        // Adjacent Gaussian weights (sigma 3.4, support -8..8) are paired into
        // bilinear taps. Keep the kernel centred and normalized throughout the spring.
        // Pair adjacent texels in device space. A DIP step would skip whole columns
        // at high scaling and make small glyphs appear several times.
        double x = horizontal ? radius / (6 * size.Width * dpi.DpiScaleX) : 0;
        double y = horizontal ? 0 : radius / (6 * size.Height * dpi.DpiScaleY);
        SetValue(BoundsProperty, new Point4D(.5 / (size.Width * dpi.DpiScaleX), .5 / (size.Height * dpi.DpiScaleY), .11877384, 0));
        SetValue(FirstProperty, new Point4D(x * 1.467606, y * 1.467606, x * 3.424881, y * 3.424881));
        SetValue(LastProperty, new Point4D(x * 5.383249, y * 5.383249, x * 7.343263, y * 7.343263));
        SetValue(WeightsProperty, new Point4D(.21365020, .13992773, .06531338, .02172177));
    }
    internal static SceneBlurEffect? Configure(Image image, double radius) {
        if (!UiEffects.Supports(image, UiShader.Blur) || image.Source is not BitmapSource { IsFrozen: true } source ||
            source.Width < 1 || source.Height < 1 || Shader.Value == null) return null;
        return ConfigurePlane(image.Effect, radius, source.Width, source.Height, source.PixelWidth, source.PixelHeight);
    }
    internal static SceneBlurEffect? ConfigurePlane(Effect? previous, double radius, double width, double height,
        double pixelWidth, double pixelHeight) {
        if (Shader.Value == null || width <= 0 || height <= 0 || pixelWidth < 1 || pixelHeight < 1) return null;
        var effect = previous as SceneBlurEffect ?? new SceneBlurEffect();
        double spacing = Math.Sqrt(2) * radius / 3;
        double x = spacing / width, y = spacing / height;
        effect.SetValue(BoundsProperty, new Point4D(.5/pixelWidth, .5/pixelHeight, .25, 0));
        effect.SetValue(FirstProperty, new Point4D(x, 0, 0, y));
        effect.SetValue(LastProperty, new Point4D(x, y, x, -y));
        effect.SetValue(WeightsProperty, new Point4D(.125, .125, .0625, .0625));
        return effect;
    }
}

// The sampler consumes quantized data. Even while smoothing is still running, many frames
// (especially silence) have identical bytes. Compare against the last successful write, not
// the last attempt: a busy WPF texture must be retried next frame.
internal sealed class SpectrumTexture(int columns, int rows) {
    internal WriteableBitmap Image { get; } = new(columns, rows, 96, 96, PixelFormats.Bgr32, null);
    internal int[] Pixels { get; } = new int[columns * rows];
    private readonly int[] _committed = new int[columns * rows];
    private bool _hasFrame;

    internal bool Upload() {
        if (_hasFrame && Pixels.AsSpan().SequenceEqual(_committed)) return false;
        if (!Image.TryLock(new Duration(TimeSpan.Zero))) return false;
        try { Image.WritePixels(new Int32Rect(0, 0, columns, rows), Pixels, columns * 4, 0); }
        finally { Image.Unlock(); }
        Pixels.CopyTo(_committed, 0);
        _hasFrame = true;
        return true;
    }
}

internal sealed class SpectrumBarsEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("SpectrumBars",
        "F007C9F557BB2C9A038A324DB51BB25B938313AEDF1E1EB08D2BF56CE726B037"));
    internal static readonly Lazy<PixelShader?> LineShader = new(() => UiEffects.Load("SpectrumLine",
        "356A6DC7C06D090A13144C54B8965E1A1629CD02A69BFCEA3CE095FFDDB2EDC8"));
    private static readonly DependencyProperty Bands = RegisterPixelShaderSamplerProperty("Bands", typeof(SpectrumBarsEffect), 1,
        SamplingMode.NearestNeighbor);
    private static DependencyProperty Constant(string name, int slot) => DependencyProperty.Register(name, typeof(Point4D),
        typeof(SpectrumBarsEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(slot)));
    private static readonly DependencyProperty SizeData = Constant("SizeData", 0);
    private static readonly DependencyProperty Ink = Constant("Ink", 1);
    private static readonly DependencyProperty Mapping = Constant("Mapping", 2);
    private SpectrumTexture? _texture;
    internal UiShader Kind => LineShader.IsValueCreated && PixelShader == LineShader.Value ? UiShader.Line : UiShader.Bars;
    public SpectrumBarsEffect() : this(false) { }
    internal SpectrumBarsEffect(bool line) {
        PixelShader = line ? LineShader.Value : Shader.Value;
        UpdateShaderValue(Bands);
        UpdateShaderValue(SizeData);
        UpdateShaderValue(Ink);
        UpdateShaderValue(Mapping);
    }
    internal static SpectrumBarsEffect? Configure(FrameworkElement target, double[] levels, double presence, Color color,
        double height, double barWidth) {
        int count = levels.Length;
        double width = target.ActualWidth;
        if (!UiEffects.Supports(target, UiShader.Bars) || count is < 1 or > 200 || height <= barWidth ||
            width < barWidth || presence <= .001 || Shader.Value == null) return null;
        var effect = target.Effect is SpectrumBarsEffect current && current.PixelShader == Shader.Value
            ? current : new SpectrumBarsEffect();
        effect.SetBars(levels, presence, color, width, height, barWidth, VisualTreeHelper.GetDpi(target).DpiScaleX);
        return effect;
    }

    internal void SetBars(double[] levels, double presence, Color color, double width, double height, double barWidth, double dpi) {
        int count = levels.Length;
        var texture = EnsureBuffer(count, 1);
        for (int i = 0; i < count; i++) {
            double edge = Math.Min(i + 1, count - i) / Math.Min(5d, count / 2d);
            double level = levels[i] * presence * Math.Min(1, .55 + .45 * edge);
            texture.Pixels[i] = (int)Math.Round(255 * Math.Clamp(level, 0, 1)) << 16;
        }
        texture.Upload();
        double pitch = count == 1 ? width : (width - barWidth) / (count - 1);
        SetConstant(SizeData, new Point4D(width, height, pitch, barWidth/2));
        SetConstant(Ink, new Point4D(color.R/255d, color.G/255d, color.B/255d, presence));
        SetConstant(Mapping, new Point4D(count, 1d/count, (count == 1 ? width : barWidth)/2, dpi));
    }

    private SpectrumTexture EnsureBuffer(int columns, int rows) {
        if (_texture is { } current && current.Image.PixelWidth == columns && current.Image.PixelHeight == rows) return current;
        var next = new SpectrumTexture(columns, rows);
        SetValue(Bands, new ImageBrush(next.Image) { Stretch = Stretch.Fill });
        return _texture = next;
    }

    private void SetConstant(DependencyProperty property, Point4D value) {
        if ((Point4D)GetValue(property) != value) SetValue(property, value);
    }

    internal static SpectrumBarsEffect? ConfigureLine(FrameworkElement target, Point[] points, double presence, Color color,
        double height, double amplitude) {
        int n = points.Length - 1;
        double width = target.ActualWidth;
        if (!UiEffects.Supports(target, UiShader.Line) || n is < 1 or > 512 || width <= 0 || amplitude <= 2 ||
            presence <= .001 || LineShader.Value == null) return null;
        var effect = target.Effect is SpectrumBarsEffect current && current.PixelShader == LineShader.Value
            ? current : new SpectrumBarsEffect(true);
        effect.SetLine(points, presence, color, width, height, amplitude, VisualTreeHelper.GetDpi(target).DpiScaleY);
        return effect;
    }

    internal void SetLine(Point[] points, double presence, Color color, double width, double height, double amplitude, double dpi) {
        int n = points.Length - 1;
        var texture = EnsureBuffer(n, 3);
        // Compute cubic terms once per segment rather than once per pixel. 255*256 is
        // exactly representable by a normalized high byte and a low byte divided by 256.
        static int Pack(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 65280);
        double Y(int i) => (height - 2 - points[Math.Clamp(i, 0, n)].Y) / (amplitude - 2);
        for (int i = 0; i < n; i++) {
            double p0 = Y(i - 1), p1 = Y(i), p2 = Y(i + 1), p3 = Y(i + 2);
            double a = .5 * (p3 - p0) + 1.5 * (p1 - p2);
            double c = .5 * (p2 - p0);
            double b = p2 - p1 - c - a;
            int r = Pack(a / 4 + .5), g = Pack(b / 5 + .5), blue = Pack(c + .5);
            texture.Pixels[i] = ((r >> 8) << 16) | (g & 0xff00) | (blue >> 8);
            texture.Pixels[n + i] = ((r & 255) << 16) | ((g & 255) << 8) | (blue & 255);
            texture.Pixels[2 * n + i] = Pack(p1) << 8;
        }
        texture.Upload();
        double span = amplitude - 2;
        SetConstant(SizeData, new Point4D(width, 1 / amplitude, span * n / width, dpi));
        SetConstant(Ink, new Point4D(color.R / 255d, color.G / 255d, color.B / 255d, presence));
        SetConstant(Mapping, new Point4D(n, 1d / n, Math.Min(height, amplitude + 6), span));
    }
}

// Adjustment is expressed in display sRGB. The natural wallpaper appearance is the default;
// no independent video readback or per-frame tone sampling is necessary.
internal readonly record struct GlassTone(double Brightness, double Saturation, double Contrast) {
    internal static readonly GlassTone Neutral = new(0, 1, 1);
    internal Point4D Coefficients => new(Contrast * Saturation, Contrast * (1 - Saturation),
        Brightness + (1 - Contrast) * .5, 0);

    // Reference operation for CPU-generated samples and brushes. Alpha-zero pixels have no usable hue.
    internal Color Apply(Color input) {
        if (input.A == 0) return Color.FromArgb(0, 0, 0, 0);
        if (this == Neutral) return input;
        double gray = .2126 * input.R + .7152 * input.G + .0722 * input.B;
        double saturation = Saturation, contrast = Contrast, offset = Brightness * 255;
        byte Channel(double channel) => (byte)Math.Round(Math.Clamp(
            ((channel - gray) * saturation + gray - 127.5) * contrast + 127.5 + offset, 0, 255));
        return Color.FromArgb(input.A, Channel(input.R), Channel(input.G), Channel(input.B));
    }
}

// Applied only to the sampled wallpaper plane of a card. The text, children,
// input and focus visual stay on their original WPF layers.
internal sealed class GlassCompositeEffect : ShaderEffect {
    internal static readonly Lazy<PixelShader?> Shader = new(() => UiEffects.Load("GlassComposite",
        "F932B3846B5857802CA5FC509398F8E82977FA17196D96FCB7CB8B2A6A0D5AC2"));
    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(GlassCompositeEffect), 0);
    private static DependencyProperty Constant(string name, int index) =>
        DependencyProperty.Register(name, typeof(Point4D), typeof(GlassCompositeEffect),
            new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(index)));
    private static readonly DependencyProperty GeometryProperty = Constant("Geometry", 0);
    private static readonly DependencyProperty CornersProperty = Constant("Corners", 1);
    private static readonly DependencyProperty TintProperty = Constant("Tint", 2);
    private static readonly DependencyProperty RimProperty = Constant("Rim", 3);
    private static readonly DependencyProperty ToneProperty = DependencyProperty.Register("Tone", typeof(Point4D),
        typeof(GlassCompositeEffect), new UIPropertyMetadata(new Point4D(1, 0, 0, 0), PixelShaderConstantCallback(4)));

    public GlassCompositeEffect() {
        PixelShader = Shader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(GeometryProperty);
        UpdateShaderValue(CornersProperty);
        UpdateShaderValue(TintProperty);
        UpdateShaderValue(RimProperty);
        UpdateShaderValue(ToneProperty);
    }

    internal static Point4D Premultiply(SolidColorBrush? brush, double strength) {
        if (brush == null) return default;
        var color = brush.Color;
        double alpha = color.A / 255d * brush.Opacity * strength;
        return new(color.R / 255d * alpha, color.G / 255d * alpha, color.B / 255d * alpha, alpha);
    }

    internal static GlassCompositeEffect? Configure(GlassSurface owner, Size size, GlassCompositeEffect? effect,
        double minimumOpacity) {
        try { return ConfigureCore(owner, size, effect, minimumOpacity); }
        catch (Exception error) when (UiEffects.RenderFailure(error)) {
            UiEffectSession.Fail(owner, UiEffectFailure.Glass, error);
            return null;
        }
    }

    private static GlassCompositeEffect? ConfigureCore(GlassSurface owner, Size size, GlassCompositeEffect? effect,
        double minimumOpacity) {
        if (!UiEffects.Supports(owner, UiShader.Glass) || !owner.IsLoaded || !owner.IsVisible || !owner.PaintsWallpaper || !owner.CanUseTransparency ||
            owner.WallpaperSource == null || size.Width < 64 || size.Height < 48 ||
            owner.Background is not SolidColorBrush { IsFrozen: true } fill ||
            owner.BorderBrush is not (null or SolidColorBrush { IsFrozen: true })) return null;
        var stroke = owner.BorderThickness;
        var dpi = VisualTreeHelper.GetDpi(owner);
        if (stroke.Left != stroke.Top || stroke.Right != stroke.Top || stroke.Bottom != stroke.Top ||
            dpi.DpiScaleX != dpi.DpiScaleY) return null;
        var tint = Premultiply(fill, owner.TintOpacity * GlassMaterial.GetOpacityMultiplier(owner));
        if (tint.W < minimumOpacity) {
            // WPF lays (min - tint) / (1 - tint) of the neutral layer under the paint.
            // Fold the resulting premultiplied contribution into the constant, so that
            // protecting text does not disable the shader for an entire wallpaper page.
            if (GlassMaterial.GetFallbackBrush(owner) is not SolidColorBrush {
                    IsFrozen: true, Opacity: 1, Color.A: 255 } neutral) return null;
            var baseTone = Premultiply(neutral, minimumOpacity - tint.W);
            tint = new Point4D(tint.X + baseTone.X, tint.Y + baseTone.Y, tint.Z + baseTone.Z, minimumOpacity);
        }
        if (Shader.Value == null) return null;
        effect ??= new GlassCompositeEffect();
        effect.SetGeometry(size, dpi.DpiScaleX, owner.CornerRadius, stroke.Left, owner.HighlightOpacity);
        effect.SetInk(tint, owner.BorderBrush as SolidColorBrush, GlassTone.Neutral);
        return effect;
    }

    internal void SetGeometry(Size size, double scale, CornerRadius corner, double stroke, double highlight) {
        double Radius(double r) => Math.Min(r, Math.Min(size.Width, size.Height) / 2) * scale;
        SetConstant(GeometryProperty, new Point4D(size.Width * scale, size.Height * scale, stroke * scale, highlight));
        SetConstant(CornersProperty, new Point4D(Radius(corner.TopLeft), Radius(corner.TopRight), Radius(corner.BottomRight), Radius(corner.BottomLeft)));
    }

    internal void SetInk(Point4D tint, SolidColorBrush? edge, GlassTone tone) {
        SetConstant(TintProperty, tint);
        SetConstant(RimProperty, Premultiply(edge, 1));
        SetConstant(ToneProperty, tone.Coefficients);
    }

    private void SetConstant(DependencyProperty property, Point4D value) {
        if ((Point4D)GetValue(property) != value) SetValue(property, value);
    }
}
