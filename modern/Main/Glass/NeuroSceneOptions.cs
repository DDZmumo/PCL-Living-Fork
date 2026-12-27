// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;

namespace PCL;

// Full builds resolve their assets from the executable. Development builds
// can still use files alongside it, without settings shared with ordinary LF.
internal static class NeuroSceneOptions
{
#if NEURO_SCENE
    internal static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "NeuroScene");
    internal static readonly string? Package = ReadPath("3853784226", "PCLLF_NEURO_PACKAGE", "scene-path.txt");
    internal static readonly string? MachinePackage = ReadPath("3523482736", "PCLLF_NEURO_MACHINE_PACKAGE", "scene-machine-love-path.txt");

    static string? ReadPath(string id, string variable, string fileName)
    {
        try {
            var local = Path.Combine(Assets, "Presets", id, "scene.pkg");
#if NEURO_PACKED
            // Never consult machine-specific paths when the pack is present.
            if (Embedded(local)) return local;
#endif
            string? path = Environment.GetEnvironmentVariable(variable);
            if (IsLocalFile(path)) return path;
            if (Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") is not ("1" or "2") &&
                !string.Equals(System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name, "LivingPCL", StringComparison.Ordinal)) return null;
            if (File.Exists(local)) return local;
            string file = Path.Combine(Assets, fileName);
            path = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            return IsLocalFile(path) ? path : null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        static bool IsLocalFile(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
            !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal) && File.Exists(path);
    }

    internal static bool Embedded(string path)
    {
#if NEURO_PACKED
        return PCLLF.NeuroAssets.SceneAssets.Contains(Path.GetRelativePath(Assets, path));
#else
        return false;
#endif
    }

    internal static bool Exists(string? path) => path != null && (Embedded(path) || File.Exists(path));
    internal static bool HasCompanions => Exists(Path.Combine(Assets, "Companions", "neuron", "shime1.png")) &&
        Exists(Path.Combine(Assets, "Companions", "eviling", "shime1.png"));

    internal static Stream OpenRead(string path)
    {
#if NEURO_PACKED
        if (PCLLF.NeuroAssets.SceneAssets.Open(Path.GetRelativePath(Assets, path)) is { } stream) return stream;
#endif
        return File.OpenRead(path);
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
