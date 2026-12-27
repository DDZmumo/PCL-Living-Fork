// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Input;
using PCLLF.Wpf.Motion;
using PCLLF.Wpf.Glass;

namespace PCL;

// The main wallpaper composites the planes below the controls. A second view of
// the planes crosses the body rim and the rail, but never covers the controls inside.
internal sealed class FloatingScreens : IDisposable
{
    readonly Window owner;
    readonly Action presentResize;
    internal bool Visible => visible;
    readonly FrameworkElement railSurface;
    readonly (Border Visual, Rect Crop)[] embeddedTiles;
    readonly FrameworkElement viewport;
    readonly GlassLauncherView view;
    readonly SceneWallpaperFrames frames;
    readonly ImageDrawing[] inside;
    readonly ImageDrawing[]? ribbonFaces;
    readonly ImageDrawing[]? cardFaces;
    readonly double[]? entryDelay;
    int entranceId;
    double entranceStart;
    bool entering;
    readonly NeuroSceneHost host;
    readonly Grid railContent, controlsFrost;
    readonly Canvas controlsUnderlay = new() { IsHitTestVisible = false };
    readonly VisualBrush controlsBrush = new() {
        ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AutoLayoutContent = false
    };
    readonly Border controlsArt = new() { IsHitTestVisible = false };
    readonly DrawingBrush behind = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    readonly DrawingBrush railBackdrop = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    readonly Border railGlass = new() {
        IsHitTestVisible = false, Opacity = 0, Visibility = Visibility.Collapsed,
        Effect = new BlurEffect { Radius = 17, RenderingBias = RenderingBias.Performance }
    };
    readonly Border readingTint = new() { IsHitTestVisible = false };
    readonly Grid modalVeil = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed, ClipToBounds = true };
    // A blur expands the drawing bounds by its radius. A relative opacity
    // mask would stretch over those margins and spill outside every tile.
    readonly VisualBrush modalArt = new() {
        ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
        Stretch = Stretch.Fill, AutoLayoutContent = false
    };
    readonly Canvas tiles = new() { IsHitTestVisible = false };
    readonly Border front = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    bool railHovered, fading;
    int fadeGeneration;
    Rect artworkBounds;
    readonly Canvas canvas = new() { IsHitTestVisible = false, Focusable = false };
    readonly FloatingScreenLayer[] planes;
    readonly TranslateTransform[] shifts;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly double[] offsetsY;
    readonly double screensCenter;
    readonly ColumnDefinition railGap;
    double centerX;
    double scale, elapsed, pointerX, pointerY;
    Rect clipBounds = Rect.Empty;
    bool clipDirty = true;
    bool visible, resizing, moving, disposed;

    internal FloatingScreens(FormMain owner, FrameworkElement viewport, SceneWallpaperFrames frames, FloatingScreenLayer[] planes, Action presentResize, bool ribbons, bool enterCards)
    {
        this.owner = owner;
        this.presentResize = presentResize;
        host = (NeuroSceneHost)owner.Content;
        this.viewport = viewport;
        view = owner.GlassView;
        this.frames = frames;
        railGap = ((Grid)view.FindName("WorkspaceGrid")).ColumnDefinitions[1];
        inside = new ImageDrawing[planes.Length];
        if (ribbons) ribbonFaces = new ImageDrawing[planes.Length];
        else {
            entranceId = view.WallpaperEntranceId;
            entering = enterCards;
            entranceStart = double.NaN;
            cardFaces = new ImageDrawing[planes.Length];
            entryDelay = new double[planes.Length];
            int order = 0;
            // Depth is authored per plane. Reveal distant cards first, then
            // advance toward the camera, rather than in texture-file order.
            foreach (int index in Enumerable.Range(0, planes.Length)
                .Where(i => !planes[i].IsTwins).OrderBy(i => planes[i].Depth).ThenBy(i => planes[i].CenterY))
                entryDelay[index] = .041 * order++;
        }
        offsetsY = new double[planes.Length];
        this.planes = planes;
        shifts = new TranslateTransform[planes.Length];
        double left = double.PositiveInfinity, right = double.NegativeInfinity;
        for (int i = 0; i < planes.Length; i++) {
            var p = planes[i];
            if (!p.IsTwins) {
                left = Math.Min(left, p.AnchorLeft);
                right = Math.Max(right, p.AnchorRight);
            }
            inside[i] = frames.AddPlane(p.Image, new Rect((p.CenterX - p.Width / 2) / 1920,
                (p.CenterY - p.Height / 2) / 1080, p.Width / 1920, p.Height / 1080), p.IsTwins);
            ImageSource art = p.Image;
            if (!p.IsTwins) {
                // A constant transparent envelope keeps the sprite's layout
                // stable when the piece turns edge-on during its descent.
                var box = new Rect(0, 0, p.Width, p.Height);
                var face = (ribbonFaces ?? cardFaces!)[i] = new ImageDrawing(p.Image, box);
                art = new DrawingImage(new DrawingGroup { Children = {
                    new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(box)), face
                }});
            }
            var visual = new Image { Source = art, Stretch = Stretch.Fill,
                RenderTransform = shifts[i] = new TranslateTransform(), IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Linear);
            tiles.Children.Add(visual);
        }
        // In this scene the outermost strip reaches both texture edges.
        // Its centre differs from the camera centre; the characters stay camera-relative.
        screensCenter = (left + right) / 2;
        // These two little panels are part of the video, not the three movable
        // screen textures. Sample the original frame directly across the join.
        embeddedTiles = ribbons ? [] : [Tile(81, 762, 138, 74), Tile(1221, 412, 235, 158)];
        railSurface = (FrameworkElement)view.FindName("NavigationSurface");
        railSurface.MouseEnter += RailHover;
        railSurface.MouseLeave += RailHover;
        railContent = (Grid)view.FindName("NavigationRailContent");
        // Sample the tiles before the outer canvas clips the controls out.
        // The existing body slice paints over the inside portion, then one
        // Gaussian pass covers both sides of the rim beneath the buttons.
        controlsFrost = (Grid)view.FindName("WindowControlsBodyFrost");
        controlsBrush.Visual = tiles;
        controlsArt.Background = controlsBrush;
        controlsUnderlay.Children.Add(controlsArt);
        controlsFrost.Children.Insert(0, controlsUnderlay);
        canvas.Children.Add(tiles);
        canvas.Children.Add(front);
        AttachModalVeil((Border)view.FindName("ModalVideoFrost"), host.ModalScrim);
        // During a depth fade the main tile mask has a hole over the rail.
        // Tint both replacement copies inside their own fading / blurred parent,
        // so the tint shares the tile alpha, opacity and transforms exactly.
        front.Background = behind;
        front.Child = ReadingLayer(new Border(), behind);
        railGlass.Background = railBackdrop;
        railGlass.Child = ReadingLayer(new Border(), railBackdrop);
        Grid.SetRowSpan(railGlass, railContent.RowDefinitions.Count);
        Panel.SetZIndex(railGlass, -1);
        railContent.Children.Add(railGlass);
        canvas.Visibility = Visibility.Hidden;
        host.AddArtwork(canvas);
        Layout();
        view.RegionsChanged += RegionsChanged;
        viewport.SizeChanged += Resize;
        NeuroSceneOptions.FloatingContent = canvas;
    }

    // Use the modal's actual fade and warning tint. Only the artwork's own
    // alpha receives frost, leaving the transparent desktop and controls alone.
    void AttachModalVeil(Border frost, Border scrim)
    {
        modalArt.Visual = tiles;
        // Match the interior colour exactly where a tile crosses the window
        // edge. Reuse the existing artwork mask so the desktop stays clear.
        canvas.Children.Add(ReadingLayer(readingTint, modalArt));
        modalVeil.OpacityMask = modalArt;
        modalVeil.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(frost.Visibility)) { Source = frost });
        var blurred = new Border {
            Background = modalArt,
            Effect = new BlurEffect { Radius = 24, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
        };
        blurred.SetBinding(UIElement.OpacityProperty, new Binding(nameof(frost.Opacity)) { Source = frost });
        var tint = new Border { Background = scrim.Background };
        tint.SetBinding(UIElement.OpacityProperty, new Binding(nameof(scrim.Opacity)) { Source = scrim });
        modalVeil.Children.Add(blurred);
        modalVeil.Children.Add(tint);
        canvas.Children.Add(modalVeil);
    }

    Border ReadingLayer(Border layer, Brush mask)
    {
        layer.IsHitTestVisible = false;
        layer.OpacityMask = mask;
        var tint = view.NeuroPageTint;
        layer.SetBinding(Border.BackgroundProperty, new Binding(nameof(Border.Background)) { Source = tint });
        layer.SetBinding(UIElement.OpacityProperty, new Binding(nameof(UIElement.Opacity)) { Source = tint });
        layer.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(UIElement.Visibility)) { Source = tint });
        return layer;
    }

    (Border, Rect) Tile(double x, double y, double width, double height)
    {
        var crop = new Rect(x / 1600, y / 900, width / 1600, height / 900);
        var tile = new Border {
            Background = new ImageBrush(frames.BaseFrame) {
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Viewbox = crop, Stretch = Stretch.Fill
            },
            IsHitTestVisible = false
        };
        Panel.SetZIndex(tile, -1);
        tiles.Children.Add(tile);
        return (tile, crop);
    }

    void Resize(object sender, SizeChangedEventArgs args)
    {
        Layout();
        clipDirty = true;
        presentResize();
        if (visible && clipDirty) UpdateClip();
    }

    internal void SetResizing(bool value)
    {
        if (disposed || resizing == value) return;
        resizing = value;
        SetRailDepth();
    }

    internal void SetMoving(bool value)
    {
        if (disposed || moving == value) return;
        moving = value;
        SetRailDepth();
    }

    void RailHover(object sender, MouseEventArgs args)
    {
        railHovered = args.RoutedEvent == Mouse.MouseEnterEvent;
        SetRailDepth();
    }

    // Crossfade only the intersection with the rail. Keep a blurred copy under
    // the buttons while hovered. Rapid reversals start at the sampled opacity.
    void SetRailDepth(bool immediate = false)
    {
        bool under = visible && !moving && !resizing && railHovered;
        double target = under ? 0 : 1, from = front.Opacity;
        int current = ++fadeGeneration;
        front.BeginAnimation(UIElement.OpacityProperty, null);
        railGlass.BeginAnimation(UIElement.OpacityProperty, null);
        front.Opacity = target;
        railGlass.Opacity = (1 - target) * .42;
        fading = visible && !immediate && MotionPreferences.AllowsAnimation && Math.Abs(target - from) > .01;
        railGlass.Visibility = under || fading ? Visibility.Visible : Visibility.Collapsed;
        if (fading) {
            var duration = TimeSpan.FromMilliseconds(200);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var fade = new DoubleAnimation(from, target, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            fade.Completed += (_, _) => {
                if (disposed || current != fadeGeneration) return;
                fading = false;
                if (!under) railGlass.Visibility = Visibility.Collapsed;
                clipDirty = true;
                UpdateClip();
            };
            front.BeginAnimation(UIElement.OpacityProperty, fade);
            railGlass.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation((1 - from) * .42, (1 - target) * .42, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
        clipDirty = true;
        if (visible) UpdateClip();
    }

    void Layout()
    {
        // Fit to the same photo, but reserve the complete authored screen extent
        // plus room for all displacements. Don't inherit WallpaperViewport's ClipToBounds.
        double w = viewport.ActualWidth, h = viewport.ActualHeight;
        double videoScale = Math.Max(w / 1920, h / 1080);
        if (videoScale <= 0) videoScale = .6;
        // Align the floating screens with the midpoint from the collapsed rail's
        // left edge to the body's right edge. The rail opens into the margin,
        // so hovering or expanding it must not move the rest of the scene.
        double halfRail = (GlassLauncherView.RailCollapsedWidth + railGap.ActualWidth) / 2;
        var inset = NeuroSceneOptions.WorkbenchInset;
        double room = Math.Min(inset.Left, inset.Right) + halfRail - 4;
        const double halfStage = 1110; // includes wave travel and maximum parallax
        scale = ribbonFaces != null ? Math.Min(videoScale, 1) : Math.Min(videoScale, (w * .5 + room) / halfStage);
        centerX = screensCenter + halfRail / scale;
        frames.SetPlaneScale(scale / videoScale);
        // The canvas still follows the video centre, so include the extra distance on the left.
        tiles.Width = canvas.Width = 2 * Math.Ceiling(ribbonFaces != null
            ? w * .5 + 2 * halfRail + Math.Min(inset.Left, inset.Right) - 4
            : halfStage * scale + halfRail);
        tiles.Height = canvas.Height = 2 * Math.Ceiling(ribbonFaces != null ? h * .5 + 68 : 600 * scale);
        artworkBounds = Rect.Empty;
        readingTint.Width = modalVeil.Width = canvas.Width;
        readingTint.Height = modalVeil.Height = canvas.Height;
        modalArt.Viewport = modalArt.Viewbox = new Rect(0, 0, canvas.Width, canvas.Height);
        if (ribbonFaces != null) {
            for (int i = 0; i < planes.Length; i++) {
                var image = (Image)tiles.Children[i];
                image.Width = planes[i].Width * scale;
                image.Height = planes[i].Height * scale;
                Canvas.SetLeft(image, (canvas.Width - image.Width) / 2);
                Canvas.SetTop(image, (canvas.Height - image.Height) / 2);
            }
            ApplyRibbons(clock.Elapsed.TotalSeconds);
            return;
        }
        foreach (var (tile, crop) in embeddedTiles) {
            tile.Width = crop.Width * videoScale * 1920;
            tile.Height = crop.Height * videoScale * 1080;
            double x = (crop.Left - .5) * videoScale * 1920;
            double y = (crop.Top - .5) * videoScale * 1080;
            Canvas.SetLeft(tile, canvas.Width * .5 + x);
            Canvas.SetTop(tile, canvas.Height * .5 + y);
            // Tiles baked into the video follow its crop. Fade if they ever lose
            // contact with the picture, rather than leaving isolated fragments.
            double horizontal = Math.Min(x + tile.Width + w * .5, w * .5 - x);
            tile.Opacity = Math.Clamp(Math.Min(horizontal, h * .5 - y) / 18, 0, 1);
        }
        // The source has a flat cut at the top of the pink twin. Anchor it at
        // the upper rim while keeping Evil's entire silhouette on the right.
        double halfHeight = h / (2 * scale);
        double twinsOffsetY = Math.Max(0, 540 - halfHeight);
        // Preserve tile shapes in a short viewport. Move only their anchor
        // positions inward so the top row never drifts off into the desktop.
        double spread = Math.Min(1, halfHeight * 1.10 / 540);
        for (int i = 0; i < planes.Length; i++) {
            var p = planes[i];
            var child = (Image)tiles.Children[i];
            child.Width = p.Width * scale;
            child.Height = p.Height * scale;
            Canvas.SetLeft(child, canvas.Width / 2 + scale * RelativeX(p) - child.Width / 2);
            double limit = Math.Max(0, halfHeight - Math.Abs(p.ShiftY) - Math.Max(5, Math.Abs(p.Depth) * 30));
            double anchor = Math.Clamp((p.AnchorY - 540) * spread, -limit, limit);
            offsetsY[i] = p.IsTwins ? twinsOffsetY : anchor - (p.AnchorY - 540);
            double top = canvas.Height / 2 + scale * (p.CenterY - 540 + offsetsY[i]) - child.Height / 2;
            Canvas.SetTop(child, top);
            if (p.IsTwins) {
                // Only the left character's top is cut in the authored texture.
                double clipY = Math.Max(0, (canvas.Height - h) / 2 - top);
                child.Clip = new RectangleGeometry(new Rect(0, clipY, child.Width, Math.Max(0, child.Height - clipY)));
            }
        }
    }

    internal void SetVisible(bool show)
    {
        if (disposed) return;
        bool toggled = visible != show;
        if (toggled) {
            visible = show;
            if (!show) view.ResetNeuroParallax();
            frames.ShowPlanes(show);
            controlsUnderlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            canvas.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            clipDirty = true;
        }
        NeuroSceneOptions.FloatingVisible = show;
        if (toggled) SetRailDepth(immediate: true);
        if (show && clipDirty) UpdateClip();
    }

    internal void ResetPointer()
    {
        pointerX = pointerY = 0;
        view.ResetNeuroParallax();
    }

    internal Vector CameraOffset {
        get {
            double norm = Math.Max(1, Math.Max(Math.Abs(pointerX), Math.Abs(pointerY)) / 60);
            return new Vector(-.5 * pointerX / norm, -.5 * pointerY / norm);
        }
    }

    internal void Present(double x, double y, bool show, bool parallax)
    {
        double t = clock.Elapsed.TotalSeconds;
        double smooth = 1 - Math.Exp(-Math.Min(t - elapsed, .25) / .1);
        elapsed = t;
        SetVisible(show);
        if (parallax) {
            double camera = ribbonFaces != null ? MachineLoveAssets.CameraStrength : FloatingScreenAssets.CameraStrength;
            pointerX += ((x * 2 - 1) * 1920 * camera - pointerX) * smooth;
            pointerY += ((y * 2 - 1) * 1080 * camera - pointerY) * smooth;
            if (show) view.PresentNeuroParallax(pointerX / (1920 * camera),
                pointerY / (1080 * camera), smooth, resizing || moving);
        }
        // The authored shake, falling ribbons and entrances run on their own clock.
        if (show) ApplyPose(t);
    }

    // One origin for the outside tiles, the in-window drawing and the frost sampler.
    double RelativeX(FloatingScreenLayer layer) => layer.CenterX - (layer.IsTwins ? 960 : centerX);

    void ApplyPose(double t)
    {
        if (ribbonFaces != null) {
            ApplyRibbons(t);
            return;
        }
        if (entranceId != view.WallpaperEntranceId) {
            entranceId = view.WallpaperEntranceId;
            entranceStart = double.NaN;
            entering = true;
        }
        if (entering && double.IsNaN(entranceStart)) {
            // Leave the wallpaper a beat to appear before its windows.
            entranceStart = t + (NeuroSceneOptions.Switching ? .23 : .09);
        }
        if (entering && (!MotionPreferences.AllowsAnimation || t - entranceStart >= .55 + .041 * planes.Length))
            entering = false;
        var camera = CameraOffset;
        double toFrame = frames.BaseFrame.Width / 1920;
        for (int i = 0; i < planes.Length; i++) {
            var layer = planes[i];
            double wave = Math.Sin(t * layer.Speed);
            double dx = wave * layer.ShiftX + camera.X * layer.Depth;
            double dy = wave * layer.ShiftY + camera.Y * layer.Depth;
            double width = layer.Width, height = layer.Height;
            if (!layer.IsTwins) {
                if (entering) {
                    double u = Math.Clamp((t - entranceStart - entryDelay![i]) / .52, 0, 1);
                    // Perspective projection along Z. The near and far presenters
                    // share both projected dimensions and the vanishing point.
                    double z = (1 - u) * (1 - u) * (1 - u);
                    double projected = 1 / (1 + 3.2 * z);
                    double extent = projected * Math.Min(1, u * 5);
                    width *= extent;
                    height *= extent;
                    dx -= RelativeX(layer) * (1 - projected) * .32;
                    dy -= (layer.CenterY + offsetsY[i] - 540) * (1 - projected) * .32;
                }
                var face = new Rect((layer.Width - width) / 2, (layer.Height - height) / 2, width, height);
                if (cardFaces![i].Rect != face) cardFaces[i].Rect = face;
            }
            shifts[i].X = scale * dx;
            shifts[i].Y = scale * dy;
            inside[i].Rect = new Rect((960 + RelativeX(layer) + dx - width / 2) * toFrame,
                (layer.CenterY + offsetsY[i] + dy - height / 2) * toFrame, width * toFrame, height * toFrame);
        }
    }

    // Group pairs share a period but not a phase. Unlike a linear progression
    // of both speed and phase, they cannot all wrap at the same instant.
    void ApplyRibbons(double time)
    {
        ReadOnlySpan<double> lanes = [-.022, .26, .96, .41, .82, .05, .49, .98, .16, .77];
        ReadOnlySpan<double> phase = [.069, .193, .26, .345, .412, .502];
        ReadOnlySpan<double> periods = [14.3, 11.8, 17.1];
        double w = viewport.ActualWidth, h = viewport.ActualHeight;
        double rail = GlassLauncherView.RailCollapsedWidth + railGap.ActualWidth;
        double toFrame = frames.BaseFrame.Width / 1920;
        for (int i = 0; i < planes.Length; i++) {
            var p = planes[i];
            double t = time * p.Speed;
            int j = i - lanes.Length;
            double age, dx;
            if (j < 0) {
                int group = i % 3;
                age = (time / periods[group] + phase[group] + (i / 3) / (group == 0 ? 4d : 3d)) % 1;
                double wind = Math.Sin(t * 1.22 + i * 2.32);
                dx = w * (lanes[i] - .5) + scale * (wind * 37 + (.5 - age) * 68);
            } else {
                // Measure the left edge from the collapsed rail. As it opens the
                // existing hover fade moves the ribbons behind the controls.
                bool left = j % 2 == 0;
                int band = j / 2 % 3;
                age = (t / 13 + phase[j % 6] + (j >= 6 ? .5 : 0)) % 1;
                double angle = t * 1.24 + band * 1.19 + (left ? 0 : 2.2) + (j >= 6 ? Math.PI : 0);
                double outward = band switch {
                    0 => 69 + 24 * Math.Sin(angle),
                    1 => 39 - 52 * Math.Cos(3 * Math.Tau * age),
                    _ => -11 + 55 * Math.Sin(angle)
                };
                outward += 6 * Math.Cos(.47 * t + 2.25 * i);
                dx = left ? -w * .5 - rail - outward : w * .5 + outward;
            }
            dx -= scale * pointerX * p.Depth * .5;
            // Fade in by size over a fixed distance at each end. Attenuating
            // vertical travel with it keeps the whole sprite inside the gutter.
            double fall = (h + 96) * (age - .5);
            double size = Math.Clamp((h * .5 + 48 - Math.Abs(fall)) / 80, .001, 1);
            double dy = fall + size * scale * (Math.Cos(.84 * t + i) * 10 - pointerY * p.Depth * .5);
            double minTurn = j < 0 ? .15 : .38;
            double width = p.Width * size;
            double height = p.Height * size * (minTurn + (1 - minTurn) * Math.Abs(Math.Sin(1.83 * t + 2.2 * i)));
            shifts[i].X = dx;
            shifts[i].Y = dy;
            ribbonFaces![i].Rect = new Rect((p.Width - width) / 2, (p.Height - height) / 2, width, height);
            inside[i].Rect = new Rect((960 + dx / scale - width / 2) * toFrame,
                (540 + dy / scale - height / 2) * toFrame, width * toFrame, height * toFrame);
        }
    }

    void RegionsChanged(object? sender, EventArgs args)
    {
        clipDirty = true;
        if (visible) UpdateClip();
    }

    void AlignControlsFrost(Rect region, Vector bodyOffset)
    {
        // The first scene can arrive before the body slice has been arranged.
        // Use the same surface bounds and halo as UpdateWallpaperClip.
        const double pad = 36;
        double left = Math.Max(bodyOffset.X, -pad), top = bodyOffset.Y;
        region.Inflate(pad, pad);
        controlsBrush.Viewbox = region;
        controlsArt.Width = region.Width;
        controlsArt.Height = region.Height;
        Canvas.SetLeft(controlsArt, -pad - left);
        Canvas.SetTop(controlsArt, -pad - top);
    }

    void UpdateClip()
    {
        if (disposed || !visible || !owner.IsLoaded || !viewport.IsLoaded) return;
        Rect bounds = host.Place(canvas, viewport);
        NeuroSceneOptions.FloatingBounds = bounds;
        if (!clipDirty && bounds == clipBounds) return;
        var regions = view.GetWorkbenchRegions();
        if (regions.Count == 0) { canvas.Clip = Geometry.Empty; return; }
        var origin = view.TranslatePoint(new Point(), owner);
        // Winding, not even-odd: e.g. the window buttons overlap the main body.
        var occupied = new GeometryGroup { FillRule = FillRule.Nonzero };
        const int rail = 0, body = 1, controls = 2;
        var extent = new RectangleGeometry(new Rect(bounds.Size));
        tiles.Clip = null;
        front.Visibility = Visibility.Collapsed;
        for (int i = 0; i < regions.Count; i++) {
            var region = regions[i];
            if (region.Opacity <= 0 || region.Bounds.IsEmpty) continue;
            Rect rect = region.Bounds;
            rect.Offset(origin.X - bounds.X, origin.Y - bounds.Y);
            double radius = region.CornerRadius;
            if (i == rail) {
                var railShape = new RectangleGeometry(rect, radius, radius);
                if (railGlass.Visibility == Visibility.Visible) {
                    var cutout = new CombinedGeometry(GeometryCombineMode.Exclude, extent, railShape);
                    cutout.Freeze();
                    tiles.Clip = cutout;
                    if (fading) {
                        front.Width = rect.Width;
                        front.Height = rect.Height;
                        Canvas.SetLeft(front, rect.Left);
                        Canvas.SetTop(front, rect.Top);
                        front.Clip = new RectangleGeometry(new Rect(rect.Size), radius, radius);
                        front.Visibility = Visibility.Visible;
                    }
                    behind.Viewbox = rect;
                    // While expanding, the grid is laid out at its full width
                    // and only partly revealed. Sample the actual content bounds
                    // rather than stretching the visible fragment across it.
                    var backdrop = railContent.TransformToVisual(view).TransformBounds(new Rect(railContent.RenderSize));
                    backdrop.Offset(origin.X - bounds.X, origin.Y - bounds.Y);
                    railBackdrop.Viewbox = backdrop;
                    if (behind.Drawing == null || artworkBounds.Size != bounds.Size) {
                        var art = new DrawingGroup();
                        // Match the canvas's negative Z-order and edge fade for
                        // the embedded crops, then reuse each live sprite shift.
                        foreach (var (tile, _) in embeddedTiles) {
                            var box = new Rect(Canvas.GetLeft(tile), Canvas.GetTop(tile), tile.Width, tile.Height);
                            var crop = new DrawingGroup { Opacity = tile.Opacity };
                            crop.Children.Add(new GeometryDrawing(tile.Background, null, new RectangleGeometry(box)));
                            art.Children.Add(crop);
                        }
                        foreach (var child in tiles.Children) {
                            if (child is not Image image) continue;
                            var box = new Rect(Canvas.GetLeft(image), Canvas.GetTop(image), image.Width, image.Height);
                            var plane = new DrawingGroup { Transform = image.RenderTransform };
                            plane.Children.Add(new ImageDrawing(image.Source, box));
                            art.Children.Add(plane);
                        }
                        railBackdrop.Drawing = behind.Drawing = art;
                        artworkBounds = bounds;
                    }
                }
                continue;
            }
            if (i == controls)
                AlignControlsFrost(rect, regions[body].Bounds.TopLeft - region.Bounds.TopLeft);
            if (i == body) {
                // Cover the border and the antialiased edge, including fractional DPI.
                const double overlap = 2.5;
                if (rect.Width <= overlap * 2 || rect.Height <= overlap * 2) continue;
                rect.Inflate(-overlap, -overlap);
                radius = Math.Max(0, radius - overlap);
            }
            occupied.Children.Add(new RectangleGeometry(rect, radius, radius));
        }
        var clip = new CombinedGeometry(GeometryCombineMode.Exclude,
            extent, occupied);
        clip.Freeze();
        canvas.Clip = clip;
        clipDirty = false;
        clipBounds = bounds;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        view.ResetNeuroParallax();
        viewport.SizeChanged -= Resize;
        railSurface.MouseEnter -= RailHover;
        railSurface.MouseLeave -= RailHover;
        view.RegionsChanged -= RegionsChanged;
        NeuroSceneOptions.FloatingContent = null;
        NeuroSceneOptions.FloatingBounds = Rect.Empty;
        NeuroSceneOptions.FloatingVisible = false;
        modalArt.Visual = null;
        controlsBrush.Visual = null;
        controlsFrost.Children.Remove(controlsUnderlay);
        railContent.Children.Remove(railGlass);
        host.RemoveArtwork(canvas);
    }
}
