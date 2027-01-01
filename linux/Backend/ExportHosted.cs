// SPDX-License-Identifier: MPL-2.0
using System.Net.Http.Json;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLLF.Desktop.Backend;

public sealed partial class ExportCatalog
{
    private static bool Hostable(ExportGroup group, string path) =>
        group is ExportGroup.Mods or ExportGroup.DisabledMods or ExportGroup.ShaderPacks or ExportGroup.ResourcePacks &&
        path.Count(c => c == '/') == 1 &&
        Path.GetExtension(path).ToLowerInvariant() is ".jar" or ".zip" or ".disabled" or ".old" or ".litemod";

    private static async Task<JObject> Lookup(string[] hashes, CancellationToken ct)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            { MaxResponseContentBufferSize = 16 << 20, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork (github.com/DDZmumo/PCL-Living-Fork)");
        using var response = await client.PostAsJsonAsync(Downloads.Trusted("https://api.modrinth.com/v2/version_files"),
            new { hashes, algorithm = "sha512" }, ct);
        response.EnsureSuccessStatusCode();
        return JObject.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    // A lookup failure must not silently switch to redistributing somebody else's JAR.
    private static async Task<Dictionary<string, JObject>> ResolveHosted(string root, Source[] files,
        IProgress<Transfer> progress, CancellationToken ct, Func<string[], CancellationToken, Task<JObject>> lookup)
    {
        if (files.Length > 5000) throw new IOException("下载清单最多支持 5,000 项。");
        var result = new Dictionary<string, JObject>(StringComparer.Ordinal);
        var buffer = new byte[81920];
        long remaining = 8L << 30;
        foreach (var batch in files.Chunk(100))
        {
            var hashes = new List<(Source File, string Sha1, string Sha512)>();
            foreach (var file in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (file.Length is <= 0 or > 1073741824 || (remaining -= file.Length) < 0)
                    throw new IOException("资源文件大小超出下载限制：" + file.Relative);
                progress.Report(new(result.Count + hashes.Count, files.Length, "校验资源文件") { Stage = "匹配 Modrinth 资源" });
                using var input = OpenSource(ValidateFile(root, file));
                using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    if (input.Position > file.Length) throw Changed(file);
                    DesktopTransfer.Read(n);
                    sha1.AppendData(buffer, 0, n);
                    sha512.AppendData(buffer, 0, n);
                }
                if (input.Position != file.Length) throw Changed(file);
                ValidateFile(root, file);
                hashes.Add((file, Convert.ToHexStringLower(sha1.GetHashAndReset()), Convert.ToHexStringLower(sha512.GetHashAndReset())));
            }
            progress.Report(new(result.Count + hashes.Count, files.Length, "从 Modrinth 获取下载地址") { Stage = "匹配 Modrinth 资源" });
            var versions = await lookup(hashes.Select(x => x.Sha512).Distinct().ToArray(), ct);
            foreach (var (file, sha1, sha512) in hashes)
            {
                ct.ThrowIfCancellationRequested();
                var matches = versions[sha512]?["files"] as JArray;
                var url = matches?.OfType<JObject>().FirstOrDefault(row =>
                    (string?)row["hashes"]?["sha512"] == sha512 && (string?)row["hashes"]?["sha1"] == sha1 &&
                    (long?)row["size"] == file.Length)?.Value<string>("url");
                if (url == null || !url.StartsWith("https://cdn.modrinth.com/data/", StringComparison.Ordinal) ||
                    Downloads.Trusted(url).Host != "cdn.modrinth.com")
                    throw new IOException($"Modrinth 未匹配到 {file.Relative}。请取消勾选此项，或确认有分发权限后改为本地打包。");
                result.Add(file.Relative, new JObject
                {
                    ["path"] = file.Relative, ["fileSize"] = file.Length,
                    ["hashes"] = new JObject { ["sha1"] = sha1, ["sha512"] = sha512 },
                    ["downloads"] = new JArray(url)
                });
            }
        }
        return result;
    }
}
