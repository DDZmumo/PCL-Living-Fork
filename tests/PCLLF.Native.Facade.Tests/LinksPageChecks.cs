// SPDX-License-Identifier: MPL-2.0
using System.Resources;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCL;
using ShapePath = System.Windows.Shapes.Path;

namespace PCLLF.Native.Facade.Tests;

internal static class LinksPageChecks
{
    // Check the actual WPF package as well as the visual tree. An unused
    // resource can still be shipped even after its Image has been removed.
    private static void CheckBundledIcons()
    {
        using var stream = Native.Main.GetManifestResourceStream("LivingPCL.g.resources")
            ?? throw new InvalidOperationException("Missing launcher WPF resource container.");
        using var reader = new ResourceReader(stream);
        var resources = reader.GetEnumerator();
        int icons = 0;
        while (resources.MoveNext()) {
            if (resources.Key is not string key || !key.StartsWith("images/links/", StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileNameWithoutExtension(key);
            Native.Check(name.ToLowerInvariant() is not ("multimc" or "modrinth" or "namemc" or "chunkbase"),
                $"Unexpected bundled link image: {key}.");
            if (key.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) icons++;
        }
        Native.Check(icons == 23, $"Expected 23 bundled link images, found {icons}.");
    }

    internal static Button[] CheckCards(FrameworkElement page)
    {
        CheckBundledIcons();
        var cards = GlassFeedbackChecks.Visuals(page).OfType<Button>()
            .Where(button => button.Tag is string)
            .ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        var externalLinks = new Dictionary<string, string>(StringComparer.Ordinal) {
            ["https://multimc.org/"] = "MultiMC", ["https://modrinth.com/"] = "Modrinth",
            ["https://namemc.com/"] = "NameMC", ["https://www.chunkbase.com/apps/seed-map"] = "Chunk Base"
        };
        foreach (var card in cards)
        {
            var name = AutomationProperties.GetName(card);
            var address = (string)card.Tag;
            Native.Check(!string.IsNullOrWhiteSpace(name) && card.IsEnabled && card.Focusable &&
                card.ActualWidth > 0 && card.ActualHeight > 0, $"Missing accessible link card: {address}.");
            Native.Check(Uri.TryCreate(address, UriKind.Absolute, out var target) && target.Scheme == Uri.UriSchemeHttps &&
                target.UserInfo.Length == 0 && addresses.Add(target.AbsoluteUri), $"Invalid or duplicate link: {address}.");
            Native.Check(names.Add(name), $"Duplicate link name: {name}.");
            var visuals = GlassFeedbackChecks.Visuals(card).ToArray();
            var paths = visuals.OfType<ShapePath>().Where(path => path.IsVisible && path.Data != null &&
                !path.Data.Bounds.IsEmpty && (path.Stroke != null || path.Fill != null)).ToArray();
            Native.Check(paths.Any(path => path.Width == 14 && DockPanel.GetDock(path) == Dock.Right),
                $"Missing trailing external-link arrow on {name}.");
            var icon = ((DockPanel)card.Content).Children[0];
            if (externalLinks.Remove(address, out string? expected)) {
                Native.Check(name == PCLCS.LauncherText.Get(expected) && visuals.OfType<TextBlock>().Any(text => text.Text == name) &&
                    !visuals.OfType<Image>().Any() && icon is ShapePath { Data: not null, Stroke: not null, Width: 34, Height: 34 } &&
                    paths.Any(path => ReferenceEquals(path, icon)) && DockPanel.GetDock(icon) == Dock.Left && !icon.IsHitTestVisible,
                    $"{name} must keep its name, address and themed external-link icon without a project image.");
            } else {
                Native.Check(icon is Image { IsVisible: true, Source: { Width: > 0, Height: > 0 } },
                    $"Missing bundled project icon on {name}.");
            }
        }
        foreach (var name in new[] { "PCL", "PCLSE", "HMCL", "BakaXL", "Prism Launcher", "BedrockBoot", "MultiMC", "Modrinth" })
            Native.Check(names.Contains(name), $"Links page lost {name}.");
        Native.Check(cards.Length == 27 && externalLinks.Count == 0, "Unexpected number of project links.");
        Native.Check(page.ActualWidth > 0 && page.ActualHeight > 0, "Links page never reached layout.");
        return cards;
    }

    // Only invoke a freshly constructed page with the browser port replaced.
    internal static void CheckClicks()
    {
        var requests = new List<string>();
        var view = new GlassLinksPage(openSite: requests.Add);
        var window = new Window { Content = view, Width = 840, Height = 720, Left = -30000, Top = -30000,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            var cards = CheckCards(view);
            Native.Check(requests.Count == 0, "Merely opening Links requested a website.");
            foreach (var button in cards)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
                Native.Check(requests.Count == 1 && requests[0] == (string)button.Tag, "Card click dispatched the wrong address.");
                requests.Clear();
            }
            var tabs = GlassFeedbackChecks.Visuals(view).OfType<GlassSegmentBar>().Single();
            var switches = GlassFeedbackChecks.Visuals(tabs).OfType<Button>().ToArray();
            Native.Check(switches.Length == 5, "Missing link category tabs.");
            foreach (int i in new[] { 1, 2, 3, 4, 0 }) {
                switches[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Native.Check(cards.Count(b => b.IsVisible) == (i == 0 ? 27 : i == 1 ? 9 : 6) && requests.Count == 0,
                    "Filtering links opened a URL or exposed the wrong number of cards.");
            }
            Console.WriteLine($"PASS {cards.Length} Links buttons, category filtering and one matching request per click. No browser opened.");
        }
        finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }
    }
}
