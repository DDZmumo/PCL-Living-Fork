// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

/// <summary>Optional OS registrations precede PATH, filesystem probes follow it.</summary>
public interface IJavaDiscoverySource
{
    Task<IReadOnlyList<string>> Homes(CancellationToken token);
    IEnumerable<string> Executables(CancellationToken token);
}
