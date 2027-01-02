// SPDX-License-Identifier: MPL-2.0
using System.Runtime.Versioning;
using System.Security.Cryptography;
using PCLCS.Agent;

namespace PCLCS.Platform;

[SupportedOSPlatform("windows")]
public sealed class WindowsLauncherPlatform : ILauncherPlatform, IUserCredentialProtection, IJavaDiscovery {
    public bool MemoryOptimizationAvailable => OperatingSystem.IsWindows();
    public void OptimizeMemory() {
        if (!MemoryOptimizationAvailable) throw new PlatformNotSupportedException();
        PCL.NativeMemoryOptimizer.Run();
    }
    public PhysicalMemorySnapshot? PhysicalMemory() => WindowsSystemServices.GetPhysicalMemory();
    public IChildProcessGroup CreateChildProcessGroup() => new WindowsChildProcessJobObject();
    public IUserCredentialProtection Credentials => this;
    public byte[] Protect(byte[] plain, byte[] purpose) => ProtectedData.Protect(plain, purpose, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] protectedBytes, byte[] purpose) => ProtectedData.Unprotect(protectedBytes, purpose, DataProtectionScope.CurrentUser);
    public IEnumerable<string> RegisteredJavaHomes(CancellationToken token) => RegisteredJavaRuntimes.Read(token);
    public IJavaDiscovery? JavaDiscovery => OperatingSystem.IsWindows() ? this : null;
    IReadOnlyList<string> IJavaDiscovery.CandidateFolders(CancellationToken token) => WindowsJavaLocations.CandidateFolders(token);
    IEnumerable<string> IJavaDiscovery.DirectFolders(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var homes = RegisteredJavaHomes(token).Concat(
            [Environment.GetEnvironmentVariable("JAVA_HOME"), Environment.GetEnvironmentVariable("JDK_HOME")]);
        return WindowsJavaLocations.DirectFolders(Environment.GetEnvironmentVariable("PATH"), homes, token);
    }
}
