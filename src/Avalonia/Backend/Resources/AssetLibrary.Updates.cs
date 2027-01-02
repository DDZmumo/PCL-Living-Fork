// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed class AssetUpdate
{
    public AssetEntry Entry { get; }
    public string Version => File.Version;
    public ResourcePlatforms Platform => File.Platform;
    public string Name => File.Name;
    internal CatalogFile File { get; }
    internal string Hash { get; }
    internal AssetLibrary Owner { get; }
    internal Func<CancellationToken, Task> Validate { get; }

    internal AssetUpdate(AssetLibrary owner, AssetEntry entry, string hash, CatalogFile file, Func<CancellationToken, Task> validate) =>
        (Owner, Entry, Hash, File, Validate) = (owner, entry, hash, file, validate);
}

public sealed partial class AssetLibrary
{
    private static async Task<string> Digest(string path, CancellationToken token)
    {
        if (new FileInfo(path).LinkTarget != null) throw new IOException("不能读取链接资源。");
        using var input = LauncherWorkspace.OpenRegularFile(path);
        var bytes = await SHA512.HashDataAsync(input, token).ConfigureAwait(false);
        DesktopTransfer.Read(input.Position);
        return Convert.ToHexStringLower(bytes);
    }

    private bool Eligible(AssetEntry entry)
    {
        if (!CanLock || entry.Directory || entry.Locked) return false;
        CheckLockPaths();
        return !ResourceUpdateLocks.IsLocked(Resolve(entry));
    }

    public Task<AssetUpdate[]> CheckUpdates(AssetEntry[] items, IProgress<Transfer> progress, CancellationToken token,
        ResourcePlatforms platform = ResourcePlatforms.Modrinth) =>
        CheckUpdates(items, progress, token, LocalModUpdates.Post, Downloads.Json, CurseForgeUpdateLookup.For(platform));

    internal async Task<AssetUpdate[]> CheckUpdates(AssetEntry[] items, IProgress<Transfer> progress, CancellationToken token,
        Func<string, object, CancellationToken, Task<JObject>> post, Func<string, CancellationToken, Task<JToken>> get,
        CurseForgeUpdateLookup? curse = null)
    {
        token.ThrowIfCancellationRequested();
        if (!CanLock || items.All(item => item.Directory || item.Locked)) return [];
        RequireEditable();
        var directory = DirectoryBinding.Capture(DirectoryPath);
        var instance = DirectoryBinding.Capture(game.Folder);
        string json = Child(game.Folder, Leaf(game.Id) + ".json");
        var version = File.Exists(json) ? await Digest(json, token).ConfigureAwait(false) : null;
        async Task Validate(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            directory.Validate(DirectoryPath);
            instance.Validate(game.Folder);
            if (version != (File.Exists(json) ? await Digest(json, ct).ConfigureAwait(false) : null))
                throw new IOException("实例版本已变化，请重新检查更新。");
        }
        var byHash = new Dictionary<string, List<AssetEntry>>();
        int done = 0;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (!Eligible(item)) continue;
            string hash = await Digest(Resolve(item), token).ConfigureAwait(false);
            if (!byHash.TryGetValue(hash, out var matches)) byHash.Add(hash, matches = []);
            matches.Add(item);
            progress.Report(new(++done, items.Length * 2, item.Name));
        }
        var result = new List<AssetUpdate>();
        string? UnlockedPath(string hash)
        {
            directory.Validate(DirectoryPath);
            return byHash[hash].FirstOrDefault(Eligible) is { } item ? Resolve(item) : null;
        }
        bool Unlocked(string hash) => UnlockedPath(hash) != null;
        string type = kind == AssetKind.ShaderPack ? "shader" : "resourcepack";
        if (curse != null)
        {
            var offers = await curse.Check(game, type, byHash.Keys, UnlockedPath, progress, token)
                .ConfigureAwait(false);
            foreach (var (hash, file) in offers)
                foreach (var item in byHash[hash])
                    result.Add(new(this, item, hash, file, Validate));
        }
        else
        {
            foreach (var group in byHash.Keys.Chunk(100))
            {
                token.ThrowIfCancellationRequested();
                var hashes = group.Where(Unlocked).ToArray();
                if (hashes.Length == 0) continue;
                var current = await post("version_files", new { algorithm = "sha512", hashes }, token).ConfigureAwait(false);
                var known = hashes.Where(hash => Unlocked(hash) && current[hash] is JObject old &&
                    old["files"] is JArray files && files.Any(f => (files.Count == 1 || (bool?)f["primary"] == true) &&
                        hash.Equals((string?)f["hashes"]?["sha512"], StringComparison.OrdinalIgnoreCase)) &&
                    (string?)old["project_id"] is { Length: > 0 } id && id.All(char.IsAsciiLetterOrDigit)).ToArray();
                if (known.Length == 0) continue;
                var ids = known.Select(hash => (string)current[hash]!["project_id"]!).Distinct();
                string url = "https://api.modrinth.com/v2/projects?ids=" +
                    Uri.EscapeDataString(new JArray(ids).ToString(Newtonsoft.Json.Formatting.None));
                var projects = await get(url, token).ConfigureAwait(false);
                var trusted = projects.OfType<JObject>().Where(p => (string?)p["project_type"] == type)
                    .Select(p => (string?)p["id"]).ToHashSet(StringComparer.Ordinal);
                var queries = known.Where(hash => Unlocked(hash) && trusted.Contains((string?)current[hash]!["project_id"]))
                    .Select(hash => new { hash, loaders = Loaders(current[hash]!), game_versions = new[] { game.Version },
                        version_types = Channels(current[hash]!) }).ToArray();
                if (queries.Length == 0) continue;
                var next = await post("version_files/update_individual", new { algorithm = "sha512", hashes = queries }, token)
                    .ConfigureAwait(false);
                foreach (var query in queries)
                {
                    token.ThrowIfCancellationRequested();
                    string hash = query.hash;
                    if (next[hash] is not JObject candidate || Candidate(current[hash]!, candidate, hash) is not { } file) continue;
                    foreach (var item in byHash[hash].Where(Eligible)) result.Add(new(this, item, hash, file, Validate));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        await Validate(token).ConfigureAwait(false);
        progress.Report(new(1, 1, curse == null ? "已检查 Modrinth" : "已检查 CurseForge"));
        return result.Where(u => Eligible(u.Entry)).ToArray();
    }

    private static string[] Loaders(JToken version) => (version["loaders"] as JArray ?? []).Values<string>()
        .OfType<string>().Select(s => s.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();

    private static string[] Channels(JToken version) => (string?)version["version_type"] switch
    {
        "alpha" => ["release", "beta", "alpha"], "beta" => ["release", "beta"], _ => ["release"]
    };

    private CatalogFile? Candidate(JToken old, JObject next, string hash)
    {
        if ((string?)old["project_id"] != (string?)next["project_id"] ||
            string.IsNullOrWhiteSpace((string?)old["id"]) || (string?)old["id"] == (string?)next["id"] ||
            (DateTimeOffset?)old["date_published"] is not { } installed ||
            next["files"] is not JArray { Count: > 0 } files ||
            files.Count > 1 && files.Count(f => (bool?)f["primary"] == true) != 1 ||
            !Channels(old).Contains((string?)next["version_type"]) || !Loaders(old).SequenceEqual(Loaders(next))) return null;
        var file = Catalog.Parse(next);
        if (file.Published is not { } published || published <= installed || !file.GameVersions.Contains(game.Version) ||
            string.IsNullOrWhiteSpace(file.VersionId) || string.IsNullOrWhiteSpace(file.Version) ||
            !file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !LauncherContentDownload.IsFileName(file.Name) ||
            file.Size is <= 0 or > (1L << 30) || file.Hash is not { Length: 128 } || !file.Hash.All(char.IsAsciiHexDigit) ||
            file.Hash.Equals(hash, StringComparison.OrdinalIgnoreCase)) return null;
        InstanceResourceNameRules.SafeName(file.Name);
        var uri = Downloads.Trusted(file.Url);
        return uri.Host == "cdn.modrinth.com" && uri.AbsolutePath.StartsWith($"/data/{file.ProjectId}/versions/", StringComparison.Ordinal)
            ? file : null;
    }

    public Task ApplyUpdates(AssetUpdate[] updates, IProgress<Transfer> progress, CancellationToken token, DesktopFiles files) =>
        ApplyUpdates(updates, progress, token, Downloads.GetAsync, files.MoveToTrash);

    internal async Task ApplyUpdates(AssetUpdate[] updates, IProgress<Transfer> progress, CancellationToken token,
        Func<Fetch, CancellationToken, Task> download, Func<string, CancellationToken, Task> move)
    {
        token.ThrowIfCancellationRequested();
        if (updates.Length == 0) return;
        RequireEditable();
        var root = DirectoryPath;
        var stage = Child(root, ".pcl-update-" + Guid.NewGuid().ToString("N"));
        int steps = updates.Length * 2 + 1;
        var originals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Check(AssetUpdate update)
        {
            if (update.Owner != this || !Eligible(update.Entry)) throw new IOException("资源已锁定或实例已变化。");
            // Minecraft and shader loaders persist the local filename (including user renames).
            // The upstream archive's name identifies a download, never the replacement destination.
            var path = Resolve(update.Entry);
            ResourceUpdateLocks.Check(path);
            return path;
        }
        foreach (var validate in updates.Select(u => u.Validate).Distinct()) await validate(token).ConfigureAwait(false);
        foreach (var update in updates)
        {
            token.ThrowIfCancellationRequested();
            if (!originals.Add(Check(update)))
                throw new IOException("多个更新指向同一资源，请分别处理。");
        }
        Directory.CreateDirectory(stage);
        var staging = DirectoryBinding.Capture(stage);
        var saved = new List<(AssetUpdate Update, string From, string Backup, string Temp)>();
        int published = 0;
        try
        {
            int i = 0;
            foreach (var update in updates)
            {
                token.ThrowIfCancellationRequested();
                staging.Validate();
                Check(update);
                string temp = Child(stage, i + ".zip");
                await download(update.File.Download(temp), token).ConfigureAwait(false);
                staging.Validate();
                if (!await update.File.VerifyUpdate(temp, token).ConfigureAwait(false))
                    throw new IOException("更新包校验失败。");
                InstanceResourcePackageRules.ValidatePackage(temp, (int)kind);
                progress.Report(new(++i, steps, update.Entry.Name));
            }
            foreach (var validate in updates.Select(u => u.Validate).Distinct()) await validate(token).ConfigureAwait(false);
            CheckLockPaths();
            using var lease = ResourceUpdateLocks.BeginReplace(originals);
            using var backups = new UpdateOriginals(staging);
            try
            {
                foreach (var update in updates)
                {
                    token.ThrowIfCancellationRequested();
                    staging.Validate();
                    backups.Validate();
                    var temp = Child(stage, published + ".zip");
                    string source = Resolve(update.Entry);
                    if (await Digest(source, token).ConfigureAwait(false) != update.Hash ||
                        !await update.File.VerifyUpdate(temp, token).ConfigureAwait(false))
                        throw new IOException("资源已变化，请重新检查更新。");
                    await update.Validate(token).ConfigureAwait(false);
                    staging.Validate();
                    backups.Validate();
                    Check(update);
                    token.ThrowIfCancellationRequested();
                    RequireEditable();
                    var backup = backups.Save(source, update.Hash);
                    saved.Add((update, source, backup, temp));
                    File.Move(temp, source);
                    progress.Report(new(updates.Length + ++published, steps, update.Entry.Name));
                }
                token.ThrowIfCancellationRequested();
                RequireEditable();
                foreach (var validate in updates.Select(u => u.Validate).Distinct()) await validate(token).ConfigureAwait(false);
                await backups.Send(token, move, RequireEditable).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                var failures = new List<Exception> { error };
                for (int index = saved.Count - 1; index >= 0; index--)
                {
                    var item = saved[index];
                    try
                    {
                        staging.Validate();
                        backups.Validate();
                        if (await Digest(item.Backup, default).ConfigureAwait(false) != item.Update.Hash)
                            throw new IOException("备份已变化，未覆盖。");
                        if (index < published && File.Exists(item.From))
                        {
                            if (!await item.Update.File.VerifyUpdate(item.From, default).ConfigureAwait(false))
                                throw new IOException("更新后的资源已变化，未覆盖。");
                            File.Move(item.From, item.Temp);
                        }
                        File.Move(item.Backup, item.From);
                    }
                    catch (Exception failed) { failures.Add(failed); }
                }
                if (failures.Count > 1) throw new AggregateException("部分资源未能自动恢复，请检查原件：" + stage, failures);
                throw;
            }
        }
        finally
        {
            try
            {
                staging.Validate();
                for (int i = 0; i < updates.Length; i++) File.Delete(Child(stage, i + ".zip"));
                Directory.Delete(stage);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        progress.Report(new(steps, steps, "更新已完成"));
    }
}
