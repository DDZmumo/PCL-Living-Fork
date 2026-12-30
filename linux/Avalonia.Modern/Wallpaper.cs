using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace PCLLF.Modern;

// The sharp background and its frosted copies all render at the stage size.
// WPF UniformToFill uses the center of the source as the focal point.
public sealed class Wallpaper : Control
{
    private static readonly Bitmap DayImage = Load("DefaultBackground");
    private static readonly Bitmap NightImage = Load("DefaultBackgroundNight");

    public static readonly StyledProperty<string?> CustomPathProperty =
        AvaloniaProperty.Register<Wallpaper, string?>(nameof(CustomPath));
    public string? CustomPath { get => GetValue(CustomPathProperty); set => SetValue(CustomPathProperty, value); }
    static string? custom;
    static Bitmap? customImage;
    static Wallpaper() => AffectsRender<Wallpaper>(CustomPathProperty);
    public bool Night { get; set; }

    public Wallpaper() => RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);

    private static Bitmap Load(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://PCLLF.Avalonia.Modern/Assets/{name}.png"));
        return new Bitmap(stream);
    }

    public override void Render(DrawingContext context)
    {
        if (custom != CustomPath)
        {
            customImage?.Dispose();
            customImage = null;
            custom = CustomPath;
            if (custom != null)
                try { customImage = new Bitmap(custom); }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        }
        var image = customImage ?? (Night ? NightImage : DayImage);
        var scale = Math.Max(Bounds.Width / image.Size.Width, Bounds.Height / image.Size.Height);
        var size = image.Size * scale;
        double x = (Bounds.Width - size.Width) / 2;
        double y = (Bounds.Height - size.Height) / 2;
        using var clip = context.PushClip(new Rect(Bounds.Size));
        context.DrawImage(image, new Rect(new Point(x, y), size));
        if (customImage != null && Night) context.FillRectangle(new SolidColorBrush(Color.Parse("#70061530")), new Rect(Bounds.Size));
    }
}
