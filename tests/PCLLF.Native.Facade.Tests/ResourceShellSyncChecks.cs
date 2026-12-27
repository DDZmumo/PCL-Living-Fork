// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceShellSyncChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckNotes(environment);
        CheckDownloadFolders(environment);
        environment.AssertNoForbiddenIo();
    }

    private static void CheckNotes(FixtureEnvironment environment) {
        var metadata = new JObject {
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = "NoteSyncFixture",
            ["Slug"] = "note-sync", ["RawName"] = "Note Sync", ["Description"] = "Fixture", ["DownloadCount"] = 0,
            ["LastUpdate"] = new DateTime(2025, 1, 1), ["Tags"] = new JArray()
        };
        var modernProject = new ResourceProject((JObject)metadata.DeepClone());
        var secondProject = new ResourceProject((JObject)metadata.DeepClone());
        var store = ResourceNoteStore.LauncherWide;
        Native.Check(Native.Full(store.FilePath).StartsWith(Native.Full(environment.Root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "The notes test could access the actual launcher folder.");

        string? ReadSecond() => ResourceNotes.Get(secondProject);
        bool SaveSecond(string? text) => ResourceNotes.Set(secondProject, text);
        var modernView = new Border();
        var secondView = new Border();
        int modernUpdates = 0, secondUpdates = 0;
        ResourceNotes.Observe(modernView, () => modernUpdates++);
        ResourceNotes.Observe(secondView, () => secondUpdates++);
        modernView.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        secondView.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        try {
            Native.Check(ResourceNotes.Get(modernProject) is null && ReadSecond() is null, "The fresh fixture already had a note.");
            Native.Check(ResourceNotes.Set(modernProject, "  modern\r\nsave  ") && ReadSecond() == "modern\nsave",
                "The second view missed a note created by the modern interface.");
            Native.Check(secondUpdates == 1 && modernUpdates == 1, "A save did not notify both loaded views exactly once.");
            Native.Check(SaveSecond("second edit") && ResourceNotes.Get(modernProject) == "second edit",
                "The modern cache missed a note edited by another view.");
            Native.Check(modernUpdates == 2 && secondUpdates == 2, "A second edit did not notify both loaded views.");
            modernView.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Native.Check(SaveSecond("") && ResourceNotes.Get(modernProject) is null && ReadSecond() is null,
                "Removing a note did not update both interfaces.");
            Native.Check(modernUpdates == 2 && secondUpdates == 3, "An unloaded view still received note events.");

            Native.Check(ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, "NoteSyncFixture", out var identity),
                "The notes fixture has an invalid resource identity.");
            Native.Check(SaveSecond("last good"), "Could not seed a recoverable note snapshot.");
            File.WriteAllText(store.FilePath, "malformed fixture");
            Native.Check(!store.TrySet(identity, "should fail", out _) &&
                ResourceNotes.Get(modernProject) == "last good" && File.ReadAllText(store.FilePath) == "malformed fixture",
                "A failed note save corrupted the file or the in-memory snapshot.");
        } finally {
            modernView.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            secondView.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        }
    }

    private static void CheckDownloadFolders(FixtureEnvironment environment) {
        var modernHost = ResourceDownloadOperations.CreateHost();
        var history = modernHost.CachedFolders;
        Native.Check(ReferenceEquals(history, ResourceDownloadOperations.CreateHost().CachedFolders), "Download hosts lost their shared folder history.");

        string original = Path.Combine(environment.Root, "versions", "from-instance");
        string other = Path.Combine(environment.Root, "versions", "other-instance");
        string picked = Path.Combine(environment.Root, "manual-folder");
        var modernMinecraft = typeof(ModMinecraft);
        var modernSelection = Native.Property(modernMinecraft, "_McInstanceSelected");
        var previousModern = modernSelection.GetValue(null);
        static void ApplyCurrentPath(Type frontend) {
            var host = Native.Call(frontend, "CreateMinecraftHost", null)!;
            ((Action)Native.Get(host, "ClearDownloadFolderCache")!)();
        }

        try {
            modernSelection.SetValue(null, new ModMinecraft.McInstance(original + Path.DirectorySeparatorChar));
            ApplyCurrentPath(modernMinecraft);
            history.Remember(ResourceTypes.Mod, picked);
            history.Remember(ResourceTypes.ResourcePack, picked);
            modernSelection.SetValue(null, new ModMinecraft.McInstance(original + Path.DirectorySeparatorChar));
            ApplyCurrentPath(modernMinecraft);
            Native.Check(history.Get(ResourceTypes.Mod) == picked && history.Get(ResourceTypes.ResourcePack) == picked,
                "Opening another view for the same instance discarded its manual download folders.");
            modernSelection.SetValue(null, new ModMinecraft.McInstance(other + Path.DirectorySeparatorChar));
            ApplyCurrentPath(modernMinecraft);
            Native.Check(history.Get(ResourceTypes.Mod) is null && history.Get(ResourceTypes.ResourcePack) is null,
                "Selecting a different instance did not invalidate the stale default folder.");
        } finally {
            modernSelection.SetValue(null, previousModern);
        }
    }
}
