// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public interface IGameWindowService
{
    Task SetTitle(int pid, string title, IProgress<string> log, CancellationToken token,
        string? javaPath, Func<bool>? current, bool maximize);
}
