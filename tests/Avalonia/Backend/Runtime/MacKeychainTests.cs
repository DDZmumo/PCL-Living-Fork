// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using PCLLF.Desktop.Platform;
using PCLLF.Host.MacOS;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class MacKeychainTests
{
    private sealed class DisposableKeychainFactAttribute : FactAttribute
    {
        public DisposableKeychainFactAttribute()
        {
            if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("PCLLF_TEST_KEYCHAIN") != "1")
                Skip = "Run only on an isolated macOS desktop with PCLLF_TEST_KEYCHAIN=1.";
        }
    }

    [DisposableKeychainFact]
    public async Task TemporaryKeychainHasScopedReadRotationAndDeletion()
    {
        var root = Directory.CreateTempSubdirectory("PCL 临时钥匙串 ");
        var password = RandomNumberGenerator.GetBytes(32);
        try
        {
            int status = SecKeychainCreate(Path.Combine(root.FullName, "test.keychain"),
                password.Length, password, 0, 0, out var keychain);
            Assert.Equal(0, status);
            Assert.NotEqual(0, keychain);
            try
            {
                // A null handle would select the system's search list. Never use it in this fixture.
                var first = new MacCredentials(root.FullName, keychain);
                var second = new MacCredentials(Path.Combine(root.FullName, "另一个配置"), keychain);
                const CredentialKind kind = CredentialKind.External;
                const string site = "https://offline.invalid/";
                Assert.Null(await first.ReadAsync(kind, site, default));
                await first.SaveAsync(kind, site, "测试甲", default);
                Assert.Equal("测试甲", await first.ReadAsync(kind, site, default));
                Assert.Null(await second.ReadAsync(kind, site, default));
                Assert.Null(await first.ReadAsync(CredentialKind.Agent, site, default));
                await first.SaveAsync(kind, site, "测试乙", default);
                Assert.Equal("测试乙", await first.ReadAsync(kind, site, default));
                await first.RemoveAsync(kind, site, default);
                Assert.Null(await first.ReadAsync(kind, site, default));
                await first.RemoveAsync(kind, site, default);
            }
            finally
            {
                int deleted = SecKeychainDelete(keychain);
                CFRelease(keychain);
                Assert.Equal(0, deleted);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            root.Delete(true);
        }
    }

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security)] private static extern int SecKeychainCreate(string path, int size,
        byte[] password, byte prompt, nint access, out nint keychain);
    [DllImport(Security)] private static extern int SecKeychainDelete(nint keychain);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint item);
}
