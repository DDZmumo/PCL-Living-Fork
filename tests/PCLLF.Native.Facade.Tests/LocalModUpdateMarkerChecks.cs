// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class LocalModUpdateMarkerChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        using var scope = new VisualAssetChecks.Scope(environment, "mod-update-marker");
        CheckLockArtwork();
        var previous = LauncherInstanceContext.Instance;
        try {
            var owner = new ModMinecraft.McInstance(scope.Root);
            LauncherInstanceContext.Instance = owner;
            Native.Cache("UiHiddenFunctionModUpdate", false);
            Settings.Entries["VersionAdvanceDisableModUpdate"].ValueCache[owner.PathVersion] = false;
            var entry = new LocalResourceFile(new FileInfo(Path.Combine(scope.Root, "fixture.jar"))) {
                ProjectVersion = new ResourceVersion { Version = "1.2.3", ReleaseDate = new DateTime(2024, 1, 1) }
            };
            var row = new GlassLocalModRow(new PageInstanceMod(), entry, false);
            row.Refresh();
            Native.Check(Native.Get(row, "_update") is null && Native.Get(row, "_disabledBadge") is null &&
                Native.Get(row, "_actionMask") is null, "An ordinary untouched mod row allocated optional visuals.");
            entry.UpdateFile = new ResourceVersion { Version = "1.2.4", ReleaseDate = new DateTime(2024, 2, 1) };
            row.Refresh();
            var arrow = (Button)Native.Get(row, "_update")!;
            var name = (TextBlock)Native.Get(row, "_title")!;
            var tags = (Panel)Native.Get(row, "_chips")!;
            var glyph = (FrameworkElement)arrow.Content;
            Native.Check(arrow.Visibility == Visibility.Visible && tags.Children.Count >= 2,
                "An updatable mod did not display its marker, version and update label.");

            foreach (string title in new[] { "钠 · 扩展", "Sodium Extra" }) {
                name.Text = title;
                row.Measure(new Size(600, 54));
                row.Arrange(new Rect(0, 0, 600, 54));
                row.UpdateLayout();
                double nameCenter = name.TranslatePoint(new Point(0, name.DesiredSize.Height / 2), row).Y;
                Native.Check(glyph.ActualHeight > 0 && Math.Abs(CenterY(glyph, row) - nameCenter) <= 1 &&
                    Math.Abs(CenterY((FrameworkElement)tags.Children[0], row) - nameCenter) <= 1,
                    "The upgrade arrow, mod name and version chip did not share a vertical center.");
            }
        } finally { LauncherInstanceContext.Instance = previous; }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS local mod upgrade marker: title, arrow and version chip alignment in Chinese and English.");
    }

    private static void CheckLockArtwork()
    {
        const int size = 32, stride = size * 4;
        var pixels = new byte[size * stride];
        for (int y = 0; y < size; ++y)
            for (int x = 8; x < 24; ++x) {
                int i = y * stride + x * 4;
                pixels[i + 1] = 204;
                pixels[i + 3] = x < 12 ? (byte)128 : (byte)255;
            }
        var icon = new Image { Source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, stride) };
        var panel = new Grid { Width = size, Height = size, Children = { icon } };
        byte[] Render() {
            panel.Measure(new Size(size, size));
            panel.Arrange(new Rect(0, 0, size, size));
            panel.UpdateLayout();
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var bytes = new byte[pixels.Length];
            bitmap.CopyPixels(bytes, stride, 0);
            return bytes;
        }
        var original = Render();
        ResourceLockArtwork.Set(panel, icon, size);
        var locked = Render();
        int edge = 14 * stride + 9 * 4, center = 14 * stride + 15 * 4;
        Native.Check(locked[14 * stride + 4 * 4 + 3] == 0 &&
            locked[edge + 3] == original[edge + 3] && locked[edge] == locked[edge + 1] && locked[edge] == locked[edge + 2] &&
            Math.Abs(locked[center] - 120) <= 1 && locked[center + 3] == 255,
            "Lock artwork added a background, double-composited transparent edges or darkened the thumbnail.");
        ResourceLockArtwork.Set(panel, null, size);
        Native.Check(original.SequenceEqual(Render()), "Unlock did not restore the original thumbnail pixels.");
    }

    private static double CenterY(FrameworkElement item, FrameworkElement row) =>
        item.TranslatePoint(new Point(0, item.ActualHeight / 2), row).Y;
}
