// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class LinksPageChecks
{
    internal static Button[] CheckCards(FrameworkElement page)
    {
        var cards = GlassFeedbackChecks.Visuals(page).OfType<Button>()
            .Where(button => button.Tag is string)
            .ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in cards)
        {
            var name = AutomationProperties.GetName(card);
            var address = (string)card.Tag;
            Native.Check(!string.IsNullOrWhiteSpace(name) && card.IsEnabled && card.Focusable &&
                card.ActualWidth > 0 && card.ActualHeight > 0, $"Missing accessible link card: {address}.");
            Native.Check(Uri.TryCreate(address, UriKind.Absolute, out var target) && target.Scheme == Uri.UriSchemeHttps &&
                target.UserInfo.Length == 0 && addresses.Add(target.AbsoluteUri), $"Invalid or duplicate link: {address}.");
            names.Add(name);
        }
        foreach (var name in new[] { "PCL", "PCLSE", "HMCL", "BakaXL", "Prism Launcher", "BedrockBoot" })
            Native.Check(names.Contains(name), $"Links page lost {name}.");
        Native.Check(cards.Length == 27 && cards.All(card => GlassFeedbackChecks.Visuals(card)
            .OfType<Image>().Any(icon => icon.Source is { Width: > 0, Height: > 0 })),
            "Each link must show its bundled project icon.");
        Native.Check(page.ActualWidth > 0 && page.ActualHeight > 0, "Links page never reached layout.");
        return cards;
    }

    // Only invoke a freshly constructed page with the browser port replaced.
    internal static void CheckClicks(bool useClassic = false)
    {
        var requests = new List<string>();
        FrameworkElement view = useClassic
            ? classic::PCLLF.Classic.ClassicFrontend.CreateLinks(new classic::PCL.MyScrollViewer(), requests.Add)
            : new GlassLinksPage(null, requests.Add);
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
