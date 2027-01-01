// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Modern;

/// <summary>Instances are owned by one workbench. No page receives the shell control.</summary>
internal sealed class WorkspacePages : IDisposable
{
    internal PageContext Context { get; }
    internal PageSurface Surface { get; } = new();
    internal WorkspaceLayout Layout { get; }
    internal AboutPage About { get; }
    internal AccountPages Accounts { get; }
    internal DownloadPages Downloads { get; }
    internal ExportPages Export { get; }
    internal HelpPage Help { get; }
    internal HomePages Home { get; }
    internal InstancePages Instances { get; }
    internal JavaPages Java { get; }
    internal KeybindingPages Keybindings { get; }
    internal LaunchPages Launch { get; }
    internal LinksPage Links { get; }
    internal LivingPage Living { get; }
    internal LogPages Logs { get; }
    internal MediaPage Media { get; }
    internal ModPages Mods { get; }
    internal MultiplayerPages Multiplayer { get; }
    internal ResourcePages Resources { get; }
    internal SettingsPages Settings { get; }
    internal TaskPages Tasks { get; }
    internal ToolPages Tools { get; }
    internal WorldPages Worlds { get; }

    internal WorkspacePages(Workbench model)
    {
        Context = new PageContext(model, Navigate);
        Layout = new(this);
        About = new(this);
        Accounts = new(this);
        Downloads = new(this);
        Export = new(this);
        Help = new(this);
        Home = new(this);
        Instances = new(this);
        Java = new(this);
        Keybindings = new(this);
        Launch = new(this);
        Links = new(this);
        Living = new(this);
        Logs = new(this);
        Media = new(this);
        Mods = new(this);
        Multiplayer = new(this);
        Resources = new(this);
        Settings = new(this);
        Tasks = new(this);
        Tools = new(this);
        Worlds = new(this);
    }

    internal void Mount()
    {
        Context.Model.PageUpdated += Layout.RenderPage;
        Living.RestoreLocalAgent();
        Layout.RenderPage();
    }

    public void Dispose()
    {
        Context.Model.PageUpdated -= Layout.RenderPage;
        Context.Dispose();
        Worlds.ResetWorldPreview();
        Living.StopLiving();
        Home.UnbindHome();
        Media.Dispose();
    }

    private void Navigate(Route target) => Layout.Navigate(target);
}
