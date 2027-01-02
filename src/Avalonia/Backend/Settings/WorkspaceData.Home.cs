// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

// Match the UiCustomType values. Only the preview workspace owns this choice.
public enum HomeSource { Blank = 0, Local = 1, Online = 2, Tips = 3 }
public sealed record HomeSettings(HomeSource Source = HomeSource.Blank, string? File = null)
{
    public string? Address { get; init; }
    public string? ContentHash { get; init; }
}

public sealed partial class WorkspaceData
{
    private HomeSettings home = new();
    public HomeSettings Home
    {
        get => home;
        set => home = value ?? new();
    }
}
