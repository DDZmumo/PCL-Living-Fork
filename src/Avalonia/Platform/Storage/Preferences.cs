// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public sealed record Preferences(string GameRoot, string JavaPath, bool Dark, string Player = "Steve")
{
    static string FileName => Path.Combine(DesktopPaths.Config, "settings.json");

    private ProfileFile? storage;

    public static Preferences Load()
    {
        var file = new ProfileFile(FileName);
        var settings = file.Load(() => new Preferences(DesktopPaths.DefaultGame, "", true),
            value => value is { GameRoot: not null, JavaPath: not null, Player: not null });
        settings.storage = file;
        return settings;
    }

    public void Save() => (storage ??= new ProfileFile(FileName)).Save(this);
}
