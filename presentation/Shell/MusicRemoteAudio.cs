// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Text;

namespace PCLLF.Presentation.Shell;

/// <summary>The only remote media origins the launcher will open. Catalogue rows
/// provide a relative storage path; the host is selected from that path and
/// can never be supplied by the server or by persisted history.</summary>
public static class MusicRemoteAudio {
    public const string StorageHost = "storage.neurokaraoke.com";
    public const string IdkHost = "idk.neurokaraoke.com";
    private const int MaxPathLength = 1024;
    private const string KeepAscii = "-._~!$&'()*+,;=:@/";

    /// <summary>Validates and canonicalises a catalogue-relative audio path. The
    /// returned path is encoded for a URL and is safe to persist instead of a full URL.</summary>
    public static bool TryNormalizePath(string? raw, out string path, out Uri uri) {
        path = "";
        uri = null!;
        if (string.IsNullOrWhiteSpace(raw) || UnsafePath(raw!)) return false;
        string value = raw!.Trim();
        if (value.Length is < 1 or > MaxPathLength) return false;
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        // Legacy entries can begin with a single slash.
        if (value[0] == '/') value = value.Substring(1);
        if (value.Length == 0) return false;
        string host;
        if (HasPrefix(value, "audio/") || HasPrefix(value, "user-audio/"))
            host = StorageHost;
        else if (HasPrefix(value, "uploads/"))
            host = IdkHost;
        else
            return false;
        string encoded = EncodePath(value);
        if (encoded.Length > MaxPathLength ||
            !Uri.TryCreate("https://" + host + "/" + encoded, UriKind.Absolute, out var parsed) || !IsAllowed(parsed)) return false;
        uri = parsed;
        path = encoded;
        return true;
    }

    public static bool TryValidate(string? url, out Uri uri) {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url) || url!.Length > MaxPathLength + 80 || UnsafePath(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) || !IsAllowed(parsed)) return false;
        uri = parsed;
        return true;
    }

    // Reject query credentials, traversal and escaped separators before Uri
    // canonicalisation can hide them in a path that is later saved to disk.
    private static bool UnsafePath(string value) {
        foreach (char c in value)
            if (char.IsControl(c) || c is '?' or '#' or '\\') return true;
        if (value.IndexOf("%2f", StringComparison.OrdinalIgnoreCase) >= 0 ||
            value.IndexOf("%5c", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        string decoded = value.IndexOf('%') < 0 ? value : Uri.UnescapeDataString(value);
        return decoded.Contains("/../") || decoded.Contains("/./") ||
            decoded.EndsWith("/..", StringComparison.Ordinal) || decoded.EndsWith("/.", StringComparison.Ordinal) ||
            decoded.EndsWith("/", StringComparison.Ordinal);
    }

    public static bool IsAllowed(Uri? uri) {
        if (uri == null || !uri.IsAbsoluteUri || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || uri.Query.Length > 0 || uri.Fragment.Length > 0) return false;
        string host = uri.Host;
        string path = uri.AbsolutePath;
        if (host.Equals(StorageHost, StringComparison.OrdinalIgnoreCase))
            return path.StartsWith("/audio/", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("/user-audio/", StringComparison.OrdinalIgnoreCase);
        if (host.Equals(IdkHost, StringComparison.OrdinalIgnoreCase))
            return path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private static bool HasPrefix(string value, string prefix) => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    // Percent-encodes unsafe bytes while preserving already-escaped %XX sequences
    // and path separators, so normal catalogue paths stay byte-for-byte identical.
    private static string EncodePath(string value) {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        var result = new StringBuilder(bytes.Length + 16);
        for (int i = 0; i < bytes.Length; i++) {
            byte b = bytes[i];
            if (b < 128 && (char.IsLetterOrDigit((char)b) || KeepAscii.IndexOf((char)b) >= 0 ||
                (b == '%' && i + 2 < bytes.Length && IsHex(bytes[i + 1]) && IsHex(bytes[i + 2])))) {
                result.Append((char)b);
            } else {
                result.Append('%').Append(b.ToString("X2"));
            }
        }
        return result.ToString();
    }

    private static bool IsHex(byte value) =>
        value is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'F' or >= (byte)'a' and <= (byte)'f';
}
