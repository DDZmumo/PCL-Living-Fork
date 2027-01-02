// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;

namespace PCLLF.Desktop.Backend;

internal static class RoomArchive
{
    internal static async Task<ComponentHealth> VerifyAsync(string path, long length, string hash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        if (file.Directory?.LinkTarget != null || file.LinkTarget != null) return ComponentHealth.Invalid;
        if (!file.Exists) return ComponentHealth.Missing;
        if (file.Length != length) return ComponentHealth.Invalid;
        using var stream = File.OpenRead(path);
        var bytes = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        DesktopTransfer.Read(stream.Position);
        return Convert.ToHexString(bytes) == hash ? ComponentHealth.Verified : ComponentHealth.Invalid;
    }
}
