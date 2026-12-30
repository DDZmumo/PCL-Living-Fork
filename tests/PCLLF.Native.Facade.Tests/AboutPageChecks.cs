// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Classic = classic::PCL;
using Modern = PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class AboutPageChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        VisualAssetChecks.VerifyChild(environment);
        var app = Application.Current;
        var resources = app.Resources;
        var window = app.MainWindow;
        var animation = Classic.ModAnimation.AniControlEnabled;
        var active = LauncherText.Active;
        var selected = LauncherText.Selected;
        var settings = Classic.Settings.Entries.Values.Select(entry => (entry.ValueCache, Saved: entry.ValueCache.ToArray())).ToArray();
        try
        {
            LauncherText.Initialize(LauncherText.Chinese);
            CheckAbout(useClassic: false);
            LinksPageChecks.CheckClicks();

            // The classic page is usable before any frontend switch or feature registration.
            app.Resources = new Classic.ClassicApplicationResources();
            Classic.ModAnimation.AniControlEnabled = animation + 1;
            void Cache(string key, object value) => Classic.Settings.Entries[key].ValueCache[""] = value;
            Cache("UiLauncherColorMode", 0);
            Cache("UiBackgroundMode", 0);
            Cache("UiBackgroundColorful", true);
            Cache("UiBackgroundOpacity", 1000);
            Cache("UiPanelOpacity", 1000);
            Classic.ModSecret.ThemeRefresh(0);
            LauncherText.Initialize(LauncherText.English);
            CheckAbout(useClassic: true);
            LinksPageChecks.CheckClicks(useClassic: true);
        }
        finally
        {
            app.Resources = resources;
            app.MainWindow = window;
            Classic.ModAnimation.AniControlEnabled = animation;
            LauncherText.Initialize(active);
            LauncherText.Select(selected);
            foreach (var (cache, saved) in settings)
            {
                cache.Clear();
                foreach (var pair in saved) cache[pair.Key] = pair.Value;
            }
        }
        environment.AssertNoForbiddenIo();
    }

    // Exercise real views with only external actions replaced. Never start a browser, updater or save dialog.
    private static void CheckAbout(bool useClassic)
    {
        var websites = new List<string>();
        int updates = 0, saves = 0;
        bool canUpdate = false;
        FrameworkElement page;
        Action open;
        if (useClassic)
        {
            var route = new Classic.PageOtherAbout(new Classic.AboutView.Actions(
                () => canUpdate, () => updates++, websites.Add, () => saves++));
            var view = (Classic.AboutView)route.Child;
            Native.Check(view.Scroll is Classic.MyScrollViewer && ReferenceEquals(route.FindName("PanBack"), view.Scroll) &&
                ReferenceEquals(route.AnimationSections, view.Scroll.Content) && Classic.LauncherEdition.WpfMark is not null,
                "Classic About lost its named scroller, animated cards or local logo.");
            page = route;
            open = view.Open;
        }
        else
        {
            var view = new Modern.GlassAboutPage(new Modern.AboutView.Actions(
                () => canUpdate, () => updates++, websites.Add, () => saves++));
            Native.Check(view.Content is ScrollEdgeFade fade && ReferenceEquals(fade.ScrollViewer, view.Scroll) &&
                SmoothScroll.GetIsEnabled(view.Scroll) && Modern.LauncherEdition.WpfMark is not null,
                "Modern About lost its smooth edge-faded scroller or local logo.");
            page = view;
            open = view.Open;
        }
        var host = new Window { Content = page, Width = 720, Height = 620, Left = -30000, Top = -30000,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            open();
            host.UpdateLayout();
            VisualAssetChecks.Drain();
            var elements = GlassFeedbackChecks.Visuals(page).ToArray();
            var sections = elements.OfType<Expander>().ToArray();
            Native.Check(sections.Length == 4 && sections.All(section => !section.IsExpanded && section.Content == null),
                "About should defer every disclosure.");
            var update = elements.OfType<Button>().Single(button => AutomationProperties.GetName(button) == LauncherText.Get("检查更新"));
            Native.Check(update.Visibility == Visibility.Collapsed, "A disabled update route remained visible.");
            canUpdate = true;
            open();
            Native.Check(update.Visibility == Visibility.Visible, "Cached About ignored a change to update visibility.");
            sections[0].IsExpanded = true;
            sections[0].IsExpanded = false;
            VisualAssetChecks.Drain();
            Native.Check(sections[0].Content == null, "Collapsed About details ran stale deferred work.");
            foreach (var section in sections) section.IsExpanded = true;
            VisualAssetChecks.Pump(() => sections.All(section => section.Content is FrameworkElement { IsLoaded: true }),
                "About disclosure content");
            host.UpdateLayout();
            var bundled = GlassFeedbackChecks.Visuals(page).OfType<Expander>().Except(sections).ToArray();
            Native.Check(bundled.Length == 7 && bundled.All(section => section.Content == null),
                "Offline notices and six local licenses should be available but deferred.");
            foreach (var section in bundled) section.IsExpanded = true;
            VisualAssetChecks.Pump(() => bundled.All(section => section.Content is FrameworkElement { IsLoaded: true }),
                "About bundled license text");
            host.UpdateLayout();
            var texts = bundled.SelectMany(section => GlassFeedbackChecks.Visuals(section).OfType<TextBox>()).ToArray();
            Native.Check(texts.Length == 7 && texts.All(text => text.IsReadOnly && text.Text.Length > 0) &&
                texts.Any(text => text.Text.Contains("Mozilla Public License Version 2.0", StringComparison.Ordinal)),
                "About could not read every bundled license.");
            Native.Check(websites.Count == 0 && updates == 0 && saves == 0, "Viewing About triggered an external action.");

            var buttons = GlassFeedbackChecks.Visuals(page).OfType<Button>().ToArray();
            var save = buttons.Single(button => Equals(button.Content, LauncherText.Get("保存对应源码")));
            Click(update);
            Click(save);
            Native.Check(updates == 1 && saves == 1 && websites.Count == 0, "Update or export reached the wrong action.");
            var links = new[] { AboutContent.Author, AboutContent.Contributor, AboutContent.Maintainer }.Concat(AboutContent.Credits)
                .Select(person => person.Action).OfType<AboutContent.Link>().Append(AboutContent.Repository)
                .Concat(AboutContent.ProjectLinks).Concat(AboutContent.LegalLinks).Concat(AboutContent.OfflineLinks)
                .Concat(AboutContent.Licenses.SelectMany(license => license.Actions)).ToList();
            foreach (var button in buttons)
            {
                var label = button.Content as string ?? AutomationProperties.GetName(button);
                if (!links.Any(link => LauncherText.Get(link.Caption) == label)) continue;
                Click(button);
                int index = links.FindIndex(link => LauncherText.Get(link.Caption) == label && websites.SequenceEqual([link.Address]));
                Native.Check(index >= 0, "About dispatched an incorrect address for " + label);
                links.RemoveAt(index);
                websites.Clear();
            }
            Native.Check(links.Count == 0 && updates == 1 && saves == 1, "Missing or misrouted About action.");
            CheckSourceArchive(useClassic ? Classic.AboutLicenses.WriteTransformerSource : Modern.AboutLicenses.WriteTransformerSource);
        }
        finally { host.Content = null; host.Close(); VisualAssetChecks.Drain(); }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static void CheckSourceArchive(Action<Stream> write)
    {
        using var output = new MemoryStream();
        write(output);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        using var input = archive.GetEntry("source-manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(input);
        var expected = manifest.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString());
        Native.Check(archive.Entries.Select(entry => entry.FullName).SequenceEqual(expected.Prepend("source-manifest.json")) &&
            archive.Entries.All(entry => entry.Length > 0) && archive.GetEntry("LICENSE") != null &&
            archive.GetEntry("src/main/java/org/jackhuang/hmcl/HMCLTransformerDiscoveryService.java") != null,
            "The source archive is missing corresponding source files or license terms.");
    }
}
