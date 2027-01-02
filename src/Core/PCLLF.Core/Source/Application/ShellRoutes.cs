// SPDX-License-Identifier: MPL-2.0
using PCLCS.Startup;

namespace PCLCS.Applications;

/// <summary>
/// Maps the launcher's existing page codes to stable IDs. The two windows reuse subpage numbers
/// across unrelated sections. Detail pages require live payloads and cannot be reconstructed here.
/// </summary>
public static class ShellRoutes {
    private sealed record Route(LegacyMainPage Page, string Id, (int Code, string? Name)[] Sections);
    private static readonly (int, string?)[] Resources = [
        (2, "mods"), (3, "modpacks"), (4, "data-packs"), (5, "resource-packs"), (6, "shaders"), (7, "maps")
    ];
    private static readonly Route[] Routes = [
        new(LegacyMainPage.Launch, "home", [(0, null)]),
        new(LegacyMainPage.InstanceSelect, "instances", [(0, null)]),
        new(LegacyMainPage.TaskManager, "tasks", [(0, null)]),
        new(LegacyMainPage.Link, "multiplayer", [(0, null)]),
        new(LegacyMainPage.Download, "downloads", [(0, "install"), .. Resources]),
        new(LegacyMainPage.Favorites, "favorites", Resources),
        new(LegacyMainPage.Setup, "settings", [
            (0, "launch"), (2, "appearance"), (3, "general"), (4, "updates"), (5, "personal"),
            (6, "java"), (7, "downloads"), (8, "backup"), (9, "experiments"), (10, "language")
        ]),
        new(LegacyMainPage.Other, "more", [
            (0, "help"), (1, "about"), (2, "tools"), (3, "schematics"), (4, "logs"),
            (5, "agent"), (6, "world-explorer"), (7, "links")
        ]),
        new(LegacyMainPage.InstanceSetup, "instance", [
            (0, "overview"), (1, "launch"), (2, "modify"), (3, "mods"), (4, "mods-disabled"),
            (5, "export"), (6, "saves"), (7, "screenshots"), (8, "resource-packs"), (9, "shaders"),
            (10, "schematics"), (11, "keybindings"), (12, "restore-points"), (14, "clone"),
            (15, "pack-update"), (16, "personal"), (18, "move"), (19, "java"), (20, "login")
        ])
    ];

    public static (string RouteId, string? SubPage)? Describe(LegacyMainPage page, int subPage) {
        foreach (var route in Routes) {
            if (route.Page != page) continue;
            foreach (var section in route.Sections)
                if (section.Code == subPage) return (route.Id, section.Name);
        }
        return null;
    }

    /// <summary>Missing sections open the default. Unknown or unavailable destinations return null.</summary>
    public static (LegacyMainPage Page, int SubPage)? Resolve(ShellSnapshot snapshot, ShellKind target) {
        // Classic's schematic entry opens a modal picker. Restore only an already chosen instance.
        if (target == ShellKind.Classic && snapshot is { RouteId: "more", SubPage: "schematics" })
            return string.IsNullOrWhiteSpace(snapshot.SettingsInstancePath) ? null : (LegacyMainPage.InstanceSetup, 10);

        foreach (var route in Routes) {
            if (route.Id != snapshot.RouteId) continue;
            foreach (var section in route.Sections)
                if (snapshot.SubPage is null || section.Name == snapshot.SubPage) return (route.Page, section.Code);
        }
        return null;
    }
}
