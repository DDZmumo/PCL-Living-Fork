// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public interface IDesktopFileActions
{
    void Open(string location);
    Task<bool> RevealAsync(string file);
    Task TrashAsync(string path, CancellationToken token);
}
