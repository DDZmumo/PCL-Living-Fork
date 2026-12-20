// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PCLLF.Wpf.Glass;

/// <summary>A shared compositor brush over the same live VideoDrawing as the wallpaper.</summary>
public sealed class LiveVideoFrost : IDisposable {
    private readonly VideoDrawing _video;
    private readonly DrawingVisual _plane = new();
    private readonly BlurEffect _blur = new() { RenderingBias = RenderingBias.Performance };
    private readonly ImageBrush _tiles;
    private readonly VisualBrush _sample;
    private readonly GeometryDrawing _material;
    private (Size Video, Size Plane, double Radius, bool Shader, bool Cpu) _layout;
    private VideoWallpaperSampler? _cpu;
    private Image? _host;
    private bool _paused;
    private bool _disposed;
    private SolidColorBrush? _base;

    public void Attach(Image? host) {
        if (_disposed || ReferenceEquals(host, _host)) return;
        _host = host;
        ResetSampler();
        if (_layout.Cpu) SampleOnCpu();
    }

    public void Pause(bool paused) {
        _paused = paused;
        _cpu?.SetPaused(paused);
    }

    private void SampleOnCpu() {
        var color = _host == null ? Color.FromRgb(36, 36, 36) : GlassMaterial.GetFallbackColor(_host);
        if (_base == null || _base.Color != color) {
            _base = new SolidColorBrush(color);
            _base.Freeze();
        }
        _material.Brush = _base;
        if (_host == null || !ReferenceEquals(_host.Source, _tiles.ImageSource)) return;
        _cpu = new VideoWallpaperSampler(_host.Dispatcher, frame => {
            if (!_disposed && frame != null && _layout.Cpu)
                _material.Brush = new ImageBrush(frame) { Stretch = Stretch.Fill };
        }, 15);
        _cpu.SetHost(_host);
        _cpu.SetPaused(_paused);
    }

    private void ResetSampler() {
        _cpu?.Dispose();
        _cpu = null;
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        ResetSampler();
        _host = null;
        _material.Brush = null;
        _plane.Effect = null;
        _tiles.ImageSource = null;
    }
    public DrawingImage Source { get; }

    public LiveVideoFrost(DrawingImage source) {
        _video = (VideoDrawing)source.Drawing;
        _tiles = new ImageBrush(source) { ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.FlipXY, Stretch = Stretch.Fill };
        _plane.Effect = _blur;
        var root = new ContainerVisual();
        root.Children.Add(_plane);
        _sample = new VisualBrush(root) { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        _material = new GeometryDrawing { Brush = _sample };
        Source = new DrawingImage(_material);
        WallpaperBlurCache.RegisterVideoFrame(Source);
        SetViewport(_video.Rect.Width, _video.Rect.Height, false, 0);
    }

    public void SetViewport(double width, double height, bool stretch, double extraBlur, DependencyObject? owner = null) {
        if (_disposed) return;
        Size video = _video.Rect.Size;
        if (video.Width <= 0 || video.Height <= 0 || width <= 0 || height <= 0) return;
        double cover = Math.Max(width / video.Width, height / video.Height);
        double displayWidth = stretch ? width : cover * video.Width;
        double displayHeight = stretch ? height : cover * video.Height;
        double scale = Math.Min(1, Math.Min(320 / displayWidth, 240 / displayHeight));
        var plane = new Size(displayWidth * scale, displayHeight * scale);
        double radius = Math.Sqrt(24 * 24 + extraBlur * extraBlur) * scale;
        // This path only serves MediaPlayer. Never upload the decoded full-size
        // frame again or perform a second blur on the paired playback path.
        bool shader = owner != null && UiEffects.Supports(owner, UiShader.Blur) && radius <= 8;
        bool cpu = UiEffects.ForceCpu || (owner != null && UiEffects.IsCpu(owner));
        if (_layout == (video, plane, radius, shader, cpu)) return;
        _layout = (video, plane, radius, shader, cpu);
        _material.Geometry = new RectangleGeometry(new Rect(new Point(), video));
        if (cpu) {
            _plane.Effect = null;
            // A resize changes only the coordinates. The sampler reads the host's latest
            // size and radius at capture time, so keep the last valid frame attached.
            if (_cpu == null) SampleOnCpu();
            return;
        }
        ResetSampler();
        _material.Brush = _sample;
        Rect viewbox = new(new Point(), plane);
        _tiles.Viewport = _sample.Viewbox = viewbox;
        _blur.Radius = radius;
        viewbox.Inflate(Math.Ceiling(radius) + 1, Math.Ceiling(radius) + 1);
        Effect? custom = null;
        try {
            if (shader) custom = SceneBlurEffect.ConfigurePlane(_plane.Effect, radius,
                viewbox.Width, viewbox.Height, viewbox.Width, viewbox.Height);
        } catch (Exception error) when (UiEffects.RenderFailure(error)) {
            UiEffectSession.Fail(owner, UiEffectFailure.Frost, error);
        }
        if (_plane.Effect != (custom ?? _blur)) _plane.Effect = custom ?? _blur;
        using DrawingContext drawing = _plane.RenderOpen();
        drawing.DrawRectangle(_tiles, null, viewbox);
    }
}
