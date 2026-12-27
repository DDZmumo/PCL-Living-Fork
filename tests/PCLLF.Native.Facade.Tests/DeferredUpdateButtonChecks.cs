using System.Collections;
using Newtonsoft.Json.Linq;
using PCLCS;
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

    private static void CheckSharedDeferredOffer() {
        const string ignoredKey = "ToolLauncherUpdateIgnoredTag";
        const string channelKey = "ToolLauncherUpdateChannel";
        const string sourceKey = "ToolLauncherUpdateSource";
        const string ignoredTag = "v90.0.0";
        const string modernTag = "v91.0.0";
        const string newerTag = "v92.0.0";
        var previousValues = new List<(IDictionary Cache, bool HadValue, object? Previous)>();
        foreach (string key in new[] { ignoredKey, channelKey, sourceKey }) {
            var entry = Native.Entries[key];
            var cache = (IDictionary)Native.Get(entry!, "ValueCache")!;
            SetFixtureValue(cache, key == ignoredKey ? ignoredTag : (object)0);
        }

        try {
            ModernUpdate.ResetDeferredUpdateIndicator();
            var modernCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            Native.Check(ModernUpdate.DeferredUpdateTag() == ignoredTag,
                "Unchecked state did not fall back to the persisted ignored tag.");

            ModernUpdate.ClearDeferredUpdate(modernCheck);
            Native.Check(ModernUpdate.DeferredUpdateTag() == "",
                "A fresh checked-no-offer state did not suppress the saved indicator in the workbench.");

            var metadata = new JObject { ["tag_name"] = modernTag };
            ModernUpdate.RememberDeferredUpdate(modernCheck, metadata, ModernUpdate.UpdateSource.Cnb);
            metadata["tag_name"] = "changed-after-publication";
            var snapshot = ModernUpdate.ReadDeferredUpdate();
            Native.Check(ModernUpdate.DeferredUpdateTag() == modernTag &&
                snapshot is not null && snapshot.Release["tag_name"]?.ToString() == modernTag &&
                snapshot.Source == (int)ModernUpdate.UpdateSource.Cnb,
                "Deferred release metadata or source was lost.");
            snapshot!.Release["tag_name"] = "changed-after-read";
            Native.Check(ModernUpdate.ReadDeferredUpdate()?.Release["tag_name"]?.ToString() == modernTag,
                "Reading an offer modified the saved snapshot.");

            ModernUpdate.RememberDeferredUpdate(modernCheck, new JObject { ["tag_name"] = newerTag }, ModernUpdate.UpdateSource.Cnb);
            Native.Check(ModernUpdate.DeferredUpdateTag() == newerTag && ModernUpdate.ReadDeferredUpdate() is not null,
                "Modern retained its old offer after a newer check.");
            Native.Check(LauncherDeferredUpdateSession.ReadOffer(modernCheck.Policy with { VersionIdentity = "another-build" }) is null,
                "A different build identity reused stale release metadata.");

            SetCached(sourceKey, (int)ModernUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null,
                "A source change reused the old release metadata or overwrote the saved tag.");
            ModernUpdate.RememberDeferredUpdate(modernCheck, new JObject { ["tag_name"] = modernTag }, ModernUpdate.UpdateSource.Cnb);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null, "An in-flight result from the old source won after the setting changed.");

            var githubCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            ModernUpdate.RememberDeferredUpdate(githubCheck, new JObject { ["tag_name"] = newerTag }, ModernUpdate.UpdateSource.GitHub);
            Native.Check(ModernUpdate.ReadDeferredUpdate()?.Source == (int)ModernUpdate.UpdateSource.GitHub, "The preferred source was not retained.");
            SetCached(channelKey, (int)ModernUpdate.UpdateChannel.StableAndPrerelease);
            Native.Check(ModernUpdate.ReadDeferredUpdate() is null,
                "A channel change retained a checked offer from the prior channel.");

            var previewCheck = ModernUpdate.CaptureDeferredUpdateCheck();
            ModernUpdate.ResetDeferredUpdateIndicator();
            ModernUpdate.RememberDeferredUpdate(previewCheck, new JObject { ["tag_name"] = newerTag }, ModernUpdate.UpdateSource.GitHub);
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

        void SetCached(string key, object value) {
            ((IDictionary)Native.Get(Native.Entries[key]!, "ValueCache")!)[""] = value;
        }
    }
}
