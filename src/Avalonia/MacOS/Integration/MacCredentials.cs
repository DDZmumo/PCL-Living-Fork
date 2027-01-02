// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal sealed class MacCredentials(string profile, nint keychain = 0) : DesktopCredentials(profile)
{
    public override string Name => "macOS 钥匙串";
    private static readonly byte[] Service = "org.pcllf.ModernPreview"u8.ToArray();
    private const int NotFound = -25300;

    protected override string? Access(Operation operation, string key, string? secret, CancellationToken token)
    {
        var account = Encoding.UTF8.GetBytes(key);
        token.ThrowIfCancellationRequested();
        var result = SecKeychainFindGenericPassword(keychain, Service.Length, Service, account.Length, account,
            out var size, out var password, out var item);
        if (result != NotFound && result != 0) throw new IOException();
        try
        {
            token.ThrowIfCancellationRequested();
            if (operation == Operation.Read)
            {
                if (result == NotFound) return null;
                if (password == 0 || size is < 1 or > 131072) throw new IOException();
                return Marshal.PtrToStringUTF8(password, size);
            }
            if (operation == Operation.Remove)
            {
                if (result != NotFound && SecKeychainItemDelete(item) != 0) throw new IOException();
                return null;
            }
            var input = Encoding.UTF8.GetBytes(secret!);
            try
            {
                int status = result == NotFound
                    ? SecKeychainAddGenericPassword(keychain, Service.Length, Service, account.Length, account,
                        input.Length, input, 0)
                    : SecKeychainItemModifyAttributesAndData(item, 0, input.Length, input);
                if (status != 0) throw new IOException();
            }
            finally { CryptographicOperations.ZeroMemory(input); }
            return null;
        }
        finally
        {
            if (result == 0)
            {
                if (password != 0) SecKeychainItemFreeContent(0, password);
                if (item != 0) CFRelease(item);
            }
        }
    }

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security)] private static extern int SecKeychainFindGenericPassword(nint keychains, int serviceLength,
        byte[] service, int accountLength, byte[] account, out int size, out nint password, out nint item);
    [DllImport(Security)] private static extern int SecKeychainAddGenericPassword(nint keychain, int serviceLength,
        byte[] service, int accountLength, byte[] account, int size, byte[] password, nint item);
    [DllImport(Security)] private static extern int SecKeychainItemModifyAttributesAndData(nint item,
        nint attributes, int size, byte[] password);
    [DllImport(Security)] private static extern int SecKeychainItemDelete(nint item);
    [DllImport(Security)] private static extern int SecKeychainItemFreeContent(nint attributes, nint password);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint item);
}
