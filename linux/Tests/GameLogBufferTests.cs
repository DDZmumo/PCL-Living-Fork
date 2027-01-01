// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class GameLogBufferTests
{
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
