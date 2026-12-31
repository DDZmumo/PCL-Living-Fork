// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
        window.Closed += (_, _) =>
        {
            Scenes.Remove(vm);
            surface.Dispose();
        };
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
    private WriteableBitmap? video, videoFrost;
    private (string? Path, int Mode)? requested;
    private bool custom, disposed;
    private Color? appliedRail;
    private long nextVideoSample;
    private int videoSamples;
    private static readonly IBrush DayBase = Brush.Parse("#F1F4F8"), NightBase = Brush.Parse("#1E2532");
    private static readonly IBrush NightTint = Brush.Parse("#70061530");
    internal event Action? Invalidated;
    internal event Action? SettingsChanged;
    internal event Action? PaletteChanged;
    internal WallpaperPalette Palette { get; private set; } = WallpaperPalette.Empty;
    internal int Mode => vm.Data.VisualMode;
    internal int Blur => Mode == 2 || !Custom ? 0 : Math.Clamp(vm.Data.BackgroundBlur, 0, 40);
    private bool Custom => video != null || custom;
    internal IBrush Panel { get; private set; } = DayBase;
    internal IBrush SubtlePanel { get; private set; } = DayBase;

    internal WallpaperScene(MainWindow window, Workbench vm)
    {
        this.window = window;
        this.vm = vm;
        vm.PropertyChanged += OnPropertyChanged;
        playback = new MediaWallpaper(window, vm, OnFrame);
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(vm.BackgroundPath)) Refresh();
        else if (e.PropertyName is nameof(vm.Dark) or nameof(vm.PanelOpacity)) ApplySettings();
    }

    internal void Refresh(bool force = false)
    {
        if (disposed) return;
        var key = (vm.BackgroundPath, Mode);
        if (!force && requested == key) { ApplySettings(); return; }
        bool profileChange = requested is { } previous && previous.Mode != Mode;
        loading?.Cancel();
        requested = key;
        video = videoFrost = null;
        videoSamples = 0;
        nextVideoSample = 0;
        ApplySettings();
        if (profileChange || force) playback.Refresh();
        // A stopped, unsupported or still loading video always has the day/night fallback.
        var path = MediaWallpaper.IsVideo(vm.BackgroundPath) ? null : vm.BackgroundPath;
        _ = LoadAsync(path, WallpaperQuality.ForMode(Mode));
    }

    private async Task LoadAsync(string? path, WallpaperQuality quality)
    {
        using var request = new CancellationTokenSource();
        loading = request;
        var token = request.Token;
        WallpaperBitmap? first = null, second = null;
        try
        {
            await decoder.WaitAsync(token);
            try
            {
                await Task.Run(() =>
                {
                    first = WallpaperBitmap.Load(path, false, quality, token);
                    if (path == null) second = WallpaperBitmap.Load(null, true, quality, token);
                }, token);
            }
            finally { decoder.Release(); }
            if (token.IsCancellationRequested || disposed) return;
            day?.Dispose();
            night?.Dispose();
            day = first;
            night = second;
            first = second = null;
            custom = path != null;
            if (video == null) SetPalette(custom ? day!.Palette : WallpaperPalette.Empty);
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
            first?.Dispose();
            second?.Dispose();
            if (loading == request) loading = null;
        }
    }

    private void OnFrame(WriteableBitmap? frame, WriteableBitmap? frost)
    {
        if (disposed || !MediaWallpaper.IsVideo(vm.BackgroundPath)) return;
        bool changed = (video == null) != (frame == null);
        video = frame;
        videoFrost = Mode == 2 ? null : frost;
        if (frame == null) SetPalette(WallpaperPalette.Empty);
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
        var seed = Custom ? Palette.Tint(vm.Data.SidebarColor, dark) : null;
        Color Tint(Color original, double weight) => seed is { } tone
            ? WallpaperPalette.Mix(original, tone, share * weight) : original;
        Color? rail = seed != null && share > 0 ? Tint(Color.Parse(dark ? "#FB152552" : "#F2D3E6FA"), 1) : null;
        // Updating a dynamic resource invalidates the whole shell. A blur or
        // opacity edit should touch only the wallpaper and the glass controls.
        if (appliedRail != rail)
        {
            appliedRail = rail;
            if (rail.HasValue)
            {
                window.Resources["Rail"] = new SolidColorBrush(rail.Value);
                window.Resources["WindowControlShade"] = new SolidColorBrush(Tint(Color.Parse(dark ? "#EF172444" : "#F2D3E6FA"), 1));
            }
            else
            {
                window.Resources.Remove("Rail");
                window.Resources.Remove("WindowControlShade");
            }
        }
        double floor = Custom ? Palette.PanelFloor(dark, density) : 0;
        IBrush Card(string hex, double adjustment) => new SolidColorBrush(Tint(Color.Parse(hex), .34),
            Mode == 2 ? 1 : Math.Max(floor, density + adjustment * density * (1 - density)));
        Panel = Card(dark ? "#34353A" : "#F7FAFF", dark ? .12 : .53);
        SubtlePanel = Card(dark ? "#1E2333" : "#F6FAFF", dark ? .19 : -.06);
        SettingsChanged?.Invoke();
        Invalidated?.Invoke();
    }

    internal void Draw(DrawingContext context, bool dark, bool frosted, Rect stage)
    {
        if (stage.Width <= 0 || stage.Height <= 0) return;
        var fallback = dark ? NightBase : DayBase;
        context.FillRectangle(fallback, stage);
        var source = dark && !custom ? night : day;
        var image = video != null ? (frosted ? videoFrost : video) : (frosted ? source?.Frost : source?.Sharp);
        if (image == null) return;
        var size = video?.Size ?? source!.Size;
        var placement = WallpaperLayout.Place(stage.Width, stage.Height, size.Width, size.Height,
            Custom ? vm.Data.BackgroundSuit : 2, video != null);
        using var opacity = context.PushOpacity(Custom ? Math.Clamp(vm.Data.BackgroundOpacity / 1000d, 0, 1) : 1);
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
        if (dark && Custom) context.FillRectangle(NightTint, stage);
    }

    public void Dispose()
    {
        disposed = true;
        vm.PropertyChanged -= OnPropertyChanged;
        loading?.Cancel();
        day?.Dispose();
        night?.Dispose();
        day = night = null;
        video = videoFrost = null;
        SettingsChanged = Invalidated = PaletteChanged = null;
    }
}
