// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopNotificationTests
{
    private sealed class Sink : DesktopNotifications
    {
        public readonly List<(string Message, bool Attention)> Received = [];
        public TaskCompletionSource<bool>? Pending;
        protected override Task<bool> ShowAsync(string message, bool attention, CancellationToken token)
        {
            Received.Add((message, attention));
            return Pending?.Task ?? Task.FromResult(true);
        }
    }

    [Fact]
    public async Task OptInOnlyAndMessagesNeverContainJobDetails()
    {
        var data = new WorkspaceData { WindowTitle = "PRIVATE", AgentInstructions = "PRIVATE" };
        Assert.False(data.BackgroundNotifications);
        var sink = new Sink();
        Assert.True(await sink.TryShowAsync(DesktopNotice.Test, false, default));
        Assert.True(await sink.TryShowAsync(DesktopNotice.Completed, true, default));
        Assert.True(await sink.TryShowAsync(DesktopNotice.Attention, false, default));
        Assert.Equal(3, sink.Received.Count);
        Assert.Single(sink.Received.Where(n => n.Attention));
        Assert.Contains("Background", sink.Received[1].Message);
        Assert.All(sink.Received, n => Assert.DoesNotContain("PRIVATE", n.Message));
    }

    [Fact]
    public async Task DisabledBackendOverlappingRequestsAndCancellationDoNotInterruptTheShell()
    {
        var sink = new Sink { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var first = sink.TryShowAsync(DesktopNotice.Test, false, default);
        Assert.False(await sink.TryShowAsync(DesktopNotice.Test, false, default));
        sink.Pending.SetException(new IOException("no bus"));
        Assert.False(await first);
        sink.Pending = null;
        Assert.False(await sink.TryShowAsync(DesktopNotice.Test, false, new(true)));
        Assert.True(await sink.TryShowAsync(DesktopNotice.Completed, true, default));
        Assert.Equal(2, sink.Received.Count);
    }
}
