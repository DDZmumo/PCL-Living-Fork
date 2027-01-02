// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class GameLogBufferTests
{
    [Fact]
    public void MacWindowHintRequiresTheLwjglMarkerAndExpiresAfterStartup()
    {
        var log = new GameLogBuffer();
        var mac = new DesktopTarget(DesktopFamily.MacOS, System.Runtime.InteropServices.Architecture.Arm64);
        Assert.Null(log.WindowStartupHint(mac));
        log.Report("<log4j:Message><![CDATA[Backend library: LWJGL version 3.3.1 build 7]]></log4j:Message>");
        Assert.Contains("65545", log.WindowStartupHint(mac));
        Assert.Null(log.WindowStartupHint(mac with { Family = DesktopFamily.Windows }));
        log.Report("Reloading ResourceManager: vanilla");
        Assert.Null(log.WindowStartupHint(mac));
    }

    [Fact]
    public async Task DiskBatchesRetainBothPipesAndFlushSparseAndFinalLines()
    {
        var root = Directory.CreateTempSubdirectory("lf-test-log-");
        try
        {
            string path = Path.Combine(root.FullName, "latest.log");
            var logs = new DesktopLogs(root.FullName);
            using (var output = new DesktopGameOutput(new GameLogBuffer(), null, "hidden-token") { Writer = logs.GameOutput() })
            {
                Assert.NotNull(output.Writer);
                output.Receive(false, "第一条 🌍 hidden-token\n");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (new FileInfo(path).Length == 0) await Task.Delay(25, deadline.Token);
                // Read the tail while the game still owns the writer.
                using var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var text = new StreamReader(read);
                Assert.Equal("第一条 🌍 [已隐藏]", await text.ReadLineAsync(deadline.Token));
                void Write(bool error)
                {
                    for (int i = 0; i < 10000; i++)
                        output.Receive(error, $"{(error ? "err" : "out")} 中文 {i}\n");
                }
                await Task.WhenAll(Task.Run(() => Write(true)), Task.Run(() => Write(false)));
                output.Receive(true, "last line");
                output.Receive(true, "");
            }
            string[] all = File.ReadAllLines(path);
            Assert.Equal(20002, all.Length);
            Assert.Equal("last line", all[^1]);
            foreach (var pipe in new[] { "out", "err" })
                Assert.Equal(Enumerable.Range(0, 10000).Select(i => $"{pipe} 中文 {i}"),
                    all.Where(line => line.StartsWith(pipe, StringComparison.Ordinal)));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task DetachedLogReusesRecorderSanitizationAndCannotDetachANewerReader()
    {
        var root = Directory.CreateTempSubdirectory("lf-game-log-");
        var buffer = new GameLogBuffer();
        buffer.Report("retained before opening");
        var display = buffer.OpenDisplay();
        try
        {
            Assert.Same(display, buffer.OpenDisplay());
            buffer.Report("Authorization: Bearer secret-test-only-0123456");
            buffer.Report("fixture-tail");
            var rendered = display.ReadBatch();
            Assert.Contains("retained before opening", rendered);
            Assert.DoesNotContain("secret-test-only", rendered);
            Assert.Contains("fixture-tail", rendered);
            var file = Path.Combine(root.FullName, "run.zip");
            var result = await display.ExportStackAsync(file);
            Assert.True(result.Success, result.Message);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(file))
            using (var reader = new StreamReader(zip.GetEntry("运行输出.log")!.Open()))
            {
                var output = await reader.ReadToEndAsync();
                Assert.DoesNotContain("secret-test-only", output);
                Assert.Contains("fixture-tail", output);
            }
            var previous = display;
            buffer.CloseDisplay(previous);
            display = buffer.OpenDisplay();
            Assert.NotSame(previous, display);
            buffer.CloseDisplay(previous);
            buffer.Report("after reopen");
            Assert.Contains("after reopen", display.ReadBatch());
            Assert.False(previous.HasOutput);
        }
        finally
        {
            buffer.CloseDisplay(display);
            root.Delete(true);
        }
    }

    [Fact]
    public void HiddenLogDoesNotQueueRendersAndVisibleReadersCoalesce()
    {
        var log = new GameLogBuffer();
        int changes = 0;
        for (int i = 0; i < 10_000; i++) log.Report("hidden " + i);
        var tail = log.Snapshot();
        Assert.Same(tail, log.Snapshot());
        Assert.StartsWith("hidden 9820" + Environment.NewLine, tail);
        Assert.EndsWith("hidden 9999", tail);
        log.Observe(() => Interlocked.Increment(ref changes));
        Parallel.For(0, 5000, i => log.Report(i.ToString()));
        Assert.Equal(1, changes);
        Assert.Equal(180, log.Snapshot().Split(Environment.NewLine).Length);
        log.Report("<log4j:Event>");
        log.Report("</log4j:Event>");
        Assert.Equal(1, changes);
        log.Report("  <log4j:Message><![CDATA[visible]]></log4j:Message>");
        Assert.Equal(2, changes);
        Assert.EndsWith(Environment.NewLine + "visible", log.Snapshot());
        log.Observe(null);
        log.Report(new string('x', 9000));
        Assert.Equal(2, changes);
        Assert.EndsWith(Environment.NewLine + new string('x', 1500), log.Snapshot());
    }
}
