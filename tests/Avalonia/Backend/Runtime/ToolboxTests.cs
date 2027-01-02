// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ToolboxTests
{
    [Fact]
    public async Task AdministratorMeasuresAvailablePhysicalMemoryWithoutStartingAnotherProcess()
    {
        long free = 1024;
        var memory = new ToolboxMemory(() => true, () => free, () => free = 4096,
            () => throw new InvalidOperationException("unexpected prompt"));
        Assert.Equal(new MemoryOptimizationResult(4096, 3072), await memory.TryStart(default)!);
        Assert.Equal(new MemoryOptimizationResult(4096, 0), await memory.TryStart(default)!);
    }

    [Fact]
    public async Task SinglePromptAndKiBResultSurviveCancellationFailureAndRetry()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        int Helper()
        {
            switch (++calls)
            {
                case 1:
                    entered.SetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                    throw new Win32Exception(1223);
                case 2: return -1;
                default: return 1234;
            }
        }
        var memory = new ToolboxMemory(() => false, () => 3L << 30,
            () => throw new InvalidOperationException("must request consent"), Helper);
        var first = memory.TryStart(default)!;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(memory.TryStart(default));
        }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => memory.TryStart(default)!);
        Assert.Equal(new MemoryOptimizationResult(3L << 30, 1234L * 1024), await memory.TryStart(default)!);
        Assert.Equal(3, calls);
    }

    private sealed class Trash(string target, bool denied = false) : IDesktopFileActions
    {
        public void Open(string location) => throw new InvalidOperationException();
        public Task<bool> RevealAsync(string file) => throw new InvalidOperationException();
        public Task TrashAsync(string path, CancellationToken token)
        {
            if (denied) throw new IOException("no system trash");
            File.Move(path, Path.Combine(target, Path.GetFileName(path)));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task CleanupUsesRegisteredGamesAndReviewedFilesOnly()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string Write(string name)
            {
                string path = Path.Combine(temp.FullName, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "sample");
                return path;
            }
            string first = temp.CreateSubdirectory("one").FullName;
            string second = temp.CreateSubdirectory("two").FullName;
            string bin = temp.CreateSubdirectory("bin").FullName;
            var candidates = new[] { Write("one/latest.log"), Write("one/logs/old.log.gz"),
                Write("one/versions/v/crash-reports/crash.txt"), Write("two/versions/x/x-natives/test.dll"),
                Write("two/versions/x/.mixin.out/nested/dump.txt"), Write("two/WailaErrorOutput.txt") };
            string changed = Write("two/debug/mutable.txt");
            string cache = temp.CreateSubdirectory("one/logs/cache").FullName;
            var keep = new[] { Write("one/logs/cache/custom.txt"), Write("one/versions/v/mods/m.jar"),
                Write("one/versions/v/saves/test/level.dat"), Write("one/versions/v/config/keep.log"),
                Write("one/options.txt"), Write("one/screenshots/p.png"), Write("two/hs_err_pid3.hprof"),
                Write("other/logs/keep.txt"), Write("one/logs/game/keep.txt") };
            string nested = Path.Combine(first, "logs", "game");
            Assert.Equal(0, ToolboxCleanup.Scan([first], first, default).Count);
            Assert.Equal(0, ToolboxCleanup.Scan([first], temp.FullName, default).Count);
            if (!OperatingSystem.IsWindows())
                Directory.CreateSymbolicLink(Path.Combine(second, "logs"), Path.Combine(temp.FullName, "other", "logs"));
            var plan = ToolboxCleanup.Scan([first, first, second, nested, Path.Combine(temp.FullName, "other")], cache, default);
            Assert.Equal(candidates.Length + 1, plan.Count);
            Assert.Equal(plan.Count * 6L, plan.Bytes);
            var late = Write("one/logs/new.log");
            File.AppendAllText(changed, "modified");
            var progress = new Progress<Transfer>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                plan.MoveToTrashAsync(new(new Trash(bin)), progress, new CancellationToken(true)));
            await Assert.ThrowsAsync<IOException>(() =>
                plan.MoveToTrashAsync(new(new Trash(bin, true)), progress, default));
            Assert.All(candidates, path => Assert.True(File.Exists(path)));
            var result = await plan.MoveToTrashAsync(new(new Trash(bin)), progress, default);
            Assert.Equal(candidates.Length, result.Moved);
            Assert.Equal(candidates.Length * 6L, result.Bytes);
            Assert.True(result.Skipped >= 3);
            Assert.All(candidates, path => Assert.True(File.Exists(Path.Combine(bin, Path.GetFileName(path)))));
            Assert.All(keep.Append(changed).Append(late), path => Assert.True(File.Exists(path)));
        }
        finally { temp.Delete(true); }
    }

    private sealed class DownloadHandler(Action onRequest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            onRequest();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("new") });
        }
    }

    [Fact]
    public async Task ConfirmedReplacementRequiresSuccessfulTransferAndAnUnchangedDestination()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(temp.FullName, "existing.txt");
            File.WriteAllText(path, "original");
            var reviewed = ToolboxDownload.Replacement.Inspect(path);
            async Task Run(Action onRequest)
            {
                using var client = new HttpClient(new DownloadHandler(onRequest));
                await new ToolboxDownload(client).Save("https://example.invalid/item", temp.FullName, "existing.txt",
                    1, new Progress<Transfer>(), default, reviewed);
            }
            await Assert.ThrowsAsync<HttpRequestException>(() => Run(() => throw new HttpRequestException("offline")));
            Assert.Equal("original", File.ReadAllText(path));
            await Assert.ThrowsAsync<IOException>(() => Run(() => File.WriteAllText(path, "edited")));
            Assert.Equal("edited", File.ReadAllText(path));
            reviewed = ToolboxDownload.Replacement.Inspect(path);
            await Run(() => { });
            Assert.Equal("new", File.ReadAllText(path));
            Assert.Empty(temp.GetFiles(".livingpcl-download-*"));
        }
        finally { temp.Delete(true); }
    }
}
