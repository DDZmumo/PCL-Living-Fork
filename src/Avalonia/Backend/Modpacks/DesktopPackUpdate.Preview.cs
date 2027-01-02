// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;
using PackEngine = PCLCS.PackUpdateEngine<PCLCS.PackUpdateFileData, PCLLF.Desktop.Backend.DesktopPack,
    PCLCS.PackUpdateChangeData<PCLCS.PackUpdateFileData>, PCLLF.Desktop.Backend.DesktopPackPlan, PCLLF.Desktop.Backend.Fetch>;

namespace PCLLF.Desktop.Backend;

// A preview owns its private copy until the dialog and any confirmed job have drained.
public sealed class DesktopPackPreview : IDisposable, IAsyncDisposable
{
    private readonly DesktopPackUpdate source;
    private readonly PackEngine engine;
    private readonly DirectoryBinding stage;
    private readonly List<DesktopPackDifference> differences = [];
    private DesktopPackPlan? prepared;
    private string? digest;
    private CatalogFile? selectedArchive;
    private string Archive => Child(stage.LogicalPath, "candidate.mrpack");
    public string Title { get; private set; } = "";
    public IReadOnlyList<DesktopPackDifference> Differences => differences;
    public string Status { get; private set; } = "";
    public bool CanApply => prepared != null;
    public bool CanInstall { get; private set; }
    private DesktopPackPreview(DesktopPackUpdate source, CurseForgePackFiles? catalog, CancellationToken token)
    {
        engine = DesktopPackUpdate.Engine(catalog, token);
        this.source = source;
        stage = DirectoryBinding.Capture(Directory.CreateTempSubdirectory("pcl-pack-review-").FullName);
    }

    public static Task<DesktopPackPreview> Prepare(DesktopPackUpdate source, string? local, CatalogFile? selected,
        string? original, IProgress<Transfer> progress, CancellationToken ct) =>
        Prepare(source, local, selected, original, progress, ct, source.Versions, FetchArchive);

    internal static Task<DesktopPackPreview> Prepare(DesktopPackUpdate source, string? local, CatalogFile? selected,
        string? original, IProgress<Transfer> progress, CancellationToken ct,
        Func<CancellationToken, Task<CatalogFile[]>> versionsForProject,
        Func<CatalogFile, string, CancellationToken, Task> download, CurseForgePackFiles? catalog = null) => Task.Run(async () =>
    {
        if (source.IsManaged || (local == null) == (selected == null)) throw new IOException("请选择普通实例和一个整合包。");
        source.Validate(ct);
        source.CheckForInterruption();
        var preview = new DesktopPackPreview(source, catalog, ct);
        try
        {
            CatalogFile? previous = null;
            if (local != null)
            {
                PackGuard.ThrowIfLocked(PackFeature.LocalUpdate);
                await CopyArchive(local, preview.Archive, ct);
            }
            else
            {
                if (!source.Online) throw new IOException("来源记录无法核实。");
                var platform = source.IsCurseForge ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth;
                if (selected!.Platform != platform) throw new IOException("所选版本的平台与来源不一致。");
                var versions = (await versionsForProject(ct)).Where(v => v.ProjectId == source.Project && v.Platform == platform).ToArray();
                var next = versions.FirstOrDefault(v => v.VersionId == selected!.VersionId);
                if (next == null || next.Hash != selected!.Hash || next.Size != selected.Size ||
                    next.ProjectId != selected.ProjectId || source.IsCurrent(next))
                    throw new IOException("平台发布文件已变化，请重新检查。");
                previous = versions.FirstOrDefault(v => v.VersionId == source.Release);
                await download(next, preview.Archive, ct);
                VerifyArchive(next, preview.Archive, ct);
                selected = next;
            }
            preview.digest = PackEngine.Digest(preview.Archive, "sha512", ct);
            progress.Report(new(0, 0, "比较整合包文件…"));
            var package = preview.ReadArchive(preview.Archive, "next", ct, out bool supported, out bool curse,
                expectedCurseForge: selected == null ? null : source.IsCurseForge);
            preview.Title = $"{package.Name} {package.Version} · Minecraft {package.Minecraft}";
            preview.selectedArchive = selected;
            preview.CanInstall = supported && (selected == null || ProjectCompatibility.SupportsPack(selected));
            var baseline = source.Baseline;
            bool verified = false;
            if (original != null && baseline == null && local != null)
            {
                var old = Child(preview.stage.LogicalPath, "original.mrpack");
                await CopyArchive(original, old, ct);
                var prior = preview.ReadArchive(old, "previous", ct, out _, out _, curse);
                if (prior.Minecraft != source.Game.Version || source.Version != null && prior.Version != source.Version)
                    throw new IOException("原始整合包与当前实例的版本不匹配。");
                baseline = PackEngine.Manifest(prior);
            }
            if (previous != null && baseline != null && supported &&
                (curse || preview.CanInstall && ProjectCompatibility.SupportsPack(previous)))
            {
                progress.Report(new(0, 0, "核对平台原始整合包…"));
                var old = Child(preview.stage.LogicalPath, "original.mrpack");
                await download(previous, old, ct);
                VerifyArchive(previous, old, ct);
                var prior = preview.ReadArchive(old, "previous", ct, out bool originalSupported, out _, curse);
                verified = originalSupported && preview.SameRuntime(prior) && VerifiedDeclaration(baseline, prior);
                package.Source = new JObject { ["platform"] = source.Platform, ["project"] = source.Project, ["version"] = selected!.VersionId };
            }
            preview.Compare(package, baseline, verified, progress, ct);
            source.Validate(ct);
            return preview;
        }
        catch { preview.Dispose(); throw; }
    }, ct);

    internal static void VerifyArchive(CatalogFile file, string path, CancellationToken ct)
    {
        var algorithm = file.Platform == ResourcePlatforms.CurseForge ? "sha1:" : "sha512:";
        if (new FileInfo(path).Length != file.Size || !PackEngine.Matches(path, algorithm + file.Hash, ct))
            throw new IOException("整合包与平台校验值不一致。");
    }

    public static Task FetchArchive(CatalogFile file, string destination, CancellationToken ct)
    {
        if (file.Platform == ResourcePlatforms.CurseForge)
        {
            var location = CurseForgePackFiles.Cdn(file.Url, file.VersionId, file.Name);
            if (file.Size is <= 0 or > (1L << 30) || file.Hash.Length != 40 || !file.Hash.All(Uri.IsHexDigit))
                throw new IOException("无法核实 CurseForge 发布文件。");
            return Downloads.GetAsync(new Fetch(location.AbsoluteUri, destination, file.Hash, file.Size)
                { CurseForgeFileId = file.VersionId }, ct);
        }
        var uri = Downloads.Trusted(file.Url);
        if (file.Size is <= 0 or > (1L << 30) || file.Hash is not { Length: 128 } || !file.Hash.All(char.IsAsciiHexDigit) ||
            uri.Host != "cdn.modrinth.com" || !uri.AbsolutePath.StartsWith($"/data/{file.ProjectId}/versions/", StringComparison.Ordinal))
            throw new IOException("无法核实平台文件来源或校验值。");
        return Downloads.GetAsync(new(file.Url, destination, file.Hash, file.Size), ct);
    }

    internal static async Task CopyArchive(string path, string target, CancellationToken ct)
    {
        if (new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 1073741824 })
            throw new IOException("请选择不超过 1 GiB 的普通整合包文件。");
        await using var input = File.OpenRead(path);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, ct);
    }

    private DesktopPack ReadArchive(string path, string name, CancellationToken ct, out bool supported, out bool curse,
        bool? expectedCurseForge = null)
    {
        stage.Validate();
        return Inspect(engine, path, Child(stage.LogicalPath, name), ct, out supported, out curse, expectedCurseForge);
    }

    internal static DesktopPack Inspect(PackEngine engine, string path, string destination, CancellationToken ct,
        out bool supported, out bool curse, bool? expectedCurseForge)
    {
        using var stream = File.OpenRead(path);
        using var archive = InstanceResourcePackageRules.OpenRead(stream, leaveOpen: true);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long left = 4L << 30;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            left = ReserveEntry(archive.Entries.Count, left, entry.Length);
            var relative = PackEngine.RelativePath(entry.FullName.TrimEnd('/'));
            if (!seen.Add(relative) || relative.Contains(':') || entry.FullName.Contains('\\') ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new IOException("整合包存在重复路径或链接。");
        }
        curse = archive.GetEntry("manifest.json") != null;
        if (expectedCurseForge.HasValue && curse != expectedCurseForge)
            throw new IOException("原包与新包的平台格式不一致。");
        if (curse)
        {
            var indexFile = archive.GetEntry("manifest.json")!;
            if (archive.GetEntry("modrinth.index.json") != null || indexFile.Length > 16 << 20)
                throw new InvalidDataException("清单过大或同时存在多份整合包清单。");
            var cf = PackEngine.JsonEntry(indexFile);
            if ((string?)cf["manifestType"] != "minecraftModpack" || (int?)cf["manifestVersion"] != 1 ||
                cf["minecraft"] is not JObject minecraft || minecraft["version"]?.Type != JTokenType.String ||
                minecraft["modLoaders"] is not JArray { Count: <= 1 } loaders ||
                loaders.Any(loader => loader["id"]?.Type != JTokenType.String) ||
                cf["files"] is not JArray { Count: <= 5000 } files ||
                files.Any(file => file is not JObject || file["projectID"]?.Type != JTokenType.Integer ||
                    file["fileID"]?.Type != JTokenType.Integer || !CurseForgePackFiles.Id((string?)file["projectID"]) ||
                    !CurseForgePackFiles.Id((string?)file["fileID"])))
                throw new InvalidDataException("CurseForge 整合包清单不完整。");
            supported = Modpacks.SupportsGame((string)minecraft["version"]!);
            return engine.ReadPackage(path, destination, ct);
        }
        var index = archive.GetEntry("modrinth.index.json") ?? throw new IOException("请选择含有效清单的 CurseForge 或 Modrinth 整合包。");
        var manifest = PackEngine.JsonEntry(index);
        if (archive.GetEntry("manifest.json") != null || (int?)manifest["formatVersion"] != 1 || (string?)manifest["game"] != "minecraft" ||
            manifest["dependencies"] is not JObject dependencies || manifest["files"] is not JArray { Count: <= 5000 })
            throw new InvalidDataException("整合包清单格式无效。");
        try { _ = Modpacks.ReadLoader(dependencies); supported = true; }
        catch (InvalidDataException) { supported = false; }
        return engine.ReadPackage(path, destination, ct);
    }

    internal static bool VerifiedDeclaration(JObject record, DesktopPack original)
    {
        if (PackEngine.RequiresBaselineRepair(record) || record["files"] is not JObject files ||
            files.Count == 0 || files.Count != original.Files.Count || (string?)record["version"] != original.Version ||
            (string?)record["minecraft"] != original.Minecraft) return false;
        return original.Files.Values.All(file => files[file.Relative!] is JObject old && (string?)old["hash"] == file.Hash &&
            (string?)old["identity"] == file.Identity && (string?)old["fileIdentity"] == file.FileIdentity &&
            ((bool?)old["optional"] ?? false) == file.OptionalFile);
    }

    // The shared update planner has no Quilt dependency resolver yet. Never
    // substitute Fabric or apply an unverified Quilt change in place.
    private bool SameRuntime(DesktopPack pack) => pack.QuiltVersion == null && source.Game.LoaderKey != "quilt" &&
        pack.Minecraft == source.Game.Version &&
        (!source.Game.HasLoader ? pack.Loaders.Count == 0 :
            pack.Loaders.Count == 1 && pack.Loaders.GetValueOrDefault(source.Game.LoaderFlags) == source.Game.LoaderVersion);

    internal static bool ContentPath(string relative)
    {
        if (PackEngine.IsPrivate(relative) || PackEngine.IsPersonal(relative) || relative.Contains(':') ||
            PackEngine.RelativePath(relative) != relative || relative.Split('/').Any(p => p.StartsWith('.'))) return false;
        return relative.Split('/')[0] is "mods" or "resourcepacks" or "shaderpacks" or "config" or "defaultconfigs" or "datapacks"
            && relative.Contains('/') && Path.GetFileName(relative).ToLowerInvariant() is not
                ("accounts.json" or "accounts.cfg" or "launcher_accounts.json" or "launcher_profiles.json" or "session.lock");
    }

    private void Compare(DesktopPack package, JObject? baseline, bool verified, IProgress<Transfer> progress, CancellationToken ct)
    {
        var game = source.Game;
        bool Allowed(JToken? path) => path?.Type != JTokenType.String || ContentPath(path.ToString());
        // Both verified releases may ship the same default options.txt. Keep
        // the player's copy (including a deletion) outside the write set.
        const string options = "options.txt";
        static bool SamePath(JToken? field) => field == null || field.Type == JTokenType.Null ||
            field.Type == JTokenType.String && field.ToString() == options;
        bool keepOptions = verified && package.Files.TryGetValue(options, out var incoming) &&
            incoming.Relative == options && incoming.Payload != null &&
            baseline?["files"]?[options] is JObject prior && (string?)prior["hash"] == incoming.Hash &&
            SamePath(prior["local"]?["relative"]) && SamePath(prior["baselineRelative"]);
        var safe = package.Files.Keys.All(path => ContentPath(path) || keepOptions && path == options) &&
            baseline?["files"] is JObject old &&
            old.Properties().All(p => keepOptions && p.Name == options ||
                ContentPath(p.Name) && Allowed(p.Value["local"]?["relative"]) && Allowed(p.Value["baselineRelative"])) &&
            (baseline["retained"] is not JObject retained || retained.Properties().All(p => ContentPath(p.Name)));
        if (!safe || baseline == null || !game.Isolated)
        {
            Status = !game.Isolated ? "实例使用共享目录，仅预览新版清单。" : baseline == null ?
                "缺少完整作者记录，仅比较同路径文件，无法判断删除或改名。" : "清单含受保护的路径，仅比较普通内容文件。";
            foreach (var (path, file) in package.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (!ContentPath(path)) { differences.Add(new(path, "保护", "不写入原实例")); continue; }
                if (!game.Isolated) { differences.Add(new(path, "清单", "未比较共享目录")); continue; }
                var target = Child(game.Data, path);
                if (PackEngine.Matches(target, file.Hash, ct)) continue;
                differences.Add(new(path, File.Exists(target) ? "不同" : "新增", "仅供比较，未确认文件归属"));
            }
            return;
        }
        var plan = engine.Plan(game.Data, baseline, package, ct);
        if (keepOptions)
        {
            foreach (var item in plan.Changes.Where(c => c.Relative == options))
            {
                item.DisplayOnly = true;
                item.AllowAuthor = false;
                item.Choice = PackUpdateChoice.PreservePersonal;
                item.Reason = "保留玩家设置，不会覆盖或恢复已删除的 options.txt。";
            }
        }
        Status = !verified ? "无法核实两版整合包属于同一平台项目，仅提供预览。" :
            !SameRuntime(package) ? "游戏版本或加载器有变化，请安装为新实例。" : "";
        if (Status.Length == 0)
        {
            try
            {
                VerifyReady(plan, ct);
                engine.DownloadChanges(plan, stage.LogicalPath, ct, (files, token) =>
                    Downloads.Batch(files, 3, progress, token).GetAwaiter().GetResult());
                VerifyReady(plan, ct);
                engine.ValidateChoices(plan, ct);
                if (engine.PlannedOperationCount(plan, ct) == 0) Status = "没有需要应用的文件变更。";
                else
                {
                    prepared = plan;
                    Status = "已核对两个平台版本和文件归属。更新前会建立备份，失败时自动尝试回滚。";
                }
            }
            catch (Exception e) when (e is not (OperationCanceledException or PackUpdateInterruptedException)) { Status = "仅限预览。 " + e.Message; }
        }
        foreach (var warning in plan.Warnings.Concat(plan.RuntimeWarnings).Distinct())
            differences.Add(new("兼容性检查", "提示", warning));
        foreach (var change in plan.Changes)
        {
            var action = !change.ApplyAuthor ? "保留" : change.Incoming == null ? "删除" : change.LocalRelative == null ? "新增" : "更新";
            var path = change.LocalRelative != null && change.Relative != change.LocalRelative ?
                change.LocalRelative + " → " + change.Relative : change.Relative;
            differences.Add(new(path ?? "", action, change.Reason ?? ""));
        }
    }

    private void VerifyReady(DesktopPackPlan plan, CancellationToken ct)
    {
        var game = source.Game;
        source.Validate(ct);
        source.CheckForInterruption();
        InstalledGameService.VerifyOrdinaryInstance(game.Folder, ct);
        LaunchPlan.ValidateIsolation(game);
        if (!game.Isolated) throw new IOException("实例环境或隔离设置不一致。");
        var changes = plan.Changes.Concat(plan.PreviewChanges).Where(change => change.ApplyAuthor).ToArray();
        if (changes.Any(change => change.Operation != PackUpdateOperation.AuthorChange || change.Conflict ||
            change.Ownership is not (PackUpdateOwnership.AuthorUnchanged or PackUpdateOwnership.AuthorRenamed) ||
            change.AffectedPaths().Any(path => path != null && !ContentPath(path))))
            throw new IOException("存在个人修改、受保护文件或无法确认归属的变更。");
        ValidatePolicy(plan);
    }

    private static void ValidatePolicy(DesktopPackPlan plan)
    {
        PackGuard.ThrowIfLocked(PackFeature.OnlineUpdate);
        var paths = plan.Changes.Concat(plan.PreviewChanges).SelectMany(c => c.AffectedPaths());
        if (PackGuard.ReadPolicy()?.UpdateRefusal(true, false, false, paths) is { } refusal) throw new IOException(refusal);
    }

    public string Apply(IProgress<Transfer> progress, CancellationToken token, Action validateSelection)
    {
        var plan = prepared ?? throw new IOException("此预览不能用于原地更新。");
        prepared = null;
        stage.Validate();
        validateSelection();
        VerifyReady(plan, token);
        engine.ValidateSnapshot(plan, token);
        // Core appends the new author record after the content operations. Check
        // its original bytes at transaction start and immediately before that swap.
        int manifestIndex = engine.PlannedOperationCount(plan, token);
        return engine.Commit(plan, source.Game.Folder, token,
            beforeApply: index => { if (index == 0 || index == manifestIndex) source.Validate(token); },
            progress: value => progress.Report(new((int)(value * 100), 100, "更新整合包")),
            validatePolicy: () => { validateSelection(); source.Validate(token, false); ValidatePolicy(plan); });
    }

    public Task InstallNew(string name, int workers, IProgress<Transfer> progress, CancellationToken token)
    {
        if (!CanInstall) throw new IOException("此整合包不能安装到新实例。");
        PackGuard.ThrowIfLocked(PackFeature.Import);
        PackGuard.ThrowIfLocked(PackFeature.Create);
        stage.Validate();
        source.Validate(token);
        _ = Downloads.NewTarget(source.Game.Root, name);
        if (!PackEngine.Matches(Archive, digest, token)) throw new IOException("预览后文件已变化。");
        return Modpacks.Install(Archive, source.Game.Root, name, workers, progress, token, online: selectedArchive);
    }

    public void Dispose()
    {
        stage.Validate();
        Directory.Delete(stage.LogicalPath, recursive: true);
    }

    public ValueTask DisposeAsync() => new(Task.Run(Dispose));
}
