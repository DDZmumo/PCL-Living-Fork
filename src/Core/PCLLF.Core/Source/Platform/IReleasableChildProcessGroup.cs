// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Platform;

/// <summary>A group whose children can deliberately outlive the launching process.</summary>
public interface IReleasableChildProcessGroup : IChildProcessGroup {
    bool TryKeepAlive();
}
