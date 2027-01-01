// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

public sealed partial class WorkspaceData
{
    // Dimensions of the normal launcher window, excluding the left rail overhang.
    // These values are independent of the Minecraft window preferences.
    public int LauncherWidth { get; set; } = 1005;
    public int LauncherHeight { get; set; } = 634;
    // Stable WPF onboarding IDs. Never mix these with login or layout preferences.
    public int GuideStep { get; set; }
    public int GuideStop { get; set; }
    public bool GuideOnly { get; set; }
    public bool SkipWindowAnimations { get; set; }
    public int BackgroundSuit { get; set; }
    public int BackgroundOpacity { get; set; } = 748;
    public int BackgroundBlur { get; set; }
    public string SidebarColor { get; set; } = "wallpaper";
    public int SidebarStrength { get; set; } = 75;
    public List<string> SidebarCustomColors { get; set; } = [];
}

// The size used for placement is the original image size, even for a reduced
// copy. This keeps the crop, tile phase and alignment identical under glass.
public readonly record struct WallpaperLayout(double X, double Y, double Width, double Height, bool Tiled)
{
    public static WallpaperLayout Place(double width, double height, double sourceWidth, double sourceHeight,
        int fit, bool video = false)
    {
        if (width <= 0 || height <= 0 || sourceWidth <= 0 || sourceHeight <= 0 ||
            !double.IsFinite(width + height + sourceWidth + sourceHeight)) return default;
        if (fit == 3) return new(0, 0, width, height, false);
        if (video) fit = 2;
        if (fit is <= 0 or > 12)
            fit = sourceWidth < width / 2 && sourceHeight < height / 2 ? 4 : 2;
        if (fit == 4) return new(0, 0, sourceWidth, sourceHeight, true);
        double scale = fit == 1 ? 1 : Math.Max(width / sourceWidth, height / sourceHeight);
        double w = sourceWidth * scale, h = sourceHeight * scale;
        double x = fit switch { 5 or 7 or 9 => 0, 6 or 8 or 10 => width - w, _ => (width - w) / 2 };
        double y = fit switch { 5 or 6 or 11 => 0, 7 or 8 or 12 => height - h, _ => (height - h) / 2 };
        return new(x, y, w, h, false);
    }
}

public readonly record struct WallpaperQuality(int ImageEdge, int FrostEdge)
{
    public static WallpaperQuality ForMode(int mode) => mode switch
    {
        0 => new(1920, 1080),
        2 => new(1280, 0),
        _ => new(1920, 540)
    };

    public static double DecodeScale(int width, int height, int edge) =>
        Math.Min(1, Math.Min((double)edge / Math.Max(width, height),
            Math.Max(1, edge * 9 / 16) / (double)Math.Min(width, height)));
}
