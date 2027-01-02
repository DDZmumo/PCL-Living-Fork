// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal sealed class LinuxJavaDiscovery : IJavaDiscoverySource
{
    public Task<IReadOnlyList<string>> Homes(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    public IEnumerable<string> Executables(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        foreach (var folder in JavaDirectories.ChildDirectories("/usr/lib/jvm"))
        {
            token.ThrowIfCancellationRequested();
            yield return Path.Combine(folder, "bin", "java");
        }
    }
}
