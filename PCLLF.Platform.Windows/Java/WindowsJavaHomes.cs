// SPDX-License-Identifier: MPL-2.0

namespace PCLCS.Platform;

/// <summary>Untrusted candidate directories only. Callers must validate the JVM before use.</summary>
public static class WindowsJavaHomes
{
    public static IReadOnlyList<string> Read(CancellationToken token) =>
        RegisteredJavaRuntimes.Read(token).ToArray();
}
