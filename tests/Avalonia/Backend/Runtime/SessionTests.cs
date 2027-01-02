// SPDX-License-Identifier: MPL-2.0
using MeloongCore;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

// Cleanup and backup relocation exclude other launcher sessions of the same user.
[CollectionDefinition("Instance admission", DisableParallelization = true)]
public sealed class InstanceAdmissionCollection;

[Collection("Instance admission")]
public sealed class SessionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ava-session-").FullName;
    private readonly LauncherSession session = new();
    private readonly Instance game;

    public SessionTests()
    {
        game = new(root, "vanilla", "1.20.1", null);
        Directory.CreateDirectory(game.Folder);
    }
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task TwoHostsProtectSharedDataAndReleaseIncompleteGroups()
    {
        var peer = new LauncherSession();
        var other = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var shared = Directory.CreateDirectory(Path.Combine(root, "存档 shared")).FullName;
        var alias = Path.Combine(shared, ".");
        if (!OperatingSystem.IsWindows())
        {
            alias = Path.Combine(root, "alias");
            Directory.CreateSymbolicLink(alias, shared);
        }
        using var launch = session.Instances.TryReserve(InstanceOperation.Launch, game.Folder, shared);
        Assert.NotNull(launch);
        Assert.False(session.Instances.IsLocked(shared, launch));
        Assert.True(peer.Instances.IsLocked(alias));
        Assert.Null(peer.Instances.TryReserve(InstanceOperation.Update, other, alias));
        Assert.Null(peer.Instances.TryReserve(InstanceOperation.Delete, game.Folder));
        Assert.False(peer.TryBeginCleanup());
        using var independent = session.Instances.TryReserve(InstanceOperation.Install, other);
        Assert.NotNull(independent);
        var child = new RedoableWorker(() => { });
        Assert.True(session.Instances.TryAcquireGroup(child, true, [shared], launch));
        await Task.Run(launch.Dispose);
        Assert.Null(peer.Instances.TryReserve(InstanceOperation.Restore, alias));
        using var next = peer.Instances.TryReserve(InstanceOperation.Delete, game.Folder);
        Assert.NotNull(next);
        launch.Dispose();
        Assert.True(session.Instances.IsLocked(game.Folder));
        session.Instances.Release(child, shared);
        Assert.False(peer.Instances.IsLocked(shared));
        next.Dispose();
        independent.Dispose();
        using var move = peer.Instances.TryReserve(InstanceOperation.MoveBackups);
        Assert.NotNull(move);
        Assert.True(session.Instances.IsLocked(other));
        Assert.Null(session.Instances.TryReserve(InstanceOperation.Snapshot, other));
        Assert.False(session.TryBeginCleanup());
        move.Dispose();
        using var recovered = session.Instances.TryReserve(InstanceOperation.Clone, other, alias);
        Assert.NotNull(recovered);
        Assert.Empty(Directory.EnumerateFileSystemEntries(shared));
    }

    [Fact]
    public async Task IndependentHostWaitsForRollbackEvenAfterCancellation()
    {
        var peer = new LauncherSession();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finish = new ManualResetEventSlim();
        var worker = new RedoableWorker(() =>
        {
            started.TrySetResult();
            finish.Wait(TimeSpan.FromSeconds(12));
        });
        Assert.True(session.Instances.TryStart(worker, true, [game.Folder], () => done.TrySetResult()));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            worker.Cancel();
            Assert.False(peer.Instances.TryAcquire(new RedoableWorker(() => { }), game.Folder));
        }
        finally { finish.Set(); }
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var recovered = peer.Instances.TryReserve(InstanceOperation.Install, game.Folder);
        Assert.NotNull(recovered);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"Collections\":[]}")]
    [InlineData("{\"Games\":\"incompatible\"}")]
    public async Task FailedWorkspaceLoadKeepsOriginalBytesAfterStartup(string contents)
    {
        string path = Path.Combine(root, "workspace.json");
        File.WriteAllText(path, contents);
        var bytes = File.ReadAllBytes(path);
        var runtime = new DesktopRuntime(new(root, "", true), WorkspaceData.Load(path), session, new Catalog((_, _) => [game]));
        Assert.True(await runtime.RefreshAsync(default));
        Assert.Throws<IOException>(() => runtime.Save("", "Steve", true, false));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void AStaleProcessCannotReplaceNewerProfile()
    {
        var path = Path.Combine(root, "workspace.json");
        var first = WorkspaceData.Load(path);
        var beforeCreate = WorkspaceData.Load(path);
        first.Save();
        Assert.Throws<IOException>(beforeCreate.Save);
        var stale = WorkspaceData.Load(path);
        first.Collections.Add("保留");
        first.Save();
        Assert.Throws<IOException>(stale.Save);
        Assert.Contains("保留", WorkspaceData.Load(path).Collections);
    }

    [Fact]
    public async Task CompletingAnInstallHonorsNavigationAndNewerChoices()
    {
        var other = new Instance(root, "installed", "1.20.1", null);
        Directory.CreateDirectory(other.Folder);
        var runtime = new DesktopRuntime(new(root, "", true), new(), session, new Catalog((_, _) => [game, other]));
        Assert.True(await runtime.RefreshAsync(default));
        var original = runtime.CaptureSelection();
        Assert.True(runtime.Select(other));
        Assert.True(runtime.Select(game));
        Assert.True(await runtime.RefreshAsync(default, other.Id, original));
        Assert.Same(game, runtime.Selected);
        Assert.True(await runtime.RefreshAsync(default, other.Id, () => false));
        Assert.Same(game, runtime.Selected);
        Assert.True(await runtime.RefreshAsync(default, other.Id, runtime.CaptureSelection()));
        Assert.Same(other, runtime.Selected);
    }

    [Fact]
    public async Task CancellationBeforeWorkAbortsButCommittedWorkIsSuccessful()
    {
        var early = new DesktopJob(session, "before");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            early.RunAsync((_, _) => throw new InvalidOperationException(), null, new CancellationToken(true)));
        var job = new DesktopJob(session, "trash");
        var committed = Path.Combine(root, "committed");
        await job.RunAsync((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            Directory.Move(game.Folder, committed);
            Assert.True(job.Cancel());
            return Task.CompletedTask;
        }, null, default, JobAccess.Delete(game));
        Assert.True(Directory.Exists(committed));
        Assert.False(job.Cancel());
        Assert.False(session.Tasks.HasActiveWork);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Fact]
    public async Task CoreCancellationKeepsTheTargetUntilTheInstallerDrains()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new DesktopJob(session, "install");
        var run = job.RunAsync(async (progress, token) =>
        {
            progress.Report(new(3, 4, "local file"));
            entered.SetResult();
            await release.Task;
            token.ThrowIfCancellationRequested();
        }, null, default, JobAccess.Install(root, game.Id));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var handle = Assert.Single(session.Tasks.GetTasks());
            Assert.Equal(.75, handle.ReadSnapshot().Progress);
            Assert.True(handle.RequestCancellation());
            Assert.False(job.Cancel());
            Assert.Equal(ApplicationTaskState.CancellationRequested, handle.ReadSnapshot().State);
            Assert.False(handle.ReadSnapshot().IsSettled);
            Assert.Null(session.TryBeginLaunch(new(game.Folder, game.Data)));
            Assert.False(session.TryBeginCleanup());
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(session.Tasks.HasActiveWork);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.False(job.Cancel());
        Assert.True(session.TryBeginCleanup());
        session.EndCleanup();
    }

    [Fact]
    public async Task FaultsReleaseBothCopyPathsAndOnlyExposeErrorType()
    {
        var job = new DesktopJob(session, "copy");
        var scope = JobAccess.Copy(game, "new");
        await Assert.ThrowsAsync<IOException>(() => job.RunAsync((_, _) =>
        {
            Assert.Null(session.TryBeginLaunch(new(game.Folder, game.Data)));
            Assert.Null(session.TryBeginLaunch(new(Path.Combine(root, "versions", "new"), root)));
            throw new IOException("sensitive error detail");
        }, null, default, scope));
        var failure = Assert.Single(session.Tasks.GetUpdates()).Snapshot;
        Assert.Equal(ApplicationTaskState.Failed, failure.State);
        Assert.Equal(nameof(IOException), failure.ErrorType);
        Assert.True(failure.IsSettled);
        Assert.False(session.Instances.IsAnyLocked);
        job.DismissFailure();
        Assert.Empty(session.Tasks.GetUpdates());
        await new DesktopJob(session, "retry").RunAsync((_, token) =>
        {
            Assert.False(job.Cancel());
            Assert.False(token.IsCancellationRequested);
            return Task.CompletedTask;
        }, null, default, scope);
        Assert.Empty(session.Tasks.GetTasks());
    }

    [Fact]
    public async Task GameReservationBlocksConflictingJobsWithoutStartingThem()
    {
        var lifetime = Assert.IsType<LaunchLifetime>(session.TryBeginLaunch(new(game.Folder, game.Data)));
        try
        {
            foreach (var scope in new[] { JobAccess.Delete(game), JobAccess.Update(game), JobAccess.Snapshot(game),
                JobAccess.Copy(game, "new", restore: true), JobAccess.Cleanup })
            {
                var job = new DesktopJob(session, "busy");
                await Assert.ThrowsAsync<IOException>(() => job.RunAsync((_, _) =>
                    throw new InvalidOperationException("unexpected start"), null, default, scope));
            }
            Assert.False(session.Tasks.HasActiveWork);
            Assert.False(session.IsCleaning);
        }
        finally { lifetime.EndLaunch(); }
        await new DesktopJob(session, "cleanup").RunAsync((_, _) =>
        {
            Assert.True(session.IsCleaning);
            Assert.Null(session.TryBeginLaunch(new(game.Folder, game.Data)));
            return Task.CompletedTask;
        }, null, default, JobAccess.Cleanup);
        Assert.False(session.IsCleaning);
    }

    private sealed class Catalog(Func<string, CancellationToken, IReadOnlyList<Instance>> scan) : IInstanceService
    {
        public IReadOnlyList<Instance> Scan(string root, CancellationToken token) => scan(root, token);
    }

    [Fact]
    public async Task DesktopSelectionBelongsToCoreAndSurvivesRebinding()
    {
        var other = new Instance(root, "alternate", "1.20.1", null);
        Directory.CreateDirectory(other.Folder);
        var catalog = new Catalog((_, _) => [game, other]);
        var data = new WorkspaceData();
        var runtime = new DesktopRuntime(new(root, "", true), data, session, catalog);
        Assert.True(await runtime.RefreshAsync(default));
        Assert.Equal(game.Folder, session.Selection.ReadSnapshot().InstancePath);
        Assert.True(runtime.Select(other));
        Assert.Equal(other.Folder, session.Selection.ReadSnapshot().InstancePath);
        Assert.False(runtime.Select(other with { }));
        using (var lease = session.Instances.TryReserve(PCLCS.InstanceOperation.Delete, other.Folder))
        {
            Assert.NotNull(lease);
            Assert.False(runtime.Select(game));
            Assert.False(runtime.ChangeRoot(Path.Combine(root, "different")));
        }
        // Recreating a view adapter must respect the shared selection even with new preferences.
        var rebound = new DesktopRuntime(new(Path.Combine(root, "unused"), "", true), new(), session, catalog);
        Assert.Equal(root, rebound.Root);
        Assert.True(await rebound.RefreshAsync(default));
        Assert.Same(other, rebound.Selected);
        session.InitializeShell(ShellKind.Classic);
        Assert.False(rebound.Select(game));
        Assert.False(await rebound.RefreshAsync(default));
        Assert.Equal(other.Folder, session.Selection.ReadSnapshot().InstancePath);
    }

    [Fact]
    public async Task LateScanCannotReplaceNewerFolderOrSelection()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        string destination = Directory.CreateDirectory(Path.Combine(root, "new-root")).FullName;
        var next = game with { Root = destination };
        Directory.CreateDirectory(next.Folder);
        var runtime = new DesktopRuntime(new(root, "", true), new(), session, new Catalog((folder, token) =>
        {
            if (folder == destination) return [next];
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10), token)) throw new TimeoutException();
            return [game];
        }));
        var pending = runtime.RefreshAsync(default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(runtime.ChangeRoot(destination));
            Assert.True(await runtime.RefreshAsync(default));
        }
        finally { release.Set(); }
        Assert.False(await pending);
        Assert.Same(next, runtime.Selected);
        Assert.Equal(next.Folder, session.Selection.ReadSnapshot().InstancePath);
        Assert.False(runtime.Select(game));
        Assert.DoesNotContain(root, runtime.Data.Folders);
    }

    [Fact]
    public async Task DesktopLaunchReadsCommittedSelectionAndSnapshotsOverridesInCore()
    {
        var data = new WorkspaceData { WindowMode = 2 };
        var local = data.For(game);
        local.Memory = 3072;
        local.Java = "/local/bin/java";
        var runtime = new DesktopRuntime(new(root, "", true), data, session, new Catalog((_, _) => [game]),
            new Probe(token =>
            {
                var lifetime = Assert.IsType<LaunchLifetime>(session.Launching);
                var request = Assert.IsType<LaunchRequest>(lifetime.Request);
                Assert.Equal("/local/bin/java", request.Java.Executable);
                Assert.Equal(3072, request.MemoryMiB);
                Assert.Equal((1040, 650), request.Window.Pixels());
                Assert.Equal(game.Folder, request.Version.LogicalPath);
                Assert.True(lifetime.RequestCancellation());
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("cancellation was lost");
            }));
        Assert.True(await runtime.RefreshAsync(default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.LaunchAsync("/other/bin/java", "Steve",
            null, null, null, (1040, 650), new Progress<string>(), new Progress<LaunchProgress>(), default));
        Assert.False(runtime.HasActiveWork);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.False(File.Exists(Path.Combine(root, ".pcllf-headless")));
    }

    private sealed class Probe(Func<CancellationToken, Task<JavaRuntime>> probe) : IJavaDiscoveryService
    {
        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token) => probe(token);
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(1, false, true)]
    [InlineData(3, true, false)]
    public async Task OnlyAnUnavailableAutomaticJavaCanRequestRediscovery(int mode, bool replaced, bool reselect)
    {
        var java = new JavaRuntime("cached", 17, PCLLF.Desktop.Platform.DesktopTarget.Current.JavaArch);
        var data = new WorkspaceData();
        var local = data.For(game);
        local.JavaMode = mode;
        local.JavaRange = "[17,18)";
        if (mode == 3) local.Java = java.Path;
        int attempts = 0;
        var runtime = new DesktopRuntime(new(root, java.Path, true), data, session, new Catalog((_, _) => [game]),
            new Probe(_ =>
            {
                attempts++;
                if (replaced) throw new FileNotFoundException("java");
                return Task.FromResult(java with { Major = 21 });
            }));
        Assert.True(await runtime.RefreshAsync(default));
        var error = await Record.ExceptionAsync(() => runtime.LaunchAsync(java.Path, "Steve", null, null, null,
            (854, 480), new Progress<string>(), new Progress<LaunchProgress>(), default, javaCandidates: [java]));
        if (reselect) Assert.IsType<JavaReselectionRequiredException>(error);
        else Assert.IsType<FileNotFoundException>(error);
        Assert.Equal(1, attempts);
        Assert.Empty(session.Games);
        Assert.False(runtime.HasActiveWork);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Fact]
    public async Task LaunchAdmissionPrecedesTheJavaProbeAndCanBeCancelledFromCore()
    {
        var launcher = new GameLaunchService(session, new Probe(token =>
        {
            var pending = Assert.IsType<LaunchLifetime>(session.Launching);
            var request = Assert.IsType<LaunchRequest>(pending.Request);
            Assert.Equal(AccountProvider.Offline, request.Account.Provider);
            Assert.Equal(2048, request.MemoryMiB);
            Assert.Null(session.TryBeginLaunch(new(game.Folder, game.Data)));
            Assert.True(pending.RequestCancellation());
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("cancellation was lost");
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => launcher.RunAsync(game, "/bin/java", "Steve",
            new Progress<string>(), default));
        Assert.Null(session.Launching);
        Assert.False(session.Instances.IsAnyLocked);
        Assert.Empty(session.Games);
        var failed = new GameLaunchService(session, new Probe(_ => throw new InvalidDataException("invalid runtime")));
        await Assert.ThrowsAsync<InvalidDataException>(() => failed.RunAsync(game, "/bin/java", "Steve",
            new Progress<string>(), default));
        Assert.Null(session.Launching);
        Assert.False(session.Instances.IsAnyLocked);
    }

    [Theory]
    [InlineData("1.8.0_442", "amd64", 8, "x64")]
    [InlineData("17.0.9", "amd64", 17, "x64")]
    [InlineData("21", "aarch64", 21, "arm64")]
    public async Task CatalogProbesOnceAndUsesTheReportedArchitecture(string version, string arch, int major, string cpu)
    {
        if (!OperatingSystem.IsLinux()) return;
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var file = Path.Combine(bin, "java");
        await File.WriteAllTextAsync(Path.Combine(root, "release"), "IMPLEMENTOR=\"Example JDK\"\nJAVA_VERSION=\"99\"\n");
        await File.WriteAllTextAsync(file, $"""
            #!/bin/sh
            echo once >> "$(dirname "$0")/calls"
            echo 'openjdk version "{version}"' >&2
            echo '    os.arch = {arch}' >&2
            echo '    java.vm.name = OpenJDK 64-Bit Server VM' >&2
            """.Replace("\r", "") + "\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var runtime = await new JavaDiscovery().ProbeAsync(file, default);
        Assert.Equal(major, runtime.Major);
        Assert.Equal(cpu, runtime.Arch);
        Assert.Equal("Example JDK", runtime.Vendor);
        Assert.Equal("HotSpot", runtime.Machine);
        Assert.Single(await File.ReadAllLinesAsync(Path.Combine(bin, "calls")));
    }
}
