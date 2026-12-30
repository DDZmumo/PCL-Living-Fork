// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record PackRelease(string Id, string Number, string Channel, string Minecraft,
        string Loaders, DateTimeOffset Published, long Size, Uri Source, string Sha512, string Sha1);

    private static PackRelease? ParsePackRelease(string project, JObject data) {
        if (!ProjectID(data.Value<string>("id")) || data.Value<string>("project_id") != project ||
            data.Value<string>("status") != "listed" || data["game_versions"] is not JArray { Count: > 0 } games ||
            data["loaders"] is not JArray { Count: > 0 } loaders || data["files"] is not JArray { Count: > 0 } files)
            return null;
        var file = files.OfType<JObject>().FirstOrDefault(f => f.Value<bool>("primary")) ?? files[0];
        if (file?.Value<string>("filename") is not string name || !name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) ||
            file["hashes"]?.Value<string>("sha512") is not { Length: 128 } digest || !digest.All(char.IsAsciiHexDigit))
            return null;
        var version = ResourceVersionRules.FromPlatformJson(data, ResourceTypes.ModPack,
            () => new ResourceVersionModel(new ResourceVersionServices { MirrorUrl = url => url }));
        if (!version.DownloadAvailable || version.FileName != name || version.Size is <= 0 or > 2_147_483_648L ||
            version.Hash is not {Length: 40} hash || !hash.All(char.IsAsciiHexDigit) || version.DownloadUrls?.FirstOrDefault() is not string url)
            return null;
        var source = PackSource(url);
        if (Uri.UnescapeDataString(source.AbsolutePath).Split('/') is not ["","data",var owner,"versions",var revision,var filename] ||
            owner != project || revision != version.Id && revision != version.Version || filename != name || name.Contains('\\'))
            return null;
        return new(version.Id!, version.Version ?? name, data.Value<string>("version_type") ?? "release",
            // Filtering takes place in the workbench. Keep every supported
            // version so a valid match after the first three isn't lost.
            string.Join(", ", games.Values<string>()), string.Join(", ", loaders.Values<string>()),
            data["date_published"]!.ToObject<DateTimeOffset>(), version.Size, source, digest.ToLowerInvariant(), hash);
    }

    private static async Task<object> PackSearch(JObject input, CancellationToken token) {
        if (input["project"] == null) {
            input["kind"] = "modpack";
            return await SearchProjects(input, token);
        }
        string project = input.Value<string>("project") ?? "";
        if (!ProjectID(project)) throw new IOException("无效的整合包项目编号。");
        if (await ProjectJson($"https://api.modrinth.com/v2/project/{project}/version", token) is not JArray result)
            throw new InvalidDataException("无法读取整合包版本列表。");
        var revisions = new List<PackRelease>();
        foreach (var version in result.OfType<JObject>()) {
            token.ThrowIfCancellationRequested();
            if (ParsePackRelease(project, version) is { } release) revisions.Add(release);
        }
        return new { versions = revisions.OrderByDescending(v => v.Published).Select(v => new {
            id = v.Id, number = v.Number, channel = v.Channel, minecraft = v.Minecraft, loaders = v.Loaders,
            size = v.Size, sha512 = v.Sha512
        }) };
    }

    private static async Task<object> PackFile(JObject input, CancellationToken token) {
        string project = input.Value<string>("project") ?? "", revision = input.Value<string>("revision") ?? "";
        if (!ProjectID(project) || !ProjectID(revision)) throw new IOException("整合包或版本编号无效。");
        string root = Root(input);
        const string prefix = "PCLLF-pack-";
        string leaf = Path.GetFileName(root);
        if (!leaf.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(leaf[prefix.Length..], "D", out _) ||
            Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException("请为整合包创建独立的临时目录。");
        // Re-resolve the selection against the API. The UI cannot provide a download URL.
        if (await ProjectJson($"https://api.modrinth.com/v2/version/{revision}", token) is not JObject data ||
            ParsePackRelease(project, data) is not { } selected || selected.Id != revision ||
            selected.Sha512 != input.Value<string>("sha512"))
            throw new IOException("整合包文件或版本信息已变化，请刷新后重选。");
        TransferMetrics.BeginBatch(1);
        const string name = "download.mrpack";
        string partial = Under(root, ".download.part");
        try {
            await using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true)) {
                await ReadProjectData(selected.Source, stream, selected.Size, token, selected.Sha512);
                stream.Position = 0;
                if (Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream), token)) != selected.Sha1)
                    throw new InvalidDataException("整合包校验失败，请重新选择版本。");
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, Under(root, name), false);
            TransferMetrics.FileDone();
            return new { id = name };
        } finally {
            boundDirectory?.Verify();
            File.Delete(partial);
        }
    }
}
