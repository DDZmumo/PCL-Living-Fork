// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Security.Cryptography;
using PCLLF.Desktop.TestFixtures;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.MMCC.Core;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ManagedInstanceChangeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf-mmc-editor-").FullName;
    private string Folder => Path.Combine(root, "versions", "fixture");
    private string Ini => Path.Combine(Folder, "PCL", "Setup.ini");
    private static readonly IProgress<Transfer> Progress = new Silent();
    private sealed class Silent : IProgress<Transfer> { public void Report(Transfer value) { } }
    public void Dispose()
    {
        InstanceConfigProviders.FlushAndDisposeWithin(root);
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task ConfirmedComponentUsesExactPreviewAndRestoresItsUndoPoint()
    {
        var view = await ManagedInstanceFixture.Publish(root);
        var editor = await ManagedInstances.OpenEditorAsync(view, default);
        Assert.False(editor.Components.Single(row => row.Uid == "net.minecraft").CanDisable);
        await Assert.ThrowsAsync<IOException>(() => editor.PreviewAsync(new("net.minecraft", Enabled: false), [], null, null, default));
        var candidate = await editor.PreviewAsync(new("fixture.custom", Enabled: false), [], null, null, default);
        Assert.True(candidate.CanCommit, candidate.Result.Failure);
        var digest = candidate.Result.Preview!.CandidateSha256;
        await Assert.ThrowsAsync<IOException>(() => candidate.CommitAsync(new string('0', 64), 2, Progress, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => candidate.CommitAsync(digest, 2, Progress, new(true)));
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        await candidate.CommitAsync(digest, 2, Progress, default);
        await Assert.ThrowsAsync<IOException>(() => candidate.CommitAsync(digest, 2, Progress, default));
        var changed = ManagedInstances.Read(view.Owner, default);
        Assert.Equal(2, changed.Details!.Generation);
        var row = (await ManagedInstances.ComponentsAsync(changed, default)).Single(item => item.Uid == "fixture.custom");
        Assert.False(row.Enabled);
        Assert.True(row.Overridden);
        var point = Assert.Single(await ManagedInstances.HistoryAsync(changed, default));
        await Assert.ThrowsAsync<IOException>(() => ManagedInstances.RestoreAsync(changed,
            point with { ManifestSha256 = new string('0', 64) }, default));
        await ManagedInstances.RestoreAsync(changed, point, default);
        var restored = ManagedInstances.Read(view.Owner, default);
        Assert.Equal(3, restored.Details!.Generation);
        Assert.True((await ManagedInstances.ComponentsAsync(restored, default)).Single(item => item.Uid == "fixture.custom").Enabled);
    }

    [Fact]
    public async Task EditedPatchAndPreferencesInvalidateProposalWithoutChangingPublication()
    {
        var view = await ManagedInstanceFixture.Publish(root);
        var editor = await ManagedInstances.OpenEditorAsync(view, default);
        string path = Path.Combine(root, "fixture.json");
        File.WriteAllText(path, editor.Patches["fixture.custom"].Replace("fixture.Custom", "fixture.Modification"));
        var (text, fact) = MmcComponentInputs.ReadPatchFile(path);
        var proposal = await editor.PreviewAsync(new("fixture.custom", PatchContentUtf8: text), [], fact, null, default);
        Assert.True(proposal.CanCommit, proposal.Result.Failure);
        var digest = proposal.Result.Preview!.CandidateSha256;
        File.AppendAllText(path, " ");
        await Assert.ThrowsAsync<IOException>(() => proposal.CommitAsync(digest, 1, Progress, default));
        File.WriteAllText(path, text);
        File.WriteAllText(Ini, "UserNote:changed\n");
        await Assert.ThrowsAsync<IOException>(() => proposal.CommitAsync(digest, 1, Progress, default));
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        Assert.Equal(view.Details!.PrimarySha256, ManagedInstances.Read(view.Owner, default).Details!.PrimarySha256);
    }

    [Fact]
    public async Task PreferencesValidateBeforeSinglePublicationPreservingOtherKeysAndStaleDrafts()
    {
        var view = await ManagedInstanceFixture.Publish(root);
        File.WriteAllText(Ini, "UserNote:preserve\n");
        var original = File.ReadAllBytes(Ini);
        var editor = ManagedInstances.Preferences(view, default);
        var draft = editor.Original with { Jvm = MmcPreferenceSource.Custom, JvmArguments = "-Dfixture=1",
            Memory = MmcPreferenceSource.Custom, MemoryStep = 17, Window = MmcPreferenceSource.Custom,
            Width = "1024", Height = "576", Fullscreen = true };
        Assert.Throws<InvalidDataException>(() => editor.Save(draft with { Width = "999999" }, default));
        foreach (string separator in new[] { "\0", "\n", "\r", "\r\n", "\v", "\f", "\u0085", "\u2028", "\u2029" })
        {
            Assert.Throws<InvalidDataException>(() => editor.Save(draft with {
                JvmArguments = "-Dfixture=1" + separator + "VersionAdvanceRun:inert"
            }, default));
            Assert.Equal(original, File.ReadAllBytes(Ini));
        }
        Assert.Throws<InvalidDataException>(() => editor.Save(draft with { Width = "1024\u2028" }, default));
        Assert.Throws<InvalidDataException>(() => editor.Save(draft with {
            Java = MmcPreferenceSource.Custom, JavaRange = "\u0085[8, 22)"
        }, default));
        Assert.ThrowsAny<OperationCanceledException>(() => editor.Save(draft, new(true)));
        Assert.Equal(original, File.ReadAllBytes(Ini));
        editor.Save(draft, default);
        var after = File.ReadAllBytes(Ini);
        Assert.Equal(draft, ManagedInstances.Preferences(view, default).Original);
        Assert.Contains("UserNote:preserve", File.ReadAllText(Ini));
        Assert.Throws<IOException>(() => editor.Save(editor.Original, default));
        Assert.Equal(after, File.ReadAllBytes(Ini));
    }

    [Fact]
    public async Task EditingWindowSizePreservesMaximizeUntilExplicitlyChanged()
    {
        var view = await ManagedInstanceFixture.Publish(root);
        File.WriteAllText(Ini, "MmcWindowMode:Custom\nMmcWindowWidth:900\nMmcWindowHeight:500\nMmcWindowMaximized:1\n");
        var editor = ManagedInstances.Preferences(view, default);
        Assert.True(editor.Original.Maximized);
        editor.Save(editor.Original with { Width = "1000", Height = "600" }, default);
        Assert.Contains("MmcWindowMaximized:1", File.ReadAllText(Ini));
        editor = ManagedInstances.Preferences(view, default);
        Assert.True(editor.Original.Maximized);
        editor.Save(editor.Original with { Maximized = false }, default);
        Assert.False(ManagedInstances.Preferences(view, default).Original.Maximized);
    }

    [Fact]
    public async Task NoCommandExecutionOrImportedTrustForPlanOnlyOrUnattendedLaunch()
    {
        var view = await ManagedInstanceFixture.Publish(root, command: true);
        var details = view.Details!;
        var selection = new DesktopManagedSelection(root, "fixture", details.Id, details.Generation, details.PrimarySha256, details.GameLeaf);
        var prefs = ManagedInstances.Preferences(view, default);
        Assert.Equal(1, prefs.PackageCommandCount);
        var primary = MmcSavedSourceStore.ReadPrimary(MmcInstancePaths.Resolve(Folder));
        var configuration = MmcInstanceLaunchPreferences.ReadPackage(MmcInstancePaths.Resolve(Folder), primary.Definition);
        var review = MmcPackageCommands.Capture(configuration)!;
        File.WriteAllText(Ini, "MmcPackageCommandConfirmed:" + review.Fingerprint + "\n");
        var account = new MmcRuntimeAccountSnapshot("Fixture", "fixture", "test-only", "test-only", "legacy", "{}");
        foreach (bool planOnly in new[] { true, false })
        {
            var login = new DesktopManagedLogin(AccountProvider.Offline, account, LaunchAccess.Demo, () => { }) {
                ReviewPackageCommands = planOnly ? (_, _) => throw new InvalidOperationException("Unexpected review") : null
            };
            var refused = await Assert.ThrowsAsync<ManagedGameDecisionRequiredException>(() =>
                InstalledGameService.LaunchDesktopManagedAsync(new(), selection,
                    new("fixture", "Fixture", Path.Combine(root, "nonexistent", "java.exe")), login, planOnly, default));
            Assert.Equal(ManagedGameDecision.Commands, refused.Required);
        }
        Assert.False(Directory.Exists(Path.Combine(Folder, "PCL", "MmcCommands")));
    }

    [Fact]
    public void CommandReviewIsActiveOnlyOrderedAndRedacted()
    {
        const string secret = "fixture-secret";
        var cfg = new MmcConfiguration(MmcConfigurationFormat.Legacy, ImmutableDictionary<string, string>.Empty
            .Add("PreLaunchCommand", secret).Add("WrapperCommand", "template").Add("PostExitCommand", "after"));
        Assert.Null(MmcPackageCommands.Capture(cfg));
        cfg = cfg with { Values = cfg.Values.Add("OverrideCommands", "true") };
        var review = MmcPackageCommands.Capture(cfg, [secret])!;
        Assert.Equal(["PreLaunchCommand", "PostExitCommand", "WrapperCommand"], review.Entries.Select(e => e.Stage));
        Assert.DoesNotContain(secret, review.Entries[0].RedactedCommand);
        Assert.DoesNotContain("template", review.ToString());
        Assert.NotEqual(review.Fingerprint, MmcPackageCommands.Capture(cfg with { Values = cfg.Values.Remove("PostExitCommand") }, [secret])!.Fingerprint);
    }

    [Fact]
    public async Task SizeLimitCoversCacheHitsAndMergedTransfers()
    {
        byte[] bytes = "fixture"u8.ToArray();
        var path = Path.Combine(root, "cached");
        File.WriteAllBytes(path, bytes);
        var cached = new Fetch("https://libraries.minecraft.net/fixture", path, Convert.ToHexString(SHA256.HashData(bytes)));
        var limited = cached with { MaximumBytes = bytes.Length - 1 };
        await Assert.ThrowsAsync<IOException>(() => Downloads.GetAsync(limited, default));
        await Assert.ThrowsAsync<IOException>(() => Downloads.Batch([limited, cached with { Size = bytes.Length }], 2, Progress, default));
        await Downloads.GetAsync(cached with { MaximumBytes = bytes.Length }, default);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ReplacingDirectoryWithIdenticalBytesRetiresTheEditor()
    {
        var view = await ManagedInstanceFixture.Publish(root);
        var preferences = ManagedInstances.Preferences(view, default);
        // Keep the same name and bytes, changing just the active directory identity.
        var game = ManagedInstances.ExistingDirectory(view, MmcPathRole.Game, default);
        var retired = Path.Combine(root, "retired-game");
        Directory.Move(game, retired);
        Directory.CreateDirectory(Path.Combine(game, "config"));
        File.Copy(Path.Combine(retired, "config", "test.cfg"), Path.Combine(game, "config", "test.cfg"));
        await Assert.ThrowsAsync<IOException>(() => ManagedInstances.OpenEditorAsync(view, default));
        Assert.Throws<IOException>(() => ManagedInstances.Preferences(view, default));
        Assert.Throws<IOException>(() => preferences.Save(preferences.Original with { Fullscreen = true }, default));
    }

    // Opt in only with a locally trusted JDK 21. The Java version probe is the
    // only process permitted during either test. No fixture command or JAR is run.
    private sealed class JavaFixtureFactAttribute : FactAttribute
    {
        public JavaFixtureFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")))
                Skip = "Set PCLLF_MMC_TEST_JAVA to a trusted Windows JDK 21 java.exe.";
        }
    }

    [JavaFixtureFact]
    public async Task DeclaredJavaVariantRequiresExplicitAdoptionAndPreservesUndo()
    {
        var java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        var view = await ManagedInstanceFixture.Publish(root);
        var runtime = new JavaRuntime(java, 21, "x86_64") { ProbedVersion = new Version(21, 0) };
        var preview = await ManagedInstances.PreviewVariantAsync(view, runtime, default);
        Assert.Equal(21, preview.Environment.JavaMajor);
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preview.AdoptAsync(2, Progress, new(true)));
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        await preview.AdoptAsync(2, Progress, default);
        var current = ManagedInstances.Read(view.Owner, default);
        Assert.Equal(2, current.Details!.Generation);
        Assert.Contains("Java 21", current.Details.PublishedRuntime);
        Assert.Single(await ManagedInstances.HistoryAsync(current, default));
    }

    [JavaFixtureFact]
    public async Task InteractiveCommandDeclineAndChangedSettingsStopBeforeAnyStage()
    {
        var java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        var view = await ManagedInstanceFixture.Publish(root, command: true, javaMajor: 21);
        var details = view.Details!;
        var selection = new DesktopManagedSelection(root, "fixture", details.Id, details.Generation, details.PrimarySha256, details.GameLeaf);
        var account = new MmcRuntimeAccountSnapshot("Fixture", "fixture", "test-only", "test-only", "legacy", "{}");
        var owner = new LauncherSession();
        int prompts = 0;
        var maximize = new List<bool>();
        Task Attempt(bool acceptStale) => InstalledGameService.LaunchDesktopManagedAsync(owner, selection,
            new("fixture", "Fixture", java, Decision: DependencyAction.Continue) { UseInstanceWindow = true },
            new DesktopManagedLogin(AccountProvider.Offline, account, LaunchAccess.Demo, () => { }) {
                Fullscreen = !acceptStale, MaximizeWindow = acceptStale, OnWindowResolved = maximize.Add,
                ReviewPackageCommands = (review, _) =>
                {
                    prompts++;
                    Assert.Equal("PreLaunchCommand", Assert.Single(review.Entries).Stage);
                    if (acceptStale) File.WriteAllText(Ini, "UserNote:stale\n");
                    return Task.FromResult(acceptStale);
                }
            }, false, default);
        const string window = "MmcWindowMode:Custom\nMmcWindowWidth:900\nMmcWindowHeight:500\nMmcWindowMaximized:True\n";
        File.WriteAllText(Ini, window);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Attempt(false));
        Assert.False(owner.Instances.IsAnyLocked);
        File.WriteAllText(Ini, window + "MmcWindowFullscreen:True\n");
        await Assert.ThrowsAsync<IOException>(() => Attempt(true));
        Assert.Equal(2, prompts);
        Assert.Equal([true, false], maximize);
        Assert.False(owner.Instances.IsAnyLocked);
        Assert.False(Directory.Exists(Path.Combine(Folder, "PCL", "MmcCommands")));
        Assert.False(Directory.Exists(Path.Combine(Folder, "PCL", "MmcSessions")));
    }
}
