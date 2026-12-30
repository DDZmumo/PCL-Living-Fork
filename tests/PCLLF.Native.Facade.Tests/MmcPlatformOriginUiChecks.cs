using System.Windows.Controls;
using PCL;
using PCLCS;
using PCLCS.Loaders;
using PCLLF.MMCC.Core;

namespace PCLLF.Native.Facade.Tests;

// Genuine Main views/Loader and owned fixtures. No installed Java, game process, external metadata or substitute backend.
internal static class MmcPlatformOriginUiChecks {
    internal static void RunViews(FixtureEnvironment environment) {
        using FileTaskScope files = new(environment);
        var first = new MmcPlatformReleaseDescriptor(ResourcePlatforms.Modrinth, "2:ProjectA", "ProjectA", "VersionA",
            new("sha512:" + new string('a', 128), "first.zip", "https://cdn.modrinth.com/first.zip", 12, new string('b', 40), new string('a', 128)), new string('c', 64));
        var second = first with { VersionId = "VersionB", File = first.File with { FileName = "second.zip", DownloadUrl = "https://cdn.modrinth.com/second.zip" } };
        var selector = new MmcPlatformReleaseSelectView([first, second], "选择原包对应的发布文件", "");
        var controls = selector.Selections;
        static RadioButton Choice(GlassDialogChoiceRow row) => (RadioButton)((Border)row.Children[0]).Child;
        Native.Check(controls.Count == 2 && controls.All(item => Choice(item).IsChecked == false) && selector.Selected is null && !selector.CanConfirm,
            "The real platform selector preselected an ambiguous/equal-digest release file.");
        using var releaseDialog = Native.Dialog(new ModMain.MyMsgBoxConverter {
            Title = "选择原包对应的发布文件", Button1 = "选择此发布文件", Button2 = "取消", ContentFactory = () => selector
        });
        var releaseConfirm = ((Button[])Native.Get(releaseDialog, "_buttons")!)[0];
        Native.Check(!releaseConfirm.IsEnabled, "The actual modal accepted an unselected release.");
        Choice(controls[1]).IsChecked = true;
        Native.Check(selector.Selected == second && selector.CanConfirm, "An explicit complete release file did not enable confirmation.");
        Native.Check(releaseConfirm.IsEnabled, "The actual modal ignored the explicit release selection.");
        var single = new MmcPlatformReleaseSelectView([first], "选择文件", "");
        Native.Check(single.Selected is null && !single.CanConfirm, "A single hash candidate bypassed explicit selection.");
        string original = Path.Combine(files.Root, "original.zip"); File.WriteAllText(original, "Input form only; backend never consumes this inert file.");
        var input = new MmcPlatformOriginInputView(new MmcInstanceOrigin(new string('d', 64), "old-name.zip"));
        Native.Check(!input.CanConfirm, "The real origin form began with implicit platform/project/version authority.");
        using var inputDialog = Native.Dialog(new ModMain.MyMsgBoxConverter {
            Title = "核实 MMC 平台来源", Button1 = "读取发布文件", Button2 = "取消", ContentFactory = () => input
        });
        var inputConfirm = ((Button[])Native.Get(inputDialog, "_buttons")!)[0];
        Native.Check(!inputConfirm.IsEnabled, "The actual modal accepted an incomplete origin form.");
        input.OriginalZip.Text = original;
        input.Platform.SelectedIndex = 0;
        input.ProjectId.Text = "ProjectA";
        input.VersionId.Text = "VersionA";
        Native.Check(input.CanConfirm, "Complete explicit original/project/version fields did not enable reading release files.");
        Native.Check(inputConfirm.IsEnabled, "The actual modal ignored the complete origin form.");
        input.ProjectId.Text = "net.minecraftforge";
        Native.Check(!input.CanConfirm && !inputConfirm.IsEnabled, "An MMC UID was accepted as a stable platform project ID.");
        input.ProjectId.Text = "123"; input.Platform.SelectedIndex = 1;
        input.VersionId.Text = "000456";
        Native.Check(!input.CanConfirm && !inputConfirm.IsEnabled, "A noncanonical CurseForge file ID was accepted.");
        input.VersionId.Text = "456";
        Native.Check(input.CanConfirm && inputConfirm.IsEnabled, "The explicit CurseForge project/file fields did not enable selection.");
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS mmc-platform-origin-views: genuine LF form and release controls require explicit project/version/file, including one or equal-digest candidates; no network or JVM.");
    }
    internal static void RunCancellationUnstarted(FixtureEnvironment environment) {
        using FileTaskScope files = new(environment); string root = Path.Combine(files.Root, "platform-binding-cancel"), game = Path.Combine(root, "minecraft");
        Directory.CreateDirectory(root); Directory.CreateDirectory(game); files.SelectMinecraft(game);
        string version = (string)Native.Call(typeof(MmcLifecycleChecks), "ImportOwned", null, root, game)!;
        var owner = new ModMinecraft.McInstance(version).Load(); var before = MmcSavedSourceStore.ReadPrimary(MmcInstancePaths.Resolve(version));
        int requests = 0;
        var catalog = MmcPlatformOriginCatalog.ForLoopbackFixtures((_, _) => {
            Interlocked.Increment(ref requests); throw new IOException("An unstarted canceled origin worker cannot request metadata.");
        }, MmcPlatformApiPolicy.ForLoopbackFixtures(new("http://127.0.0.1:1/v2/"), new("http://127.0.0.1:1/v1/")));
        Type ui = Native.Type("PCL.MmcPlatformOriginUi"), updates = Native.Type("PCL.MmcPackageUpdateUi");
        var register = Native.Property(ui, "RegisterTask"); object? oldRegister = register.GetValue(null);
        var scheduler = (LegacyLoaderHost<ModLoader.LoaderBase, ModBase.LoadState, LauncherLoadingState>)Native.Field(typeof(ModLoader), "NativeLoaderHost").GetValue(null)!;
        Action oldRefresh = scheduler.RefreshExtraDownload; ModLoader.LoaderCombo<string>? actual = null;
        try {
            scheduler.RefreshExtraDownload = () => { };
            register.SetValue(null, new Action<ModLoader.LoaderCombo<string>>(value => { actual = value; ModLoader.LoaderTaskbar.Add(value); }));
            using (var pause = new MmcRootUpdatePause(() => actual)) {
                Native.Static("PCL.MmcPlatformOriginUi", "StartBinding", owner, Path.Combine(root, "owned.zip"), ResourcePlatforms.Modrinth, "ProjectA", "VersionA", catalog);
                Native.Check(actual is not null && pause.Captured, "The real origin Loader root was not captured before worker scheduling.");
                actual!.Cancel(); pause.Release(); pause.AwaitReturn();
                Native.Check(!(bool)Native.Property(updates, "HasActiveOperation").GetValue(null)!, "Unstarted origin cancellation retained the shared MMC update busy fence.");
                Native.Check(Native.Get(actual.Loaders.Single(), "LastRunningThread") is null && requests == 0, "Unstarted origin cancellation left a real producer or metadata request.");
                actual.Loaders.Single().Start(version);
                Native.Check(Native.Get(actual.Loaders.Single(), "LastRunningThread") is null && requests == 0, "Late worker Start escaped the canceled origin fence.");
            }
            Native.Check(MmcSavedSourceStore.ReadPrimary(MmcInstancePaths.Resolve(version)).Sha256 == before.Sha256, "Unstarted origin cancellation changed the primary definition.");
            Native.Call(typeof(FileTaskScope), "FinishActualTasks", files);
        } finally { register.SetValue(null, oldRegister); scheduler.RefreshExtraDownload = oldRefresh; if (actual is not null) ModLoader.LoaderTaskbar.Remove(actual); }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS mmc-platform-origin-cancel-unstarted: actual Main Loader cancellation and late Start keep zero producers/requests and preserve source authority; no JVM or game.");
    }
}
