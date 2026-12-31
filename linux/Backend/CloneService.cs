// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;
using Plan = PCLCS.InstanceCloneMigrationPlanData<PCLCS.InstanceCloneMigrationChangeData>;
using PackEngine = PCLCS.PackUpdateEngine<PCLCS.PackUpdateFileData, PCLCS.PackUpdatePackageData<PCLCS.PackUpdateFileData>,
    PCLCS.PackUpdateChangeData<PCLCS.PackUpdateFileData>, PCLCS.PackUpdatePlanData<PCLCS.PackUpdatePackageData<PCLCS.PackUpdateFileData>,
    PCLCS.PackUpdateChangeData<PCLCS.PackUpdateFileData>>, object>;

namespace PCLLF.Desktop.Backend;

public sealed record CloneOptions(bool Saves = false, bool Screenshots = false, bool Servers = false);
public sealed record EnvironmentPoint(string Id, DateTime Created, string Label)
{
    public bool Healthy { get; init; }
    public string? Description { get; init; }
    public int FileCount { get; init; }
    internal string Revision { get; init; } = "";
}

/// <summary>Only the source and its isolated copy from the current catalog may participate in a migration.</summary>
public sealed class ClonePreview
{
    internal Plan Plan { get; }
    public Instance Original { get; }
    public Instance Copy { get; }
    public IReadOnlyList<string> Changes { get; }
    public JobAccess Access => CloneService.PairAccess(Copy, Original);
    internal ClonePreview(Instance copy, Instance original, Plan plan)
    {
        Copy = copy;
        Original = original;
        Plan = plan;
        Changes = plan.Changes.Select(c => $"{c.Kind} · {(c.Relative![0] == 'v' ? "实例" : "游戏")}/{c.Relative[2..]}").ToArray();
    }
}

/// <summary>Run inside a DesktopJob with the relevant JobAccess. The session owns game and instance leases.</summary>
public sealed class CloneService
{
    private static readonly object Gate = new();
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private readonly InstanceCloneEngine<Instance, InstanceCloneOptionsData, InstanceCloneResultData,
        InstanceCloneMigrationChangeData, Plan> engine;
    private readonly EnvironmentHistoryEngine<Instance> history;
    private readonly PackEngine updates = new(new() { EnsureWithin = Within, AtomicWrite = Write });

    public CloneService() : this(DesktopPaths.Data) { }
    internal CloneService(string storage)
    {
        history = new(Gate, new()
        {
            DataRoot = () => storage, Hash = LocalGameDataStore.Hash, AtomicWrite = Write,
            Target = updates.Target, RelativePath = Relative, AddSlashSuffix = WithSeparator,
            RemoveExtendedPrefix = path => path, SafeName = InstanceResourceNameRules.SafeName,
            Digest = path => PackEngine.Digest(path), EnsureNoLinks = NoLinks, EnsureWithin = Within,
            SamePath = Same, Info = message => System.Diagnostics.Trace.TraceInformation(message),
            Warn = (error, message) => System.Diagnostics.Trace.TraceWarning("{0} {1}", message, error.Message),
            ApplyTransactionWithProgress = (g, v, ops, t, progress, check) =>
                updates.ApplyTransactionWithProgress(g, v, ops, t, progress, check)
        });
        engine = new(Gate, new()
        {
            PreserveMinecraftId = true,
            RemoveExtendedPrefix = path => path, RelativePath = Relative, SafeName = SafeName,
            AddSlashSuffix = WithSeparator, EnsureWithin = Within, SamePath = Same,
            // DesktopJob already holds the launch exclusion for both the version and its effective data path.
            HasActiveGame = _ => false, HasPending = path => updates.Pending(path).Count != 0,
            CaptureEnvironment = (v, g, label, t) => history.Capture(v, g, label, t),
            ApplyTransaction = (g, v, ops, t, check) => updates.ApplyTransaction(g, v, ops, t, check)
        }, () => new(), () => new(), () => new(), () => new());
    }

    private static void Write(string file, byte[] data) => LocalGameDataStore.AtomicWrite(file, data, null, false);
    private static string WithSeparator(string path) => Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
    internal static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), Comparison);
    internal static void NoLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            if (new FileInfo(current).LinkTarget != null ||
                (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("请使用不含符号链接的普通游戏目录。");
    }

    private static string Relative(string path)
    {
        if (path.Contains(':') || path.Contains('\\') && !OperatingSystem.IsWindows())
            throw new IOException("环境文件路径无效。");
        return PackEngine.RelativePath(path);
    }

    private static void Within(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path).Replace(Path.DirectorySeparatorChar, '/');
        if (!Same(Child(parent, Relative(relative)), path)) throw new IOException("文件不在游戏目录内。");
    }

    private static string SafeName(string name)
    {
        InstanceInstaller.ValidateName(name);
        return InstanceResourceNameRules.SafeName(Leaf(name));
    }

    public static string Destination(Instance game, string name)
    {
        if (!game.HasDataDirectory) throw new IOException("此实例不支持克隆。");
        if (name.Length > 100 || name.IndexOfAny(['!', ';']) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"\A(?:COM0|LPT0|CLOCK\$)(?:\.|$)|.{2,}~\d",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException("测试版本名称包含 Minecraft 不支持的字符。");
        return Downloads.NewTarget(game.Root, SafeName(name));
    }

    private static void Validate(Instance game)
    {
        if (!game.HasDataDirectory || !InstanceService.IsModern(game.Version))
            throw new IOException("此实例不支持克隆或迁回。");
        var folder = Child(game.Root, "versions/" + Leaf(game.Id));
        NoLinks(folder);
        MmcInstanceCapabilities.RequireLegacy(folder, "克隆或测试副本迁回");
        var file = Child(folder, game.Id + ".json");
        if (new FileInfo(file).Length > 16 * 1024 * 1024) throw new IOException("版本配置文件过大。");
        var json = InstanceService.Read(folder, game.Id);
        var version = new McVersion(game.Id, json);
        if ((string?)json["id"] != game.Version || json["inheritsFrom"] != null || version.VanillaName != game.Version ||
            json["arguments"]?["jvm"] is not Newtonsoft.Json.Linq.JArray || version.HasOptiFine ||
            (version.ModLoaderVersions.Count != 0 && game.Fabric == null) ||
            (string?)json["pcllfFabric"] != game.Fabric ||
            InstanceCatalogService.ResolveInstanceIsolation(folder, (bool?)json["pcllfIsolated"]) != game.Isolated)
            throw new IOException("版本配置或隔离设置已变化，请重新选择实例。");
    }

    private static Action<double> Progress(IProgress<Transfer>? target, string label)
    {
        int last = -1;
        return value =>
        {
            int percent = (int)(Math.Clamp(value, 0, 1) * 100);
            if (percent <= last) return;
            target?.Report(new(percent, 100, label));
            last = percent;
        };
    }

    public InstanceCloneResultData Create(Instance game, string name, CloneOptions options,
        CancellationToken token, IProgress<Transfer>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        Validate(game);
        Destination(game, name);
        return engine.CloneWithProgress(game.Folder, game.Data, name, new()
        {
            CopySaves = options.Saves, CopyScreenshots = options.Screenshots, CopyServers = options.Servers
        }, token, Progress(progress, "正在校验并创建独立测试副本"), validateRequest: () => Validate(game));
    }

    public Instance? Original(Instance copy, IReadOnlyList<Instance> catalog)
    {
        if (!File.Exists(Child(copy.Folder, "PCL/CloneOrigin.json"))) return null;
        Validate(copy);
        if (!copy.Isolated) throw new IOException("测试副本必须使用独立游戏目录。");
        var folder = engine.SourceVersionFolder(copy.Folder);
        var source = catalog.FirstOrDefault(item => Same(item.Folder, folder) && Same(item.Root, copy.Root))
            ?? throw new IOException("来源实例未在当前列表中找到，请刷新实例列表。");
        Validate(source);
        return source;
    }

    public static JobAccess PairAccess(Instance copy, Instance original) =>
        new(InstanceOperation.Clone, copy.Folder, copy.Data, original.Folder, original.Data);

    private void ValidatePair(Instance copy, Instance original)
    {
        Validate(copy);
        Validate(original);
        if (!copy.Isolated || !Same(copy.Root, original.Root) || !Same(engine.SourceVersionFolder(copy.Folder), original.Folder))
            throw new IOException("测试副本的来源或游戏目录已改变，请重新预览。");
        // The desktop metadata can independently select a shared game directory. Never migrate an
        // isolation change or a Minecraft upgrade without the corresponding world backup workflow.
        var incoming = InstanceService.Read(copy.Folder, copy.Id);
        if (copy.Version != original.Version ||
            InstanceCatalogService.ResolveInstanceIsolation(original.Folder, (bool?)incoming["pcllfIsolated"]) != original.Isolated)
            throw new IOException("迁回会更改 Minecraft 版本或原实例的隔离设置，已停止自动迁回。");
    }

    public ClonePreview Preview(Instance copy, Instance original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidatePair(copy, original);
        var plan = engine.PreviewMigration(copy.Folder, original.Data, token);
        if (!Same(plan.SourceVersionFolder!, original.Folder)) throw new IOException("测试副本来源已变化。");
        return new(copy, original, plan);
    }

    public string? Apply(ClonePreview preview, CancellationToken token, IProgress<Transfer>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        ValidatePair(preview.Copy, preview.Original);
        progress?.Report(new(0, 0, "正在重新校验变更并保存原环境还原点"));
        return engine.ApplyMigration(preview.Plan, token,
            beforeApply: i => { if (i == 0) progress?.Report(new(0, 0, "正在迁移测试环境")); });
    }

    public bool Pending(Instance game) => updates.Pending(game.Folder).Count != 0;
    public void Recover(Instance game, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate(game);
        updates.Recover(game.Folder, game.Data);
    }

    public EnvironmentPoint[] Points(Instance game)
    {
        Validate(game);
        return history.Points(game.Folder).Select(DescribePoint).ToArray();
    }

    private static EnvironmentPoint DescribePoint(JObject p) =>
        new((string)p["id"]!, ((DateTime)p["created"]!).ToLocalTime(), (string?)p["label"] ?? "")
        {
            Healthy = (bool?)p["healthy"] == true, Description = (string?)p["description"],
            FileCount = (p["files"] as JObject)?.Count ?? 0,
            Revision = LocalGameDataStore.Hash(System.Text.Encoding.UTF8.GetBytes(p.ToString(Newtonsoft.Json.Formatting.None)))
        };

    public string HistoryFolder(Instance game)
    {
        Validate(game);
        var folder = history.Store(game.Folder);
        NoLinks(folder);
        return folder;
    }

    public void DeletePoints(Instance game, IReadOnlyList<EnvironmentPoint> selected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckHistory(game);
        lock (Gate)
        {
            var points = history.Points(game.Folder);
            var requested = selected.ToDictionary(point => point.Id, StringComparer.Ordinal);
            var expired = points.Where(p => requested.ContainsKey((string)p["id"]!)).ToHashSet();
            if (expired.Count == 0 || expired.Count != requested.Count ||
                expired.Any(p => requested[(string)p["id"]!] != DescribePoint(p)))
                throw new IOException("还原点已变化，请刷新后重新选择。");
            if (!CanCollect(game, points, expired, token))
                throw new IOException("发现未识别或损坏的还原点文件，已停止删除。");
            history.DeletePointsWithCancellation(game.Folder, requested.Keys, token);
        }
    }

    private void CheckHistory(Instance game)
    {
        Validate(game);
        if (Pending(game)) throw new IOException("请先恢复未完成的环境修改。");
    }

    public string Capture(Instance game, CancellationToken token, IProgress<Transfer>? progress = null)
    {
        CheckHistory(game);
        return history.CaptureWithProgress(game.Folder, game.Data, "手动保存", token, Progress(progress, "正在保存环境还原点"));
    }

    internal void CaptureBeforeLaunch(Instance game, int keep, CancellationToken token)
    {
        CheckHistory(game);
        // The shared history engine hashes files synchronously. Reject Unix special
        // files before entering it, including named pipes that could block a launch.
        if (!OperatingSystem.IsWindows())
            foreach (string path in history.Files(game.Folder, game.Data).Values)
            {
                token.ThrowIfCancellationRequested();
                using var source = LauncherWorkspace.OpenRegularFile(path);
            }
        string id = history.Capture(game.Folder, game.Data, "游戏启动前", token);
        if (keep is < 1 or > 100) return;
        // PruneAutomatic also reclaims unreferenced object files. Skip pruning
        // if an unknown object or legacy manifest is present in this store.
        var points = history.Points(game.Folder);
        if (points.Any(p => p["manual"]?.Type != Newtonsoft.Json.Linq.JTokenType.Boolean)) return;
        var automatic = points.Where(p => !history.IsManualPoint(p)).ToArray();
        if (automatic.Length <= keep) return;
        if (automatic.Any(p => (string?)p["label"] is not ("游戏启动前" or "修改游戏组件前" or "更新模组前" or
            "整合包更新前" or "恢复前自动保存" or "测试副本迁移前"))) return;
        var expired = automatic.Where(p => (string?)p["id"] != id).Skip(keep - 1).ToHashSet();
        if (CanCollect(game, points, expired, token)) history.PruneAutomatic(game.Folder, keep, id, token);
    }

    private bool CanCollect(Instance game, List<JObject> points, HashSet<JObject> expired, CancellationToken token)
    {
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var retained = new HashSet<string>(StringComparer.Ordinal);
        foreach (var point in points)
        {
            token.ThrowIfCancellationRequested();
            if (point["files"] is not JObject files) return false;
            foreach (var file in files.Properties())
            {
                var hash = file.Value.ToString();
                expected.Add(hash);
                if (!expired.Contains(point)) retained.Add(hash);
            }
        }
        var objects = Path.Combine(history.Store(game.Folder), "objects");
        NoLinks(objects);
        foreach (string path in Directory.EnumerateFiles(objects))
        {
            token.ThrowIfCancellationRequested();
            string hash = "sha1:" + Path.GetFileName(path);
            if (!expected.Contains(hash)) return false;
            if (retained.Contains(hash)) continue;
            NoLinks(path);
            using var file = LauncherWorkspace.OpenRegularFile(path);
            if ("sha1:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(file)) != hash) return false;
        }
        return true;
    }

    public string Restore(Instance game, string id, CancellationToken token, IProgress<Transfer>? progress = null)
    {
        CheckHistory(game);
        if (!Guid.TryParseExact(id, "N", out _)) throw new IOException("还原点编号无效。");
        return history.RestoreWithProgress(game.Folder, game.Data, game.Root, id, token, Progress(progress, "正在恢复游戏环境"));
    }
}
