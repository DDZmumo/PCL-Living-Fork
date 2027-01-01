// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class DeferredNativesTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-retired-natives-");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(false, "unchanged")]
    [InlineData(true, "unchanged")]
    [InlineData(true, "modified")]
    [InlineData(true, "extra")]
    [InlineData(false, "moved")]
    [InlineData(false, "bad-journal")]
    public void OnlyUnchangedPrivateDirectoriesOfExitedSessionsAreRetired(bool local, string mode)
    {
        if (!OperatingSystem.IsWindows()) return;
        var data = root.CreateSubdirectory("game").FullName;
        var cache = root.CreateSubdirectory("cache").FullName;
        var folder = LaunchNativeDirectory.Plan(data, cache, windows: true, authentication: local);
        _ = LaunchNativeDirectory.Create(folder);
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "java")).FullName, "test.dll");
        File.WriteAllText(path, "original");
        var record = new DeferredNatives(cache, data, folder, default);
        record.RecordReady(Environment.ProcessId);
        string journal = Assert.Single(Directory.GetFiles(Path.Combine(cache, "natives", "pending")));
        DeferredNatives.Recover(cache, data, default);
        Assert.True(File.Exists(path)); // active
        // A PID that no longer has the recorded start time is a different process.
        var json = JObject.Parse(File.ReadAllText(journal));
        json["Started"] = 1;
        File.WriteAllText(journal, json.ToString());
        DeferredNatives.Recover(cache, root.CreateSubdirectory("different").FullName, default);
        Assert.True(File.Exists(path));
        switch (mode)
        {
            case "modified": File.WriteAllText(path, "new data"); break;
            case "extra": File.WriteAllText(Path.Combine(folder, "extra.dat"), "player data"); break;
            case "moved":
                Directory.Move(folder, folder + "-old");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "replacement");
                break;
            case "bad-journal": File.WriteAllText(journal, "{invalid"); break;
        }
        DeferredNatives.Recover(cache, data, default);
        Assert.Equal(mode != "unchanged", File.Exists(path));
        Assert.Equal(mode != "unchanged", Directory.Exists(folder));
        Assert.Equal(mode != "unchanged", File.Exists(journal));
    }
}
