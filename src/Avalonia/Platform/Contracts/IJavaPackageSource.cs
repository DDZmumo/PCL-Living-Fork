// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public interface IJavaPackageSource
{
    bool Manages(string path, string vendor);
    Task<string?> Candidate(int major, CancellationToken token);
}
