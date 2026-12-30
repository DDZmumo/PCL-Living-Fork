extern alias classic;
extern alias classicPresentation;
using System.Collections.Concurrent;
using PCLCS.Applications;
using ClassicMain = classic::PCL.ModMain;
using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using PCLCS;
using ClassicSettings = classic::PCL.Settings;
using ClassicUpdate = classic::PCL.ModLauncherUpdate;
using ModernUpdate = PCL.ModLauncherUpdate;

namespace PCLLF.Native.Facade.Tests;

internal static class DeferredUpdateButtonChecks
{
    internal static void Run(FixtureEnvironment environment) {
        using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
        PCLLF.Native.Facade.Tests.Native.Check(view.FindName("BodyFrame") is System.Windows.Controls.Border,
            "The actual native workbench is missing its body surface.");
        CheckSharedDeferredOffer();
        environment.AssertNoForbiddenIo();
    }

    private static void CheckSourcePrompts(string tag) {
        var modern = new ModernUpdate.UpdatePromptView(tag, ModernUpdate.PreferredUpdateSource());
        Native.Check(((PCL.IGlassDialogContent)modern).PreferredWidth == 570 &&
            modern.SourcePicker.Style == PCL.GlassDialogControls.Style("GlassPresentationComboBox") &&
            AutomationProperties.GetName(modern.SourcePicker) == LauncherText.Get("本次下载源") &&
            modern.SelectedSource == ModernUpdate.UpdateSource.GitHub,
            "The modern update prompt lost its dialog style, accessible name or preferred source.");
        modern.SourcePicker.SelectedIndex = 0;
        Native.Check(modern.SelectedSource == ModernUpdate.UpdateSource.Cnb &&
            ModernUpdate.PreferredUpdateSource() == ModernUpdate.UpdateSource.GitHub,
            "The modern prompt did not keep its source selection local to this download.");

        var resources = Application.Current.Resources;
        try {
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var legacy = new ClassicUpdate.UpdatePromptView(tag, ClassicUpdate.PreferredUpdateSource());
            Native.Check(legacy.PreferredWidth == 570 && legacy.SourcePicker.Items.Count == 2 &&
                legacy.SourcePicker.Items[1] is classic::PCL.MyComboBoxItem { Content: "GitHub Releases" } &&
                legacy.SelectedSource == ClassicUpdate.UpdateSource.GitHub &&
                ((TextBlock)legacy.Children[0]).Text == ((TextBlock)modern.Children[0]).Text,
                "Classic lost its source picker, preferred source or shared update version text.");
            legacy.SourcePicker.SelectedIndex = 0;
            Native.Check(legacy.SelectedSource == ClassicUpdate.UpdateSource.Cnb &&
                ClassicUpdate.PreferredUpdateSource() == ClassicUpdate.UpdateSource.GitHub,
                "The classic prompt did not keep its source selection local to this download.");
        } finally {
            Application.Current.Resources = resources;
        }
    }

    private static void CheckClassicDecision() {
        var session = PCL.LauncherApplicationServices.Session;
        var runtime = Native.Field(typeof(ClassicMain), "NativeMessages").GetValue(null)!;
        var host = (classicPresentation::PCLLF.Presentation.Shell.MainMessageHost<ClassicMain.MyMsgBoxConverter, ClassicMain.MyMsgBoxType>)
            Native.Get(runtime, "host")!;
        var panel = new StackPanel();
        var queue = new ConcurrentQueue<ClassicMain.MyMsgBoxConverter>();
        var previous = (host.Panel, host.Queue, host.DragStop, host.RequestTick, host.IsUiThread);
        var resources = Application.Current.Resources;
        var original = session.ActiveShell;
        int modernCount = PCL.ModMain.WaitingMyMsgBox.Count;
        host.Panel = () => panel;
        host.Queue = () => queue;
        host.DragStop = () => { };
        host.RequestTick = () => { };
        host.IsUiThread = () => false;
        try {
            session.InitializeShell(ShellKind.Modern);
            using var handoff = session.TrySwitch(ShellKind.Classic) ?? throw new Exception("Missing update handoff.");
            ModernUpdate.RequestSelectedUpdate(LauncherUpdatePageChecks.Release("v92.0.0"), ModernUpdate.UpdateSource.Cnb);
            handoff.Commit();
            VisualAssetChecks.Observe(80);
            Native.Check(queue.IsEmpty && !session.Updates.BlocksShellSwitch && session.Updates.IsChecking,
                "An uncommitted replacement consumed the selected update.");
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            handoff.Dispose();
            VisualAssetChecks.Pump(() => !queue.IsEmpty || !session.Updates.IsChecking, "route the selected update to classic");
            Native.Check(queue.Count == 1 && queue.TryPeek(out var prompt) &&
                prompt.ContentFactory?.Invoke() is ClassicUpdate.UpdatePromptView && ClassicUpdate.IsCheckingForShellSwitch &&
                PCL.ModMain.WaitingMyMsgBox.Count == modernCount, "Modern created or duplicated a dialog after switching to classic.");
        } finally {
            try {
                VisualAssetChecks.Pump(() => {
                    while (queue.TryDequeue(out var item)) { item.Result = 2; item.WaitFrame.Continue = false; }
                    return !session.Updates.IsChecking;
                }, "cancel the selected update in the active module");
                session.InitializeShell(original);
            } finally {
                Application.Current.Resources = resources;
                (host.Panel, host.Queue, host.DragStop, host.RequestTick, host.IsUiThread) = previous;
            }
        }
    }

    private static void CheckSharedDeferredOffer() {
        const string ignoredKey = "ToolLauncherUpdateIgnoredTag";
        const string channelKey = "ToolLauncherUpdateChannel";
        const string sourceKey = "ToolLauncherUpdateSource";
        const string ignoredTag = "v90.0.0";
        const string modernTag = "v91.0.0";
        const string classicTag = "v92.0.0";
        IDictionary classicEntries = (IDictionary)Native.Field(typeof(ClassicSettings), "Entries").GetValue(null)!;
        var previousValues = new List<(IDictionary Cache, bool HadValue, object? Previous)>();
        foreach (string key in new[] { ignoredKey, channelKey, sourceKey }) {
            for (int shell = 0; shell < 2; shell++) {
                var entry = shell == 0 ? Native.Entries[key] : classicEntries[key];
                var cache = (IDictionary)Native.Get(entry!, "ValueCache")!;
                SetFixtureValue(cache, key == ignoredKey ? ignoredTag : (object)0);
            }
        }

        try {
            var updates = PCL.LauncherApplicationServices.Session.Updates;
            Native.Check(ReferenceEquals(updates, classic::PCL.LauncherApplicationServices.Session.Updates),
                "The update service must survive a live switch between the two shells.");
            using (var checkLease = updates.TryBeginCheck()) {
                Native.Check(checkLease is not null && updates.IsChecking && !ModernUpdate.IsCheckingForShellSwitch &&
                    !ClassicUpdate.IsCheckingForShellSwitch && classic::PCL.LauncherApplicationServices.Session.Updates.TryBeginCheck() is null,
                    "An in-flight check must prevent duplicate work while permitting a shell switch.");
                using var decision = updates.BeginDecisionAsync().GetAwaiter().GetResult();
                Native.Check(ModernUpdate.IsCheckingForShellSwitch && ClassicUpdate.IsCheckingForShellSwitch,
                    "The non-transferable update decision must be visible to both shells.");
            }
            Native.Check(!ModernUpdate.IsCheckingForShellSwitch && !ClassicUpdate.IsCheckingForShellSwitch,
                "The shared check lease did not settle.");
            CheckClassicDecision();
            ModernUpdate.ResetDeferredUpdateIndicator();
            var modernCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            var classicCheck = ClassicUpdate.CaptureDeferredUpdateCheck();
            Native.Check(modernCheck == classicCheck, "The two real shells disagree on their deferred-update policy.");
            Native.Check(ModernUpdate.DeferredUpdateTag() == ignoredTag && ClassicUpdate.DeferredUpdateTag() == ignoredTag,
                "Unchecked state did not fall back to the persisted ignored tag.");

            ClassicUpdate.ClearDeferredUpdate(classicCheck);
            Native.Check(ModernUpdate.DeferredUpdateTag() == "" && ClassicUpdate.DeferredUpdateTag() == "",
                "A fresh checked-no-offer state did not suppress the saved indicator in both shells.");

            var metadata = new JObject { ["tag_name"] = modernTag };
            ModernUpdate.RememberDeferredUpdate(modernCheck, metadata, ModernUpdate.UpdateSource.Cnb);
            metadata["tag_name"] = "changed-after-publication";
            var classicRead = ClassicUpdate.ReadDeferredUpdate();
            Native.Check(ModernUpdate.DeferredUpdateTag() == modernTag && ClassicUpdate.DeferredUpdateTag() == modernTag &&
                classicRead is not null && classicRead.Release["tag_name"]?.ToString() == modernTag &&
                classicRead.Source == (int)ClassicUpdate.UpdateSource.Cnb,
                "Classic lost the release metadata or source deferred by modern.");
            classicRead!.Release["tag_name"] = "changed-after-read";
            Native.Check(ModernUpdate.ReadDeferredUpdate()?.Release["tag_name"]?.ToString() == modernTag,
                "Reading an offer allowed one shell to modify the other shell's snapshot.");

            ClassicUpdate.RememberDeferredUpdate(classicCheck, new JObject { ["tag_name"] = classicTag }, ClassicUpdate.UpdateSource.Cnb);
            Native.Check(ModernUpdate.DeferredUpdateTag() == classicTag && ModernUpdate.ReadDeferredUpdate() is not null,
                "Modern retained its old offer after classic recorded a newer one.");
            Native.Check(updates.Deferred.ReadOffer(classicCheck.Policy with { VersionIdentity = "another-build" }) is null,
                "A different build identity reused stale release metadata.");

            SetBoth(sourceKey, (int)ModernUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null && ClassicUpdate.DeferredUpdateTag() == ignoredTag,
                "A source change reused the old release metadata or overwrote the saved tag.");
            ModernUpdate.RememberDeferredUpdate(modernCheck, new JObject { ["tag_name"] = modernTag }, ModernUpdate.UpdateSource.Cnb);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null, "An in-flight result from the old source won after the setting changed.");

            var githubCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            ClassicUpdate.RememberDeferredUpdate(githubCheck, new JObject { ["tag_name"] = classicTag }, ClassicUpdate.UpdateSource.GitHub);
            CheckSourcePrompts(classicTag);
            Native.Check(ModernUpdate.ReadDeferredUpdate()?.Source == (int)ModernUpdate.UpdateSource.GitHub, "The preferred source was not retained.");
            SetBoth(channelKey, (int)ModernUpdate.UpdateChannel.StableAndPrerelease);
            Native.Check(ClassicUpdate.ReadDeferredUpdate() is null && ClassicUpdate.DeferredUpdateTag() == ignoredTag,
                "A channel change retained a checked offer from the prior channel.");

            var previewCheck = ClassicUpdate.CaptureDeferredUpdateCheck();
            ClassicUpdate.ResetDeferredUpdateIndicator();
            ClassicUpdate.RememberDeferredUpdate(previewCheck, new JObject { ["tag_name"] = classicTag }, ClassicUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null && ModernUpdate.DeferredUpdateTag() == ignoredTag,
                "A retired check republished its offer after invalidation.");
        }
        finally {
            ModernUpdate.ResetDeferredUpdateIndicator();
            foreach (var (cache, hadValue, previous) in previousValues) {
                if (hadValue) cache[""] = previous;
                else cache.Remove("");
            }
        }

        void SetFixtureValue(IDictionary cache, object value) {
            previousValues.Add((cache, cache.Contains(""), cache[""]));
            cache[""] = value;
        }

        void SetBoth(string key, object value) {
            ((IDictionary)Native.Get(Native.Entries[key]!, "ValueCache")!)[""] = value;
            ((IDictionary)Native.Get(classicEntries[key]!, "ValueCache")!)[""] = value;
        }
    }
}
