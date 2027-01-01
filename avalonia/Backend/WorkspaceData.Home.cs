// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

// Match the offline UiCustomType values. Only the preview workspace owns this choice.
public enum HomeSource { Blank = 0, Local = 1, Tips = 3 }
public sealed record HomeSettings(HomeSource Source = HomeSource.Blank, string? File = null);

public sealed partial class WorkspaceData
{
    private HomeSettings home = new();
    public HomeSettings Home
    {
        get => home;
        set => home = value ?? new();
    }
}
