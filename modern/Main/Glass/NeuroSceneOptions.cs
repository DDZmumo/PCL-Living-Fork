// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;

namespace PCL;

// A local preview build only. Never store the Workshop location in shared LF preferences.
internal static class NeuroSceneOptions
{
#if NEURO_SCENE
    internal static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "NeuroScene");
    internal static readonly string? Package = ReadPath("PCLLF_NEURO_PACKAGE", "scene-path.txt");
    internal static readonly string? MachinePackage = ReadPath("PCLLF_NEURO_MACHINE_PACKAGE", "scene-machine-love-path.txt");

    static string? ReadPath(string variable, string fileName)
    {
        try {
            string? path = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(path)) {
                // Only an explicitly configured product build uses this path by default.
                if (Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") is not ("1" or "2") &&
                    !string.Equals(System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name, "LivingPCL", StringComparison.Ordinal)) return null;
                string file = Path.Combine(Assets, fileName);
                if (File.Exists(file)) path = File.ReadAllText(file).Trim();
            }
            return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
                ? path : null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static bool Enabled => Package != null || MachinePackage != null;
#else
    internal static bool Enabled => false;
    internal static string? MachinePackage => null;
#endif
    // The scene that actually has a presentable frame. A pending choice
    // never changes the launch layout before its wallpaper is on screen.
    internal static int CurrentPreset { get; set; }
    internal static string WallpaperPhase { get; set; } = "Idle";
    internal static bool Switching => WallpaperPhase != "Idle";
    // Custom images and videos use an independent layout, without changing the last presented preset.
    internal static bool CardOnLeft { get; set; }
    internal static System.Windows.FrameworkElement? Workbench { get; set; }
    // Reserve the same overflow on each side without changing the native window size.
    internal static System.Windows.Thickness WorkbenchInset => Enabled ? new(160, 64, 160, 84) : default;
    internal static int ExtraWidth => (int)(WorkbenchInset.Left + WorkbenchInset.Right);
    internal static int ExtraHeight => (int)(WorkbenchInset.Top + WorkbenchInset.Bottom);
    internal static int VideoWidth { get; set; }
    internal static int VideoHeight { get; set; }
    internal static int Frames { get; set; }
    internal static double PointerX { get; set; } = .5;
    internal static double PointerY { get; set; } = .5;
    internal static string Error { get; set; } = "";
    internal static System.Windows.FrameworkElement? FloatingContent { get; set; }
    internal static System.Windows.Rect FloatingBounds { get; set; }
    internal static bool FloatingVisible { get; set; }
    internal static Action<double, double>? Pointer { get; set; }
    internal static void PushPointer(double x, double y) => Pointer?.Invoke(x, y);
}
