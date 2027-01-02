// SPDX-License-Identifier: MPL-2.0
using PCL;

namespace PCLLF.Desktop.Backend;

/// <summary>Only a release returned by the shared upstream checker can be passed back for installation.</summary>
public sealed class RoomUpdate
{
    internal TerracottaUpstream Release { get; }
    internal RoomUpdate(TerracottaUpstream release) => Release = release;
    public string Version => Release.Version;
    public string Page => Release.Page;
    public DateTimeOffset? Published => Release.Published;
    public string Notes => Release.Notes;
    public string? Unavailable => Release.Unavailable;
    public bool IsNewerThan(string version) => Release.IsNewerThan(version);
    public bool CanInstall(string version) => Release.Package != null && IsNewerThan(version);
}
