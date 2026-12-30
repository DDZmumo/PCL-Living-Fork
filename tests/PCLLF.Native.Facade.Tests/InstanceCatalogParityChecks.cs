// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
extern alias classic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PCLCS;
using PCLCS.Applications;
using ClassicMc = classic::PCL.ModMinecraft;
using ModernMc = PCL.ModMinecraft;

namespace PCLLF.Native.Facade.Tests;

internal static class InstanceCatalogParityChecks {
    private sealed record Entry(string Id, string Name, int Card, int State, string? MinecraftVersion,
        bool Starred, bool Managed, Guid? ManagedId);

    internal static void Run(FixtureEnvironment environment) {
        string fixture = Path.Combine(environment.Data, "m2");
        string root = Path.Combine(fixture, "游戏 目录");
        string versions = Path.Combine(root, "versions");
        Directory.CreateDirectory(Path.Combine(versions, "empty"));

        // Creation order, name order and display order all differ. Two releases share a drop.
        var previous = Create("A 旧补丁", "1.20.1", "2023-06-12", 4);
        var selected = Create("Z 上次选择", "1.20.6", "2024-04-29", 3);
        // Only the parent supplies mainClass. Resolving against a live window's current
        // folder instead of this scan's root will make the non-first selection invalid.
        var selectedFile = Path.Combine(selected.Id, selected.Name + ".json");
        var child = JsonNode.Parse(File.ReadAllText(selectedFile))!.AsObject();
        child.Remove("mainClass");
        child["inheritsFrom"] = previous.Name;
        File.WriteAllText(selectedFile, child.ToJsonString());
        var hidden = Create("隐藏 收藏", "1.16.5", "2021-01-15", 1, starred: true, hidden: true);
        var broken = Create("缺少入口", null, "", 6);
        var latest = Create("B 最新", "1.21.4", "2024-12-03", 3);
        var favorite = Create("置顶 实例", "1.12.2", "2017-09-18", -1, starred: true);
        var installing = Create("正在 安装", "1.19.4", "2023-03-14", 3);
        string marker = Path.Combine(installing.Id, ".pclignore");
        File.WriteAllText(marker, "installation in progress");
        string managedRoot = MmcLifecycleChecks.ImportOwned(fixture, root);
        var inspection = MmcInstanceInspector.Read(managedRoot);
        Native.Check(inspection.IsConsistent, "The offline MMC fixture was not installed consistently.");
        var managed = new Entry(managedRoot, "managed", 3, 1, "1.7.10", false, true, inspection.Definition!.InstanceId);
        Entry[] expected = [favorite, latest, selected, managed, previous, broken, hidden];
        string preferences = Path.Combine(root, "PCL.ini");
        File.WriteAllText(preferences, $"Version:{selected.Name}\r\n");

        // Read the pristine tree first. Both desktop adapters legitimately persist list caches.
        string? executable = Environment.GetEnvironmentVariable("PCLLF_HEADLESS_EXE");
        if (string.IsNullOrWhiteSpace(executable))
            Console.WriteLine("SKIP Headless process comparison (PCLLF_HEADLESS_EXE not set).");
        CheckReadOnly(expected, selected, selected.Name, runProcess: true);
        var session = PCL.LauncherApplicationServices.Session;
        Native.Check(ReferenceEquals(session, classic::PCL.LauncherApplicationServices.Session), "The two adapters need the same launcher session.");
        WithClassicGuards(fixture, () => {
            var initialShell = session.ActiveShell;
            try {
                session.InitializeShell(ShellKind.Modern);
                ScanDesktop<ModernMc.McInstance, ModernMc.McInstance.McInstanceState, ModernMc.McInstanceCardType,
                    ModernMc.McFolder, ModernMc.McLibEntry, PCL.ModNet.NetFile>(typeof(ModernMc), PCL.LauncherApplicationServices.Instances);
                session.InitializeShell(ShellKind.Classic);
                ScanDesktop<ClassicMc.McInstance, ClassicMc.McInstance.McInstanceState, ClassicMc.McInstanceCardType,
                    ClassicMc.McFolder, ClassicMc.McLibEntry, classic::PCL.ModNet.NetFile>(typeof(ClassicMc), classic::PCL.LauncherApplicationServices.Instances);
                Native.Check(ReferenceEquals(Native.Field(typeof(PCL.ModBase), "IniCache").GetValue(null), session.Settings.IniCache) &&
                    ReferenceEquals(Native.Field(typeof(classic::PCL.ModBase), "IniCache").GetValue(null), session.Settings.IniCache) &&
                    ReferenceEquals(PCL.Settings.Entries["LaunchFolders"].ValueCache, classic::PCL.Settings.Entries["LaunchFolders"].ValueCache) &&
                    !ReferenceEquals(PCL.Settings.Entries["LoginType"].ValueCache, classic::PCL.Settings.Entries["LoginType"].ValueCache),
                    "Settings caches either diverged or shared a Main-specific enum.");
            } finally { session.InitializeShell(initialShell); }
        });
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS instance catalog: both Main scanners, publication order, cache hit, saved selection fallback and marker changes.");
        if (!string.IsNullOrWhiteSpace(executable))
            Console.WriteLine("PASS Headless scan --root: UTF-8 JSON, ordered entries including MMC, selection and unchanged game directory.");

        void CheckReadOnly(Entry[] ordered, Entry target, string saved, bool runProcess) {
            var before = CaptureTree(root);
            CheckUnchanged("Control snapshot before scanning", before);
            var catalog = InstanceCatalogService.Scan(root);
            CheckUnchanged("Core", before);
            Native.Check(catalog.Root == root && catalog.SelectedId == target.Id,
                $"Core catalog expected {target.Id} in {root}, got {catalog.SelectedId} in {catalog.Root}.");
            CheckRows("Core", catalog.Instances.Select(item => new Entry(item.Id, item.Name, item.Card, item.State,
                item.MinecraftVersion, item.Starred, item.Managed, item.ManagedId)).ToArray(), ordered, saved);
            if (!runProcess || string.IsNullOrWhiteSpace(executable)) return;
            JsonNode? output;
            try { output = RunHeadless(executable, fixture, root); }
            finally { CheckUnchanged("Headless", before); }
            var contract = new { root, selectedId = target.Id, instances = ordered };
            Native.Check(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(contract, JsonSerializerOptions.Web), output),
                $"Headless JSON differs from the Core catalog or saved selection for {target.Name}.");
        }

        void CheckUnchanged(string host, (string Path, DateTime Modified, string? Hash)[] before) {
            var after = CaptureTree(root);
            if (before.SequenceEqual(after)) return;
            string Show((string Path, DateTime Modified, string? Hash) row) =>
                $"{Path.GetRelativePath(root, row.Path)} {row.Modified.Ticks} {row.Hash?[..8]}";
            throw new InvalidOperationException($"{host} changed the game directory: before [{string.Join(", ", before.Except(after).Take(8).Select(Show))}] after [{string.Join(", ", after.Except(before).Take(8).Select(Show))}].");
        }

        Entry Create(string name, string? version, string date, int card, bool starred = false, bool hidden = false) {
            string directory = Path.Combine(versions, name);
            Directory.CreateDirectory(Path.Combine(directory, "PCL"));
            File.WriteAllText(Path.Combine(directory, name + ".json"), version is null ? "{}" :
                $$"""{"id":"{{name}}","clientVersion":"{{version}}","mainClass":"net.minecraft.client.main.Main","type":"release","releaseTime":"{{date}}T12:00:00Z","libraries":[]}""");
            File.WriteAllText(Path.Combine(directory, "PCL", "Setup.ini"),
                $"CustomInfo:fixture\r\nIsStar:{starred}\r\nDisplayType:{(hidden ? 1 : 0)}\r\n");
            return new(directory, name, card, version is null ? 0 : 1, version, starred, false, null);
        }

        void CheckRows(string source, Entry[] rows, Entry[] ordered, string saved) {
            Native.Check(rows.Length == ordered.Length, $"{source} returned {rows.Length} entries, expected {ordered.Length}.");
            for (int i = 0; i < rows.Length; i++)
                Native.Check(rows[i] == ordered[i], $"{source} row {i}: expected {ordered[i]}, got {rows[i]}.");
            Native.Check(LegacyBaseOperations.ReadIniFromDisk(preferences, "Version") == saved,
                $"{source} did not retain the expected saved selection {saved}.");
            Native.Check(File.Exists(marker) && File.ReadAllText(marker) == "installation in progress",
                $"{source} removed or changed the installation marker.");
        }

        void ScanDesktop<TInstance, TState, TCard, TFolder, TLibrary, TNetFile>(Type module,
            IInstanceSelectionApplicationService<TInstance> application)
            where TInstance : LegacyMcInstance<TInstance, TState, TCard>
            where TState : struct, Enum where TCard : struct, Enum where TNetFile : class {
            string shell = module.Assembly.GetName().Name!;
            string folder = root + Path.DirectorySeparatorChar;
            var service = Native.Field(module, "Service").GetValue(null)!;
            var host = (LegacyMinecraftHost<TInstance, TFolder, TLibrary, TNetFile, TCard>)service.GetType()
                .GetFields(Native.Flags).Single(field => field.FieldType == typeof(LegacyMinecraftHost<TInstance, TFolder, TLibrary, TNetFile, TCard>))
                .GetValue(service)!;
            var runtime = (host.Selection ?? throw new InvalidOperationException("Missing shared catalog owner.")).Runtime;
            var savedRuntime = (runtime.FolderCache, runtime.Instance, Cards: host.Instances(), First: host.FirstLoad(),
                Force: host.ForceRefresh());
            var publish = host.StoreInstances;
            var select = host.StoreSelectedInstance;
            var refresh = host.RefreshRecentWorlds;
            var clear = host.ClearDownloadFolderCache;
            var animation = host.AnimationControlEnabled;
            var read = host.Instance.ReadIni;
            var write = host.Instance.WriteIni;
            var order = new List<string>();
            int reads = 0, rebuilds = 0;
            try {
                host.StoreFolderCache(folder);
                host.StoreFirstLoad(true);
                host.StoreForceRefresh(true);
                // Keep the real selection setter and services. Only suppress window callbacks
                // and the account-switch check, as in the application-services fixture.
                host.AnimationControlEnabled = () => 1;
                host.RefreshRecentWorlds = () => order.Add("recent");
                host.ClearDownloadFolderCache = () => order.Add("downloads");
                host.StoreInstances = cards => { publish(cards); order.Add("cards"); };
                host.StoreSelectedInstance = item => {
                    select(item);
                    var snapshot = application.ReadSnapshot();
                    order.Add(ReferenceEquals(item, snapshot.Instance) && host.Instances().Values
                        .SelectMany(group => group).Any(row => ReferenceEquals(item, row)) ? "selected" : "unpublished");
                };
                host.Instance.ReadIni = (file, key, fallback) => {
                    if (file == preferences && key == "CardCount") reads++;
                    return read(file, key, fallback);
                };
                host.Instance.WriteIni = (file, key, value) => {
                    write(file, key, value);
                    if (file == preferences && key == "CardCount") rebuilds++;
                    if (file == preferences && key == "Version") order.Add("saved");
                };
                var beforeCancel = CaptureTree(root);
                Scan(canceled: true);
                Native.Check(beforeCancel.SequenceEqual(CaptureTree(root)) && order.Count == 0 && host.FirstLoad(),
                    $"{shell} wrote or published a canceled catalog.");
                Pass("first load", expected, selected, cached: false);
                Pass("cache hit", expected, selected, cached: true);

                write(preferences, "Version", broken.Name);
                CheckReadOnly(expected, favorite, broken.Name, module == typeof(ModernMc));
                Pass("invalid saved item", expected, favorite, cached: true);
                // Change only an existing version's marker. A folder-name-only cache
                // would continue to offer the pending install or fail to restore it.
                string pending = Path.Combine(favorite.Id, ".pclignore");
                File.WriteAllText(pending, "updating");
                Entry[] visible = expected[1..];
                CheckReadOnly(visible, latest, favorite.Name, module == typeof(ModernMc));
                Pass("marker added", visible, latest, cached: false);
                Native.Check(File.Exists(pending) && File.ReadAllText(pending) == "updating", $"{shell} cleared the update marker.");
                File.Delete(pending);
                CheckReadOnly(expected, latest, latest.Name, module == typeof(ModernMc));
                Pass("marker removed", expected, latest, cached: false);
                Pass("restored cache", expected, latest, cached: true);

                // An installation can begin after the cache lookup stamp was taken.
                // Publish its filtered cards under the stamp seen by the cold reader.
                var force = host.ForceRefresh;
                try {
                    host.ForceRefresh = () => {
                        host.ForceRefresh = force;
                        File.WriteAllText(pending, "began during scan");
                        return true;
                    };
                    Pass("installation started during scan", visible, latest, cached: false);
                } finally {
                    host.ForceRefresh = force;
                    File.Delete(pending);
                }
                Pass("installation published after scan", expected, latest, cached: false);
                Pass("post-install cache", expected, latest, cached: true);

                // The old folder contains an equally valid instance with the same display name.
                string stale = Directory.CreateDirectory(Path.Combine(fixture, shell + "-old", "versions", latest.Name)).FullName;
                File.Copy(Path.Combine(latest.Id, latest.Name + ".json"), Path.Combine(stale, latest.Name + ".json"));
                if (module == typeof(ModernMc))
                    CheckLaunchRoot(PCL.LauncherApplicationServices.Launch, PCL.LauncherApplicationServices.LaunchOwner, new PCL.ModLaunch.McLaunchOptions { Instance = new(stale) },
                        new PCL.ModLaunch.McLaunchOptions { Instance = new(managedRoot) });
                else
                    CheckLaunchRoot(classic::PCL.LauncherApplicationServices.Launch, classic::PCL.LauncherApplicationServices.LaunchOwner, new classic::PCL.ModLaunch.McLaunchOptions { Instance = new(stale) },
                        new classic::PCL.ModLaunch.McLaunchOptions { Instance = new(managedRoot) });

                void CheckLaunchRoot<TOptions>(ILaunchApplicationService<TOptions> launches, object owner, TOptions oldRoot, TOptions sameRoot)
                    where TOptions : class {
                    var commands = (LaunchApplicationCommands<TOptions, TInstance>)Native.Get(owner, "commands")!;
                    var saved = (commands.CanStart, commands.ReportBusy, commands.Start);
                    var selection = session.Selection.ReadSnapshot();
                    var tree = CaptureTree(stale);
                    var starts = new List<string>();
                    try {
                        // Exercise real resolution/lease ownership, without any account or game activity.
                        commands.CanStart = () => true;
                        commands.ReportBusy = () => { };
                        commands.Start = _ => { starts.Add(Native.Full(session.Launching!.Target.Version)); return false; };
                        Native.Check(!launches.Start(oldRoot) && starts.Count == 0 && session.Launching == null &&
                            !session.Instances.IsLocked(stale) && ReferenceEquals(selection, session.Selection.ReadSnapshot()) &&
                            tree.SequenceEqual(CaptureTree(stale)), $"{shell} admitted or modified an old catalog target.");
                        Native.Check(!launches.Start(sameRoot) && starts.SequenceEqual([managedRoot]) && session.Launching == null &&
                            !session.Instances.IsLocked(managedRoot), $"{shell} lost or retained a valid MMC target.");
                    } finally { (commands.CanStart, commands.ReportBusy, commands.Start) = saved; }
                }

                write(preferences, "Version", selected.Name);
                var cards = (Dictionary<TCard, List<TInstance>>)Native.Call(module, "InitMcInstanceListWithoutCache", null, folder)!;
                CheckRows(shell + " uncached", Rows(cards), expected, selected.Name);
            } finally {
                host.Instance.ReadIni = read;
                host.Instance.WriteIni = write;
                host.StoreSelectedInstance = select;
                host.StoreInstances = publish;
                host.AnimationControlEnabled = animation;
                host.RefreshRecentWorlds = refresh;
                host.ClearDownloadFolderCache = clear;
                runtime.FolderCache = savedRuntime.FolderCache;
                publish(savedRuntime.Cards);
                runtime.Instance = savedRuntime.Instance;
                host.StoreFirstLoad(savedRuntime.First);
                host.StoreForceRefresh(savedRuntime.Force);
            }

            void Scan(bool canceled) =>
                Native.Call(service.GetType(), "InitMcInstanceList", service, folder, (Func<bool>)(() => canceled));

            void Pass(string phase, Entry[] ordered, Entry target, bool cached) {
                string source = $"{shell} {phase}";
                order.Clear();
                reads = rebuilds = 0;
                Scan(canceled: false);
                Native.Check(order.SequenceEqual(["cards", "selected", "saved", "recent", "downloads"]),
                    $"{source} publication order: {string.Join(", ", order)}.");
                Native.Check(!host.FirstLoad() && !host.ForceRefresh() &&
                    (cached ? reads == 1 && rebuilds == 0 : rebuilds == 1),
                    $"{source} read CardCount {reads} times and rebuilt the list {rebuilds} times.");
                var cards = host.Instances();
                CheckRows(source, Rows(cards), ordered, target.Name);
                var snapshot = application.ReadSnapshot();
                var published = cards.Values.SelectMany(group => group).Single(item => Native.Full(item.PathVersion) == target.Id);
                Native.Check(Native.Full(snapshot.Folder) == root && ReferenceEquals(snapshot.Instance, published) &&
                    ReferenceEquals(host.SelectedInstance(), published), $"{source} published a different selection from the application.");
                var before = session.Selection.ReadSnapshot();
                if (module == typeof(ModernMc)) {
                    var rows = ClassicMc.McInstanceList.Values.SelectMany(group => group).ToArray();
                    Native.Check(rows.Select(row => Native.Full(row.PathVersion)).SequenceEqual(ordered.Select(item => item.Id)) &&
                        ReferenceEquals(rows.Single(row => Native.Full(row.PathVersion) == target.Id), ClassicMc.McInstanceSelected) &&
                        Native.Full(ClassicMc.McFolderSelected) == root, $"{source}: classic projection diverged.");
                } else {
                    var rows = ModernMc.McInstanceList.Values.SelectMany(group => group).ToArray();
                    Native.Check(rows.Select(row => Native.Full(row.PathVersion)).SequenceEqual(ordered.Select(item => item.Id)) &&
                        ReferenceEquals(rows.Single(row => Native.Full(row.PathVersion) == target.Id), ModernMc.McInstanceSelected) &&
                        Native.Full(ModernMc.McFolderSelected) == root, $"{source}: modern projection diverged.");
                }
                Native.Check(ReferenceEquals(before, session.Selection.ReadSnapshot()) &&
                    !ModernMc.McInstanceListForceRefresh && !ClassicMc.McInstanceListForceRefresh &&
                    order.SequenceEqual(["cards", "selected", "saved", "recent", "downloads"]),
                    $"{source}: projecting the other Main replayed the selection.");
            }

            static Entry[] Rows(Dictionary<TCard, List<TInstance>> cards) =>
                cards.SelectMany(card => card.Value.Select(instance => {
                    int state = Convert.ToInt32(instance.State);
                    return new Entry(Native.Full(instance.PathVersion), instance.Name, Convert.ToInt32(card.Key), state,
                        state == 0 ? null : instance.Version.VanillaName, instance.IsStar, instance.UsesMmcBackend,
                        instance.UsesMmcBackend ? instance.Config.ContextStamp.InstanceId : null);
                })).ToArray();
        }
    }

    internal static void WithClassicGuards(string fixture, Action scan) {
        // Classic has its own static ModBase identity and Settings backend. Reuse the fixture's
        // guarded platform delegates before the first scan, leaving the actual INI and models intact.
        var restore = new Stack<Action>();
        try {
            Guard(typeof(classic::PCL.ModSecret), "IdentityService", "ReadHardware", "ReadSeed", "WriteSeed", "AvailablePhysicalMemory");
            Guard(typeof(classic::PCL.Settings), "Backend", "ReadRegistry", "WriteRegistry", "HasRegistry", "OpenRegistry", "IdentifyCandidates");
            Seed("SystemSystemCache", Path.Combine(fixture, "classic-cache") + Path.DirectorySeparatorChar);
            Seed("SystemDebugDelay", false);
            Seed("LivingModpackMode", false);
            scan();
        } finally {
            while (restore.TryPop(out var undo)) undo();
        }

        void Seed(string key, object value) {
            var cache = classic::PCL.Settings.Entries[key].ValueCache;
            bool saved = cache.TryGetValue("", out var old);
            restore.Push(() => { if (saved) cache[""] = old!; else cache.TryRemove("", out _); });
            cache[""] = value;
        }

        void Guard(Type type, string field, params string[] names) {
            object Host(Type owner) => Native.Get(Native.Field(owner, field).GetValue(null)!, "host")!;
            object guarded = Host(Native.Type(type.FullName!)), target = Host(type);
            foreach (string name in names) {
                var old = Native.Get(target, name);
                restore.Push(() => Native.Set(target, name, old));
                Native.Set(target, name, Native.Get(guarded, name));
            }
        }
    }

    private static (string Path, DateTime Modified, string? Hash)[] CaptureTree(string root) =>
        new DirectoryInfo(root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Prepend(new DirectoryInfo(root))
            .OrderBy(item => item.FullName, StringComparer.Ordinal)
            .Select(item => {
                // Directory enumeration can cache the parent's pre-cleanup timestamp on NTFS.
                // Read each entry directly for both sides of the comparison.
                item.Refresh();
                return (item.FullName, item.LastWriteTimeUtc,
                    item is FileInfo ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(item.FullName))) : null);
            }).ToArray();

    private static JsonNode? RunHeadless(string executable, string fixture, string root) {
        Native.Check(Path.IsPathFullyQualified(executable) && File.Exists(executable),
            "PCLLF_HEADLESS_EXE must be the absolute path to the built Headless apphost.");
        var start = new ProcessStartInfo(executable) {
            WorkingDirectory = fixture, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "scan", "--root", root }
        };
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Headless did not start.");
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(15_000)) {
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
            throw new TimeoutException("Headless catalog scan timed out.");
        }
        string error = stderr.GetAwaiter().GetResult();
        Native.Check(child.ExitCode == 0, $"Headless exited with {child.ExitCode}: {error}");
        return JsonNode.Parse(stdout.GetAwaiter().GetResult());
    }
}
