// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// Only a verified platform match can produce a candidate. Keep the original hash and
// directory identity across the interval in which the user reviews the update list.
public sealed record LocalModUpdate
{
    public string Path { get; }
    public string Name { get; }
    public string Version => File.Version;
    public ResourcePlatforms Platform => File.Platform;
    internal CatalogFile File { get; }
    internal string OriginalHash { get; }
    internal string GameVersion { get; }
    internal DirectoryBinding Mods { get; }
    internal ModDownloadTarget? InstanceTarget { get; }

    internal LocalModUpdate(string path, string hash, CatalogFile file, string gameVersion, DirectoryBinding mods,
        ModDownloadTarget? instanceTarget = null)
    {
        Path = path;
        Name = file.Name + path[ModFileNames.EnabledPath(path).Length..];
        File = file;
        OriginalHash = hash;
        GameVersion = gameVersion;
        Mods = mods;
        InstanceTarget = instanceTarget;
    }
}

public static class LocalModUpdates
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(12)
    }) { MaxResponseContentBufferSize = 32 << 20, Timeout = TimeSpan.FromSeconds(45) };

    static LocalModUpdates() =>
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork (github.com/DDZmumo/PCL-Living-Fork)");

    internal static Task<JObject> Post(string route, object payload, CancellationToken token) =>
        Downloads.RetryTransfer(async () =>
        {
            var uri = Downloads.Trusted("https://api.modrinth.com/v2/" + route);
            using var response = await Client.PostAsJsonAsync(uri, payload, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return JObject.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        }, token);

    private static async Task<string> Digest(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (new FileInfo(path).LinkTarget != null) throw new IOException("不能更新链接文件。");
        using var stream = LauncherWorkspace.OpenRegularFile(path);
        return Convert.ToHexStringLower(await SHA512.HashDataAsync(stream, token).ConfigureAwait(false));
    }

    public static Task<IReadOnlyList<LocalModUpdate>> Check(Instance game, IReadOnlyList<string> files,
        IProgress<Transfer> progress, CancellationToken token, ResourcePlatforms platform = ResourcePlatforms.Modrinth) =>
        Check(game, files, progress, token, Post, CurseForgeUpdateLookup.For(platform));

    internal static async Task<IReadOnlyList<LocalModUpdate>> Check(Instance game, IReadOnlyList<string> files,
        IProgress<Transfer> progress, CancellationToken token, Func<string, object, CancellationToken, Task<JObject>> post,
        CurseForgeUpdateLookup? curse = null)
    {
        token.ThrowIfCancellationRequested();
        if (files.Count == 0) return [];
        if (!game.HasLoader) throw new IOException("请先为此实例安装模组加载器，再检查模组更新。");
        var mods = DirectoryBinding.Capture(LocalMods.Folder(game));
        var target = Directory.Exists(game.Folder) ? new ModDownloadTarget(mods.LogicalPath, game.Folder, game.Data) : null;
        var byHash = new Dictionary<string, List<string>>();
        var result = new List<LocalModUpdate>();
        int read = 0;
        foreach (string path in files.Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (!LocalMods.IsLocked(game, path))
            {
                string hash = await Digest(path, token).ConfigureAwait(false);
                if (!byHash.TryGetValue(hash, out var group)) byHash.Add(hash, group = []);
                group.Add(path);
            }
            if (++read == files.Count || read % Math.Max(1, files.Count / 200) == 0)
                progress.Report(new(read, files.Count * 2, Path.GetFileName(path)));
        }
        void Add(string hash, CatalogFile file)
        {
            foreach (var path in byHash[hash]) result.Add(new(path, hash, file, game.Version, mods, target));
        }
        string? Unlocked(string hash)
        {
            mods.Validate();
            return byHash[hash].FirstOrDefault(path => !LocalMods.IsLocked(game, path));
        }
        if (curse != null)
        {
            var offers = await curse.Check(game, "mod", byHash.Keys, Unlocked, progress, token).ConfigureAwait(false);
            foreach (var (hash, file) in offers) Add(hash, file);
        }
        else
        {
            int checkedHashes = 0;
            foreach (var group in byHash.Keys.Chunk(100))
            {
                token.ThrowIfCancellationRequested();
                var hashes = group.Where(hash => Unlocked(hash) != null).ToArray();
                if (hashes.Length == 0) continue;
                var current = await post("version_files", new { algorithm = "sha512", hashes }, token).ConfigureAwait(false);
                var known = hashes.Where(hash => Unlocked(hash) != null && current[hash]?["files"]?.Any(file =>
                    hash.Equals((string?)file["hashes"]?["sha512"], StringComparison.OrdinalIgnoreCase)) == true).ToArray();
                if (known.Length != 0)
                {
                    var newer = await post("version_files/update_individual", new
                    {
                        algorithm = "sha512",
                        hashes = known.Select(hash => new { hash, loaders = new[] { game.LoaderKey }, game_versions = new[] { game.Version } })
                    }, token).ConfigureAwait(false);
                    foreach (string hash in known)
                    {
                        token.ThrowIfCancellationRequested();
                        if (newer[hash] is not JObject next || current[hash] is not JObject old ||
                            Candidate(game, hash, old, next) is not { } file) continue;
                        Add(hash, file);
                    }
                }
                checkedHashes += hashes.Length;
                progress.Report(new(byHash.Count + checkedHashes, 2 * byHash.Count, "正在比对 Modrinth 版本"));
            }
        }
        token.ThrowIfCancellationRequested();
        mods.Validate();
        target?.Validate(game.Data);
        if (byHash.Count == 0) progress.Report(new(1, 1, "未找到可检查更新的模组"));
        return result.Where(item => !LocalMods.IsLocked(game, item.Path)).ToArray();
    }

    private static CatalogFile? Candidate(Instance game, string hash, JObject old, JObject next)
    {
        string? project = (string?)old["project_id"];
        if (string.IsNullOrEmpty(project) || !project.All(char.IsAsciiLetterOrDigit) ||
            string.IsNullOrWhiteSpace((string?)old["id"]) || (DateTimeOffset?)old["date_published"] is not { } installed ||
            next["files"] is not JArray { Count: > 0 }) return null;
        var file = Catalog.Parse(next);
        if (file.ProjectId != project || file.VersionId == (string?)old["id"] || string.IsNullOrWhiteSpace(file.VersionId) ||
            file.Published is not { } published || published <= installed ||
            !file.GameVersions.Contains(game.Version) || !game.MatchesLoader(file.Loaders) ||
            string.IsNullOrWhiteSpace(file.Version) || !LauncherContentDownload.IsFileName(file.Name) ||
            !file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || file.Size is <= 0 or > (1L << 30) ||
            file.Hash is not { Length: 128 } || !file.Hash.All(char.IsAsciiHexDigit) ||
            hash.Equals(file.Hash, StringComparison.OrdinalIgnoreCase)) return null;
        _ = InstanceResourceNameRules.SafeName(file.Name);
        var uri = Downloads.Trusted(file.Url);
        return uri.Host == "cdn.modrinth.com" && uri.AbsolutePath.StartsWith($"/data/{project}/versions/", StringComparison.Ordinal)
            ? file : null;
    }

    private sealed class Change(LocalModUpdate update, string target, string temp)
    {
        public LocalModUpdate Update => update;
        public string Target => target;
        public string Temp => temp;
        public string Backup = null!;
        public bool Saved, Published;
    }

    public static Task Apply(Instance game, IReadOnlyList<LocalModUpdate> updates, IProgress<Transfer> progress,
        CancellationToken token, DesktopFiles files) => Apply(game, updates, progress, token, Downloads.GetAsync, files.MoveToTrash);

    internal static async Task Apply(Instance game, IReadOnlyList<LocalModUpdate> updates, IProgress<Transfer> progress,
        CancellationToken token, Func<Fetch, CancellationToken, Task> download, Func<string, CancellationToken, Task> move)
    {
        token.ThrowIfCancellationRequested();
        if (updates.Count == 0) return;
        JobAccess.CheckMods(game);
        string mods = LocalMods.Folder(game);
        string stage = Child(mods, ".pcl-update-" + Guid.NewGuid().ToString("N"));
        var changes = new List<Change>();
        int steps = updates.Count * 2 + 1;
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var instances = updates.Select(update => update.InstanceTarget).OfType<ModDownloadTarget>().Distinct().ToArray();
        foreach (var instance in instances) instance.Validate(game.Data);
        foreach (var update in updates)
        {
            token.ThrowIfCancellationRequested();
            update.Mods.Validate(mods);
            string target = Child(mods, update.Name);
            if (!targets.Add(ModFileNames.EnabledPath(target))) throw new IOException("多个更新指向同一个模组，请分别检查。");
            CheckPaths(update, target);
            changes.Add(new(update, target, Child(stage, changes.Count + ".new")));
        }
        Directory.CreateDirectory(stage);
        var owner = DirectoryBinding.Capture(stage);
        try
        {
            int done = 0;
            foreach (var change in changes)
            {
                token.ThrowIfCancellationRequested();
                var file = change.Update.File;
                owner.Validate();
                await download(file.Download(change.Temp), token).ConfigureAwait(false);
                progress.Report(new(++done, steps, file.Name));
            }

            // Refresh both lock keys under a single cross-process lease. Downloads must
            // finish before this point so a user can still lock a mod during the transfer.
            token.ThrowIfCancellationRequested();
            owner.Validate();
            foreach (var instance in instances) instance.Validate(game.Data);
            foreach (var change in changes)
            {
                token.ThrowIfCancellationRequested();
                change.Update.Mods.Validate(mods);
                CheckPaths(change.Update, change.Target);
            }
            using var lease = ResourceUpdateLocks.BeginReplace(changes.SelectMany(c => new[] { c.Update.Path, c.Target }));
            using var backups = new UpdateOriginals(owner);
            try
            {
                foreach (var change in changes)
                {
                    owner.Validate();
                    var update = change.Update;
                    if (!await update.File.VerifyUpdate(change.Temp, token).ConfigureAwait(false))
                        throw new IOException("模组更新文件校验失败。");
                    using (var jar = ZipFile.OpenRead(change.Temp))
                        if (!HasMetadata(jar, game.LoaderKey))
                            throw new InvalidDataException($"更新文件缺少 {game.LoaderName} 模组信息。");
                    if (await Digest(update.Path, token).ConfigureAwait(false) != update.OriginalHash)
                        throw new IOException("原模组已变化，请重新检查更新。");
                    owner.Validate();
                    update.Mods.Validate(mods);
                    CheckPaths(update, change.Target);
                    token.ThrowIfCancellationRequested();
                    JobAccess.CheckMods(game);
                    change.Backup = backups.Save(update.Path, update.OriginalHash);
                    change.Saved = true;
                    File.Move(change.Temp, change.Target);
                    change.Published = true;
                    progress.Report(new(++done, steps, update.Name));
                }
                await backups.Send(token, move, () =>
                {
                    foreach (var instance in instances) instance.Validate(game.Data);
                    token.ThrowIfCancellationRequested();
                    JobAccess.CheckMods(game);
                }).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                foreach (var change in changes.Where(c => c.Saved).Reverse())
                {
                    try
                    {
                        owner.Validate();
                        backups.Validate();
                        change.Update.Mods.Validate(mods);
                        await Restore(change).ConfigureAwait(false);
                    }
                    catch (Exception error) { errors.Add(error); }
                }
                if (errors.Count > 1) throw new AggregateException("部分模组未能自动恢复，请检查备份：" + stage, errors);
                throw;
            }
        }
        finally
        {
            // Never recursively remove the stage. An unrestored original is kept for recovery.
            try
            {
                owner.Validate();
                foreach (var change in changes)
                {
                    if (!change.Published) File.Delete(change.Temp);
                }
                if (!Directory.EnumerateFileSystemEntries(stage).Any()) Directory.Delete(stage);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        progress.Report(new(steps, steps, "更新已完成"));

        void CheckPaths(LocalModUpdate update, string target)
        {
            if (!game.MatchesLoader(update.File.Loaders) || game.Version != update.GameVersion || LocalMods.IsLocked(game, update.Path))
                throw new IOException("模组已锁定或实例版本已变化，请重新检查更新。");
            string enabled = ModFileNames.EnabledPath(target);
            foreach (string sibling in new[] { enabled, enabled + ".disabled", enabled + ".old", target }.Distinct())
                if (!sibling.Equals(update.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                    (File.Exists(sibling) || Directory.Exists(sibling) || new FileInfo(sibling).LinkTarget != null))
                    throw new IOException("已存在同名模组，未覆盖：" + Path.GetFileName(sibling));
        }
    }

    internal static bool HasMetadata(ZipArchive jar, string? loader) => loader switch
    {
        "fabric" => jar.GetEntry("fabric.mod.json") != null,
        "quilt" => jar.GetEntry("quilt.mod.json") != null || jar.GetEntry("fabric.mod.json") != null,
        "forge" => jar.GetEntry("META-INF/mods.toml") != null || jar.GetEntry("mcmod.info") != null,
        "neoforge" => jar.GetEntry("META-INF/neoforge.mods.toml") != null || jar.GetEntry("META-INF/mods.toml") != null,
        "liteloader" => jar.GetEntry("litemod.json") != null,
        _ => false
    };

    private static async Task Restore(Change change)
    {
        if (await Digest(change.Backup, default).ConfigureAwait(false) != change.Update.OriginalHash)
            throw new IOException("备份内容已变化，无法自动恢复。");
        if (change.Published && File.Exists(change.Target))
        {
            if (!await change.Update.File.VerifyUpdate(change.Target, default).ConfigureAwait(false))
                throw new IOException("保留了外部修改的模组：" + change.Target);
            File.Move(change.Target, change.Temp);
            change.Published = false;
        }
        File.Move(change.Backup, change.Update.Path);
    }
}
