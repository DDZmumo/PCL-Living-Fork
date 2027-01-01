// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed class Wallpaper : Control
{
    private static readonly ConditionalWeakTable<Workbench, WallpaperScene> Scenes = new();
    private WallpaperScene? scene;
    public static readonly StyledProperty<string?> CustomPathProperty =
        AvaloniaProperty.Register<Wallpaper, string?>(nameof(CustomPath));
    public string? CustomPath { get => GetValue(CustomPathProperty); set => SetValue(CustomPathProperty, value); }
    public bool Night { get; set; }

    public Wallpaper() => DataContextChanged += (_, _) => Connect();

    internal static void Attach(MainWindow window, Workbench vm)
    {
        var surface = new WallpaperScene(window, vm);
        Scenes.Add(vm, surface);
        window.Closed += Closed;
        void Closed(object? sender, EventArgs args)
        {
            window.Closed -= Closed;
            Scenes.Remove(vm);
            surface.Dispose();
        }
        surface.Refresh();
    }

    internal static WallpaperScene? Scene(Workbench? model) =>
        model != null && Scenes.TryGetValue(model, out var result) ? result : null;

    internal static Task ValidateImageAsync(string path, CancellationToken token) => Task.Run(() =>
    {
        using var test = WallpaperBitmap.Decode(path, false, 1280, token, out _);
        token.ThrowIfCancellationRequested();
    }, token);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Connect();
    }

    private void Connect()
    {
        var current = Scene(TopLevel.GetTopLevel(this)?.DataContext as Workbench);
        if (scene == current) return;
        Disconnect();
        scene = current;
        if (scene == null) return;
        scene.Invalidated += InvalidateVisual;
        scene.SettingsChanged += ApplySettings;
        ApplySettings();
        InvalidateVisual();
    }

    private void ApplySettings()
    {
        if (scene == null) return;
        if (Night) Classes.Set("shown", scene.ShowNight);
        RenderOptions.SetBitmapInterpolationMode(this,
            scene.Mode == 0 ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.MediumQuality);
        int radius = scene.Blur;
        if (radius == 0) Effect = null;
        else if (Effect is BlurEffect blur) blur.Radius = radius;
        else Effect = new BlurEffect { Radius = radius };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Disconnect();
        base.OnDetachedFromVisualTree(e);
    }

    private void Disconnect()
    {
        if (scene != null)
        {
            scene.Invalidated -= InvalidateVisual;
            scene.SettingsChanged -= ApplySettings;
            scene = null;
        }
    }

    public override void Render(DrawingContext context)
    {
        using var clip = context.PushClip(new Rect(Bounds.Size));
        scene?.Draw(context, Night, false, new Rect(Bounds.Size));
    }
}

// Window-scoped resources shared by both theme layers and every glass panel.
// A source or quality change replaces the complete set atomically. Tint, size,
// opacity, placement and background blur edits never open or decode a file.
internal sealed class WallpaperScene : IDisposable
{
    private readonly MainWindow window;
    private readonly Workbench vm;
    private readonly MediaWallpaper playback;
    private readonly SemaphoreSlim decoder = new(1);
    private CancellationTokenSource? loading;
    private WallpaperBitmap? day, night;
    private IDisposable? retire;
    internal bool ShowNight => !custom && night != null && (vm.Dark || day == null);
    internal int ResidentWallpapers => (day == null ? 0 : 1) + (night == null ? 0 : 1);
    private WriteableBitmap? video, videoFrost;
    private (string? Path, int Mode)? requested;
    private bool custom, disposed, retired;
    private Color? appliedRail;
    private long nextVideoSample;
    private int videoSamples;
    private static readonly IBrush DayBase = Brush.Parse("#F1F3F6"), NightBase = Brush.Parse("#181818");
    private Color? panelTone;
    private double panelShare;
    internal event Action? Invalidated;
    internal event Action? SettingsChanged;
    internal event Action? PaletteChanged;
    internal WallpaperPalette Palette { get; private set; } = WallpaperPalette.Empty;
    internal int Mode => vm.Data.VisualMode;
    internal int Blur => Mode == 2 ? 0 : Math.Clamp(vm.Data.BackgroundBlur, 0, 40);
    private bool Custom => video != null || custom;
    internal bool HasVideo => video != null;
    internal Color ApplyPanelTint(Color color) => panelTone is { } tone
        ? WallpaperPalette.Mix(color, tone, panelShare) : color;
    internal IBrush Panel { get; private set; } = DayBase;
    internal IBrush SubtlePanel { get; private set; } = DayBase;
    internal IBrush Rail { get; private set; } = DayBase;
    internal IBrush Caption { get; private set; } = DayBase;
    internal IBrush Heading { get; private set; } = DayBase;
    internal IBrush Section { get; private set; } = DayBase;

    internal WallpaperScene(MainWindow window, Workbench vm)
    {
        this.window = window;
        this.vm = vm;
        vm.PropertyChanged += OnPropertyChanged;
        playback = new MediaWallpaper(window, vm, OnFrame);
    }

    internal void SetActivity(bool sleeping, bool hidden)
    {
        if (disposed) return;
        playback.SetSleeping(sleeping);
        if (retired && !hidden)
        {
            retired = false;
            Refresh(force: true);
        }
    }

    internal void ReleasePausedResources(bool hidden)
    {
        if (disposed) return;
        playback.ReleasePausedResources(hidden);
        if (!hidden) return;
        retired = true;
        loading?.Cancel();
        video = videoFrost = null;
        ReleaseImages();
        Invalidated?.Invoke();
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (retired || disposed) return;
        if (e.PropertyName == nameof(vm.BackgroundPath)) Refresh();
        else if (e.PropertyName == nameof(vm.Dark) && !custom && video == null && vm.BackgroundPath == null)
        {
            // Leave the displayed layer intact until the new one is decoded.
            // The selection can reverse before the first decode has finished.
            if (loading != null || (vm.Dark ? night : day) == null)
            {
                loading?.Cancel();
                _ = LoadAsync(null, WallpaperQuality.ForMode(Mode), transition: true);
            }
            else
            {
                SetPalette((vm.Dark ? night : day)!.Palette);
                RetireInactive();
            }
            ApplySettings();
        }
        else if (e.PropertyName is nameof(vm.Dark) or nameof(vm.PanelOpacity)) ApplySettings();
    }

    internal void Refresh(bool force = false)
    {
        if (disposed || retired) return;
        var key = (vm.BackgroundPath, Mode);
        if (!force && requested == key) { ApplySettings(); return; }
        loading?.Cancel();
        requested = key;
        video = videoFrost = null;
        videoSamples = 0;
        nextVideoSample = 0;
        // A playing video owns the only sharp/frost pair. Do not decode and
        // retain both theme wallpapers behind it for the entire session.
        if (playback.Refresh())
        {
            ReleaseImages();
            SetPalette(WallpaperPalette.Empty);
            ApplySettings();
            return;
        }
        ApplySettings();
        _ = LoadAsync(MediaWallpaper.IsVideo(vm.BackgroundPath) ? null : vm.BackgroundPath, WallpaperQuality.ForMode(Mode));
    }

    private void RetireInactive()
    {
        retire?.Dispose();
        if (day == null || night == null) return;
        // The 320 ms theme transition only needs both layers while blending.
        retire = DispatcherTimer.RunOnce(() =>
        {
            retire = null;
            if (disposed || custom || night == null || day == null) return;
            if (vm.Dark) { day.Dispose(); day = null; }
            else { night.Dispose(); night = null; }
            Invalidated?.Invoke();
        }, TimeSpan.FromMilliseconds(400));
    }

    private async Task LoadAsync(string? path, WallpaperQuality quality, bool transition = false)
    {
        using var request = new CancellationTokenSource();
        loading = request;
        var token = request.Token;
        bool dark = path == null && vm.Dark;
        WallpaperBitmap? next = null;
        try
        {
            await decoder.WaitAsync(token);
            try
            {
                next = await Task.Run(() => WallpaperBitmap.Load(path, dark, quality, token), token);
            }
            finally { decoder.Release(); }
            if (token.IsCancellationRequested || disposed) return;
            if (!transition || custom) ReleaseImages();
            if (dark) { night?.Dispose(); night = next; }
            else { day?.Dispose(); day = next; }
            next = null;
            custom = path != null;
            RetireInactive();
            if (video == null) SetPalette((dark ? night : day)!.Palette);
            ApplySettings();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            if (disposed) return;
            vm.Notify("无法加载背景图片 · " + error.Message);
            if (path != null) await LoadAsync(null, quality);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            next?.Dispose();
            if (loading == request) loading = null;
        }
    }

    private void OnFrame(WriteableBitmap? frame, WriteableBitmap? frost)
    {
        if (disposed || !MediaWallpaper.IsVideo(vm.BackgroundPath)) return;
        bool changed = (video == null) != (frame == null);
        video = frame;
        videoFrost = Mode == 2 ? null : frost;
        if (frame == null)
        {
            SetPalette(WallpaperPalette.Empty);
            _ = LoadAsync(null, WallpaperQuality.ForMode(Mode));
        }
        else if (videoSamples < 3 && Environment.TickCount64 >= nextVideoSample)
        {
            videoSamples++;
            nextVideoSample = Environment.TickCount64 + 1000;
            var palette = WallpaperPalette.Sample(frame);
            var seed = palette.Colors.FirstOrDefault();
            if (Math.Max(seed.R, Math.Max(seed.G, seed.B)) >= 24) videoSamples = 3;
            SetPalette(palette);
            changed = true;
        }
        if (changed) ApplySettings();
        else Invalidated?.Invoke();
    }

    private void SetPalette(WallpaperPalette palette)
    {
        Palette = palette;
        PaletteChanged?.Invoke();
    }

    internal void ApplySettings()
    {
        if (disposed) return;
        bool dark = vm.Dark;
        double density = Math.Clamp(vm.PanelOpacity, 0, 1);
        double share = Math.Clamp(vm.Data.SidebarStrength, 0, 100) / 100d;
        bool wallpaper = Custom || day != null || night != null;
        panelTone = wallpaper && share > 0 ? Palette.Tint(vm.Data.SidebarColor, dark) : null;
        panelShare = share * .34;
        Color Chrome(Color original) => panelTone is { } tone ? WallpaperPalette.Mix(original, tone, share) : original;
        var neutral = dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(248, 249, 251);
        var secondary = dark ? Color.FromRgb(32, 32, 32) : Colors.White;
        Color? rail = panelTone.HasValue ? Chrome(neutral) : null;
        // Updating a dynamic resource invalidates the whole shell. A blur or
        // opacity edit should touch only the wallpaper and the glass controls.
        if (appliedRail != rail)
        {
            appliedRail = rail;
            if (rail.HasValue)
            {
                window.Resources["Rail"] = new SolidColorBrush(rail.Value);
                window.Resources["WindowControlShade"] = new SolidColorBrush(Chrome(secondary));
            }
            else
            {
                window.Resources.Remove("Rail");
                window.Resources.Remove("WindowControlShade");
            }
        }
        // Match GlassPageResources and GlassLauncherView. The page brush has
        // its own alpha, then the surface applies the panel opacity multiplier.
        // A sharp wallpaper needs a stronger base, but never blur the text.
        bool plain = Mode == 2;
        double floor = plain || !wallpaper ? 0 : Palette.PanelFloor(dark, density);
        double body = plain ? dark ? .94 + .06 * density : .88 + .12 * density : density;
        var card = dark ? plain ? Color.FromRgb(31, 31, 34) : Color.FromRgb(60, 60, 60) : Color.FromRgb(250, 250, 251);
        double cardAlpha = plain ? dark ? 216 : 188 : 170;
        double sideAlpha = plain ? dark ? 240 + 15 * density : 220 + 28 * density : 224 * density;
        double sideTint = plain ? dark ? .88 : .81 : .72;
        Panel = new SolidColorBrush(ApplyPanelTint(card), Math.Max(floor, cardAlpha / 255 * body * body));
        SubtlePanel = new SolidColorBrush(ApplyPanelTint(secondary), Math.Max(floor, sideAlpha / 255 * sideTint * body));
        // The heading is a colourless frosted sample with only the neutral
        // contrast floor. Its performance fallback uses the secondary card.
        Heading = plain ? new SolidColorBrush(ApplyPanelTint(secondary), .85 * sideAlpha / 255)
            : new SolidColorBrush(secondary, Palette.PanelFloor(dark, density));
        // Section labels use the same pre-blurred, window-aligned scene and
        // adaptive card tint. Pure black used to obscure the sample on dark themes.
        Section = plain ? SubtlePanel : new SolidColorBrush(ApplyPanelTint(card),
            Math.Max(floor, (dark ? .57 : .67) * body * body));

        double low = Math.Max(0, 1 - density * 2);
        double minimum = dark ? .83 + .02 * density - .11 * low : .70 + .04 * density - .10 * low;
        double railTint = (dark ? 245 : 247) / 255d * density * (wallpaper ? 1 : .48);
        Rail = new SolidColorBrush(Chrome(neutral), plain ? 1 : Math.Max(minimum, railTint));
        Caption = new SolidColorBrush(Chrome(secondary), plain ? 1 : Math.Max(floor, sideAlpha / 255 * .66 * body));
        SettingsChanged?.Invoke();
        Invalidated?.Invoke();
    }

    internal void Draw(DrawingContext context, bool dark, bool frosted, Rect stage)
    {
        if (stage.Width <= 0 || stage.Height <= 0) return;
        // The shared custom image/video is hosted by the day layer in both
        // themes. Only built-in backgrounds take their theme from that layer.
        var fallback = (Custom ? vm.Dark : dark) ? NightBase : DayBase;
        context.FillRectangle(fallback, stage);
        var source = dark && !custom ? night ?? day : day;
        var image = video != null ? (frosted ? videoFrost : video) : (frosted ? source?.Frost : source?.Sharp);
        if (image == null) return;
        var size = video?.Size ?? source!.Size;
        var placement = WallpaperLayout.Place(stage.Width, stage.Height, size.Width, size.Height,
            vm.Data.BackgroundSuit, video != null);
        using var opacity = context.PushOpacity(Math.Clamp(vm.Data.BackgroundOpacity / 1000d, 0, 1));
        if (placement.Tiled)
        {
            var tiles = new ImageBrush(image)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                DestinationRect = new RelativeRect(0, 0, placement.Width, placement.Height, RelativeUnit.Absolute)
            };
            context.FillRectangle(tiles, stage);
        }
        else
        {
            context.DrawImage(image, new Rect(stage.X + placement.X, stage.Y + placement.Y, placement.Width, placement.Height));
        }
    }

    private void ReleaseImages()
    {
        retire?.Dispose();
        retire = null;
        day?.Dispose();
        night?.Dispose();
        day = night = null;
        custom = false;
    }

    public void Dispose()
    {
        disposed = true;
        vm.PropertyChanged -= OnPropertyChanged;
        loading?.Cancel();
        playback.Dispose();
        ReleaseImages();
        video = videoFrost = null;
        SettingsChanged = Invalidated = PaletteChanged = null;
    }
}
