// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public static class RegisteredJava
{
    public static Task<IReadOnlyList<string>> Homes(CancellationToken token, IJavaDiscoverySource? source = null)
    {
        token.ThrowIfCancellationRequested();
        return source?.Homes(token) ?? Task.FromResult<IReadOnlyList<string>>([]);
    }
}
