// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public interface IDesktopService
{
    Task<string?> PickFolderAsync();
    Task<string?> PickExecutableAsync();
    void OpenFolder(string path);
}
