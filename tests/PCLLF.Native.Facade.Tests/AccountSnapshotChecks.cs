// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
extern alias classic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Classic = classic::PCL;
using PCL;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static class AccountSnapshotChecks {
    internal static void Run(FixtureEnvironment environment) {
        var store = new SkinLibraryStore(Path.Combine(environment.Data, "AccountSnapshots"), _ => { });
        var first = store.ImportTexture("First", SkinLibraryChecks.Png(64, 64));
        var other = store.ImportTexture("Other", SkinLibraryChecks.Png(64, 64, 45));
        var cape = store.ImportTexture("Cape", SkinLibraryChecks.Png(64, 32), SkinTextureKind.Cape);
        var path = Path.Combine(store.RootDirectory, "OfflineAppearances.json");
        store.SetOfflineTexture("Player", SkinTextureKind.Skin, first.Id);
        store.SetOfflineTexture("Second", SkinTextureKind.Skin, other.Id);
        var initial = store.GetOfflineAppearance("Second");
        int revision = store.OfflineAppearanceRevision;

        // An exclusive handle permits metadata queries on Windows, but any content read fails.
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
            for (int i = 0; i < 300; i++)
                Native.Check(ReferenceEquals(initial, store.GetOfflineAppearance("Second")) &&
                    store.FindOfflineSkinFile("Player") == Path.Combine(store.RootDirectory, first.Id),
                    "An unchanged assignment file was reopened during display refresh.");
            CheckOtherPlayer(store, initial);
            ExpectIo(() => store.ReadOfflineTextures("Second"), "Launch trusted a stale assignment.");
            ExpectIo(() => store.SetOfflineTexture("Second", SkinTextureKind.Skin, null), "An edit trusted a stale assignment.");
            Native.Check(store.OfflineAppearanceRevision == revision, "A failed edit invalidated the role list.");
        }
        store.SetOfflineTexture("Second", SkinTextureKind.Cape, cape.Id);
        Native.Check(store.OfflineAppearanceRevision != revision &&
            store.GetOfflineAppearance("Second") == new OfflineSkinAppearance(other.Id, cape.Id),
            "A successful local change did not invalidate the display snapshot.");
        var renamed = store.Rename(other.Id, "Third");
        Native.Check(store.GetOfflineAppearance("Second").SkinId == renamed.Id, "Rename kept a stale skin assignment.");
        store.Remove(renamed.Id);
        Native.Check(store.GetOfflineAppearance("Second") == new OfflineSkinAppearance(null, cape.Id), "Removal lost the retained cape.");

        var external = new SkinLibraryStore(store.RootDirectory, _ => { });
        external.SetOfflineTexture("Second", SkinTextureKind.Skin, first.Id);
        Native.Check(store.GetOfflineAppearance("Second") == new OfflineSkinAppearance(first.Id, cape.Id),
            "A second store's change was not picked up.");
        File.WriteAllText(path, "{");
        ExpectIo(() => store.GetOfflineAppearance("Second"), "Invalid assignments reused the last valid display.");
        File.Delete(path);
        Native.Check(store.GetOfflineAppearance("Second") == new OfflineSkinAppearance(), "Deletion left an assigned skin.");
        external.SetOfflineTexture("Second", SkinTextureKind.Cape, cape.Id);
        Native.Check(store.GetOfflineAppearance("Second").CapeId == cape.Id, "Recreation of the assignments was missed.");
        CheckSites();
    }

    private static void ExpectIo(Action action, string message) {
        try { action(); } catch (IOException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void CheckOtherPlayer(SkinLibraryStore store, OfflineSkinAppearance expected) {
        var host = Native.Get(Native.Field(typeof(Settings), "Backend").GetValue(null)!, "host")!;
        var read = Native.Get(host, "ReadRegistry");
        var identify = (Func<string>)Native.Get(host, "Identify")!;
        var names = LegacySettingsCrypto.Encrypt("Player¨Second", "PCL" + identify());
        var before = new[] { "LoginType", "LoginLegacyName" }.ToDictionary(key => key, key => Settings.Entries[key].ValueCache.GetValueOrDefault(""));
        try {
            Native.Set(host, "ReadRegistry", new Func<string, string, string?, string?>((_, key, fallback) => key switch {
                LfRegistryStorage.LoginTypeName => ((int)ModLaunch.McLoginType.Legacy).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "LoginLegacyName" => names, _ => fallback
            }));
            var account = new SkinLibraryApplicationService(store).ReadAccount("Second");
            Native.Check(account.Target?.Name == "Second" && account.CanImportCurrent && ReferenceEquals(account.OfflineAppearance, expected),
                "A non-active role did not resolve its skin from the current display snapshot.");
            CheckOfflineDeck(Path.Combine(store.RootDirectory, "Deck"));
        } finally {
            Native.Set(host, "ReadRegistry", read);
            Restore(before);
        }
    }

    private static void CheckOfflineDeck(string root) {
        var store = new SkinLibraryStore(root, _ => { });
        var writer = new SkinLibraryStore(root, _ => { });
        var first = writer.ImportTexture("First", SkinLibraryChecks.Png(64, 64));
        var other = writer.ImportTexture("Other", SkinLibraryChecks.Png(64, 64, 45));
        var service = LauncherApplicationServices.SkinLibrary;
        var original = Native.Get(service, "library");
        var login = Native.Field(typeof(InstanceLogin), "active");
        var priorLogin = login.GetValue(null);
        // This test calls Open outside Application.Run. Give async avatar callbacks
        // the same UI context as a real account page before requesting any heads.
        var previousContext = SynchronizationContext.Current;
        try {
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            Native.Set(service, "library", new Lazy<SkinLibraryService>(() => new(store, LauncherApplicationServices.Session.Accounts)));
            using var view = new GlassLauncherView();
            using var page = new GlassAccountWorkspace(view);
            page.Open();
            var heads = (Dictionary<string, Task<BitmapSource?>>)Native.Get(page, "_offlineHeads")!;
            var cards = (List<FrameworkElement>)Native.Get(page, "_cards")!;
            var initial = Head();
            writer.SetOfflineTexture("Second", SkinTextureKind.Skin, first.Id);
            var added = CheckRefresh(initial, "external creation");
            writer.SetOfflineTexture("Second", SkinTextureKind.Skin, other.Id);
            var changed = CheckRefresh(added, "external edit");
            Native.Check(!Pixel(added.Result!).SequenceEqual(Pixel(changed.Result!)), "The rendered second player's skin did not change.");
            File.Delete(Path.Combine(root, "OfflineAppearances.json"));
            var removed = CheckRefresh(changed, "external deletion");
            foreach (var provider in new[] { ModLaunch.McLoginType.Ms, ModLaunch.McLoginType.Auth }) {
                login.SetValue(null, new InstanceLogin(provider));
                page.Refresh();
                writer.SetOfflineTexture("Second", SkinTextureKind.Skin, provider == ModLaunch.McLoginType.Ms ? first.Id : other.Id);
                login.SetValue(null, priorLogin);
                page.Refresh();
                var reopened = Head();
                Native.Check(!ReferenceEquals(removed, reopened) && reopened.Result != null,
                    $"Returning from {provider} reused a cached offline avatar.");
                removed = reopened;
            }

            Task<BitmapSource?> Head() {
                VisualAssetChecks.Pump(() => heads.ContainsKey("Second") && heads.Values.All(task => task.IsCompleted),
                    "Offline card head tasks");
                VisualAssetChecks.Drain();
                var avatar = heads["Second"];
                var card = cards.Single(item => AutomationProperties.GetName(item) == "Second");
                var profile = (StackPanel)((Grid)((Grid)card.Tag).Children[0]).Tag;
                var image = ((Border)profile.Children[0]).Child as Image;
                Native.Check(LauncherAccountSession.OfflineName == "Player", "Resolving the second card changed the active player.");
                Native.Check(avatar.Result is not null && ReferenceEquals(image?.Source, avatar.Result),
                    "The second card did not show its own loaded image.");
                return avatar;
            }
            void Poll() {
                // Expire only the five-second fallback, preserving the current identity and binding revision.
                var request = Native.Get(page, "_offlineRequest")!;
                Native.Set(request, "Item5", 0L);
                Native.Set(page, "_offlineRequest", request);
                page.Refresh();
            }
            Task<BitmapSource?> CheckRefresh(Task<BitmapSource?> previous, string action) {
                int revision = store.OfflineAppearanceRevision;
                Poll();
                var next = Head();
                Native.Check(!ReferenceEquals(previous, next) && store.OfflineAppearanceRevision == revision + 1,
                    $"The inactive player's avatar was not invalidated once on {action}.");
                Poll();
                Native.Check(ReferenceEquals(next, heads["Second"]) && store.OfflineAppearanceRevision == revision + 1,
                    $"An unchanged probe repeated the invalidation after {action}.");
                return next;
            }
            static byte[] Pixel(BitmapSource avatar) {
                var sample = new byte[4];
                avatar.CopyPixels(new Int32Rect(avatar.PixelWidth / 2, avatar.PixelHeight / 2, 1, 1), sample, 4, 0);
                return sample;
            }
        } finally {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            login.SetValue(null, priorLogin);
            Native.Set(service, "library", original);
        }
    }

    private static void CheckSites() {
        const string sites = """
            [{"Name":"Fixture","Server":"https://fixture.invalid/api","Accounts":[{"Username":"fixture",
              "Password":"dummy","AccessToken":"old","ClientToken":"client","SelectedId":"one",
              "Profiles":[{"Id":"one","Name":"First"},{"Id":"two","Name":"Second"}]}]}]
            """;
        const string selection = """{"Server":"https://fixture.invalid/api","Username":"fixture","ProfileId":"one"}""";
        var before = new[] { "LfSkinSites", "LfSkinSiteSelection", "LfSkinSiteActive" }
            .ToDictionary(key => key, key => Settings.Entries[key].ValueCache.GetValueOrDefault(""));
        try {
            Native.Cache("LfSkinSites", sites);
            Native.Cache("LfSkinSiteSelection", selection);
            Native.Cache("LfSkinSiteActive", 1);
            var display = GlassSkinSites.CurrentForDisplay() ?? throw new InvalidOperationException("Missing site display.");
            for (int i = 0; i < 300; i++)
                Native.Check(ReferenceEquals(display, GlassSkinSites.CurrentForDisplay()), "Unchanged site display was rebuilt.");
            var role = GlassSkinSites.Characters(display.ToSite()).First();
            Native.Check(role.Profile.Name == "First" && role.Account.Profiles.Count == 2 &&
                role.Account.Password == "" && role.Account.AccessToken == "" && role.Account.ClientToken == "",
                "Account cards lost their role list or retained credentials.");
            role.Profile.Name = "Edited";
            Native.Check(GlassSkinSites.Characters(display.ToSite()).First().Profile.Name == "First" && GlassSkinSites.CurrentForLaunch()?.Account.AccessToken == "old",
                "The mutable card role escaped into the display cache or launch state.");
            Native.Cache("LfSkinSiteSelection", selection.Replace("one", "two"));
            Native.Check(GlassSkinSites.CurrentForDisplay()?.Request.Name == "Second", "A role switch retained the previous profile.");
            Native.Cache("LfSkinSites", sites.Replace("Second", "Latest").Replace("old", "new"));
            Native.Check(GlassSkinSites.CurrentForDisplay()?.ProfileName == "Latest" && GlassSkinSites.CurrentForLaunch()?.Account.AccessToken == "new",
                "Updated site settings did not reach the display or the launch credential read.");
            Native.Cache("LfSkinSites", "[]");
            Native.Check(GlassSkinSites.CurrentForDisplay() == null, "Deleting the server retained a role.");
            Native.Cache("LfSkinSites", sites);
            Native.Check(GlassSkinSites.CurrentForDisplay()?.ProfileName == "Second", "The restored server was not rediscovered.");
            Native.Cache("LfSkinSiteActive", 0);
            Native.Check(GlassSkinSites.CurrentForDisplay() == null, "Deactivation retained a site role.");
        } finally { Restore(before); }
        CheckClassicSites(sites, selection);
    }

    private static void CheckClassicSites(string sites, string selection) {
        var before = new[] { "LfSkinSites", "LfSkinSiteSelection", "LfSkinSiteActive" }
            .ToDictionary(key => key, key => Classic.Settings.Entries[key].ValueCache.GetValueOrDefault(""));
        try {
            Classic.Settings.Entries["LfSkinSites"].ValueCache[""] = sites;
            Classic.Settings.Entries["LfSkinSiteSelection"].ValueCache[""] = selection;
            Classic.Settings.Entries["LfSkinSiteActive"].ValueCache[""] = 1;
            var display = Classic.GlassSkinSites.CurrentForDisplay() ?? throw new InvalidOperationException("Missing classic site.");
            var role = display.ToCharacter();
            Native.Check(ReferenceEquals(display, Classic.GlassSkinSites.CurrentForDisplay()) && role.Profile.Name == "First" &&
                role.Account.AccessToken == "" && role.Account.Password == "" && role.Account.ClientToken == "" &&
                Classic.GlassSkinSites.CurrentForLaunch()?.Account.AccessToken == "old",
                "Classic account display leaked credentials or changed the login source.");
            Classic.Settings.Entries["LfSkinSiteSelection"].ValueCache[""] = selection.Replace("one", "two");
            Native.Check(Classic.GlassSkinSites.CurrentForDisplay()?.ToCharacter().Profile.Name == "Second",
                "Classic account refresh did not select the new role.");
        } finally {
            foreach (var (key, value) in before) {
                if (value is null) Classic.Settings.Entries[key].ValueCache.TryRemove("", out _);
                else Classic.Settings.Entries[key].ValueCache[""] = value;
            }
        }
    }

    private static void Restore(Dictionary<string, object?> before) {
        foreach (var (key, value) in before) {
            if (value is null) Settings.Entries[key].ValueCache.TryRemove("", out _);
            else Native.Cache(key, value);
        }
    }
}
