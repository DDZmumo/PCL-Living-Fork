// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using PCL;
using PCLLF.Wpf.Glass;
using Updates = PCL.ModLauncherUpdate;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroUpdate(FormMain window, GlassLauncherView view, Action<double, double> setSize,
        Action<string> capture, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2",
            "The update preview must run inside the isolated scene fixture.");
        var releases = CheckNeuroFeed(log);
        string version = ModBase.VersionBaseName;
        string display = ModBase.NeuroVersionDisplay;

        // Inject before PageChange calls Open(), which may automatically check
        // for updates. No transport, updater or installer is started by this page.
        var shell = Native.Get(window, "glassShell")!;
        var page = (GlassLauncherUpdatePage)Native.Property(shell.GetType(), "UpdatePage").GetValue(shell)!;
        var catalog = page.Catalog;
        var read = catalog.ReadReleases;
        var request = catalog.RequestUpdate;
        catalog.ReadReleases = (_, _) => new List<JObject>();
        catalog.RequestUpdate = _ => throw new InvalidOperationException("An update preview must never request installation.");
        try {
            setSize(1280, 830);
            window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate);
            Refresh(window);
            VisualAssetChecks.Pump(() => ReferenceEquals(view.PageContentHost.Content, page) && !catalog.IsChecking,
                "local theme update page");
            if (!catalog.HasChecked) catalog.SetReleases([], null);
            VisualAssetChecks.Observe(850);
            CheckBanner("neuro-update");
            setSize(980, 620);
            VisualAssetChecks.Observe(600);
            CheckBanner("neuro-update-small");

            // The screenshots above show the installed edition, never a fictitious offer.
            // Only exercise the available-state controls if the sample is still newer.
            catalog.SetReleases(releases, null);
            VisualAssetChecks.Observe(550);
            window.UpdateLayout();
            Native.Check(catalog.Filter("").All(entry => entry.Version.StartsWith("neuro-v", StringComparison.Ordinal)),
                "A non-theme release escaped into the visible update history.");
            if (Updates.CompareReleaseVersions("neuro-v1.10", version) > 0) {
                Native.Check((string?)catalog.LatestUpdateRelease?["tag_name"] == "neuro-v1.10",
                    "The update page chose a different edition or ordered the suffix lexically.");
                var controls = Native.Get(page, "_view")!;
                var check = Bounds((Button)Native.Get(controls, "_check")!);
                var install = Bounds((Button)Native.Get(controls, "_install")!);
                Native.Check(check.Width > 0 && check.Height > 0 && install.Width > 0 && install.Height > 0 &&
                    new Rect(page.RenderSize).Contains(check) && new Rect(page.RenderSize).Contains(install) &&
                    !check.IntersectsWith(install), $"Narrow update actions missing or overlapping: {check}, {install}.");
            }
            log("PASS theme update page: two portraits, paired logos and installed identity at 1280x830 and 980x620.");
        } finally {
            window.PageChange(FormMain.PageType.Launch);
            Refresh(window);
            catalog.Reset();
            catalog.ReadReleases = read;
            catalog.RequestUpdate = request;
        }
        VisualAssetChecks.Observe(800);

        Rect Bounds(FrameworkElement item) =>
            item.TransformToAncestor(page).TransformBounds(new Rect(item.RenderSize));

        void CheckBanner(string name)
        {
            window.UpdateLayout();
            capture(name);
            var visuals = Descendants<FrameworkElement>(page).ToArray();
            Native.Check(visuals.OfType<TextBlock>().Any(text => text.IsVisible && text.Text == display),
                $"Missing special edition label on {name}.");
            var core = visuals.OfType<TextBlock>().Single(t => t.Text == "PCLLF 内核版本 " + ModBase.ReleaseBaselineVersion);
            Native.Check(core.IsVisible && Bounds(core).Top >= Bounds(visuals.OfType<TextBlock>().First(t => t.Text == display)).Bottom - 1 &&
                Native.Main.GetName().Version?.ToString(3) == ModBase.ReleaseBaselineVersion.Split('-')[0],
                $"Missing or inconsistent PCLLF core version on {name}.");
            var elements = new List<Rect>();
            foreach (string suffix in new[] { "Neuro", "PCL", "Wordmark", "Evil" }) {
                string id = "Neuro.Update." + suffix;
                var item = visuals.SingleOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
                Native.Check(item is { IsVisible: true, Opacity: > 0 } &&
                    (suffix is "Neuro" or "Evil" ? item is Image { Source: not null } : item.OpacityMask is ImageBrush { ImageSource: not null }),
                    $"Missing artwork {id} on {name}.");
                Rect rect = Bounds(item!);
                Rect shown = Rect.Intersect(rect, new Rect(page.RenderSize));
                Native.Check(shown.Width > 20 && shown.Height > 12 &&
                    shown.Width >= .9 * rect.Width && shown.Height >= .9 * rect.Height,
                    $"{id} not visible within {name}: {rect}, page={page.RenderSize}.");
                elements.Add(rect);
            }
            for (int i = 1; i < elements.Count; i++)
                Native.Check(elements[i - 1].Right <= elements[i].Left + 1, $"Overlapping banner artwork on {name}: {string.Join(", ", elements)}.");
        }
    }

    // The UI preview and the offline CI group exercise the same updater and local feed.
    internal static List<JObject> CheckNeuroFeed(Action<string> log)
    {
        string version = ModBase.VersionBaseName;
        Native.Check(version == "neuro-v" + ModBase.NeuroVersion &&
            ModBase.VersionDisplay == "Neuro-sama Special Version V" + ModBase.NeuroVersion &&
            Native.Main.GetName().Version?.ToString(3) == ModBase.ReleaseBaselineVersion.Split('-')[0],
            "Special edition display, tag or PCLLF core version disagrees with the build.");
        Native.Check(ModBase.LauncherExecutableName == $"PCL-Living-Fork-neurosamasp-{ModBase.NeuroVersion}.exe",
            "The special edition export filename must match its release assets.");
        const string repository = "DDZmumo/PCL-Living-Fork";
        const string list = "https://api.github.com/repos/" + repository + "/releases?per_page=100&page=";
        const string download = "https://github.com/" + repository + "/releases/download/";
        static JObject Release(string number, string? tag = null, string? title = null, bool preview = false, bool draft = false)
        {
            tag ??= "neuro-v" + number;
            JObject Asset(string name) => new() {
                ["name"] = name, ["size"] = 4096, ["browser_download_url"] = download + tag + "/" + name
            };
            return new JObject {
                ["tag_name"] = tag, ["name"] = title ?? "Neuro-sama Special Version V" + number,
                ["draft"] = draft, ["prerelease"] = preview, ["body"] = "Local fixture",
                ["assets"] = new JArray(Asset($"PCL-Living-Fork-neurosamasp-{number}.exe"), Asset("SHA256SUMS.txt"))
            };
        }

        if (Environment.GetEnvironmentVariable("PCLLF_NEURO_BUNDLE") is { Length: > 0 } bundle)
        {
            string number = ModBase.VersionBaseName["neuro-v".Length..];
            using var input = File.OpenRead(bundle);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant();
            var folder = Directory.CreateTempSubdirectory("lf-neuro-update-");
            string staged = Path.Combine(folder.FullName, "candidate.exe");
            string target = Path.Combine(folder.FullName, "installed.exe");
            try
            {
                string Download(string claimed)
                {
                    var info = Release(claimed);
                    info["assets"]![0]!["size"] = input.Length;
                    return Updates.DownloadUpdate(info, staged, new Updates.UpdateTransport {
                        ReadText = _ => $"{hash}  PCL-Living-Fork-neurosamasp-{claimed}.exe",
                        Download = (_, path, _) => File.Copy(bundle, path, true),
                        ReadJson = url => throw new InvalidOperationException(url),
                        ReadReleaseList = url => throw new InvalidOperationException(url)
                    });
                }
                bool rejected = false;
                try { Download(number == "0.0" ? "0.1" : "0.0"); }
                catch (Exception e) when (e.Message.Contains("特别版通道")) { rejected = true; }
                Native.Check(rejected && Download(number) == hash && Updates.IsLivingExecutable(staged),
                    "Bundled update must match the release tag even with valid SHA256.");
                File.Copy(bundle, target);
                Updates.ReplaceExecutable(staged, target, hash, false);
                Updates.ValidateExecutable(target, hash);
                log("PASS native special bundle, tag mismatch rejection and isolated in-place replacement.");
            }
            finally
            {
                File.Delete(staged);
                File.Delete(target);
                folder.Delete();
            }
        }

        var excluded = new[] {
            Release("98.0.0", "v98.0.0", "PCL Living Fork 98.0.0"),
            Release("99.0.0-pre-1", "v99.0.0-pre-1", "PCL Living Fork 99.0.0-pre-1", preview: true),
            Release("7.1", draft: true), Release("7.2", preview: true),
            Release("7.3", title: "Neuro-sama Special Version V7.4"), Release("7.4", title: "PCL Living Fork 7.4"),
            Release("7.5", tag: "v7.5.0"), Release("7.6", tag: "neuro-v7.6-pre-1")
        };
        var notes = Release("1.8");
        notes["assets"] = new JArray();
        var first = new JArray(Enumerable.Range(0, 99).Select(i => Release($"9.0.{i}", $"v9.0.{i}", "PCL Living Fork")));
        first.Add(Release("1.9"));
        var second = new JArray(excluded) { notes, Release("1.10"), Release("1.9") };
        var requests = new List<string>();
        bool foreignOnly = false;
        Exception Forbidden(string url)
        {
            requests.Add(url);
            return new InvalidOperationException("Unexpected update transport call: " + url);
        }
        var transport = new Updates.UpdateTransport {
            ReadJson = url => throw Forbidden(url),
            ReadText = url => throw Forbidden(url),
            Download = (url, _, _) => throw Forbidden(url),
            ReadReleaseList = url => {
                requests.Add(url);
                if (url == list + "1") return foreignOnly ? new JArray(excluded) : first;
                if (url == list + "2" && !foreignOnly) return second;
                throw Forbidden(url);
            }
        };
        void CheckRequests()
        {
            string[] expected = foreignOnly ? [list + "1"] : [list + "1", list + "2"];
            Native.Check(requests.SequenceEqual(expected), "Unexpected update routes: " + string.Join(", ", requests));
            requests.Clear();
        }

        var releases = Updates.GetPageReleases(Updates.UpdateSource.Cnb, Updates.UpdateChannel.StableAndPrerelease, transport);
        CheckRequests();
        Native.Check(releases.Select(value => (string?)value["tag_name"]).OrderBy(tag => tag, StringComparer.Ordinal)
            .SequenceEqual(new[] { "neuro-v1.10", "neuro-v1.8", "neuro-v1.9" }) && !Updates.CanInstallPageRelease(notes),
            "Special history leaked another edition, omitted notes, or kept duplicate tags.");
        var latest = Updates.FindLatestRelease("neuro-v1.9", transport);
        CheckRequests();
        Native.Check((string?)latest?["tag_name"] == "neuro-v1.10" && Updates.CanInstallPageRelease(latest!) &&
            Updates.CompareReleaseVersions("neuro-v1.10", "neuro-v1.9") > 0 &&
            Updates.ShouldPromptForUpdate("neuro-v1.10", "neuro-v1.9", "") &&
            !Updates.ShouldPromptForUpdate("neuro-v1.9", "neuro-v1.10", "") &&
            !Updates.ShouldPromptForUpdate("v98.0.0", "neuro-v1.0", "") &&
            !Updates.ShouldPromptForUpdate("v99.0.0-pre-1", "neuro-v1.0", ""),
            "Special updater accepted another channel or compared the version as text.");

        var wrongName = Release("1.10");
        wrongName["assets"]![0]!["name"] = "PCL-Living-Fork-neurosamasp-1.9.exe";
        wrongName["assets"]![0]!["browser_download_url"] = download + "neuro-v1.10/PCL-Living-Fork-neurosamasp-1.9.exe";
        var ordinaryName = Release("1.10");
        ordinaryName["assets"]![0]!["name"] = "PCL-Living-Fork-1.10.exe";
        ordinaryName["assets"]![0]!["browser_download_url"] = download + "neuro-v1.10/PCL-Living-Fork-1.10.exe";
        var wrongTag = Release("1.10");
        wrongTag["assets"]![1]!["browser_download_url"] = download + "v98.0.0/SHA256SUMS.txt";
        var missingHashes = Release("1.10");
        ((JArray)missingHashes["assets"]!).RemoveAt(1);
        Native.Check(!excluded.Concat(new[] { wrongName, ordinaryName, wrongTag, missingHashes }).Any(Updates.CanInstallPageRelease),
            "The updater accepted a mismatched title, channel, file, tag or missing checksum.");

        foreignOnly = true;
        Native.Check(!Updates.GetPageReleases(Updates.UpdateSource.GitHub, Updates.UpdateChannel.Stable, transport).Any(),
            "An ordinary-only feed appeared in the special release history.");
        CheckRequests();
        Native.Check(Updates.FindLatestRelease("neuro-v1.0", transport) == null,
            "The updater offered a foreign release instead of an empty result.");
        CheckRequests();
        log("PASS isolated special update feed: GitHub pagination, V1.10 > V1.9, foreign releases and bad assets rejected.");
        // Also check catalogue filtering when a mixed provider returns unfiltered results.
        return releases.Concat(excluded).ToList();
    }
}
