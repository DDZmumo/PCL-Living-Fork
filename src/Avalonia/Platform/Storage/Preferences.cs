// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public sealed record Preferences(string GameRoot, string JavaPath, bool Dark, string Player = "Steve")
{
    static string FileName => Path.Combine(DesktopPaths.Config, "settings.json");

    private ProfileFile? storage;

    public static Preferences Load() => Load(FileName);

    internal static Preferences Load(string path)
    {
        var file = new ProfileFile(path);
        var settings = file.Load(() => new Preferences(DesktopPaths.DefaultGame, "", true),
            value => value is { GameRoot: not null, JavaPath: not null, Player: not null });
        settings.storage = file;
        return settings;
    }

    internal ProfileFile Storage => storage ??= new ProfileFile(FileName);
    public void Save() => Storage.Save(this);
}
