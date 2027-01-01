// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace PCLCS.Platform;

public interface IChildProcessGroup : IDisposable {
    bool IsActive { get; }
    bool TryAttach(Process process);
}

public interface IUserCredentialProtection {
    byte[] Protect(byte[] plain, byte[] purpose);
    byte[] Unprotect(byte[] protectedBytes, byte[] purpose);
}

/// <summary>Desktop runtime locations. Recursive search and direct installations have different safety rules.</summary>
public interface IJavaDiscovery {
    IReadOnlyList<string> CandidateFolders(CancellationToken token);
    IEnumerable<string> DirectFolders(CancellationToken token);
}

public interface IJavaInstallerPlatform {
    void VerifyPublisher(string path, string vendor);
    int RunInstaller(ProcessStartInfo start);
}

public readonly record struct PhysicalMemorySnapshot(ulong TotalPhysicalMemory, ulong AvailablePhysicalMemory);

public interface ILauncherPlatform {
    bool MemoryOptimizationAvailable { get; }
    void OptimizeMemory();
    PhysicalMemorySnapshot? PhysicalMemory();
    IChildProcessGroup CreateChildProcessGroup();
    IUserCredentialProtection? Credentials { get; }
    IJavaDiscovery? JavaDiscovery => null;
    IEnumerable<string> RegisteredJavaHomes(CancellationToken token);
}

internal sealed class PortableLauncherPlatform : ILauncherPlatform {
    public bool MemoryOptimizationAvailable => false;
    public void OptimizeMemory() => throw new PlatformNotSupportedException("当前平台不支持内存优化。");
    public PhysicalMemorySnapshot? PhysicalMemory() => null;
    public IChildProcessGroup CreateChildProcessGroup() => throw new PlatformNotSupportedException("当前宿主没有子进程组实现。");
    public IUserCredentialProtection? Credentials => null;
    public IEnumerable<string> RegisteredJavaHomes(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return Array.Empty<string>();
    }
}
