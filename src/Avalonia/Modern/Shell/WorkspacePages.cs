// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Modern;

/// <summary>Instances are owned by one workbench. No page receives the shell control.</summary>
internal sealed class WorkspacePages
{
    internal PageContext Context { get; }
    internal PageSurface Surface { get; } = new();
    internal WorkspaceLayout Layout { get; }
    internal AboutPage About { get; }
    internal DownloadPages Downloads { get; }
    internal ExportPages Export { get; }
    internal HelpPage Help { get; }
    internal InstancePages Instances { get; }
    internal JavaPages Java { get; }
    internal KeybindingPages Keybindings { get; }
    internal LaunchPages Launch { get; }
    internal LinksPage Links { get; }
    internal LivingPage Living { get; }
    internal MediaPage Media { get; }
    internal ModPages Mods { get; }
    internal MultiplayerPages Multiplayer { get; }
    internal ResourcePages Resources { get; }
    internal SettingsPages Settings { get; }
    internal WorldPages Worlds { get; }

    internal WorkspacePages(Workbench model)
    {
        Context = new PageContext(model, Navigate);
        Layout = new(this);
        About = new(this);
        Downloads = new(this);
        Export = new(this);
        Help = new(this);
        Instances = new(this);
        Java = new(this);
        Keybindings = new(this);
        Launch = new(this);
        Links = new(this);
        Living = new(this);
        Media = new(this);
        Mods = new(this);
        Multiplayer = new(this);
        Resources = new(this);
        Settings = new(this);
        Worlds = new(this);
    }

    private void Navigate(Route target) => Layout.Navigate(target);
}
