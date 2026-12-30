// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Security.Cryptography;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Platform;
using Channel = PCLCS.Applications.LauncherUpdateChannel;
using Source = PCLCS.Applications.LauncherUpdateSource;
using Updates = PCLCS.Applications.LauncherUpdateApplicationService;
using Policy = PCLCS.LauncherDeferredUpdateSession.Policy;

internal static class LauncherUpdateTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("launcher updates distinguish opt-in previews, development builds and numeric ordering", Versions);
        yield return ("launcher update consent, admission and deferred offers are scoped to a session", Session);
        yield return ("launcher update feed order respects channel, preferred source and stale mirrors", Feeds);
        yield return ("launcher catalogues discard partial pages and keep history without installable assets", Catalogue);
        yield return ("launcher downloads bind the asset and manifest to the exact project, version and source", Metadata);
        yield return ("launcher notes require the installed stable tag and preserve local text offline", Notes);
        yield return ("launcher update prompts honor suppression, manual retry and changes during consent", Workflow);
        yield return ("launcher checks follow the active shell and block switches only during consent", CheckHandoff);
        yield return ("launcher updates release interrupted decisions and wait through commit or rollback", DecisionHandoff);
        yield return ("launcher downloads survive handoff and protect publication through shutdown", TransferHandoff);
        yield return ("launcher update retries pin version, size and checksums in both directions", Retry);
        yield return ("launcher update cancellation stops requests, fallback and publication after late results", Cancellation);
        yield return ("launcher update staging requires a checked executable and a shutdown reservation", Installation);
        yield return ("launcher update staging refuses a replaced directory and preserves unrelated content", ReplacedDirectory);
        yield return ("Windows update helper rejects malformed arguments, foreign binaries and bad hashes before starting a process", WindowsHelper);
    }

    private const string Tag = "v2.1.0";
    private const string Name = "PCL-Living-Fork-2.1.0.exe";
    private const string GitHub = "https://github.com/DDZmumo/PCL-Living-Fork/releases/download/";
    private const string Cnb = "https://cnb.cool/ddzmumo/PCL-Living-Fork/-/releases/download/";
    private const string Exact = "https://api.github.com/repos/DDZmumo/PCL-Living-Fork/releases/tags/";
    private static readonly byte[] Payload = "fixture-only"u8.ToArray();
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Payload));
    private static readonly LauncherUpdateVersion Version = new("dev_edition", "2.0.0");
    private static readonly Policy DefaultPolicy = new("fixture", 0, 0);

    private static JObject Release(Source source = Source.Cnb, string tag = Tag) {
        string name = "PCL-Living-Fork-" + tag.TrimStart('v') + ".exe";
        string prefix = (source == Source.Cnb ? Cnb : GitHub) + tag + "/";
        return new JObject {
            ["tag_name"] = tag, ["draft"] = false, ["prerelease"] = tag.Contains('-'),
            ["assets"] = new JArray(
                new JObject { ["name"] = name, ["browser_download_url"] = prefix + name, ["size"] = Payload.Length },
                new JObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = prefix + "SHA256SUMS.txt" })
        };
    }

    private static void Versions() {
        Check(Version.CompareReleaseVersions("dev_edition", "v2.0.0") > 0 &&
            Version.CompareReleaseVersions("dev_edition", "dev_edition") == 0 &&
            Version.CompareReleaseVersions("2.1.0-pre-10", "2.1.0-pre-3") > 0 &&
            Version.CompareReleaseVersions("v2.1.0-pre-12", "v2.1.0") < 0 &&
            Version.CompareReleaseVersions("v2.1.0.0", "2.1.0") == 0);
        Check(!Version.NewerReleaseForChannel("v2.0.0", Channel.Stable));
        Check(!Version.NewerReleaseForChannel("v2.1.0-pre-1", Channel.Stable));
        Check(Version.NewerReleaseForChannel("v2.1.0-pre-1", Channel.StableAndPrerelease));
        foreach (string invalid in new[] { "dev_edition", "2.1", "v2.1.0-pre-", "v2.1.0\n" })
            Check(!Version.NewerReleaseForChannel(invalid, Channel.StableAndPrerelease));
        Check(Updates.PreferredUpdateChannel(-1) == Channel.Stable && Updates.PreferredUpdateSource(999) == Source.Cnb);
        Check(!Version.ShouldPromptForUpdate(Tag, Tag, Channel.Stable) && Version.ShouldPromptForUpdate(Tag, "v2.0.0", Channel.Stable));
    }

    private static void Session() {
        var session = new LauncherSession();
        var updates = session.Updates;
        var other = new LauncherSession().Updates;
        var first = updates.TryBeginCheck()!;
        Check(updates.IsChecking && session.Updates.TryBeginCheck() is null && !other.IsChecking);
        first.Dispose();
        using var next = updates.TryBeginCheck();
        first.Dispose();
        Check(next is not null && updates.IsChecking);
        var check = updates.Deferred.Capture(DefaultPolicy);
        var offer = Release();
        Check(updates.DeferredUpdateTag(DefaultPolicy, Version, () => Tag) == Tag);
        Check(!other.Deferred.Complete(check, DefaultPolicy, offer, 0));
        Check(updates.Deferred.Complete(check, DefaultPolicy, offer, 0));
        offer["tag_name"] = "overwritten";
        var read = updates.ReadDeferredUpdate(DefaultPolicy, Version)!;
        Check((string?)read.Release["tag_name"] == Tag);
        read.Release["tag_name"] = "changed";
        Check(updates.DeferredUpdateTag(DefaultPolicy, Version, () => "") == Tag);
        Check(updates.ReadDeferredUpdate(DefaultPolicy with { PreferredSource = 1 }, Version) is null);

        int saved = -1, refreshes = 0, consent = 0;
        bool Change(int value, bool yes) => updates.ChangeUpdateChannel(Channel.Stable, value,
            () => { consent++; return yes; }, value => saved = value, () => refreshes++);
        Check(!Change(1, false) && !Change(3, true) && Change(0, false));
        Check(consent == 1 && saved == -1 && refreshes == 0 && updates.Deferred.IsCurrent(check, DefaultPolicy));
        Check(Change(1, true) && saved == 1 && refreshes == 1 && !updates.Deferred.IsCurrent(check, DefaultPolicy));
        Check(!updates.Deferred.Complete(check, DefaultPolicy, Release(), 0));
        var sourceCheck = updates.Deferred.Capture(DefaultPolicy);
        updates.ChangeUpdateSource(Source.Cnb, 1, value => saved = value, () => refreshes++);
        Check(refreshes == 2 && !updates.Deferred.IsCurrent(sourceCheck, DefaultPolicy));
    }

    private static void Feeds() {
        var updates = new LauncherSession().Updates;
        var t = new Transport { Json = url => url == Updates.CnbManifestUrl ? Release(Source.Cnb, "v2.0.0") : Release(Source.GitHub) };
        JObject Latest(Source source, Channel channel = Channel.Stable) => updates.FindLatestReleaseForChannel(Version, source, channel, t);
        Check((string?)Latest(Source.Cnb)["tag_name"] == Tag && t.Reads.SequenceEqual([Updates.CnbManifestUrl, Updates.GitHubLatestUrl]));
        t.Reads.Clear();
        t.Json = _ => Release(Source.GitHub, "v2.0.0");
        Check((string?)Latest(Source.GitHub)["tag_name"] == "v2.0.0" && t.Reads.SequenceEqual([Updates.GitHubLatestUrl]));
        t.Reads.Clear();
        t.Json = _ => Release(Source.Cnb, "v2.1.0-pre-12");
        Check((string?)Latest(Source.Cnb, Channel.StableAndPrerelease)["tag_name"] == "v2.1.0-pre-12" &&
            t.Reads.SequenceEqual([Updates.CnbPreviewManifestUrl]));
        var draft = Release(Source.GitHub, "v99.0.0");
        draft["draft"] = true;
        t.Reads.Clear();
        t.List = _ => new JArray(draft, Release(Source.GitHub, "v2.1.0-pre-2"), Release(Source.GitHub, "v2.1.0-pre-10"));
        Check((string?)Latest(Source.GitHub, Channel.StableAndPrerelease)["tag_name"] == "v2.1.0-pre-10" &&
            t.Reads.SequenceEqual([Updates.GitHubReleaseListUrl]));
        t.Reads.Clear();
        t.Json = url => url == Updates.GitHubLatestUrl ? Release(Source.GitHub) : Release(Source.Cnb, "v99.0.0-pre-1");
        Check((string?)Latest(Source.Cnb)["tag_name"] == Tag && t.Reads.SequenceEqual([Updates.CnbManifestUrl, Updates.GitHubLatestUrl]));
        var offline = new IOException("offline");
        t.Json = _ => throw offline;
        Check(ReferenceEquals(Reject<IOException>(() => Latest(Source.GitHub)).InnerException, offline));
    }

    private static void Catalogue() {
        var updates = new LauncherSession().Updates;
        var page = new JArray(Enumerable.Range(0, 100).Select(i => Release(Source.GitHub, $"v1.0.{i}")));
        var history = Release(Source.Cnb, "v0.1.0");
        history["assets"] = new JArray();
        var t = new Transport { List = url => url.StartsWith("https://api.github.com/", StringComparison.Ordinal) ? page :
            new JArray(history, history.DeepClone(), Release(Source.Cnb, "v2.1.0-pre-1")) };
        var list = updates.GetPageReleases(Source.GitHub, Channel.Stable, t);
        Check(t.Reads.Count == 3 && t.Reads[1].EndsWith("&page=2") && t.Reads[2].EndsWith("page_size=100&page=1"));
        Check(list.Count == 1 && (string?)list[0]["tag_name"] == "v0.1.0" && !Updates.CanInstallPageRelease(list[0]));
        t.List = url => url.EndsWith("page=1") ? page : throw new IOException("fixture lost connection");
        Reject<IOException>(() => updates.GetPageReleases(Source.Cnb, Channel.Stable, t));
    }

    private static void Metadata() {
        Check(Updates.CanInstallPageRelease(Release()));
        foreach (Action<JObject> corrupt in new Action<JObject>[] {
            j => j.Remove("prerelease"), j => j["draft"] = "false", j => j["prerelease"] = true,
            j => j["assets"]![0]!["size"] = 0, j => j["assets"]![0]!["size"] = 1024L * 1024 * 1024 + 1,
            j => j["assets"]![0]!["browser_download_url"] = Cnb + "v2.0.0/" + Name,
            j => j["assets"]![1]!["browser_download_url"] = GitHub + Tag + "/SHA256SUMS.txt",
            j => j["assets"]![0]!["browser_download_url"] = "https://cnb.cool.invalid/" + Name,
            j => j["assets"]![0]!["browser_download_url"] = Cnb + Tag + "/" + Name + "?unreviewed=true",
            j => ((JArray)j["assets"]!).Add(j["assets"]![0]!.DeepClone()),
            j => ((JArray)j["assets"]!).Add(j["assets"]![1]!.DeepClone()),
            j => { string name = "PCL-Living-Fork-..\\other.exe"; j["assets"]![0]!["name"] = name;
                j["assets"]![0]!["browser_download_url"] = Cnb + Tag + "/" + Uri.EscapeDataString(name); }
        }) {
            var release = Release();
            corrupt(release);
            Check(!Updates.CanInstallPageRelease(release));
        }
        Check(Updates.ManifestHash(Hash.ToUpperInvariant() + " *" + Name + "\r\n", Name) == Hash);
        Reject<InvalidDataException>(() => Updates.ManifestHash(Hash + "  other.exe", Name));
        Reject<InvalidDataException>(() => Updates.ManifestHash(Hash + "  " + Name + "\n" + new string('a', 64) + "  " + Name, Name));
    }

    private static void Notes() {
        var updates = new LauncherSession().Updates;
        var t = new Transport { Json = url => {
            var release = Release(Source.Cnb, url == Exact + Tag ? Tag : "v9.0.0");
            release["body"] = "# Test";
            return release;
        } };
        var result = updates.ReadCurrentReleaseNotes("2.1.0", "local", Source.Cnb, t);
        Check(result is { FromRelease: true, Markdown: "# Test" } && result.Url.EndsWith("/tag/" + Tag) &&
            t.Reads.SequenceEqual([Updates.CnbManifestUrl, Exact + Tag]));
        t.Reads.Clear();
        t.Json = _ => throw new IOException();
        Check(updates.ReadCurrentReleaseNotes("dev_edition", "local", Source.GitHub, t).Markdown == "local" && t.Reads.Count == 0);
        Check(updates.ReadCurrentReleaseNotes("2.1.0", "local", Source.GitHub, t) is { FromRelease: false, Markdown: "local" } &&
            t.Reads.SequenceEqual([Exact + Tag, Updates.CnbManifestUrl]));
    }

    private static void Workflow() {
        var updates = new LauncherSession().Updates;
        var t = new Transport { Json = _ => Release() };
        string ignored = Tag;
        var policy = DefaultPolicy;
        bool enabled = true, invalidate = false;
        int waits = 0, prompts = 0, saves = 0, refreshes = 0;
        var decision = LauncherUpdateChoice.Download;
        var actions = new LauncherUpdateCheckActions {
            ReadPolicy = () => policy,
            ReadIgnoredTag = () => ignored,
            SaveIgnoredTag = value => { saves++; ignored = value; },
            DeferredChanged = () => refreshes++,
            NoUpdate = _ => throw new Exception("Unexpected no-update notification"),
            AutomaticCheckEnabled = () => enabled,
            WaitForStartupNotice = () => { waits++; return true; },
            TakePreloaded = (_, _) => Release(),
            Prompt = (tag, source) => {
                Check(source == Source.Cnb && tag == Tag);
                prompts++;
                if (invalidate) updates.Deferred.Invalidate();
                return new(decision, Source.GitHub);
            }
        };
        LauncherUpdateSelection? Run(bool startup, JObject? selected = null) => updates.CheckForUpdates(
            updates.Deferred.Capture(policy), Version, startup, actions, t, selected);
        Check(Run(true) is null && prompts == 0 && waits == 0 && refreshes == 1 && t.Reads.Count == 0);
        var pending = updates.ReadDeferredUpdate(policy, Version)!;
        Check(Run(false, pending.Release) is { Source: Source.GitHub, Channel: Channel.Stable } &&
            ignored == "" && saves == 1 && prompts == 1 && updates.ReadDeferredUpdate(policy, Version) is null);
        decision = LauncherUpdateChoice.Defer;
        Check(Run(true) is null && prompts == 2 && waits == 1 && ignored == Tag && saves == 2);
        decision = LauncherUpdateChoice.Download;
        invalidate = true;
        Check(Run(false) is null && prompts == 3 && ignored == Tag && saves == 2);
        enabled = false;
        Check(Run(true) is null && prompts == 3 && waits == 1 && t.Reads.Count == 1);
        t.Json = _ => { policy = policy with { Channel = 1 }; return Release(); };
        Check(Run(false) is null && prompts == 3 && saves == 2);
    }

    private static void CheckHandoff() {
        var session = new LauncherSession();
        var updates = session.Updates;
        using var admission = updates.TryBeginCheck();
        int prompts = 0;
        var t = new Transport {
            Json = _ => {
                Check(updates.IsChecking && !updates.BlocksShellSwitch && updates.TryBeginCheck() is null);
                using var change = session.TrySwitch(ShellKind.Classic)!;
                change.Commit();
                return Release();
            }
        };
        var actions = new LauncherUpdateCheckActions {
            ReadPolicy = () => DefaultPolicy,
            AutomaticCheckEnabled = () => true,
            ReadIgnoredTag = () => "",
            SaveIgnoredTag = _ => { },
            DeferredChanged = () => { },
            NoUpdate = _ => throw new Exception("Unexpected no update"),
            WaitForStartupNotice = () => {
                Check(session.ActiveShell == ShellKind.Classic && !updates.BlocksShellSwitch);
                return true;
            },
            Prompt = (_, source) => {
                Check(session.ActiveShell == ShellKind.Classic && !session.IsSwitching && updates.BlocksShellSwitch);
                Check(session.TrySwitch(ShellKind.Modern, out var reason) is null && reason == updates.SwitchBlockReason && reason != null);
                if (++prompts == 2) throw new IOException("failed to present");
                return new(LauncherUpdateChoice.Download, source);
            }
        };
        var check = updates.Deferred.Capture(DefaultPolicy);
        Check(updates.CheckForUpdates(check, Version, true, actions, t) is not null);
        Check(prompts == 1 && !updates.BlocksShellSwitch && updates.IsChecking);
        Reject<IOException>(() => updates.CheckForUpdates(check, Version, false, actions, t, selected: Release()));
        Check(prompts == 2 && !updates.BlocksShellSwitch && updates.IsChecking);
    }

    private static void DecisionHandoff() {
        var session = new LauncherSession();
        var updates = session.Updates;
        for (int index = 0; index < 20; index++) {
            var target = session.ActiveShell == ShellKind.Modern ? ShellKind.Classic : ShellKind.Modern;
            using var change = session.TrySwitch(target)!;
            var pending = updates.BeginDecisionAsync().AsTask();
            using var cancel = new CancellationTokenSource();
            var dropped = updates.BeginDecisionAsync(cancel.Token).AsTask();
            Check(!pending.IsCompleted && !updates.BlocksShellSwitch);
            cancel.Cancel();
            Reject<OperationCanceledException>(() => dropped.GetAwaiter().GetResult());
            bool commit = index % 2 == 0;
            if (commit) change.Commit();
            Check(!pending.IsCompleted && !updates.BlocksShellSwitch);
            change.Dispose();
            using var first = pending.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(first.Shell == (commit ? change.Target : change.Source) && first.Shell == session.ActiveShell && !first.Replacing);
            var next = updates.BeginDecisionAsync().AsTask();
            Check(!next.IsCompleted && updates.BlocksShellSwitch);
            first.Dispose();
            using var second = next.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            first.Dispose();
            Check(updates.BlocksShellSwitch && second.Shell == session.ActiveShell && !session.IsSwitching);
        }
        Check(!updates.BlocksShellSwitch);
    }

    private static void TransferHandoff() {
        using var temp = new Temp();
        foreach (bool commit in new[] { true, false }) {
            var session = new LauncherSession();
            var updates = session.Updates;
            using var admission = updates.TryBeginCheck();
            var transferring = new TaskCompletionSource<LauncherSession.ShellSwitch>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Transport {
                Transfer = download => {
                    Check(updates.IsChecking && !updates.BlocksShellSwitch);
                    var change = session.TrySwitch(ShellKind.Classic) ?? throw new Exception("Transfer blocked switching");
                    File.WriteAllBytes(download.Target, Payload);
                    transferring.SetResult(change);
                }
            };
            int exits = 0;
            void StableOwner() {
                Check(updates.BlocksShellSwitch && !session.IsSwitching && updates.SwitchBlockReason!.Contains("替换"));
                Check(session.ActiveShell == (commit ? ShellKind.Classic : ShellKind.Modern));
                Check(session.TrySwitch(commit ? ShellKind.Modern : ShellKind.Classic) is null);
            }
            var installer = new Installer { Start = _ => StableOwner() };
            var actions = new LauncherUpdateInstallActions(() => false, () => false,
                () => { StableOwner(); return new Lease(StableOwner); }, () => { StableOwner(); exits++; });
            var task = Task.Run(() => updates.DownloadAndUpdate(new(Release(), Source.Cnb, Channel.Stable),
                temp.Root, Name, t, installer, actions));
            using var switching = transferring.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (commit) switching.Commit();
            Check(!task.IsCompleted && installer.Starts == 0 && exits == 0);
            switching.Dispose();
            task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(installer.Starts == 1 && exits == 1 && !updates.BlocksShellSwitch && t.Downloads.Count == 1);
        }
    }

    private static void Retry() {
        using var temp = new Temp();
        var updates = new LauncherSession().Updates;
        var installer = new Installer();
        foreach (var source in new[] { Source.Cnb, Source.GitHub }) {
            var t = new Transport { Json = _ => Release(Source.GitHub) };
            int attempts = 0;
            t.Transfer = download => {
                Check(download.Size == Payload.Length && download.Hash == Hash && download.Target == temp.Target);
                if (++attempts == 1) throw new IOException("first mirror unavailable");
                File.WriteAllBytes(download.Target, Payload);
            };
            string first = source == Source.Cnb ? Cnb : GitHub;
            string second = source == Source.Cnb ? GitHub : Cnb;
            Check(updates.DownloadUpdate(Release(source), temp.Target, t, installer) == Hash);
            Check(attempts == 2 && t.Downloads.Select(d => d.Url).SequenceEqual([first + Tag + "/" + Name, second + Tag + "/" + Name]));
            Check(t.Reads.Contains(Exact + Tag) == (source == Source.Cnb));
            File.Delete(temp.Target);

            attempts = 0;
            t.Text = url => (url.StartsWith(first, StringComparison.Ordinal) ? Hash : new string('0', 64)) + "  " + Name;
            Reject<InvalidDataException>(() => updates.DownloadUpdate(Release(source), temp.Target, t, installer));
            Check(attempts == 1 && !File.Exists(temp.Target));
        }
        var wrong = new Transport { Json = _ => Release(Source.GitHub, "v3.0.0") };
        Reject<InvalidDataException>(() => updates.ReleaseForDownloadSource(Release(), Source.GitHub, wrong));
        wrong.Json = _ => {
            var release = Release(Source.GitHub);
            release["assets"]![0]!["size"] = Payload.Length + 1;
            return release;
        };
        Reject<InvalidDataException>(() => updates.ReleaseForDownloadSource(Release(), Source.GitHub, wrong));
        Check(wrong.Reads.SequenceEqual([Exact + Tag, Exact + Tag]) && wrong.Downloads.Count == 0);
    }

    private static void Cancellation() {
        using var temp = new Temp();
        var updates = new LauncherSession().Updates;
        var installer = new Installer();
        var canceled = new OperationCanceledException("synthetic");
        var t = new Transport {
            Json = _ => throw new AggregateException(new IOException("wrapped", canceled)),
            List = _ => throw canceled, Transfer = _ => throw canceled
        };
        Check(ReferenceEquals(Reject<OperationCanceledException>(() =>
            updates.FindLatestReleaseForChannel(Version, Source.GitHub, Channel.Stable, t)), canceled));
        Check(ReferenceEquals(Reject<OperationCanceledException>(() => updates.GetPageReleases(Source.Cnb, Channel.Stable, t)), canceled));
        Check(ReferenceEquals(Reject<OperationCanceledException>(() => updates.ReadCurrentReleaseNotes("2.1.0", "local", Source.Cnb, t)), canceled));
        Check(ReferenceEquals(Reject<OperationCanceledException>(() => updates.DownloadUpdate(Release(), temp.Target, t, installer)), canceled));
        Check(t.Reads.Count == 4 && t.Downloads.Count == 1 && t.Logs == 0 && !File.Exists(temp.Target));
        t.Text = _ => throw new ThreadInterruptedException();
        Reject<ThreadInterruptedException>(() => updates.DownloadUpdate(Release(), temp.Target, t, installer));
        Check(t.Reads.Count == 5 && t.Downloads.Count == 1 && t.Logs == 0);

        using var stop = new CancellationTokenSource();
        t.Text = _ => { stop.Cancel(); return Hash + "  " + Name; };
        var late = Reject<OperationCanceledException>(() => updates.DownloadUpdate(Release(), temp.Target, t, installer, stop.Token));
        Check(late.CancellationToken == stop.Token && t.Reads.Count == 6 && t.Downloads.Count == 1);
        Reject<OperationCanceledException>(() => updates.GetPageReleases(Source.GitHub, Channel.Stable, t, stop.Token));
        Check(t.Reads.Count == 6);
    }

    private static void Installation() {
        using var temp = new Temp();
        var updates = new LauncherSession().Updates;
        const string stagedName = "PCL-Living-Fork-dev_edition.exe";
        string folder = Directory.CreateDirectory(LauncherRuntimePaths.UpdateFolder(temp.Root)).FullName;
        string staged = Path.Combine(folder, stagedName);
        File.WriteAllText(staged, "previous");
        bool reserved = false, stopped = false;
        var installer = new Installer { Start = file => { Check(reserved && file == staged); } };
        var t = new Transport();
        var actions = new LauncherUpdateInstallActions(() => false, () => false, () => {
            Check(!reserved);
            reserved = true;
            return new Lease(() => reserved = false);
        }, () => { Check(reserved && installer.Starts == 1); stopped = true; });
        var selection = new LauncherUpdateSelection(Release(), Source.Cnb, Channel.Stable);
        void Run(LauncherUpdateInstallActions ports, CancellationToken token = default) =>
            updates.DownloadAndUpdate(selection, temp.Root, stagedName, t, installer, ports, token);

        Reject<InvalidOperationException>(() => Run(actions with { DeletionActive = () => true }));
        Check(t.Reads.Count == 0);
        Reject<InvalidOperationException>(() => Run(actions with { DownloadsActive = () => true }));
        Reject<InvalidOperationException>(() => Run(actions with { ReserveShutdown = () => null }));
        Check(!reserved && !stopped && installer.Starts == 0 && File.ReadAllText(staged) == "previous");
        using var stop = new CancellationTokenSource();
        t.Transfer = download => { File.WriteAllBytes(download.Target, Payload); stop.Cancel(); };
        Reject<OperationCanceledException>(() => Run(actions, stop.Token));
        Check(!stopped && installer.Starts == 0 && Directory.GetFiles(folder).Length == 1 && File.ReadAllText(staged) == "previous");
        t.Transfer = download => File.WriteAllBytes(download.Target, Payload);
        Run(actions);
        Check(!reserved && stopped && installer.Starts == 1 && File.ReadAllBytes(staged).SequenceEqual(Payload) &&
            Directory.GetFiles(folder).Length == 1);

        stopped = false;
        installer.Start = _ => throw new IOException("helper failed");
        Reject<IOException>(() => Run(actions));
        Check(!reserved && !stopped && installer.Starts == 2 && Directory.GetFiles(folder).Length == 1);
    }

    private static void ReplacedDirectory() {
        using var temp = new Temp();
        var updates = new LauncherSession().Updates;
        var installer = new Installer();
        var t = new Transport { Transfer = download => {
            string directory = Path.GetDirectoryName(download.Target)!;
            Directory.Move(directory, directory + "-retired");
            Directory.CreateDirectory(directory);
            File.WriteAllText(download.Target, "foreign");
        } };
        var actions = new LauncherUpdateInstallActions(() => false, () => false,
            () => throw new Exception("unexpected reservation"), () => throw new Exception("unexpected shutdown"));
        Reject<IOException>(() => updates.DownloadAndUpdate(new(Release(), Source.Cnb, Channel.Stable), temp.Root, Name, t, installer, actions));
        Check(installer.Starts == 0 && t.Downloads.Count == 1 && File.ReadAllText(t.Downloads[0].Target) == "foreign");
    }

    private static void WindowsHelper() {
        int inspections = 0;
        var installer = new WindowsUpdateInstaller("Fixture", (_, _) => { inspections++; return false; });
        Check(!installer.HandleUpdateCommand([]) && !installer.HandleUpdateCommand(["--other-worker"]));
        Reject<InvalidDataException>(() => installer.HandleUpdateCommand(["--livingpcl-update"]));
        Reject<InvalidDataException>(() => installer.HandleUpdateCommand(["--livingpcl-update", "0", "old.exe", Hash]));
        string foreign = typeof(LauncherSession).Assembly.Location;
        using var input = File.OpenRead(foreign);
        string hash = Convert.ToHexStringLower(SHA256.HashData(input));
        Check(!installer.IsLivingExecutable(foreign));
        Check(Reject<Exception>(() => installer.ValidateExecutable(foreign, hash)).Message.Contains("PCL Living Fork"));
        Check(Reject<Exception>(() => installer.ValidateExecutable(foreign, Hash)).Message.Contains("SHA256"));
        if (!OperatingSystem.IsWindows()) Reject<PlatformNotSupportedException>(() => installer.BeginReplacement(foreign, hash));
        Check(inspections == 0);
    }

    private sealed class Transport : ILauncherUpdateTransport {
        internal readonly List<string> Reads = new();
        internal readonly List<LauncherUpdateDownload> Downloads = new();
        internal int Logs;
        internal Func<string, JObject> Json = _ => throw new IOException("unexpected release");
        internal Func<string, JArray> List = _ => throw new IOException("unexpected catalogue");
        internal Func<string, string> Text = _ => Hash + "  " + Name;
        internal Action<LauncherUpdateDownload> Transfer = d => File.WriteAllBytes(d.Target, Payload);
        public JObject ReadJson(string url, CancellationToken token) { Reads.Add(url); return Json(url); }
        public JArray ReadReleaseList(string url, CancellationToken token) { Reads.Add(url); return List(url); }
        public string ReadText(string url, CancellationToken token) { Reads.Add(url); return Text(url); }
        public void Download(LauncherUpdateDownload download, CancellationToken token) { Downloads.Add(download); Transfer(download); }
        public void Log(string message) => Logs++;
    }

    private sealed class Installer : ILauncherUpdateInstaller {
        internal int Starts;
        internal Action<string>? Start;
        public void ValidateExecutable(string staged, string expectedHash) {
            if (expectedHash != Hash || !File.ReadAllBytes(staged).SequenceEqual(Payload))
                throw new InvalidDataException("fixture payload did not match");
        }
        public void BeginReplacement(string staged, string expectedHash) {
            ValidateExecutable(staged, expectedHash);
            Starts++;
            Start?.Invoke(staged);
        }
    }

    private sealed class Temp : IDisposable {
        internal readonly string Root = DirectoryBinding.Capture(Directory.CreateTempSubdirectory("pcl-updates-").FullName).PhysicalPath;
        internal string Target => Path.Combine(Root, "fixture.exe");
        public void Dispose() => Directory.Delete(Root, true);
    }
    private sealed class Lease(Action release) : IDisposable {
        public void Dispose() => release();
    }
    private static void Check(bool passed, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(passed))] string? assertion = null) {
        if (!passed) throw new Exception(assertion);
    }
    private static T Reject<T>(Action action) where T : Exception {
        try { action(); } catch (T error) { return error; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
