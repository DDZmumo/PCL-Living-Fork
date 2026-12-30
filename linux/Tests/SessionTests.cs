// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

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

    private sealed class Probe(Func<CancellationToken, Task<JavaRuntime>> probe) : IJavaDiscoveryService
    {
        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token) => probe(token);
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) => throw new NotSupportedException();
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
