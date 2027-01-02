// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using PCLCS;

namespace PCLLF.Desktop.Backend;

// Remote manifests name libraries but do not control the repository list or
// the destination. Use the exact declared coordinate, never a bare filename.
internal static class MavenLibrary
{
    internal const string Forge = "https://maven.minecraftforge.net/";
    internal const string NeoForge = "https://maven.neoforged.net/releases/";
    internal const string Fabric = "https://maven.fabricmc.net/";
    internal const string Quilt = "https://maven.quiltmc.org/repository/release/";
    internal const string Mojang = "https://libraries.minecraft.net/";
    internal const string Lite = "https://mirror.lzu.edu.cn/bmclapi/com/mumfrey/liteloader/";
    internal const string Central = "https://repo.maven.apache.org/maven2/";
    private static readonly string[] Origins = [Mojang, Forge, NeoForge, Fabric, Quilt, Lite, Central];

    internal static bool IsRepository(Uri uri) => uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        Origins.Any(prefix => uri.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal));

    internal static string Coordinate(string name)
    {
        var split = name.Split('@');
        var parts = split[0].Split(':');
        if (parts.Length is < 3 or > 4 || name.Length > 512 || split.Length > 2 ||
            split.Length == 2 && split[1] is not ("jar" or "zip" or "txt" or "lzma") ||
            parts.Any(p => p is "" or "." or ".." || !p.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '_' or '-')) ||
            parts[0].Split('.').Any(part => part.Length == 0))
            throw new InvalidDataException("不支持的 Maven 坐标。");
        return $"{parts[0].Replace('.', '/')}/{parts[1]}/{parts[2]}/{string.Join('-', parts.Skip(1))}." +
            (split.Length == 1 ? "jar" : split[1]);
    }

    internal static async Task<string> ChecksumAsync(string url, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || !IsRepository(address))
            throw new InvalidDataException("支持库地址不受信任。");
        var checksum = (await Downloads.TextAsync(url + ".sha1", 2048, token).ConfigureAwait(false)).Trim();
        var match = Regex.Match(checksum, @"\A([0-9a-fA-F]{40})(?:\s|$)", RegexOptions.NonBacktracking);
        if (!match.Success) throw new InvalidDataException("无法确认支持库的校验值。");
        return match.Groups[1].Value.ToLowerInvariant();
    }

    private static string? Address(LegacyMinecraftLibrary file, string root)
    {
        var relative = Path.GetRelativePath(Path.Combine(root, "libraries"), file.LocalPath)
            .Replace(Path.DirectorySeparatorChar, '/');
        if (relative.StartsWith("../", StringComparison.Ordinal) || relative.Contains(':') ||
            relative.Contains('\\') || relative.Contains('%')) return null;
        if (file.Url != null)
        {
            if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var address) || !IsRepository(address)) return null;
            if (file.OriginalName?.StartsWith("com.mumfrey:liteloader:", StringComparison.Ordinal) == true &&
                Coordinate(file.OriginalName) == relative &&
                uriEquals(Downloads.LiteUrl(file.OriginalName.Split(':')[2]), address)) return address.AbsoluteUri;
            return Origins.Any(prefix => uriEquals(prefix + relative, address)) ? address.AbsoluteUri : null;
        }
        if (file.OriginalName == null || Coordinate(file.OriginalName) != relative) return null;
        return (relative switch
        {
            _ when relative.StartsWith("net/fabricmc/", StringComparison.Ordinal) => Fabric,
            _ when relative.StartsWith("org/quiltmc/", StringComparison.Ordinal) => Quilt,
            _ when relative.StartsWith("net/minecraftforge/", StringComparison.Ordinal) => Forge,
            _ when relative.StartsWith("net/neoforged/", StringComparison.Ordinal) => NeoForge,
            _ => Mojang
        }) + relative;

        static bool uriEquals(string expected, Uri actual) =>
            string.Equals(expected, Uri.UnescapeDataString(actual.AbsoluteUri), StringComparison.Ordinal);
    }

    internal static Fetch? Download(LegacyMinecraftLibrary file, string root)
    {
        var hash = file.SecuritySha256 ?? file.SHA1;
        if (hash == null || hash.Length is not (40 or 64) || !hash.All(Uri.IsHexDigit) ||
            Address(file, root) is not { } url) return null;
        return new(url, file.LocalPath, hash, file.Size > 0 ? file.Size : null);
    }

    internal static async Task<Fetch?> ResolveMissingAsync(LegacyMinecraftLibrary file, string root, CancellationToken token)
    {
        if (Address(file, root) is not { } url) return null;
        string hash = await ChecksumAsync(url, token).ConfigureAwait(false);
        return new(url, file.LocalPath, hash, file.Size > 0 ? file.Size : null);
    }
}
