// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

// Called only for an explicit CurseForge check. A fingerprint is a lookup hint,
// never proof of file identity. Keep the stronger local digest for publication.
internal sealed class CurseForgeUpdateLookup(Func<string, HttpMethod, string?, CancellationToken, JToken>? transport = null)
{
    internal static CurseForgeUpdateLookup? For(ResourcePlatforms platform) => platform switch
    {
        ResourcePlatforms.Modrinth => null,
        ResourcePlatforms.CurseForge => new(),
        _ => throw new ArgumentOutOfRangeException(nameof(platform))
    };

    internal const string Endpoint = "https://api.curseforge.com/v1/fingerprints/432";
    private readonly Func<string, HttpMethod, string?, CancellationToken, JToken> send = transport ?? CurseForgePackFiles.Official;
    private sealed record LocalFile(string OriginalHash, uint Fingerprint, string Sha1, long Size);

    private static LocalFile Read(string hash, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (new FileInfo(path).LinkTarget != null) throw new IOException("不能检查链接文件。");
        using var source = LauncherWorkspace.OpenRegularFile(path);
        var data = new LocalResourceFileData<ResourceProjectModelData, ResourceVersionModelData>(new(path), new()
        {
            ReadHashCache = _ => "", WriteHashCache = (_, _) => { },
            OpenFingerprintStream = LauncherWorkspace.OpenRegularFile
        });
        uint fingerprint = data.GetCurseForgeHash(() => token.IsCancellationRequested);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] block = new byte[64 * 1024];
        int count;
        while ((count = source.Read(block)) > 0)
        {
            token.ThrowIfCancellationRequested();
            sha1.AppendData(block, 0, count);
            sha512.AppendData(block, 0, count);
        }
        DesktopTransfer.Read(source.Position);
        if (Convert.ToHexStringLower(sha512.GetHashAndReset()) != hash)
            throw new IOException("资源已变化，请重新检查更新。");
        return new(hash, fingerprint, Convert.ToHexStringLower(sha1.GetHashAndReset()), source.Position);
    }

    internal Task<Dictionary<string, CatalogFile>> Check(Instance game, string kind, IEnumerable<string> hashes,
        Func<string, string?> unlocked, IProgress<Transfer> progress, CancellationToken token) => Task.Run(() =>
    {
        var result = new Dictionary<string, CatalogFile>();
        var catalog = new CurseForgeCatalog((url, ct) => send(url, HttpMethod.Get, null, ct));
        var projects = new Dictionary<string, CatalogFile[]>();
        var keys = hashes.ToArray();
        int done = 0;
        foreach (string[] group in keys.Chunk(100))
        {
            var batch = new List<LocalFile>();
            foreach (string hash in group)
            {
                token.ThrowIfCancellationRequested();
                if (unlocked(hash) is { } path) batch.Add(Read(hash, path, token));
            }
            batch.RemoveAll(local => unlocked(local.OriginalHash) == null);
            if (batch.Count == 0) continue;
            string query = new JObject { ["fingerprints"] = new JArray(batch.Select(f => f.Fingerprint).Distinct()) }
                .ToString(Formatting.None);
            token.ThrowIfCancellationRequested();
            var response = send(Endpoint, HttpMethod.Post, query, token);
            if (response["data"]?["exactMatches"] is not JArray { Count: <= 1000 } matches)
                throw new InvalidDataException("无法核实 CurseForge 文件指纹。");
            foreach (var local in batch)
            {
                token.ThrowIfCancellationRequested();
                if (unlocked(local.OriginalHash) == null) continue;
                var candidates = matches.OfType<JObject>().Where(m => m["file"] is JObject f &&
                    m["id"]?.Type == JTokenType.Integer && (string?)m["id"] == (string?)f["modId"] &&
                    (uint?)f["fileFingerprint"] == local.Fingerprint && (long?)f["fileLength"] == local.Size &&
                    f["hashes"] is JArray list && list.OfType<JObject>().Any(h => (int?)h["algo"] == 1 &&
                        local.Sha1.Equals((string?)h["value"], StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
                if (candidates.Length != 1) continue;
                string id = (string)candidates[0]["id"]!;
                var current = CurseForgeCatalog.ParseFile((JObject)candidates[0]["file"]!, id, kind);
                if (!current.Hash.Equals(local.Sha1, StringComparison.OrdinalIgnoreCase)) continue;
                if (!projects.TryGetValue(id, out var files))
                    projects.Add(id, files = catalog.Files(id, game.Version, "", token, kind));
                var next = files.FirstOrDefault(file => file.VersionId != current.VersionId &&
                    file.Published > current.Published && !file.Hash.Equals(local.Sha1, StringComparison.OrdinalIgnoreCase) &&
                    Rank(file) <= Rank(current) && (kind == "mod" ? game.MatchesLoader(file.Loaders) :
                        kind != "shader" || current.Loaders.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(file.Loaders)));
                if (next == null || unlocked(local.OriginalHash) == null) continue;
                InstanceResourceNameRules.SafeName(next.Name);
                result.Add(local.OriginalHash, next);
            }
            done += group.Length;
            progress.Report(new(keys.Length + done, keys.Length * 2, "正在比对 CurseForge 版本"));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }, token);

    private static int Rank(CatalogFile file) => file.Channel switch
    {
        "Release" => 1, "Beta" => 2, "Alpha" => 3, _ => throw new InvalidDataException("未知的 CurseForge 发布类型。")
    };
}
