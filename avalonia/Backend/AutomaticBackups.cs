// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed partial class GameSettings
{
    public bool? BackupWorlds { get; set; }
    // Null inherits both retention fields. The launch toggle is independent: old
    // profiles can already override it without having chosen a pruning policy.
    public bool? KeepAllWorlds { get; set; }
    public int WorldBackupRetention { get; set; } = 5;
    public bool? CaptureHistory { get; set; }
    public bool? PruneHistory { get; set; }
    public int HistoryRetention { get; set; } = 10;
}

public sealed partial class WorkspaceData
{
    public bool BackupWorlds { get; set; }
    public bool KeepAllWorlds { get; set; }
    public int WorldBackupRetention { get; set; } = 5;
    public bool CaptureHistory { get; set; }
    public bool PruneHistory { get; set; }
    public int HistoryRetention { get; set; } = 10;
    public int DownloadLimitKiB { get; set; }

    // A zero limit means keep all. Treat invalid imported limits as keep-all too.
    private static int WorldLimit(bool keepAll, int count) =>
        !keepAll && count is >= 1 and <= 50 ? count : 0;

    public AutomaticBackupPolicy BackupPolicy(GameSettings game) => new(
        game.BackupWorlds ?? BackupWorlds,
        game.KeepAllWorlds is bool keepAll
            ? WorldLimit(keepAll, game.WorldBackupRetention)
            : WorldLimit(KeepAllWorlds, WorldBackupRetention),
        game.CaptureHistory ?? CaptureHistory,
        game.PruneHistory.HasValue
            ? game.PruneHistory.Value && game.HistoryRetention is >= 1 and <= 100 ? game.HistoryRetention : 0
            : PruneHistory && HistoryRetention is >= 1 and <= 100 ? HistoryRetention : 0);
}

public sealed record AutomaticBackupPolicy(bool Worlds = false, int WorldLimit = 0, bool History = false, int HistoryLimit = 0)
{
    public bool Enabled => Worlds || History;
}

public static class AutomaticBackups
{
    private sealed record Receipt(string File, string Digest);
    private sealed record Ledger(int Schema, string Source, List<Receipt> Entries);
    private static readonly Regex ArchiveSuffix = new(@"-\d{8}-\d{6}-[a-f0-9]{5}\.zip\z", RegexOptions.CultureInvariant);

    public static string WorldFolder(Instance game) => Child(BackupFolder(game), "automatic-worlds");

    // Called only after the instance and game directory are reserved.
    internal static void RecoverBeforeLaunch(string gameFolder, string profile, IProgress<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Only the launcher's own profile can authorize automatic recovery. Never
        // treat an imported pack's backup-store as a trusted transaction journal.
        var root = Child(profile, "world-backups");
        if (!Directory.Exists(root)) return;
        var engine = WorldEngine(profile, log);
        if (!engine.HasPendingRecovery(gameFolder)) return;
        log.Report("正在核对未完成的存档操作…");
        engine.RecoverBeforeLaunch(gameFolder, token);
        if (engine.HasPendingRecovery(gameFolder)) throw new IOException("存档恢复尚未完成，请先检查存档备份。");
    }

    internal static PCLCS.WorldBackupEngine<Instance> WorldEngine(string profile, IProgress<string>? log = null) =>
        new(new()
        {
            CaseSensitivePaths = !OperatingSystem.IsWindows(),
            RemoveExtendedPrefix = path => path,
            ProfileAddress = relative => Child(profile, relative),
            Watchers = () => [], UiBusy = () => false, Dispatch = callback => callback(),
            Warn = (_, text) => log?.Report(text), Hint = (text, _) => log?.Report(text),
            NotifyChanged = () => { }
        });

    // A failed optional backup leaves the game and older backups usable.
    internal static async Task RunAsync(Instance game, AutomaticBackupPolicy policy, IProgress<string> log,
        CancellationToken token, Action validate, string? worldFolder = null, CloneService? history = null)
    {
        token.ThrowIfCancellationRequested();
        if (!policy.Enabled || !game.HasDataDirectory) return;
        if (policy.History)
        {
            validate();
            try
            {
                (history ?? new CloneService()).CaptureBeforeLaunch(game, policy.HistoryLimit, token);
                log.Report("已保存游戏启动前的环境还原点。");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                log.Report("环境还原点创建或保留策略执行失败，继续启动：" + e.GetBaseException().Message);
            }
        }
        if (!policy.Worlds) return;
        validate();
        try
        {
            string saves = DataFolder(game, "saves");
            CloneService.NoLinks(saves);
            if (!Directory.Exists(saves)) return;
            string directory = worldFolder ?? WorldFolder(game);
            var binding = DirectoryBinding.Capture(saves);
            foreach (var source in Directory.EnumerateDirectories(saves))
            {
                token.ThrowIfCancellationRequested();
                binding.Validate();
                if (Path.GetFileName(source).StartsWith('.')) continue;
                try
                {
                    CloneService.NoLinks(source);
                    var level = Child(source, "level.dat");
                    if (!File.Exists(level)) continue;
                    if (PCLCS.WorldMetadataFiles.Read(source, true, WorldLibrary.CheckMetadata) == null)
                        throw new InvalidDataException("存档元数据无效，已保留之前的备份。");
                    await SaveWorld(source, directory, policy.WorldLimit, token).ConfigureAwait(false);
                    log.Report("存档自动备份完成：" + Path.GetFileName(source));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    log.Report("存档备份或保留策略执行失败，继续启动：" + e.GetBaseException().Message);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            log.Report("无法读取存档目录，继续启动：" + e.GetBaseException().Message);
        }
    }

    private static async Task<string> Digest(string path, CancellationToken token)
    {
        CloneService.NoLinks(path);
        await using var input = LauncherWorkspace.OpenRegularFile(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
    }

    internal static async Task SaveWorld(string source, string directory, int keep, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CloneService.NoLinks(source);
        CloneService.NoLinks(directory);
        var relative = Path.GetRelativePath(source, directory);
        if (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("自动备份目录不能位于存档中。");
        var world = DirectoryBinding.Capture(source);
        string sessionLock = Child(source, "session.lock");
        if (File.Exists(sessionLock))
        {
            using (LauncherWorkspace.OpenRegularFile(sessionLock)) { }
            using var exclusive = File.Open(sessionLock, FileMode.Open, FileAccess.Read, FileShare.None);
            if (OperatingSystem.IsLinux()) exclusive.Lock(0, 1);
        }
        Directory.CreateDirectory(directory);
        var store = DirectoryBinding.Capture(directory);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(world.PhysicalPath)));
        string index = Child(directory, ".world-" + key + ".json");
        CloneService.NoLinks(index);
        CloneService.NoLinks(index + ".lock");
        if (File.Exists(index))
        {
            using var input = LauncherWorkspace.OpenRegularFile(index);
            if (input.Length > 4 << 20) throw new IOException("自动备份索引过大，已保留原件。");
        }
        var profile = new ProfileFile(index);
        bool fallback = false;
        var ledger = profile.Load(() => { fallback = true; return new Ledger(1, key, []); }, value =>
            value is { Schema: 1, Entries: not null } && value.Source == key &&
            value.Entries.All(entry => entry is { File: not null, Digest.Length: 64 } && entry.Digest.All(Uri.IsHexDigit)) &&
            value.Entries.DistinctBy(entry => entry.File, StringComparer.OrdinalIgnoreCase).Count() == value.Entries.Count);
        if (fallback && File.Exists(index)) throw new IOException("自动备份索引损坏，已保留原件。");
        string stamp = "PCLLF.AutomaticWorld.1/" + key;
        var archive = await Backup(source, directory, token, stamp).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        world.Validate();
        store.Validate();
        var newest = new Receipt(Path.GetFileName(archive), await Digest(archive, token).ConfigureAwait(false));
        using (var input = LauncherWorkspace.OpenRegularFile(archive))
        using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
        {
            if (zip.Comment != stamp || zip.GetEntry("level.dat") is not { Length: > 0 and <= 8388608 } level)
                throw new InvalidDataException("存档备份缺少世界数据，已保留之前的备份。");
            using var metadata = new GZipStream(level.Open(), CompressionMode.Decompress);
            if (PCLCS.WorldMetadataReader.Read(metadata, true) == null)
                throw new InvalidDataException("无法读取新备份中的世界数据，已保留之前的备份。");
        }
        var entries = ledger.Entries.Prepend(newest).ToList();
        int limit = keep is >= 1 and <= 50 ? keep : entries.Count;
        // Publish the new index before retiring anything. On a conflict or interrupted
        // update a ZIP may be untracked, but no older backup is removed on its behalf.
        store.Validate();
        token.ThrowIfCancellationRequested();
        profile.Save(ledger with { Entries = entries.Take(limit).ToList() });
        foreach (var item in entries.Skip(limit))
        {
            token.ThrowIfCancellationRequested();
            var match = ArchiveSuffix.Match(item.File);
            if (!match.Success || item.File != FitLeaf(name, match.Value[..^4], ".zip.partial") + ".zip") continue;
            string file = Child(directory, item.File);
            store.Validate();
            if (!File.Exists(file) || await Digest(file, token).ConfigureAwait(false) != item.Digest) continue;
            using (var input = LauncherWorkspace.OpenRegularFile(file))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
                if (zip.Comment != stamp) continue;
            // Recheck the staged file, not the old name, to avoid deleting a replacement.
            string staged = Child(directory, ".retire-" + Guid.NewGuid().ToString("N"));
            store.Validate();
            File.Move(file, staged);
            try
            {
                if (await Digest(staged, token).ConfigureAwait(false) != item.Digest)
                    throw new IOException("自动备份已被替换，已停止清理。");
                store.Validate();
                token.ThrowIfCancellationRequested();
                File.Delete(staged);
            }
            catch
            {
                store.Validate();
                if (!Path.Exists(file)) File.Move(staged, file);
                throw;
            }
        }
    }
}
