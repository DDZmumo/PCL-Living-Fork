// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Platform;

/// <summary>Authenticates the actual application binary and starts the platform replacement protocol.</summary>
public interface ILauncherUpdateInstaller {
    void ValidateExecutable(string staged, string expectedHash);
    void BeginReplacement(string staged, string expectedHash);
}
