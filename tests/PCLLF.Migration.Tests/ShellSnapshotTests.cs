// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLCS.Startup;
using Json = System.Text.Json.JsonSerializer;
using Page = PCLCS.Startup.LegacyMainPage;

internal static class ShellSnapshotTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("shell snapshots serialize only handoff data and retain distinct instance identities", Snapshot);
        yield return ("shell page IDs round-trip independently of reused section numbers", Routes);
        yield return ("shell recovery ignores unknown routes, live details and unconfirmed commands", Fallback);
    }

    private static void Check(bool condition, string error) {
        if (!condition) throw new InvalidOperationException(error);
    }

    private static void Snapshot() {
        Check((int)ShellKind.Classic == 0 && (int)ShellKind.Modern == 1, "UiShellStyle changed");
        var snapshot = new ShellSnapshot {
            Kind = ShellKind.Modern, RouteId = "instance", SubPage = "java", ScrollAnchor = .625,
            InstancePath = "fixture/versions/一 号", SettingsInstancePath = "fixture/versions/two",
            Left = -1200.5, Top = 108.75, Width = 900, Height = 720, Maximized = true,
            MonitorId = "secondary", FocusName = "JavaPicker"
        };
        var json = Json.Serialize(snapshot);
        Check(Json.Deserialize<ShellSnapshot>(json) == snapshot, "handoff lost value data");
        Check(JsonConvert.DeserializeObject<ShellSnapshot>(JsonConvert.SerializeObject(snapshot)) == snapshot,
            "launcher JSON changed the payload");
        string[] expected = ["Kind", "RouteId", "SubPage", "InstancePath", "SettingsInstancePath", "ScrollAnchor",
            "Left", "Top", "Width", "Height", "Maximized", "MonitorId", "FocusName"];
        var properties = JObject.Parse(json).Properties().ToArray();
        Check(expected.ToHashSet().SetEquals(properties.Select(p => p.Name)) && properties.All(p => p.Value is JValue),
            "snapshot contains unexpected state");
    }

    private static void Routes() {
        var settings = ShellRoutes.Describe(Page.Setup, 2);
        Check(settings == ("settings", "appearance") && ShellRoutes.Describe(Page.Other, 2) == ("more", "tools"),
            "same numeric route resolved outside its parent");
        Check(ShellRoutes.Resolve(new() { RouteId = "favorites" }, ShellKind.Modern) == (Page.Favorites, 2),
            "missing category should open Mod");
        Check(ShellRoutes.Resolve(new(), ShellKind.Classic) == (Page.Launch, 0), "default shell page");
        int count = 0;
        foreach (var page in Enum.GetValues<LegacyMainPage>())
            for (int sub = -1; sub <= 21; sub++) {
                if (ShellRoutes.Describe(page, sub) is not { } id) continue;
                count++;
                var snapshot = new ShellSnapshot { RouteId = id.RouteId, SubPage = id.SubPage };
                Check(ShellRoutes.Resolve(snapshot, ShellKind.Modern) == (page, sub), $"modern {id}");
                if (id != ("more", "schematics"))
                    Check(ShellRoutes.Resolve(snapshot, ShellKind.Classic) == (page, sub), $"classic {id}");
            }
        Check(count == 54, $"unexpected restorable destinations: {count}");
        foreach (var option in PCLCS.LauncherVisibility.Setup)
            Check(ShellRoutes.Describe(Page.Setup, option.Route) != null, $"missing setting {option.Key}");
        foreach (var option in PCLCS.LauncherVisibility.More)
            Check(ShellRoutes.Describe(Page.Other, option.Route) != null, $"missing More item {option.Key}");
    }

    private static void Fallback() {
        var source = new ShellSnapshot { RouteId = "more", SubPage = "schematics", InstancePath = "versions/selected" };
        Check(ShellRoutes.Resolve(source, ShellKind.Classic) is null, "implicit instance picker");
        var chosen = source with { SettingsInstancePath = "versions/editor" };
        Check(ShellRoutes.Resolve(chosen, ShellKind.Classic) == (Page.InstanceSetup, 10), "wrong schematic editor");
        Check(source.InstancePath == chosen.InstancePath, "launch selection changed");
        foreach (var invalid in new[] {
            source with { RouteId = "missing" }, source with { SubPage = "4" },
            source with { RouteId = "home", SubPage = "about" }, source with { RouteId = "settings", SubPage = "links" }
        }) Check(ShellRoutes.Resolve(invalid, ShellKind.Modern) is null, $"admitted invalid route {invalid.RouteId}");
        Check(ShellRoutes.Describe(Page.HelpDetail, 0) is null && ShellRoutes.Describe(Page.ResourceDetail, 0) is null &&
            ShellRoutes.Describe(Page.Download, 1) is null && ShellRoutes.Describe((Page)99, 0) is null,
            "unsupported live page can cross a shell boundary");
    }
}
