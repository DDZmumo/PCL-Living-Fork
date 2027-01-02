// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Security.Cryptography;
using PCLLF.Desktop.TestFixtures;
using PCLLF.Desktop.Platform;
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

    // Opt in only with a locally trusted JDK 21. The process fixture below
    // builds a small local class. No downloaded game or package command runs.
    private sealed class JavaFixtureFactAttribute : FactAttribute
    {
        public JavaFixtureFactAttribute(bool windowsOnly = false)
        {
            if (windowsOnly && !OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")))
                Skip = "Requires a supported host and PCLLF_MMC_TEST_JAVA pointing at a trusted JDK 21 executable.";
        }
    }

    [Fact]
    public async Task ImportDoesNotUseUnconfirmedRuntimeOrCreateInstance()
    {
        var archive = ManagedInstanceFixture.CreateArchive(root);
        var before = File.ReadAllBytes(archive);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Modpacks.Install(archive, root, "fixture", 1, Progress, new(true), []));
        var untrusted = new JavaRuntime(Path.Combine(root, "untrusted"), 21, DesktopTarget.Current.JavaArch);
        var error = await Assert.ThrowsAsync<IOException>(() =>
            Modpacks.Install(archive, root, "fixture", 1, Progress, default, [untrusted]));
        Assert.Contains("Java", error.Message);
        Assert.False(Directory.Exists(Folder));
        Assert.Equal(before, File.ReadAllBytes(archive));
    }

    [Fact]
    public async Task RepairRequiresFreshReviewAndPreservesExternallyEditedJson()
    {
        var view = await ManagedInstanceFixture.Publish(root);
        var projection = Path.Combine(Folder, "fixture.json");
        File.AppendAllText(projection, " ");
        var changed = ManagedInstances.Read(view.Owner, default);
        Assert.Equal(ManagedStatus.ChangedProjection, changed.Status);
        var first = await ManagedInstances.PreviewRepair(changed, default);
        Assert.NotNull(first.Difference);
        await Assert.ThrowsAsync<IOException>(() => first.Apply(null, 1, Progress, default));
        File.AppendAllText(projection, "  ");
        var external = File.ReadAllBytes(projection);
        await Assert.ThrowsAsync<IOException>(() => first.Apply(first.Difference.ObservedProjectionSha256, 1, Progress, default));
        Assert.Equal(external, File.ReadAllBytes(projection));
        var current = await ManagedInstances.PreviewRepair(ManagedInstances.Read(view.Owner, default), default);
        await current.Apply(current.Difference!.ObservedProjectionSha256, 1, Progress, default);
        Assert.Equal(external, File.ReadAllBytes(Path.Combine(Folder, current.Difference.BackupRelativePath)));
        Assert.Equal(MmcInstanceInspector.Read(Folder).Definition!.InstalledProjection!.OutputJsonSha256,
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(projection))));
        var rebuilt = ManagedInstances.Read(view.Owner, default);
        Assert.Equal(ManagedStatus.Consistent, rebuilt.Status);
        Assert.True(rebuilt.Details!.Generation > view.Details!.Generation);
        File.Delete(projection);
        var missing = await ManagedInstances.PreviewRepair(ManagedInstances.Read(view.Owner, default), default);
        Assert.Null(missing.Difference);
        await missing.Apply(null, 1, Progress, default);
        Assert.Equal(MmcInstanceInspector.Read(Folder).Definition!.InstalledProjection!.OutputJsonSha256,
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(projection))));
        Assert.Equal(ManagedStatus.Consistent, ManagedInstances.Read(view.Owner, default).Status);
    }

    [Fact]
    public void ManagedReleasesUseExactProviderFileIdAndOriginalDigest()
    {
        string sha1 = new('a', 40), sha512 = new('f', 128);
        var file = new MmcPlatformReleaseFile("4100123", "sample.zip",
            "https://edge.forgecdn.net/files/4100/123/sample.zip", 129, sha1, null);
        var cf = new MmcPlatformReleaseDescriptor(ResourcePlatforms.CurseForge,
            "CurseForge:123", "123", "4100123", file, new string('c', 64));
        CatalogFile entry = Assert.IsType<CatalogFile>(DesktopPackUpdate.ManagedFile(cf));
        Assert.Equal("cf:123", entry.ProjectKey);
        Assert.Equal(sha1, entry.Hash);
        Assert.Equal("4100123", entry.Download("new.zip").CurseForgeFileId);
        Assert.Null(DesktopPackUpdate.ManagedFile(cf with { VersionId = "4100124" }));
        Assert.Null(DesktopPackUpdate.ManagedFile(cf with { File = file with { Sha1 = null } }));
        Assert.ThrowsAny<IOException>(() => DesktopPackUpdate.ManagedFile(cf with
        {
            File = file with { DownloadUrl = "https://edge.forgecdn.net/files/4100/124/sample.zip" }
        }));
        var mr = new MmcPlatformReleaseDescriptor(ResourcePlatforms.Modrinth, "Modrinth:123", "123", "RevA",
            file with { FileId = "sha512:" + sha512, Sha512 = sha512,
                DownloadUrl = "https://cdn.modrinth.com/data/123/versions/RevA/sample.zip" }, new string('d', 64));
        var candidate = Assert.IsType<CatalogFile>(DesktopPackUpdate.ManagedFile(mr));
        Assert.Equal("123", candidate.ProjectKey);
        Assert.Equal(sha512, candidate.Hash);
        Assert.Null(candidate.Download("new.zip").CurseForgeFileId);
        Assert.Null(DesktopPackUpdate.ManagedFile(mr with { ProjectId = "456" }));
        Assert.Null(DesktopPackUpdate.ManagedFile(mr with { File = mr.File with { FileName = "sample.mrpack" } }));
        Assert.Null(DesktopPackUpdate.ManagedFile(mr with { File = mr.File with { Sha512 = null } }));
        var big = new Fetch(file.DownloadUrl, "new.zip", sha1, 2L << 30)
            { MaximumBytes = MmcPlatformOriginCodec.MaximumPackageBytes };
        Assert.Equal(1L << 30, big.ReadBudget);
        Assert.Equal(2L << 30, (big with { VerifiedManagedArchive = true }).ReadBudget);
        Assert.Equal(100, (big with { VerifiedManagedArchive = true, MaximumBytes = 100 }).ReadBudget);
        Assert.Equal(1L << 30, (big with { VerifiedManagedArchive = true, Size = null }).ReadBudget);
    }

    [JavaFixtureFact]
    public async Task ManagedUpdateBindsConfirmationToPlanAndRestoresPersonalChanges()
    {
        var java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var runtime = await new JavaDiscovery().ProbeAsync(java, ct);
        var original = ManagedInstanceFixture.CreateArchive(root);
        var indexes = Directory.CreateDirectory(Path.Combine(root, "assets", "indexes"));
        File.WriteAllBytes(Path.Combine(indexes.FullName, "fixture.json"), ManagedInstanceFixture.Index);
        await Modpacks.Install(original, root, "fixture", 1, Progress, ct, [runtime]);
        var game = Assert.Single(new InstanceService().Scan(root, ct));
        var state = new DesktopPackUpdate(game, ct);
        var config = Path.Combine(Folder, state.Managed.Details!.GameLeaf, "config");
        var local = Path.Combine(config, "test.cfg");
        var added = Path.Combine(config, "new.cfg");
        File.WriteAllText(local, "mine");
        var revised = ManagedInstanceFixture.CreateArchive(root, revised: true);
        Assert.False(state.Online);
        Assert.True((await state.InspectManagedZip(original, ct)).Original);
        Assert.False((await state.InspectManagedZip(revised, ct)).Original);
        await Assert.ThrowsAsync<IOException>(() => state.OriginCandidates(revised, ct, ResourcePlatforms.CurseForge,
            "123", "456"));
        await Assert.ThrowsAsync<IOException>(() => state.OriginCandidates(original, ct, ResourcePlatforms.Modrinth,
            "MissingVersion", ""));
        string temporary;
        await using (var candidate = await state.PrepareManaged(revised, null, [runtime], 1, Progress, ct))
        {
            var preview = candidate.Preview;
            temporary = preview.WorkingRoot;
            Assert.NotEmpty(preview.Files);
            Assert.Empty(preview.Errors);
            await Assert.ThrowsAsync<IOException>(() => candidate.Apply(new string('0', 64), Progress, ct));
            Assert.False(File.Exists(added));
            Assert.Equal("mine", File.ReadAllText(local));
            var choices = preview.Files.Where(f => f.CanChoose && !f.MergeConfiguration)
                .Select(f => new MmcPackageFileDecision(f.ChangeId, f.RelativePath.EndsWith("test.cfg")
                    ? PackUpdateChoice.PreservePersonal : PackUpdateChoice.UseAuthor)).ToArray();
            await candidate.Choose(preview.PreviewSha256, new([], [.. choices]), ct);
            Assert.False(candidate.Preview.RequiresChoices);
            await candidate.Apply(candidate.Preview.PreviewSha256, Progress, ct);
        }
        Assert.False(Directory.Exists(temporary));
        Assert.Equal("mine", File.ReadAllText(local));
        Assert.Equal("added", File.ReadAllText(added));
        var updated = ManagedInstances.Read(game, ct);
        Assert.Equal(2, updated.Details!.Generation);
        await ManagedInstances.RestoreAsync(updated, Assert.Single(await ManagedInstances.HistoryAsync(updated, ct)), ct);
        Assert.False(File.Exists(added));
        Assert.Equal("mine", File.ReadAllText(local));
        Assert.Equal(3, ManagedInstances.Read(game, ct).Details!.Generation);
    }

    [JavaFixtureFact]
    public async Task LocalPrismArchiveRunsInOwnedJvmAndLeavesSourceIntact()
    {
        var java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var (instance, archive, sourceBytes) = await PreparePrismFixtureAsync(java, ct);
        var selection = Assert.IsType<DesktopManagedSelection>(instance.ManagedSelection);
        var session = new LauncherSession();
        var options = new InstalledGameOptions("fixture", "Fixture", java, Decision: DependencyAction.Continue);
        var account = new MmcRuntimeAccountSnapshot("Fixture", "00000000000000000000000000000001",
            "test-only", "test-only", "legacy", "{}");
        var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var login = new DesktopManagedLogin(AccountProvider.Offline, account, LaunchAccess.Demo, () => { })
        {
            Output = (_, line) => output.Enqueue(line.ToString())
        };
        var result = await InstalledGameService.LaunchDesktopManagedAsync(session, selection, options, login, false, ct);
        Assert.True(result.Started);
        Assert.True(result.ExitCode == 0, string.Join("\n", output));
        Assert.Contains(output, line => line.Contains("fixture stderr"));
        Assert.Equal("ok", File.ReadAllText(Path.Combine(Folder, selection.GameRootLeaf, "fixture-finished")));
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Equal(sourceBytes, File.ReadAllBytes(archive));
        Assert.True(result.Managed!.HostSupportsExecution);
        Assert.Equal(DesktopTarget.Current.MinecraftOS, result.Managed.OperatingSystem);
    }

    [DesktopSkinTests.WorkerFact]
    public async Task InstalledWorkerUsesManagedOfflineAccountAndDemo()
    {
        var java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var (instance, archive, source) = await PreparePrismFixtureAsync(java, ct);
        var selection = Assert.IsType<DesktopManagedSelection>(instance.ManagedSelection);
        File.WriteAllText(Path.Combine(Folder, selection.GameRootLeaf, "check-skin"), "");
        var session = new LauncherSession();
        var log = new GameLogBuffer();
        var launcher = new GameLaunchService(session, new JavaDiscovery())
        {
            Skins = DesktopSkinTests.Fixture(Path.Combine(root, "skins"), Environment.GetEnvironmentVariable("PCLLF_TEST_SKIN_HOST"))
        };
        var code = await launcher.RunAsync(instance, java, "Fixture", log, ct,
            new(OfflineUuid: DesktopSkinTests.Id, Access: LaunchAccess.Demo));
        string output = log.Snapshot();
        Assert.True(code == 0, output);
        Assert.Contains("fixture skin ready", output);
        Assert.DoesNotContain("本地皮肤服务不可用", output);
        Assert.DoesNotContain("http://127.0.0.1:", output);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Equal(source, File.ReadAllBytes(archive));
    }

    private async Task<(Instance, string, byte[])> PreparePrismFixtureAsync(string java, CancellationToken ct)
    {
        var compiler = new System.Diagnostics.ProcessStartInfo(java)
        {
            UseShellExecute = false, WorkingDirectory = root, RedirectStandardError = true,
            ArgumentList = { "-m", "jdk.compiler/com.sun.tools.javac.Main", "-d", ".", "Custom.java" }
        };
        File.WriteAllText(Path.Combine(root, "Custom.java"), """
            package fixture;
            public final class Custom {
                public static void main(String[] args) throws Exception {
                    if (!"1".equals(System.getProperty("fixture"))) throw new IllegalStateException("JVM args");
                    if (!java.nio.file.Files.exists(java.nio.file.Path.of("config/test.cfg"))) throw new IllegalStateException("cwd");
                    if (java.nio.file.Files.exists(java.nio.file.Path.of("check-skin"))) {
                        if (!java.util.Arrays.asList(args).contains("--demo")) throw new IllegalStateException("demo missing");
                        if (!"client".equals(System.getProperty("authlibinjector.side"))) throw new IllegalStateException("agent missing");
                        if (!System.getProperty("os.name").startsWith("Windows") &&
                            "WINDOWS-ROOT".equals(System.getProperty("javax.net.ssl.trustStoreType")))
                            throw new IllegalStateException("unsupported trust store");
                        System.out.println("fixture skin ready");
                    }
                    System.out.println("Created: 32x32 textures/test-atlas");
                    System.err.println("fixture stderr");
                    Thread.sleep(400);
                    java.nio.file.Files.writeString(java.nio.file.Path.of("fixture-finished"), "ok");
                }
            }
            """);
        using (var javac = System.Diagnostics.Process.Start(compiler)!)
        {
            var diagnostics = javac.StandardError.ReadToEndAsync(ct);
            await javac.WaitForExitAsync(ct);
            Assert.True(javac.ExitCode == 0, await diagnostics);
        }
        using var jar = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(jar, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            using var file = zip.CreateEntry("fixture/Custom.class").Open();
            file.Write(File.ReadAllBytes(Path.Combine(root, "fixture", "Custom.class")));
        }
        var archive = ManagedInstanceFixture.CreateArchive(root, testJar: jar.ToArray());
        var sourceBytes = File.ReadAllBytes(archive);
        var runtime = await new JavaDiscovery().ProbeAsync(java, ct);
        var indexes = Directory.CreateDirectory(Path.Combine(root, "assets", "indexes"));
        File.WriteAllBytes(Path.Combine(indexes.FullName, "fixture.json"), ManagedInstanceFixture.Index);
        await Modpacks.Install(archive, root, "fixture", 1, Progress, ct, [runtime]);
        var instance = Assert.Single(new InstanceService().Scan(root, ct));
        Assert.Null(instance.Problem);
        return (instance, archive, sourceBytes);
    }

    [JavaFixtureFact]
    public async Task DeclaredJavaVariantRequiresExplicitAdoptionAndPreservesUndo()
    {
        var java = Environment.GetEnvironmentVariable("PCLLF_MMC_TEST_JAVA")!;
        var view = await ManagedInstanceFixture.Publish(root);
        var runtime = new JavaRuntime(java, 21, DesktopTarget.Current.JavaArch) { ProbedVersion = new Version(21, 0) };
        var preview = await ManagedInstances.PreviewVariantAsync(view, runtime, default);
        Assert.Equal(21, preview.Environment.JavaMajor);
        Assert.Equal(DesktopTarget.Current.MinecraftOS, preview.Environment.OperatingSystem);
        Assert.True(DesktopTarget.Current.MatchesArchitecture(preview.Environment.Architecture));
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preview.AdoptAsync(2, Progress, new(true)));
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        await preview.AdoptAsync(2, Progress, default);
        var current = ManagedInstances.Read(view.Owner, default);
        Assert.Equal(2, current.Details!.Generation);
        Assert.Contains("Java 21", current.Details.PublishedRuntime);
        Assert.Single(await ManagedInstances.HistoryAsync(current, default));
    }

    [JavaFixtureFact(windowsOnly: true)]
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
