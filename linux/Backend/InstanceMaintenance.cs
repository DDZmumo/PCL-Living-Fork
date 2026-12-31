// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

/// <summary>Run in a DesktopJob that reserves the source, its game folder and the destination.</summary>
public static class InstanceMaintenance
{
    public static string Rename(Instance game, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        InstanceInstaller.ValidateName(Leaf(name));
        if (name.Contains(Path.PathSeparator) || FitLeaf(name, "", "-natives") != name)
            throw new IOException("实例名称过长或含有 Java 类路径分隔符。");
        var next = game with { Id = name };
        var check = Prepare(game, next, ct);
        return OrdinaryInstanceMaintenance.RenamePreservingMinecraftId(game.Folder, name, check, ct);
    }

    public static void SetIsolation(Instance game, bool isolated, CancellationToken ct)
    {
        var check = Prepare(game, game with { Isolated = isolated }, ct);
        OrdinaryInstanceMaintenance.SetIsolation(game.Folder, isolated, check, ct);
    }

    private static Action Prepare(Instance game, Instance next, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!game.HasDataDirectory || !InstanceService.IsModern(game.Version))
            throw new IOException("仅能修改已识别的普通实例。请先检查实例状态或使用 MMC 管理。");
        var folder = Child(game.Root, "versions/" + Leaf(game.Id));
        CloneService.NoLinks(folder);
        var root = DirectoryBinding.Capture(game.Root);
        var version = DirectoryBinding.Capture(folder);
        var paths = new[] { folder, game.Data, next.Folder, next.Data }.Distinct().ToArray();

        void Check()
        {
            ct.ThrowIfCancellationRequested();
            root.Validate();
            version.Validate();
            CloneService.NoLinks(next.Folder);
            try { InstalledGameService.VerifyOrdinaryInstance(folder, ct); }
            catch (InvalidOperationException e) { throw new IOException(e.Message, e); }
            var json = ReadObject(Child(folder, game.Id + ".json"), 16 << 20);
            if ((string?)json["id"] != game.Version || json["libraries"] is not JArray || json["inheritsFrom"] != null ||
                (string?)json["pcllfFabric"] != game.Fabric)
                throw new IOException("版本配置已改变，请刷新实例列表。");
            var setup = Child(folder, "PCL/Setup.ini");
            if (Exists(setup))
            {
                using var file = LauncherWorkspace.OpenRegularFile(setup);
                if (file.Length > MmcManagementReader.MaximumDocumentBytes) throw new IOException("实例配置文件过大。");
            }
            if (InstanceCatalogService.ResolveInstanceIsolation(folder, (bool?)json["pcllfIsolated"]) != game.Isolated)
                throw new IOException("版本隔离设置已改变，请刷新实例列表。");

            CheckCloneLinks(game, next, ct);
            CheckActivity(game.Root, paths, ct);
            if (game.Id != next.Id) CheckRestorePoints(game, next);
            root.Validate();
            version.Validate();
            ct.ThrowIfCancellationRequested();
        }
        // Check before admission as well as after waiting for configuration writers.
        Check();
        return Check;
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static JObject ReadObject(string path, int limit = 1 << 20)
    {
        using var file = LauncherWorkspace.OpenRegularFile(path);
        if (file.Length > limit) throw new IOException("无法确认实例状态，记录文件过大：" + path);
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        if (file.Length != bytes.Length) throw new IOException("读取期间记录已更改，请刷新后重试。");
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new System.Text.UTF8Encoding(false, true));
            return JObject.Parse(reader.ReadToEnd(), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }
        catch (Exception e) when (e is JsonException or System.Text.DecoderFallbackException)
        {
            throw new IOException("无法确认实例状态，请先检查记录文件：" + path, e);
        }
    }

    private static void CheckCloneLinks(Instance game, Instance next, CancellationToken ct)
    {
        // Inspect all siblings, including hidden and unfinished versions omitted by a UI list.
        foreach (var sibling in Directory.EnumerateDirectories(Path.Combine(game.Root, "versions")))
        {
            ct.ThrowIfCancellationRequested();
            if (new DirectoryInfo(sibling).LinkTarget != null) throw new IOException("存在目录链接，无法确认测试副本来源。");
            string file = Child(sibling, "PCL/CloneOrigin.json");
            if (!Exists(file)) continue;
            if (CloneService.Same(sibling, game.Folder)) throw new IOException("测试副本需要保留原名称和隔离设置，以便迁回。");
            var origin = ReadObject(file);
            var source = (string?)origin["sourceVersionFolder"];
            if (origin["schema"]?.ToString() != "1" || string.IsNullOrEmpty(source) || !Path.IsPathFullyQualified(source))
                throw new IOException("测试副本的来源记录无效，请先检查：" + file);
            if (CloneService.Same(source, game.Folder) || CloneService.Same(source, next.Folder))
                throw new IOException("该路径仍与测试副本关联，请先处理副本：" + Path.GetFileName(sibling));
        }
    }

    private static void CheckRestorePoints(Instance game, Instance next)
    {
        // Both stores are keyed by the version path. Never orphan an old point
        // or attach a previous, unrelated version's restore points to this one.
        var history = new EnvironmentHistoryEngine<Instance>(new(), new()
        {
            DataRoot = () => DesktopPaths.Data, Hash = LocalGameDataStore.Hash
        });
        foreach (var path in new[] { BackupFolder(game), BackupFolder(next), history.Store(game.Folder), history.Store(next.Folder) })
        {
            if (!Exists(path)) continue;
            CloneService.NoLinks(path);
            if (Directory.EnumerateFileSystemEntries(path).Any())
                throw new IOException("原名称或新名称下仍有关联的备份或环境还原点，请先妥善保存并处理：" + path);
        }
    }

    private static void CheckActivity(string root, string[] paths, CancellationToken ct)
    {
        string journal = Child(DesktopPaths.Logs, "LastGameRun.json");
        if (Exists(journal)) CheckJournal(journal, paths);
        foreach (string profile in new[] { DesktopPaths.Data, Child(root, "backup-store") })
        {
            if (!Exists(profile)) continue;
            var backups = new WorldBackupEngine<Instance>(new()
            {
                CaseSensitivePaths = !OperatingSystem.IsWindows(), RemoveExtendedPrefix = path => path,
                ProfileAddress = name => Child(profile, name), Watchers = () => [], Warn = (_, _) => { }
            });
            foreach (string path in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (backups.HasActiveGame(path)) throw new IOException("游戏会话尚未确认结束，请先退出游戏。");
                if (backups.HasPendingRecovery(path)) throw new IOException("存在未完成的存档恢复，请先处理后再修改实例。");
            }
        }
        foreach (string path in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(path)) continue;
            Probe(Child(path, "logs/latest.log"), false);
            Probe(Child(path, "logs/debug.log"), false);
            var saves = Child(path, "saves");
            if (!Exists(saves)) continue;
            foreach (string world in Directory.EnumerateDirectories(saves))
            {
                ct.ThrowIfCancellationRequested();
                CloneService.NoLinks(world);
                Probe(Child(world, "session.lock"), true);
            }
        }
    }

    internal static void CheckJournal(string path, string[] folders)
    {
        var run = ReadObject(path);
        if (run["EndedAt"]?.Type == JTokenType.Date || run["Recovered"] is JValue { Value: true }) return;
        if ((string?)run["InstanceFolder"] is not { } version || (string?)run["GameFolder"] is not { } game ||
            !Path.IsPathFullyQualified(version) || !Path.IsPathFullyQualified(game))
            throw new IOException("无法确认上次游戏使用的目录，请先检查运行记录。");
        if (!folders.Any(folder => CloneService.Same(folder, version) || CloneService.Same(folder, game))) return;
        if (!int.TryParse(run["ProcessId"]?.ToString(), out int pid) || pid <= 0 ||
            run["ProcessStartUtc"] is not JValue { Value: DateTime start } ||
            LocalGameDataStore.ProcessMatches(pid, start.ToUniversalTime().Ticks))
            throw new IOException("上次启动的游戏尚未确认退出，请先检查游戏进程。");
    }

    private static void Probe(string path, bool world)
    {
        if (!Exists(path)) return;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                using var regular = LauncherWorkspace.OpenRegularFile(path);
            }
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, world ? FileShare.None : FileShare.Read | FileShare.Delete);
            // Java's FileChannel uses POSIX record locks, separate from FileShare on Linux.
            if (world && OperatingSystem.IsLinux()) file.Lock(0, 1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException("游戏文件被占用或无法访问，请先确认游戏已退出：" + path, error);
        }
    }
}
