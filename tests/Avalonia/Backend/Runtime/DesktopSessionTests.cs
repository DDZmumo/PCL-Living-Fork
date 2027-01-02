// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DesktopSessionTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("LF 工作区 ");
    public void Dispose() => temp.Delete(true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PortableHostsNeedNoInstallerAndInterruptedInstallsMustRecoverBeforeStartup(bool mac)
    {
        string root = temp.FullName;
        string program = Directory.CreateDirectory(Path.Combine(root,
            mac ? "PCL Living Fork Preview.app/Contents/MacOS" : "current")).FullName;
        Assert.Null(DesktopInstallation.Hold(program, mac));
        Assert.Empty(Directory.GetFileSystemEntries(program));
        File.WriteAllText(Path.Combine(program, "preview.json"), "{}");
        File.WriteAllText(Path.Combine(root, ".pcllf-preview.json"), "{}");
        Assert.ThrowsAny<IOException>(() => DesktopInstallation.Hold(program, mac));
        File.WriteAllText(Path.Combine(root, ".pcllf-install.lock"), "");
        string pending = Path.Combine(root, ".pcllf-pending.json");
        File.WriteAllText(pending, "{}");
        Assert.ThrowsAny<IOException>(() => DesktopInstallation.Hold(program, mac));
        File.Delete(pending);
        using var first = DesktopInstallation.Hold(program, mac);
        using var second = DesktopInstallation.Hold(program, mac);
        Assert.NotNull(first);
        Assert.NotNull(second);
        var parked = Path.Combine(root, "versions", new string('b', 64));
        Assert.Throws<IOException>(() => DesktopInstallation.Hold(mac ? Path.Combine(parked, "Contents/MacOS") : parked, mac));
    }

    [Fact]
    public void DesktopAndScriptCannotOwnTheSameProfile()
    {
        static bool OtherThread(string profile) => Task.Factory.StartNew(() =>
        {
            using var lease = DesktopSession.TryAcquireWorker(profile);
            return lease != null;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
        using (var owner = new DesktopSession(temp.FullName, [])) Assert.False(OtherThread(temp.FullName));
        using (var worker = DesktopSession.TryAcquireWorker(temp.FullName))
        {
            Assert.NotNull(worker);
            Assert.False(OtherThread(temp.FullName));
        }
        Assert.True(OtherThread(temp.FullName));
    }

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
            owner.Attach((request, _) => received.Add(request));
            Assert.Equal([DesktopRequest.Help], received);
            Send("pcllf-preview://open/instances");
            Send("pcllf-preview://open/instances?path=/tmp/other");
            Assert.Equal([DesktopRequest.Help, DesktopRequest.Instances, DesktopRequest.Restore], received);
            var pack = Path.Combine(temp.FullName, "测试 模组.mrpack");
            string? reviewed = null;
            owner.Attach((kind, value) => { if (kind == DesktopRequest.ReviewPack) reviewed = value; });
            Send(new Uri(pack).AbsoluteUri);
            Assert.Equal(pack, reviewed);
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
        owner.Attach((request, _) => received.Add(request));
        Assert.Equal([DesktopRequest.Java], received);
        var command = owner.RestartCommand(Path.Combine(temp.FullName, "dotnet"), Path.Combine(temp.FullName, "host.dll"));
        Assert.False(command.UseShellExecute);
        Assert.Equal([Path.Combine(temp.FullName, "host.dll"), "--wait", "--software", "--wayland"], command.ArgumentList);
    }

    [Theory]
    [InlineData("file://remote/path/a.mrpack")]
    [InlineData("file:///tmp/a.mrpack?launch=true")]
    [InlineData("https://example.invalid/a.mrpack")]
    [InlineData("pcllf-preview://open/file/a.mrpack")]
    [InlineData("file:///tmp/line%0A.mrpack")]
    [InlineData("relative.mrpack")]
    [InlineData("/tmp/test.zip")]
    public void OnlyLocalModrinthFilesCanRequestReview(string input) =>
        Assert.Null(DesktopSession.LocalPack(input));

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
