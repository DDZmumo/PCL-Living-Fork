// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

[CollectionDefinition("Desktop bundle rules", DisableParallelization = true)]
public sealed class BundlePolicyCollection;

[Collection("Desktop bundle rules")]
public sealed partial class BundleTests
{
    private sealed class Rules : IDisposable
    {
        private readonly Func<ModpackPolicy?> old = PackGuard.ReadPolicy;
        private readonly Func<bool> enabled = PackGuard.ModeEnabled;
        public Rules(ModpackPolicy rules) : this(() => rules) { }
        public Rules(Func<ModpackPolicy?> read)
        {
            PackGuard.ReadPolicy = read;
            PackGuard.ModeEnabled = () => read() != null;
        }
        public void Dispose() { PackGuard.ReadPolicy = old; PackGuard.ModeEnabled = enabled; }
    }

    private async Task<DesktopBundle> Open(ModpackPolicy? rules = null)
    {
        string dir = Path.Combine(root, "isolated");
        if (!File.Exists(Output))
        {
            var options = new ExportOptions("测试世界", "1", Delivery: ExportDelivery.Restricted, Policy: rules?.Serialize());
            await Catalog().WriteBundleAsync(Output, options, ["mods/approved.jar"], Silent, default, Fixture());
            ZipFile.ExtractToDirectory(Output, dir);
        }
        var pack = DesktopBundle.Read(Path.Combine(dir, "PCLLF"), "win-x64")!;
        pack.Attach(Path.Combine(root, "player"), Path.Combine(root, "private-game"));
        return pack;
    }

    [Fact]
    public async Task SessionUnlockNeverMutatesTheAuthorOrNormalProfile()
    {
        var pack = await Open();
        var files = Directory.GetFiles(Distribution);
        var layout = DesktopLayout.Resolve(DesktopFamily.Linux, root, root, root, _ => null);
        var separate = layout.ForBundle(pack.ProfileKey);
        Assert.NotEqual(layout.Config, separate.Config);
        Assert.NotEqual(layout.DefaultGame, separate.DefaultGame);
        Assert.NotEqual(layout.Runtime, separate.Runtime);
        Assert.NotEqual(layout.Cache, separate.Cache);
        using (new Rules(() => pack.ActiveRules))
        {
            Assert.True(PackGuard.Locked(PackFeature.Import));
            pack.Unlock(false);
            Assert.False(PackGuard.Locked(PackFeature.Import));
            pack = await Open();
            Assert.True(PackGuard.Locked(PackFeature.Import));
            pack.Unlock(true);
            pack = await Open();
            Assert.True(pack.PermanentlyUnlocked);
            Assert.False(PackGuard.Locked(PackFeature.Import));
        }
        Assert.False(PackGuard.ModeEnabled());
        Assert.Equal(files.Order(), Directory.GetFiles(Distribution).Order());
        Assert.False(Directory.Exists(layout.Config));
    }

    [Fact]
    public async Task CancelledPreparationDoesNotScanOrUnlockAndCrashReceiptAvoidsDuplicateInstall()
    {
        var pack = await Open();
        using var guard = new Rules(() => pack.ActiveRules);
        var runtime = new DesktopRuntime(new(root, "", false), new(), services: new() { Bundle = pack });
        using var cancel = new CancellationTokenSource();
        bool observed = false;
        var reporter = new Observer(_ =>
        {
            if (observed) return;
            observed = true;
            Assert.True(pack.Preparing);
            Assert.True(PackGuard.Locked(PackFeature.Create));
            Assert.False(runtime.RefreshAsync(default).GetAwaiter().GetResult());
            Assert.Throws<InvalidOperationException>(() => pack.Unlock(false));
            Assert.Throws<InvalidOperationException>(() => pack.CheckInstall(root, pack.Name, "dummy"));
            cancel.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pack.PrepareAsync(1, reporter, cancel.Token));
        Assert.True(observed);
        Assert.False(pack.Preparing);
        Assert.False(pack.Prepared);
        var game = Path.Combine(root, "private-game");
        Assert.Empty(Directory.EnumerateFileSystemEntries(game));
        string folder = Path.Combine(game, "versions", pack.Name);
        Put(folder, pack.Name + ".json", "{}");
        await Assert.ThrowsAsync<IOException>(() => pack.PrepareAsync(1, Silent, default));
        Assert.False(pack.Prepared);
        Directory.CreateDirectory(Path.Combine(folder, "PCL"));
        pack.WriteReceipt(folder);
        string stateFile = Path.Combine(root, "player", "bundle-state.json");
        Assert.False(File.Exists(stateFile));
        pack = await Open();
        Assert.False(File.Exists(stateFile)); // A secondary invocation only reads the receipt.
        Assert.True(pack.Prepared);
        await pack.PrepareAsync(1, new Observer(_ => Assert.Fail("unexpected reinstall")), default);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, pack.Name + ".json")));
        Assert.True(PackGuard.Locked(PackFeature.Create));
    }

    private sealed class CatalogSource : IInstanceService
    {
        public IReadOnlyList<Instance> Scan(string root, CancellationToken token) =>
            [new(root, "one", "1.20.1", null), new(root, "two", "1.20.1", null)];
    }

    private sealed class PinnedCatalog(string name) : IInstanceService
    {
        public bool Missing { get; set; }
        public IReadOnlyList<Instance> Scan(string root, CancellationToken token)
        {
            var sibling = new Instance(root, "other", "1.20.1", null) { SelectedByCore = true };
            return Missing ? [sibling] : [sibling, new(root, name, "1.20.1", null)];
        }
    }

    [Fact]
    public async Task RestartPinsPreparedGameAfterTemporaryUnlockAndNeverAdoptsAnotherInstance()
    {
        var pack = await Open(new ModpackPolicy { [PackFeature.Switch] = PackAccess.Disabled });
        using var guard = new Rules(() => pack.ActiveRules);
        var folder = Path.Combine(pack.GameDirectory, "versions", pack.Name);
        Put(folder, pack.Name + ".json", "{}");
        Directory.CreateDirectory(Path.Combine(folder, "PCL"));
        pack.WriteReceipt(folder);
        await pack.PrepareAsync(1, Silent, default);
        Assert.True(pack.Prepared);
        var otherRoot = Path.Combine(root, "other-game");
        var catalog = new PinnedCatalog(pack.Name);
        DesktopRuntime Restart() => new(new(otherRoot, "", true), new(), catalog: catalog, services: new() { Bundle = pack });
        pack.Unlock(false);
        Assert.Equal(otherRoot, Restart().Root);
        pack = await Open();
        var runtime = Restart();
        Assert.Equal(pack.GameDirectory, runtime.Root);
        Assert.True(await runtime.RefreshAsync(default, "other"));
        Assert.Equal(pack.Name, runtime.Selected?.Id);
        Assert.False(runtime.Select(runtime.Versions[0]));
        catalog.Missing = true;
        Assert.True(await runtime.RefreshAsync(default));
        Assert.Null(runtime.Selected);
        Assert.True(pack.Prepared);
        catalog.Missing = false;
        Assert.True(await runtime.RefreshAsync(default));
        Assert.Equal(pack.Name, runtime.Selected?.Id);
        File.Delete(Path.Combine(folder, "PCL", "BundleReceipt.txt"));
        Assert.False(runtime.Select(runtime.Selected!));
        var error = await Assert.ThrowsAsync<IOException>(() => runtime.LaunchAsync("fixture", "Steve", null, null, null,
            (854, 480), new Progress<string>(), new Progress<LaunchProgress>(), default));
        Assert.Contains("随包实例", error.Message);
        Assert.False(runtime.HasActiveWork);
        Assert.True(pack.Prepared); // Refresh can still run and clear the stale selection.
        Assert.True(await runtime.RefreshAsync(default));
        Assert.Null(runtime.Selected);
        Assert.False(pack.Prepared);
        pack = await Open();
        Assert.False(pack.Prepared);
        Assert.False(Restart().ChangeRoot(otherRoot));
        await Assert.ThrowsAsync<IOException>(() => pack.PrepareAsync(1, Silent, default));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, pack.Name + ".json")));
    }

    [Fact]
    public async Task PolicyRejectsDirectWritesQueueAndSwitchWithoutCallingProducer()
    {
        var policy = new ModpackPolicy { [PackFeature.Switch] = PackAccess.Disabled,
            [PackFeature.Clone] = PackAccess.Disabled, [PackFeature.Restore] = PackAccess.Disabled,
            [PackFeature.Mods] = PackAccess.ReadOnly };
        using var guard = new Rules(policy);
        var runtime = new DesktopRuntime(new(root, "", true), new(), catalog: new CatalogSource());
        await runtime.RefreshAsync(default, "one");
        var one = runtime.Versions[0];
        Assert.True(runtime.Select(one));
        Assert.False(runtime.Select(runtime.Versions[1]));
        Assert.False(runtime.ChangeRoot(Path.Combine(root, "other")));
        await runtime.RefreshAsync(default, "two");
        Assert.Equal("one", runtime.Selected!.Id);
        bool called = false;
        foreach (var access in new[] { JobAccess.Install(root, "third"), JobAccess.Delete(one),
            JobAccess.Copy(one, "x"), JobAccess.Copy(one, "y", true) })
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.CreateJob("policy").RunAsync(
                (_, _) => { called = true; return Task.CompletedTask; }, null, default, access));
        Assert.False(called);
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.Install(one, [], default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Modpacks.Install("x", root, "x", 1, Silent, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Downloads.Install(root, "x", "1.20.1", null, 1, Silent, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Catalog().WriteAsync(Output, new("Pack", "1"), [], Silent, default));
        Assert.False(Path.Exists(Output));
    }

    [Fact]
    public async Task WarningRequiresNewConsentForEachInstanceAndAttempt()
    {
        using var guard = new Rules(new ModpackPolicy());
        var one = new Instance(root, "one", "1.20.1", null);
        var two = one with { Id = "two" };
        Assert.Null(await JobAccess.ReviewModsAsync(one, (_, _) => Task.FromResult(false)));
        Assert.Throws<IOException>(() => JobAccess.CheckMods(one));
        var access = (await JobAccess.ReviewModsAsync(one, (_, _) => Task.FromResult(true)))!;
        var runtime = new DesktopRuntime(new(root, "", true), new());
        Task Run() => runtime.CreateJob("approval").RunAsync((_, _) =>
        {
            JobAccess.CheckMods(one);
            Assert.Throws<IOException>(() => JobAccess.CheckMods(two));
            return Task.CompletedTask;
        }, null, default, access);
        await Run();
        Assert.Throws<IOException>(() => JobAccess.CheckMods(one));
        await Assert.ThrowsAsync<IOException>(Run);
    }

    [Fact]
    public void ReopeningInheritedLaunchPreferencesDoesNotCreateAProtectedEdit()
    {
        var policy = new ModpackPolicy { [PackFeature.Java] = PackAccess.ReadOnly,
            [PackFeature.Arguments] = PackAccess.ReadOnly };
        using var guard = new Rules(policy);
        string path = Path.Combine(root, "work.json");
        var game = new Instance(root, "old", "1.20.1", null) { DisableJavaWrapper = true };
        var initial = WorkspaceData.Load(path);
        initial.Games[game.Folder] = new();
        // Simulate an older profile with no explicit per-instance flags.
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(initial));
        var loaded = WorkspaceData.Load(path);
        var settings = loaded.For(game);
        loaded.Save();
        Assert.Null(settings.DisableKeybindPatch);
        Assert.Null(settings.DisableLwjglAgent);
        Assert.Null(settings.DisableJavaWrapper);
        settings.DisableJavaWrapper = true;
        Assert.Throws<IOException>(loaded.Save);
        Assert.Null(settings.DisableJavaWrapper);
    }

    [Fact]
    public void ProtectedFieldsAreRestoredBeforeSaveEvenAfterBatchEdit()
    {
        var policy = new ModpackPolicy { [PackFeature.Memory] = PackAccess.ReadOnly, [PackFeature.Jvm] = PackAccess.ReadOnly,
            [PackFeature.Custom] = PackAccess.ReadOnly, [PackFeature.Home] = PackAccess.ReadOnly };
        using var guard = new Rules(policy);
        string file = Path.Combine(root, "work.json");
        var data = WorkspaceData.Load(file);
        var local = data.For(new Instance(root, "one", "1.20.1", null));
        data.Save();
        var before = File.ReadAllBytes(file);
        int original = data.Memory;
        data.Memory = 1024;
        local.JvmArguments = "-Dsample=changed";
        data.Home = new(HomeSource.Tips);
        data.MusicFiles.Add("user");
        Assert.Throws<IOException>(data.Save);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(original, data.Memory);
        Assert.Equal("", local.JvmArguments);
        Assert.Equal(HomeSource.Blank, data.Home.Source);
        Assert.Empty(data.MusicFiles);
        data.ProfileName = "Offline";
        data.Save();
        Assert.Equal("Offline", WorkspaceData.Load(file).ProfileName);
    }
}
