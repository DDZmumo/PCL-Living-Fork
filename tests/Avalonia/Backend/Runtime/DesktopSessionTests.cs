// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopSessionTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("LF 工作区 ");
    public void Dispose() => temp.Delete(true);

    [Fact]
    public void OwnProfileBeforeStartupAndReleaseAtExit()
    {
        // The Windows mutex is thread-affine and reentrant on the owning thread.
        using (var owner = new DesktopSession(temp.FullName, []))
        {
            Assert.False(owner.Secondary);
            Assert.True(owner.CanReceive);
            using var other = new DesktopSession(Path.Combine(temp.FullName, "other"), []);
            Assert.False(other.Secondary);
            void Send(string argument)
            {
                var result = Task.Factory.StartNew(() =>
                {
                    using var second = new DesktopSession(Path.Combine(temp.FullName, "."), [argument]);
                    return (second.Secondary, second.Forwarded);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
                Assert.Equal((true, true), result);
            }
            var received = new List<DesktopRequest>();
            Send("pcllf-preview://open/help");
            Send("--ignored");
            owner.Attach(received.Add);
            Assert.Equal([DesktopRequest.Help], received);
            Send("pcllf-preview://open/instances");
            Send("pcllf-preview://open/instances?path=/tmp/other");
            Assert.Equal([DesktopRequest.Help, DesktopRequest.Instances, DesktopRequest.Restore], received);
        }
        using var next = new DesktopSession(temp.FullName, ["--wait"]);
        Assert.False(next.Secondary);
    }

    [Fact]
    public void RestartPreservesBackendOnly()
    {
        using var owner = new DesktopSession(temp.FullName,
            ["--wayland", "--software", "--launch-script", "ticket", "pcllf-preview://open/java"]);
        var received = new List<DesktopRequest>();
        owner.Attach(received.Add);
        Assert.Equal([DesktopRequest.Java], received);
        var command = owner.RestartCommand(Path.Combine(temp.FullName, "dotnet"), Path.Combine(temp.FullName, "host.dll"));
        Assert.False(command.UseShellExecute);
        Assert.Equal([Path.Combine(temp.FullName, "host.dll"), "--wait", "--software", "--wayland"], command.ArgumentList);
    }

    [Theory]
    [InlineData("pcllf-preview://open/../help")]
    [InlineData("pcllf-preview://open/settings#fragment")]
    [InlineData("pcllf-preview://open/launch")]
    [InlineData("pcllf-preview://open/classic")]
    [InlineData("file:///home")]
    [InlineData(null)]
    public void InvalidLinksCanOnlyRestore(string? link) =>
        Assert.Equal(DesktopRequest.Restore, DesktopSession.Parse(link));
}
