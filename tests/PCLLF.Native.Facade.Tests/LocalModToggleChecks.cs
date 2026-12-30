// SPDX-License-Identifier: MPL-2.0
extern alias classicPresentation;
extern alias classicWpf;
using System.Collections.Concurrent;
using System.Windows.Controls;
using System.Windows.Threading;
using PCLCS;
using Classic = classicPresentation::PCLLF.Presentation.Mods;
using Modern = PCLLF.Presentation.Mods;
using ClassicImpact = classicWpf::PCLCS.ModDependencyImpactItemData;
using Entry = PCLCS.LocalResourceFileData<PCLCS.ResourceProjectModelData, PCLCS.ResourceVersionModelData>;

namespace PCLLF.Native.Facade.Tests;

internal static class LocalModToggleChecks {
    internal static void Run(string root) {
        CheckPage(Path.Combine(root, "modern-toggle"), false);
        CheckPage(Path.Combine(root, "classic-toggle"), true);
    }

    // Exercise both production controllers, including the classic panel and modern paged rows.
    private static void CheckPage(string root, bool classic) {
        string folder = Path.Combine(root, "mods");
        Directory.CreateDirectory(folder);
        var entries = new List<Entry>();
        Entry NewMod(string path) => new(new FileInfo(path), new() {
            HideUpdates = () => false, DisableInstanceUpdates = () => false
        });
        Entry Add(string name, string text = "first") {
            var entry = NewMod(Path.Combine(folder, name));
            File.WriteAllText(entry.StorageKey, text);
            entries.Add(entry);
            return entry;
        }
        var first = Add("ToggleOne.jar");
        first.DeclaredModIds = ["test-id"];
        first.Display = "Local alias";
        first.Description = "Local description";
        first.Version = "1.2.3";
        first.UpdateFile = new ResourceVersionData<ResourceReleaseTypes>(new()) { Version = "1.2.4" };
        string discoveryHash = new('a', 40);
        Native.Set(first, "lookupHash", discoveryHash);
        var held = Add("ToggleTwo.jar");
        var conflict = Add("ToggleThree.jar");
        var other = Add("ToggleThree.jar.disabled", "other");
        var duplicate = Add("ToggleFour.jar");
        var survivor = Add("ToggleFour.jar.old");
        var interior = Add("ToggleFive.old.jar.DISABLED");
        var items = new ConcurrentDictionary<string, CheckBox>();
        var selected = new List<string>();
        var loads = new List<int>();
        object instance = new();
        int confirms = 0, refreshes = 0, messages = 0, warnings = 0, writes = 0, busy = 0, impacts = 0;
        bool accept = false, switchInstance = false, writing = false, requestImpact = false;
        Action? beforeWrite = null, beforeWork = null, beforeProjection = null;
        string gameFolder = root;
        var dispatcher = Dispatcher.CurrentDispatcher;
        var workers = new List<Task>();
        string search = "";
        object host, view, controller;
        Action load, searchRun, release, delete;
        Action<int> filter;
        Action<bool> batch;
        Action<CheckBox> toggle;
        Func<CheckBox[]> rows;
        if (classic) {
            var panel = new StackPanel();
            var filters = Enumerable.Range(0, 6).Select(i => new classicWpf::PCLCS.ResourcePageFilter(
                new RadioButton(), i, () => false, _ => { }, _ => { })).ToArray();
            var ui = new Classic.LegacyModPageView {
                List = () => panel, ListBack = () => panel, Filters = () => filters,
                SelectionBar = (int count, ref int previous, bool animate) => refreshes++
            };
            var ports = new Classic.LegacyModPageHost<Entry, ResourceProjectModelData, ResourceVersionModelData,
                CheckBox, object, object, Button, ClassicImpact> {
                InspectImpacts = (_, _) => requestImpact ? [new() { Name = "Dependency", Reasons = ["missing"] }] : [],
                ImpactConfirm = (_, _, _) => { dispatcher.VerifyAccess(); impacts++; return 0; }
            };
            var page = new Classic.LegacyModPage<Entry, ResourceProjectModelData, ResourceVersionModelData,
                CheckBox, object, object, Button, ClassicImpact>(ui, ports);
            view = ui; host = ports; rows = () => panel.Children.Cast<CheckBox>().ToArray();
            controller = page; release = page.ReleaseRows;
            load = page.LoadUI; searchRun = page.SearchRun; filter = page.FilterChanged;
            batch = page.SelectED; toggle = page.ToggleItem; delete = page.DeleteSelected;
        } else {
            var list = new ItemsControl();
            var filters = Enumerable.Range(0, 6).Select(i => new ResourcePageFilter(
                new RadioButton(), i, () => false, _ => { }, _ => { })).ToArray();
            var ui = new Modern.LegacyModPageView {
                List = () => list, Filters = () => filters,
                SelectionBar = (int count, ref int previous, bool animate) => refreshes++
            };
            var ports = new Modern.LegacyModPageHost<Entry, ResourceProjectModelData, ResourceVersionModelData,
                CheckBox, object, object, Button, ModDependencyImpactItemData> {
                InspectImpacts = (_, _) => requestImpact ? [new() { Name = "Dependency", Reasons = ["missing"] }] : [],
                ImpactConfirm = (_, _, _) => { dispatcher.VerifyAccess(); impacts++; return 0; }
            };
            var page = new Modern.LegacyModPage<Entry, ResourceProjectModelData, ResourceVersionModelData,
                CheckBox, object, object, Button, ModDependencyImpactItemData>(ui, ports);
            view = ui; host = ports; rows = () => list.Items.Cast<CheckBox>().ToArray();
            controller = page; release = page.ReleaseRows;
            load = page.LoadUI; searchRun = page.SearchRun; filter = page.FilterChanged;
            batch = page.SelectED; toggle = page.ToggleItem; delete = page.DeleteSelected;
        }
        void Check(bool ok, string message) => Native.Check(ok, $"{Path.GetFileName(root)}: {message}");
        var back = new Border();
        foreach (var field in new[] { "Root", "Back", "Empty" })
            Native.Set(view, field, (Func<System.Windows.FrameworkElement>)(() => back));
        foreach (var field in new[] { "EnableDisable", "EnableEnable", "EnableUpdate" })
            Native.Set(view, field, (Action<bool>)(_ => { }));
        Native.Set(view, "SetSelectionText", (Action<string>)(_ => { }));
        Native.Set(view, "Search", (Func<string>)(() => search));
        Native.Set(view, "SetSearch", (Action<string>)(text => search = text));
        Native.Set(host, "Items", (Func<ConcurrentDictionary<string, CheckBox>>)(() => items));
        Native.Set(host, "Selected", (Func<List<string>>)(() => selected));
        Native.Set(host, "SetSelected", (Action<List<string>>)(value => selected = value));
        Native.Set(host, "Output", (Func<List<Entry>>)(() => entries));
        Native.Set(host, "Instance", (Func<object>)(() => instance));
        Native.Set(host, "IsCurrentPage", (Func<bool>)(() => { dispatcher.VerifyAccess(); return true; }));
        Native.Set(host, "ShiftDown", (Func<bool>)(() => { dispatcher.VerifyAccess(); return true; }));
        Native.Set(host, "GameFolder", (Func<object, string>)(_ => gameFolder));
        Native.Set(host, "AnyLocked", (Func<bool>)(() => writing));
        Native.Set(host, "Locked", (Func<object, bool>)(_ => writing));
        Native.Set(host, "WithModWriteLock", (Action<object, Action>)((owner, commit) => {
            Check(!dispatcher.CheckAccess(), "File work ran on the WPF dispatcher.");
            writes++;
            writing = true;
            try { beforeWrite?.Invoke(); commit(); } finally { writing = false; }
        }));
        Native.Set(host, "ConfirmMode", (Func<string, bool>)(_ => {
            confirms++;
            if (switchInstance) instance = new();
            return accept;
        }));
        Native.Set(host, "NewMod", (Func<string, Entry>)NewMod);
        Native.Set(host, "NewItem", (Func<Entry, bool, CheckBox>)((mod, value) => new() { Tag = mod, IsChecked = value }));
        Native.Set(host, "BindUpdate", (Action<Entry, CheckBox>)((mod, row) => row.Tag = mod));
        Native.Set(host, "BindRowEvents", (Action<CheckBox>)(_ => { }));
        Native.Set(host, "RefreshLoaderWarning", (Action<CheckBox, object>)((_, _) => { }));
        Native.Set(host, "Entry", (Func<CheckBox, Entry>)(row => (Entry)row.Tag));
        Native.Set(host, "SetChecked", (Action<CheckBox, bool>)((row, value) => row.IsChecked = value));
        Native.Set(host, "AnimationControl", (Func<int>)(() => 0));
        Native.Set(host, "ChangeAnimationControl", (Action<int>)(_ => { }));
        Native.Set(host, "Background", (Action<Action, string, ThreadPriority>)((work, _, _) =>
            workers.Add(Task.Run(() => { beforeWork?.Invoke(); work(); }))));
        Native.Set(host, "DispatchWait", (Action<Action>)(work => {
            Check(!writing, "Waited for WPF while holding a file lock.");
            dispatcher.Invoke(work);
        }));
        Native.Set(host, "Dispatch", (Action<Action>)(work => {
            Check(!writing, "Projected before releasing the instance lock.");
            beforeProjection?.Invoke();
            dispatcher.BeginInvoke(work);
        }));
        Native.Set(host, "Hint", (Action<string, int, bool>)((text, type, _) => {
            dispatcher.VerifyAccess();
            if (type == 1) warnings++;
            if (text == "正在修改 Mod 文件，请稍候。") busy++;
        }));
        Native.Set(host, "Message", (Func<string, string, string, string, bool, int>)((_, _, _, _, _) => {
            Check(!writing, "Opened a conflict dialog while holding the instance lock.");
            return ++messages;
        }));
        Native.Set(host, "LoaderRun", (Func<int, bool>)(mode => { loads.Add(mode); return true; }));
        void Wait() {
            VisualAssetChecks.Pump(() => Native.Get(controller, "pendingFileAction") is null || workers.Any(task => task.IsFaulted),
                "A background toggle never released the page.");
            foreach (var worker in workers) worker.GetAwaiter().GetResult();
            workers.Clear();
        }
        var requestBatch = batch;
        var requestToggle = toggle;
        batch = enable => { requestBatch(enable); Wait(); };
        toggle = item => { requestToggle(item); Wait(); };

        load();
        search = "Toggle"; searchRun(); filter(1);
        selected = [first.StorageKey, held.StorageKey, conflict.StorageKey, duplicate.StorageKey];
        refreshes = 0;
        batch(false);
        Check(confirms == 1 && writes == 0 && refreshes == 0 && selected.Count == 4, "Cancel changed the selection.");
        accept = switchInstance = true;
        batch(false);
        Check(confirms == 2 && writes == 0 && File.Exists(first.StorageKey), "A stale confirmation changed the previous instance.");
        switchInstance = false;
        ResourceUpdateLocks.SetLocked([first.StorageKey], true);
        var originalRow = items[held.StorageKey];
        using (File.Open(held.StorageKey, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) batch(false);
        Check(confirms == 3 && writes == 1 && messages == 1 && warnings == 1 && refreshes == 1 &&
            loads.SequenceEqual([2]), "A mixed batch must confirm and refresh once, with one conflict and one failure.");
        Check(rows().Length == 2 && rows().Contains(originalRow) && originalRow.IsChecked == true &&
            selected.SequenceEqual([held.StorageKey, conflict.StorageKey]) && search == "Toggle",
            "A failed or conflicting row was moved or dropped from the enabled search.");
        Check(File.Exists(held.StorageKey) && !File.Exists(held.StorageKey + ".disabled") &&
            File.ReadAllText(conflict.StorageKey) == "first" && File.ReadAllText(other.StorageKey) == "other",
            "The failed move or conflict overwrote a file.");
        string disabled = first.StorageKey + ".disabled";
        var renamed = entries.Single(mod => mod.StorageKey == disabled);
        Check(entries.Count == 6 && !File.Exists(duplicate.StorageKey) &&
            ReferenceEquals(entries.Single(mod => mod.StorageKey == survivor.StorageKey), survivor) &&
            renamed.DeclaredModIds.SequenceEqual(["test-id"]) && renamed.Display == first.Display &&
            renamed.Description == first.Description && renamed.Version == first.Version &&
            renamed.UpdateSourceSha1(first.UpdateFile) == discoveryHash &&
            ResourceUpdateLocks.IsLocked(disabled), "An identical target, declaration or update preference was lost.");
        File.WriteAllText(other.StorageKey, "first");
        // A read-shared copy can be compared successfully while the OS still forbids deleting it.
        using (File.Open(conflict.StorageKey, FileMode.Open, FileAccess.Read, FileShare.Read))
            toggle(items[conflict.StorageKey]);
        Check(File.Exists(conflict.StorageKey) && File.Exists(other.StorageKey) && selected.Count == 2 &&
            refreshes == 1 && warnings == 2, "A refused duplicate deletion lost one of the files or changed the UI.");
        batch(false);
        Check(rows().Length == 0 && selected.Count == 0 && refreshes == 2 && loads.SequenceEqual([2, 2]),
            "The enabled filter retained hidden rows after the last two successes.");
        filter(0);
        selected = [interior.StorageKey];
        using (ResourceUpdateLocks.BeginReplace([interior.StorageKey])) toggle(items[interior.StorageKey]);
        Check(File.Exists(interior.StorageKey) && refreshes == 3 && warnings == 3 && !writing,
            "A toggle crossed an active update lease or leaked the instance lock.");
        var provider = PackGuard.ReadPolicy;
        try {
            beforeWrite = () => PackGuard.ReadPolicy = () => new ModpackPolicy { [PackFeature.Mods] = PackAccess.ReadOnly };
            toggle(items[interior.StorageKey]);
        } finally {
            PackGuard.ReadPolicy = provider;
            beforeWrite = null;
        }
        Check(File.Exists(interior.StorageKey) && refreshes == 3 && warnings == 4 && !writing,
            "A pack that returned to read-only mode was still modified.");
        toggle(items[interior.StorageKey]);
        string enabled = Path.Combine(folder, "ToggleFive.old.jar");
        Check(confirms == 8 && selected.SequenceEqual([enabled]) && File.Exists(enabled) &&
            items[enabled].IsChecked == true && rows().Length == 5, "A single toggle lost its selected row or interior suffix.");
        File.Delete(disabled);
        selected = [disabled, held.StorageKey + ".disabled"];
        batch(true);
        Check(File.Exists(held.StorageKey) && search == "Toggle" && refreshes == 5 && loads.SequenceEqual([2, 2, 2, 1]),
            "A stale file aborted later moves, reset the search or requested multiple rescans.");
        entries.Clear();
        for (int i = 0; i < 90; i++) Add($"Bulk{i:D3}.jar");
        load(); filter(1);
        selected = entries.Select(mod => mod.StorageKey).ToList();
        refreshes = 0;
        loads.Clear();
        batch(false);
        Check(entries.All(mod => !mod.IsEnabled && File.Exists(mod.StorageKey)) && rows().Length == 0 &&
            refreshes == 1 && loads.SequenceEqual([2]) && selected.Count == 0,
            "The batch stopped at the first page or rebuilt the list more than once.");
        filter(2);
        Check(rows().Length == (classic ? 90 : 30), "The classic list or modern page lost its own row strategy.");
        filter(0);
        search = ".disabled";
        searchRun();
        CheckBox match = rows().First();
        selected = [((Entry)match.Tag).StorageKey];
        toggle(match);
        Check(rows().All(row => !((Entry)row.Tag).IsEnabled) && rows().Length == (classic ? 89 : 30) &&
            selected.Count == 0 && search == ".disabled", "A filename search retained the renamed file or its selection.");

        filter(0);
        search = ""; searchRun();
        var active = entries.Single(entry => entry.IsEnabled);
        selected = [active.StorageKey];
        int baseline = writes;
        requestImpact = true;
        batch(false);
        requestImpact = false;
        Check(impacts == 1 && writes == baseline && selected.Count == 1 && File.Exists(active.StorageKey),
            "Declining the dependency warning did not cancel the pending batch.");
        void WhileQueued(Action action) {
            using var resume = new ManualResetEventSlim();
            beforeWork = () => {
                if (!resume.Wait(6000)) throw new TimeoutException("Test worker was not released.");
            };
            try {
                requestBatch(false);
                Check(workers.Count == 1 && File.Exists(active.StorageKey), "The command did not return before file work.");
                action();
            } finally {
                resume.Set();
                Wait();
                beforeWork = null;
            }
        }
        WhileQueued(() => {
            requestBatch(false);
            Check(busy == 1 && workers.Count == 1, "A repeated click queued a second operation or gave no feedback.");
            release();
        });
        Check(writes == baseline && items.Count == 0 && rows().Length == 0 && File.Exists(active.StorageKey),
            "A released page was rebuilt by a queued toggle.");
        load();
        selected = [active.StorageKey];
        WhileQueued(() => {
            try {
                PackGuard.ReadPolicy = () => new ModpackPolicy { [PackFeature.Mods] = PackAccess.ReadOnly };
                PackGuard.CancelRestrictedWriters();
            } finally { PackGuard.ReadPolicy = provider; }
        });
        Check(writes == baseline && File.Exists(active.StorageKey), "A queued writer survived a pack-policy cancellation.");
        beforeProjection = () => dispatcher.Invoke(release);
        batch(false);
        beforeProjection = null;
        Check(File.Exists(active.StorageKey + ".disabled") && rows().Length == 0 && items.IsEmpty,
            "A completed background move resurrected a page released before its dispatcher callback.");

        void Redirect(string name, string? version, bool afterCheck) {
            gameFolder = Path.Combine(root, name);
            string directory = Path.Combine(gameFolder, "mods", version ?? "");
            string outside = Path.Combine(gameFolder, "outside");
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(outside);
            entries.Clear();
            var entry = Add(Path.Combine(directory, "redirect.jar.disabled"));
            string redirected = Path.Combine(outside, entry.File.Name);
            File.WriteAllText(redirected, "outside");
            load();
            string original = Path.TrimEndingDirectorySeparator(directory) + "-original";
            void Switch() {
                Directory.Move(directory, original);
                Native.Call(typeof(ToolboxCleanupChecks), "CreateJunction", null, directory, outside);
            }
            try {
                if (afterCheck) beforeWrite = Switch;
                else Switch();
                toggle(items[entry.StorageKey]);
                Check((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 &&
                    File.ReadAllText(redirected) == "outside" && !File.Exists(Path.Combine(outside, "redirect.jar")) &&
                    File.Exists(Path.Combine(original, entry.File.Name)) && ReferenceEquals(entries.Single(), entry),
                    "A stale row escaped the game's physical mods directory.");
            } finally {
                beforeWrite = null;
                if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(directory);
            }
        }
        Redirect("linked-mods", null, false);
        Redirect("linked-legacy", "1.12.2", true);

        gameFolder = Path.Combine(root, "changed");
        string mods = Directory.CreateDirectory(Path.Combine(gameFolder, "mods")).FullName;
        entries.Clear();
        var stale = Add(Path.Combine(mods, "changed.jar.disabled"));
        string destination = Path.Combine(mods, "changed.jar");
        load();
        loads.Clear();
        beforeWrite = () => File.WriteAllText(stale.StorageKey, "replaced after validation");
        toggle(items[stale.StorageKey]);
        Check(File.ReadAllText(stale.StorageKey) == "replaced after validation" && !File.Exists(destination) &&
            loads.SequenceEqual([1]) && ReferenceEquals(stale, entries.Single()), "A changed source was activated.");
        beforeWrite = () => File.WriteAllText(destination, "created after validation");
        toggle(items[stale.StorageKey]);
        beforeWrite = null;
        Check(File.ReadAllText(destination) == "created after validation" && File.Exists(stale.StorageKey) &&
            loads.SequenceEqual([1, 1]) && ReferenceEquals(stale, entries.Single()), "A late destination was overwritten.");

        string externalFile = Path.Combine(gameFolder, "external.jar");
        string leaf = Path.Combine(mods, "linked.jar.disabled");
        File.WriteAllText(externalFile, "external");
        try {
            File.CreateSymbolicLink(leaf, externalFile);
            entries.Clear();
            entries.Add(NewMod(leaf));
            load();
            toggle(items[leaf]);
            Check((File.GetAttributes(leaf) & FileAttributes.ReparsePoint) != 0 &&
                File.ReadAllText(externalFile) == "external" && !File.Exists(Path.Combine(mods, "linked.jar")),
                "A file symbolic link was treated as a regular archive.");
        } catch (IOException error) when ((error.HResult & 0xffff) == 1314) {
            Console.WriteLine("SKIP file symbolic link creation requires Windows developer mode or the symlink privilege.");
        } finally {
            if (File.Exists(leaf) && (File.GetAttributes(leaf) & FileAttributes.ReparsePoint) != 0) File.Delete(leaf);
        }
        // Use only this fixture's files. Changing either the override file or a matching
        // old Forge peer during confirmation invalidates the exact pending removal.
        gameFolder = Path.Combine(root, "removal");
        mods = Directory.CreateDirectory(Path.Combine(gameFolder, "mods")).FullName;
        var version = new McVersion("1.12.2", true);
        version.ModLoaderVersions[ModLoaders.Forge] = "fixture";
        Native.Set(host, "GameVersion", (Func<object, McVersion?>)(_ => version));
        entries.Clear();
        var enabledCopy = Add(Path.Combine(mods, "same.jar"));
        var disabledCopy = Add(Path.Combine(mods, "same.jar.disabled"));
        var another = Add(Path.Combine(mods, "another.jar"));
        string dependencies = FabricDependencyOverrideFile.PathIn(gameFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(dependencies)!);
        string forge = Directory.CreateDirectory(Path.Combine(mods, "1.12.2")).FullName;
        load();
        selected = [disabledCopy.StorageKey, another.StorageKey];
        requestImpact = true;
        delete(); Wait();
        requestImpact = false;
        Check(selected.Count == 2 && entries.Count == 3 && entries.All(e => File.Exists(e.StorageKey)),
            "Declining a deletion lost a selection or removed a file.");
        beforeWrite = () => File.WriteAllText(dependencies, "{}");
        delete(); Wait();
        beforeWrite = () => File.WriteAllText(Path.Combine(forge, "new-peer.jar"), "later");
        delete(); Wait();
        beforeWrite = null;
        Check(selected.Count == 2 && entries.Count == 3 && entries.All(e => File.Exists(e.StorageKey)),
            "A change in Fabric overrides or a legacy Forge directory bypassed the dependency check.");
        loads.Clear();
        delete(); Wait();
        Check(!File.Exists(disabledCopy.StorageKey) && !File.Exists(another.StorageKey) && File.Exists(enabledCopy.StorageKey)
            && entries.SequenceEqual([enabledCopy]) && selected.Count == 0 && loads.SequenceEqual([2]),
            "Removal did not update only the selected files once.");
        Console.WriteLine($"PASS {Path.GetFileName(root)} background moves and removal, cancellation, locks, paging, search and junctions.");
    }
}
