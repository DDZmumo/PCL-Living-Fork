// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using PCLCS.Platform;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal sealed class WindowsCredentials(string profile, IUserCredentialProtection protection)
    : DesktopCredentials(profile)
{
    public override string Name => "Windows 当前用户保护 (DPAPI)";

    protected override string? Access(Operation operation, string key, string? secret, CancellationToken token)
    {
        var folder = new DirectoryInfo(Path.Combine(Profile, "credentials"));
        if (folder.LinkTarget != null) throw new IOException();
        var file = new FileInfo(Path.Combine(folder.FullName, key + ".bin"));
        if (file.LinkTarget != null) throw new IOException();
        var purpose = Encoding.UTF8.GetBytes("PCLLF.ModernPreview." + key);
        token.ThrowIfCancellationRequested();
        switch (operation)
        {
            case Operation.Read:
                if (!file.Exists) return null;
                if (file.Length > 256 * 1024) throw new IOException();
                var data = protection.Unprotect(File.ReadAllBytes(file.FullName), purpose);
                try { return new UTF8Encoding(false, true).GetString(data); }
                finally { CryptographicOperations.ZeroMemory(data); }
            case Operation.Remove:
                if (folder.Exists) File.Delete(file.FullName);
                return null;
            default:
                folder.Create();
                var input = Encoding.UTF8.GetBytes(secret!);
                byte[] encrypted;
                try { encrypted = protection.Protect(input, purpose); }
                finally { CryptographicOperations.ZeroMemory(input); }
                var stage = file.FullName + "." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var writer = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        writer.Write(encrypted);
                    token.ThrowIfCancellationRequested();
                    File.Move(stage, file.FullName, true);
                }
                finally { File.Delete(stage); }
                return null;
        }
    }
}
