// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public interface IWpfSettingsSource
{
    WpfSettingsSnapshot? Read(string? location);
}
