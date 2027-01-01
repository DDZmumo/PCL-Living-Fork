// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Collections;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Presentation.Windowing;

namespace PCLLF.Native.Facade.Tests;

internal static class NativeModDownloadChecks {
    internal static void Run(FixtureEnvironment environment) {
        string root=Path.Combine(environment.Data,"mod-download-"+Guid.NewGuid().ToString("N")),mods=Path.Combine(root,"mods");Directory.CreateDirectory(mods);
        string Jar(string folder,string name,string id,string version) {
            Directory.CreateDirectory(folder);string path=Path.Combine(folder,name);
            using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
            using var writer=new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            writer.Write(new JObject{["schemaVersion"]=1,["id"]=id,["name"]=id,["version"]=version}.ToString());return path;
        }
        Type inspector=Native.Type("PCL.ModDependencyInspector"),installer=Native.Type("PCL.ModDownloadInstaller");
        object context=Activator.CreateInstance(Native.Type("PCL.ModDependencyInspector+InspectionContext"),true)!;
        Native.Set(context,"MinecraftVersion","1.20.1");Native.Set(context,"LoaderKnown",true);
        ((IDictionary)Native.Get(context,"LoaderVersions")!).Add("fabricloader","0.16.0");
        string old=Jar(mods,"old.jar","fixture_core","9.0"),extra=Jar(mods,"other.jar","unrelated","1.0"),incoming=Jar(root,"new.jar","fixture_core","2.0");
        var result=new ModFileInstall((path,token)=>(IReadOnlyCollection<string>?)Native.Call(installer,"ReadIds",null,path,context,token))
            .Install(incoming,Path.Combine(mods,"chosen.jar"));
        Native.Check(result.ReplacedFiles==1&&!File.Exists(old)&&File.Exists(extra)&&File.Exists(result.Destination),"Actual Main archive identities did not replace the explicit version or removed another mod.");
        var before=LocalResourceLoaders.LocalResourceLoader.Output;var previousInstance=LauncherInstanceContext.Instance;
        try {
            var owner=BackupResourceChecks.Instance(Path.Combine(root,"game","versions","fixture"));
            owner.Version=new McVersion("1.20.1",true);LauncherInstanceContext.Instance=owner;
            string disabled=result.Destination+".disabled";File.Copy(result.Destination,disabled);
            var first=new LocalResourceFile(result.Destination){DeclaredModIds=new[]{"fixture_core"}};
            var second=new LocalResourceFile(disabled){DeclaredModIds=new[]{"fixture_core"}};
            var other=new LocalResourceFile(extra){DeclaredModIds=new[]{"unrelated"}};
            LocalResourceLoaders.LocalResourceLoader.Output=new(){first,second,other};
            var page=new PageInstanceMod();object controller=Native.Get(page,"Native")!;Native.Call(controller.GetType(),"LoadUI",controller);
            Native.Check(page.ModItems.Count==3&&((ItemsControl)page.FindName("PanList")).Items.Count==3,"Enabled and disabled files with the same basename collided in the real page row dictionary.");
            var item=page.ModItems[first.StorageKey];item.Checked=true;page.CheckChanged(item,new ModBase.RouteEventArgs());
            Native.Check(page.SelectedMods.Count==1&&page.SelectedMods[0]==first.StorageKey,"Selecting one duplicate also selected its disabled sibling.");
            var filter=(RadioButton)page.FindName("BtnFilterDuplicate");
            filter.IsChecked = true;
            Native.Check(((ItemsControl)page.FindName("PanList")).Items.Count==2,"Actual native duplicate filter missed root-ID conflicts.");
            var project=new ResourceProject(new JObject{["Platform"]=(int)ResourcePlatforms.Modrinth,["Types"]=(int)ResourceTypes.Mod,["Id"]="fixture-project",["Slug"]="fixture-project",["RawName"]="Fixture",["Description"]="Fixture summary",["Website"]="https://example.invalid",["LastUpdate"]=DateTime.UtcNow,["DownloadCount"]=0,["Tags"]=new JArray()});
            var version=(ResourceVersion)Activator.CreateInstance(typeof(ResourceVersion))!;
            version.Hash=Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(first.File.FullName))).ToLowerInvariant();
            first.Project=project;first.ProjectVersion=version;
            Native.Check((bool)Native.Call(installer,"MatchesVerifiedProject",null,first.File.FullName,project,CancellationToken.None)!,"Exact cached platform match was not checked against current file bytes.");
            File.AppendAllText(first.File.FullName,"changed");
            Native.Check(!(bool)Native.Call(installer,"MatchesVerifiedProject",null,first.File.FullName,project,CancellationToken.None)!,"A stale project/version cache authorized replacement after its file bytes changed.");
            string taskRoot=Path.Combine(root,"task-mods");
            string taskOld=Jar(taskRoot,"previous.jar","task_core","9.0"),taskSource=Jar(root,"task-source.jar","task_core","1.0");
            var chosen=(ResourceVersion)Activator.CreateInstance(typeof(ResourceVersion))!;
            chosen.GameVersions=new(){"1.20.1"};chosen.ModLoaders=ModLoaders.Fabric;
            string target=Path.Combine(taskRoot,"selected.jar");
            var task=(ModLoader.LoaderTask<string,string>)Native.Call(installer,"CreateInstallTask",null,project,chosen,taskSource,target,null,false)!;
            // WaitForExit starts the task. A second call with null after Start("")
            // selects a new input and races itself for the exclusive write lease.
            task.WaitForExit("");
            Native.Check(task.State==ModBase.LoadState.Finished&&File.Exists(target)&&!File.Exists(taskOld),"The actual Main post-download task did not execute its coordinated replacement.");
            Native.Check(!(bool)Native.Property(typeof(ModMinecraft.McInstanceLock),"IsAnyLocked").GetValue(null)!,"Completed mod install retained its instance write lease.");
            string failedOld=Jar(taskRoot,"failed-existing.jar","other_core","1.0");
            var failed=(ModLoader.LoaderTask<string,string>)Native.Call(installer,"CreateInstallTask",null,project,chosen,Path.Combine(root,"missing.jar"),Path.Combine(taskRoot,"missing-target.jar"),null,false)!;
            bool rejected=false;try{failed.WaitForExit("");}catch(Exception){rejected=true;}
            Native.Check(rejected&&File.Exists(failedOld)&&!File.Exists(Path.Combine(taskRoot,"missing-target.jar")),"A failed post-download task removed an existing mod or published a partial file.");
        } finally {LocalResourceLoaders.LocalResourceLoader.Output=before;LauncherInstanceContext.Instance=previousInstance;}
        RefreshInstalledModRows(environment);
        SelectedDeletion(environment);
        LocalInstallTransactions(root);
        try { DragInstall(environment); }
        finally { FileTaskShell.CloseUnshownHosts(); }
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS native mod downloads: actual Main JAR parser and explicit version replacement, duplicate native rows/selection/filter and current-byte project proof; no live HTTP/game/account.");
    }

    private static void RefreshInstalledModRows(FixtureEnvironment environment)
    {
        var loader = LocalResourceLoaders.LocalResourceLoader;
        var previousInput = loader.Input;
        var previousOutput = loader.Output;
        var previousState = loader.State;
        var previousInstance = LauncherInstanceContext.Instance;
        bool previousBannerSetting = Settings.Get<bool>("UiShowModUpdateBanner");
        try
        {
            var owner = BackupResourceChecks.Instance(Path.Combine(environment.Data, "refresh-mods", "versions", "fixture"));
            owner.Version = new McVersion("1.20.1", true);
            LauncherInstanceContext.Instance = owner;
            var folder = Path.Combine(owner.PathIndie, "mods");
            Directory.CreateDirectory(folder);
            LocalResourceFile LocalMod(string name)
            {
                string path = Path.Combine(folder, name);
                File.WriteAllText(path, "fixture mod");
                return new LocalResourceFile(path);
            }
            var original = LocalMod("refresh-fixture-original.jar");
            original.ProjectVersion = new ResourceVersion { Version = "1", ReleaseDate = new DateTime(2026, 1, 1) };
            original.UpdateFile = new ResourceVersion { Version = "2", ReleaseDate = new DateTime(2026, 2, 1) };
            loader.Input = folder;
            loader.Output = new() { original };
            loader.State = ModBase.LoadState.Finished;
            Native.Cache("UiShowModUpdateBanner", true);
            var page = new PageInstanceMod();
            var controller = Native.Get(page, "Native")!;
            var loaderHost = Native.Get(controller, "host")!;
            var search = (TextBox)page.FindName("SearchBox");
            var list = (ItemsControl)page.FindName("PanList");
            Native.Call(typeof(PageInstanceMod), "UpdateLoaderState", page, false);
            search.Text = "refresh-fixture";
            page.ModItems[original.StorageKey].Checked = true;
            var added = LocalMod("refresh-fixture-added.jar");
            // A scan can finish while the mod page is out of view. No UI state callback runs in that interval.
            loader.Output = new() { original, added };
            Native.Call(typeof(PageInstanceMod), "UpdateLoaderState", page, false);
            Native.Check(list.Items.OfType<GlassLocalModRow>().Any(row => row.Entry.StorageKey == added.StorageKey) &&
                search.Text == "refresh-fixture" && page.SelectedMods.SequenceEqual(new[] { original.StorageKey }),
                "Returning after an off-page scan left a stale mod list or reset its search and selection.");

            int requestedRun = -1;
            Native.Set(loaderHost, "LoaderRun", new Func<int, bool>(type => { requestedRun = type; return true; }));
            ((IRefreshable)page).Refresh();
            Native.Check(requestedRun == (int)ModLoader.LoaderFolderRunType.ForceRun,
                "The mod management sidebar refresh did not request a fresh folder scan.");
            requestedRun = -1;
            loader.State = ModBase.LoadState.Loading;
            ((IRefreshable)page).Refresh();
            Native.Check(requestedRun == -1, "Refreshing restarted an active scan for the same instance.");
            loader.State = ModBase.LoadState.Finished;
            Native.Check(page.FindName("BtnManageRefresh") is null && page.FindName("BtnHintRefresh") is null &&
                page.FindName("CheckShowUpdateBanner") is null, "Refresh and update reminder controls remained on the mod page.");

            var banner = (ContentControl)Native.Get(page, "_updateBanner")!;
            Native.Check(banner.Visibility == Visibility.Visible, "The optional reminder did not appear by default.");
            var dismiss = LogicalChildren(banner).OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "关闭模组更新提醒");
            dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, dismiss));
            var filter = (RadioButton)page.FindName("BtnFilterCanUpdate");
            Native.Check(banner.Visibility == Visibility.Collapsed &&
                filter.Visibility == Visibility.Visible && !Settings.Get<bool>("UiShowModUpdateBanner"),
                "Dismissing the reminder hid the update filter or failed to persist the toggle.");
            Settings.Set("UiShowModUpdateBanner", true);
            Native.Call(typeof(PageInstanceMod), "UpdateLoaderState", page, false);
            Native.Check(banner.Visibility == Visibility.Visible && Settings.Get<bool>("UiShowModUpdateBanner"),
                "Returning to the mod page did not show the re-enabled update reminder.");
        }
        finally
        {
            Settings.Set("UiShowModUpdateBanner", previousBannerSetting);
            loader.Input = previousInput;
            loader.Output = previousOutput;
            loader.State = previousState;
            LauncherInstanceContext.Instance = previousInstance;
        }
        Console.WriteLine("PASS off-page mod scan, manual refresh, and persisted mod update reminder.");

        static IEnumerable<DependencyObject> LogicalChildren(DependencyObject parent)
        {
            foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var descendant in LogicalChildren(child)) yield return descendant;
            }
        }
    }

    private static void SelectedDeletion(FixtureEnvironment environment) {
        var previousOutput=LocalResourceLoaders.LocalResourceLoader.Output;var previousInstance=LauncherInstanceContext.Instance;
        try {
            foreach(string[] selection in new[]{new[]{".disabled"},new[]{".old"},new[]{""},new[]{"",".disabled"}}) {
                string fixture=Path.Combine(environment.Data,"selected-mod-delete-"+Guid.NewGuid().ToString("N"));
                var owner=BackupResourceChecks.Instance(Path.Combine(fixture,"game","versions","fixture"));owner.Version=new McVersion("1.20.1",true);
                LauncherInstanceContext.Instance=owner;string folder=Path.Combine(owner.PathIndie,"mods");Directory.CreateDirectory(folder);
                Native.Check(Path.GetFullPath(folder).StartsWith(Path.GetFullPath(environment.Data)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Deletion fixture escaped its owned root.");
                var entries=new List<LocalResourceFile>();var bytes=new Dictionary<string,byte[]>();
                foreach(string suffix in new[]{"",".disabled",".old"}) {
                    string path=Path.Combine(folder,"foo.jar"+suffix);
                    using(var zip=ZipFile.Open(path,ZipArchiveMode.Create))using(var writer=new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
                        writer.Write(new JObject{["schemaVersion"]=1,["id"]="selected_delete_fixture",["version"]="1.0",["name"]="Fixture "+suffix}.ToString());
                    var entry=new LocalResourceFile(path);entries.Add(entry);bytes[entry.StorageKey]=File.ReadAllBytes(path);
                }
                LocalResourceLoaders.LocalResourceLoader.Output=entries;
                var snapshot=entries.ToArray();
                var page=new PageInstanceMod();object controller=Native.Get(page,"Native")!,host=Native.Get(controller,"host")!;
                Native.Set(host,"ShiftDown",new Func<bool>(()=>true));
                Native.Set(host,"IsCurrentPage",new Func<bool>(()=>true));
                Native.Set(host,"ConfirmMode",new Func<string,bool>(_=>true));
                Native.Set(host,"LoaderRun",new Func<int,bool>(_=>false));
                Native.Set(host,"Background",new Action<Action,string,ThreadPriority>((action,_,_)=>action()));
                Native.Set(host,"Dispatch",new Action<Action>(action=>action()));
                string[]? inspected=null;
                var inspect=Native.Field(host.GetType(),"InspectImpacts");Type signature=inspect.FieldType;
                var args=signature.GetMethod("Invoke")!.GetParameters().Select(p=>System.Linq.Expressions.Expression.Parameter(p.ParameterType,p.Name)).ToArray();
                var capture=new Action<string[]>(paths=>inspected=paths.ToArray());
                var invoke=System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(capture),args[1]);
                var body=System.Linq.Expressions.Expression.Block(invoke,System.Linq.Expressions.Expression.New(signature.GetMethod("Invoke")!.ReturnType));
                inspect.SetValue(host,System.Linq.Expressions.Expression.Lambda(signature,body,args).Compile());
                Native.Call(controller.GetType(),"LoadUI",controller);
                var selected=selection.Select(suffix=>entries.Single(entry=>entry.File.Name=="foo.jar"+suffix)).ToArray();
                page.SelectedMods.AddRange(selected.Select(entry=>entry.StorageKey));
                Native.Call(controller.GetType(),"DeleteSelected",controller);
                // This invokes production FileUtils.Delete with Shift held: real permanent
                // deletion of GUID-owned fixtures, with no stubbed filesystem or recycle bin.
                foreach(var entry in snapshot) {
                    if(selected.Contains(entry)) Native.Check(!File.Exists(entry.File.FullName),"Selected mod was not actually deleted.");
                    else Native.Check(File.Exists(entry.File.FullName)&&File.ReadAllBytes(entry.File.FullName).SequenceEqual(bytes[entry.StorageKey]),
                        "Deleting only selected duplicates removed or changed an unselected enabled/disabled JAR.");
                }
                Native.Check(inspected is not null&&inspected.Length==selected.Length&&selected.All(entry=>inspected.Any(path=>MeloongCore.PathUtils.IsSame(path,entry.File.FullName))),
                    "Dependency inspection expanded beyond the exact selected deletion paths.");
            }
        } finally {LocalResourceLoaders.LocalResourceLoader.Output=previousOutput;LauncherInstanceContext.Instance=previousInstance;}
        Console.WriteLine("PASS selected mod deletion: actual permanent delete of disabled-only, old-only, enabled-only and mixed selections; unselected bytes and exact inspection scope preserved.");
    }

    private static void LocalInstallTransactions(string fixture)
    {
        string game = Path.Combine(fixture, "local-install"), mods = Path.Combine(game, "mods");
        Directory.CreateDirectory(mods);
        string Put(string folder, string name, string contents) {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, contents);
            return path;
        }
        string first = Put(game, "keep.old.jar.DISABLED", "new1"), second = Put(game, "other.litemod", "new2");
        string existing = Put(mods, "keep.old.jar", "old1"), other = Put(mods, "other.litemod", "old2");
        string added = Put(game, "legacy.OLD", "new3"), addedTarget = Path.Combine(mods, "legacy.jar");
        string[] batch = [first, added, second];
        IEnumerable<string> Stages() => Directory.EnumerateDirectories(game, ".pcl-local-install-*");
        int backups = 0;
        string[]? Install(string[] files, Action<Action>? write = null, CancellationToken token = default,
            Func<IReadOnlyList<string>, bool>? confirm = null) =>
            LocalModInstall.Install(game, files, confirm ?? (_ => true), write ?? (work => work()), backup => {
                Native.Check(File.ReadAllText(backup) == (Path.GetFileName(backup) == "keep.old.jar" ? "old1" : "old2"),
                    "The retired backup did not preserve the original bytes.");
                backups++;
                File.Delete(backup);
            }, token);
        void Rejected(Action action) {
            try { action(); }
            catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("An invalid, canceled or conflicting local import was accepted.");
        }
        void Originals() => Native.Check(File.ReadAllText(existing) == "old1" && File.ReadAllText(other) == "old2" &&
            !File.Exists(addedTarget) && backups == 0 && !Stages().Any() && !Directory.EnumerateDirectories(mods).Any(),
            "An incomplete local import lost an original, published a partial batch or leaked staging.");

        Rejected(() => Install([first, Put(game, "wrong.exe.disabled", "invalid")]));
        Rejected(() => Install([first, Put(game, "extra.txt", "invalid")]));
        Rejected(() => Install([first, Put(game, "KEEP.old.jar", "duplicate")]));
        Rejected(() => Install([first, Path.Combine(game, "missing.jar")]));
        Rejected(() => Install([first, Put(game, "empty.jar", "")]));
        Native.Check(Install([existing]) is { Length: 0 } && Install(batch, confirm: names => {
            Native.Check(names.SequenceEqual(new[] { "keep.old.jar", "other.litemod" }), "Overwrite consent included unrelated names.");
            return false;
        }) is null, "An already installed file or a declined overwrite triggered a copy.");
        Rejected(() => Install(batch, confirm: _ => {
            File.AppendAllText(second, "changed during confirmation");
            return true;
        }));
        File.WriteAllText(second, "new2");
        Originals();

        using var cancellation = new CancellationTokenSource();
        Rejected(() => Install(batch, work => { cancellation.Cancel(); work(); }, cancellation.Token));
        bool stagingReady = false;
        Rejected(() => Install(batch, work => {
            var stage = Stages().Single();
            stagingReady = !Directory.EnumerateDirectories(mods).Any() && Directory.EnumerateFiles(stage, "*.new").Count() == batch.Length;
            File.AppendAllText(Directory.EnumerateFiles(stage, "*.new").First(), "tampered");
            work();
        }));
        Native.Check(stagingReady, "The commit began before the whole batch was staged.");
        Originals();
        try {
            Rejected(() => Install(batch, work => { ResourceUpdateLocks.SetLocked([existing], true); work(); }));
            Originals();
        } finally { ResourceUpdateLocks.SetLocked([existing], false); }
        DateTime stamp = File.GetLastWriteTimeUtc(existing);
        Rejected(() => Install(batch, work => {
            File.WriteAllText(existing, "edit");
            File.SetLastWriteTimeUtc(existing, stamp);
            work();
        }));
        Native.Check(File.ReadAllText(existing) == "edit", "A same-length external change was overwritten after the prompt.");
        File.WriteAllText(existing, "old1");
        Rejected(() => Install(batch, work => { File.WriteAllText(addedTarget, "external"); work(); }));
        Native.Check(File.ReadAllText(addedTarget) == "external" && File.ReadAllText(existing) == "old1",
            "An unconfirmed target appearing during preparation was overwritten, or an earlier replacement was not restored.");
        File.Delete(addedTarget);

        // Allow the last target to be hashed but deny its atomic replacement. Both an
        // earlier overwrite and an earlier new install must roll back on real disk.
        Rejected(() => Install(batch, work => {
            using var held = new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.Read);
            work();
        }));
        Originals();
        Native.Check(Install(batch) is { Length: 3 } && File.ReadAllText(existing) == "new1" &&
            File.ReadAllText(other) == "new2" && File.ReadAllText(addedTarget) == "new3" &&
            File.ReadAllText(first) == "new1" && backups == 2 && !Stages().Any() && !Directory.EnumerateDirectories(mods).Any(),
            "Local import did not publish the verified batch, preserve source bytes, or retire only the replaced files.");

        // Simulate a concurrent edit after publication, just as pack permission is revoked.
        // Restoration must keep both the outside edit and the original in protected staging.
        File.WriteAllText(first, "next");
        var policy = PackGuard.ReadPolicy;
        int writer = Environment.CurrentManagedThreadId;
        AggregateException? recovery = null;
        try {
            Install([first], work => {
                PackGuard.ReadPolicy = () => {
                    if (Environment.CurrentManagedThreadId == writer && File.ReadAllText(existing) == "next") {
                        File.WriteAllText(existing, "external");
                        throw new OperationCanceledException();
                    }
                    return policy();
                };
                work();
            });
        } catch (AggregateException error) { recovery = error; }
        finally { PackGuard.ReadPolicy = policy; }
        string retained = Stages().Single();
        Native.Check(recovery?.Message.Contains(retained, StringComparison.OrdinalIgnoreCase) == true &&
            File.ReadAllText(existing) == "external" && File.ReadAllText(Path.Combine(retained, "keep.old.jar")) == "new1" &&
            !Directory.EnumerateDirectories(mods).Any(), "Failed rollback lost an external edit or the original recovery path.");

        string fresh = Path.Combine(game, "new-instance"), newMods = Path.Combine(fresh, "mods");
        Rejected(() => LocalModInstall.Install(fresh, [first], _ => false, work => work(), File.Delete));
        Native.Check(!Directory.Exists(fresh), "An ordinary instance that disappeared was silently recreated.");
        Directory.CreateDirectory(fresh);
        Rejected(() => LocalModInstall.Install(fresh, [first], _ => false, work => {
            Native.Check(!Directory.Exists(newMods), "An uncommitted install already created the live mods directory.");
            File.WriteAllText(newMods, "occupied");
            work();
        }, File.Delete));
        Native.Check(File.ReadAllText(newMods) == "occupied" && !Directory.EnumerateDirectories(fresh, ".pcl-local-install-*").Any(),
            "A new obstruction at the mods directory was overwritten or left staging.");
        File.Delete(newMods);
        LocalModInstall.Install(fresh, [first], _ => false, work => work(), File.Delete);
        Native.Check(File.ReadAllText(Path.Combine(newMods, "keep.old.jar")) == "next", "The first install did not create mods under the game root.");
        Console.WriteLine("PASS local Mod imports: name validation, consent, source and target changes, resource locks, protected staging, cancellation and real sharing-violation rollback.");
    }

    private static void DragInstall(FixtureEnvironment environment)
    {
        using var scope = new FileTaskScope(environment);
        string root = Path.Combine(scope.Root, "drag-install");
        var owner = BackupResourceChecks.Instance(Path.Combine(root, "game", "versions", "fixture"));
        owner.Version = new McVersion("1.20.1", true);
        owner.Version.ModLoaderVersions[ModLoaders.Fabric] = "0.16.1";
        string mods = Path.Combine(owner.PathIndie, "mods");
        string Jar(string name, string id) {
            string path = Path.Combine(root, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            writer.Write(new JObject { ["schemaVersion"] = 1, ["id"] = id, ["version"] = "1.0.0" }.ToString());
            return path;
        }
        string incoming = Jar("drag.fixture.jar", "drag_fixture");
        string disabled = Jar("drag.second.jar.disabled", "drag_second");

        FormMain main = FileTaskShell.Install();
        LauncherInstanceContext.Instance = owner;
        main.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceMod);
        Native.Check(main.PageCurrentSub == FormMain.PageSubType.InstanceMod, "The real WPF fixture did not select Mod management.");
        var page = new PageInstanceMod();
        object modPage = Native.Get(page, "Native")!;
        object modHost = Native.Get(modPage, "host")!;
        Task? drop = null;
        int refreshes = 0, confirmations = 0, modeChecks = 0, commits = 0, overwritePrompts = 0, recoveryPrompts = 0;
        bool expectConfirmation = false;
        int uiThread = Environment.CurrentManagedThreadId;
        Native.Set(modHost, "ConfirmMode", new Func<string, bool>(_ => {
            Native.Check(Environment.CurrentManagedThreadId == uiThread, "Install confirmation policy ran off-thread.");
            modeChecks++;
            return true;
        }));
        var withLock = (Action<ModMinecraft.McInstance, Action>)Native.Get(modHost, "WithModWriteLock")!;
        Native.Set(modHost, "WithModWriteLock", new Action<ModMinecraft.McInstance, Action>((instance, commit) => {
            Native.Check(Environment.CurrentManagedThreadId != uiThread && ReferenceEquals(instance, owner),
                "Mod installation reached the wrong instance or committed on the UI thread.");
            withLock(instance, () => {
                Native.Check(ModMinecraft.McInstanceLock.IsLocked(instance), "The install published without the instance lease.");
                commit();
                commits++;
            });
        }));
        Native.Set(modHost, "ForceFolderLoader", new Action<string>(folder => {
            Native.Check(Environment.CurrentManagedThreadId == uiThread && Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) == mods,
                "The post-install refresh ran off-thread or targeted a different instance.");
            refreshes++;
        }));
        Native.Set(modHost, "Message", new Func<string, string, string, string, bool, int>((body, title, _, _, _) => {
            if (title == "Mod 安装未完成") {
                Native.Check(Environment.CurrentManagedThreadId == uiThread && body.Contains(".pcl-local-install-", StringComparison.Ordinal),
                    "Incomplete rollback did not expose the recovery path on the UI thread.");
                recoveryPrompts++;
                return 1;
            }
            if (title == "Mod 覆盖确认") {
                Native.Check(Environment.CurrentManagedThreadId == uiThread && body.Contains("drag.fixture.jar", StringComparison.Ordinal) &&
                    body.Contains(owner.Name, StringComparison.Ordinal), "Overwrite confirmation used the wrong thread or target.");
                overwritePrompts++;
                return 2;
            }
            Native.Check(expectConfirmation && Environment.CurrentManagedThreadId == uiThread && title == "Mod 安装确认" &&
                body.Contains(owner.Name, StringComparison.Ordinal), "The drop confirmation used the wrong window thread or instance.");
            confirmations++;
            return 2;
        }));
        var host = (LegacyMainWindowHost<FormMain.PageStackData, ModMinecraft.McInstance, ModAnimation.AniData>)Native.Call(typeof(FormMain), "CreateWindowHost", main)!;
        host.NewThread = (work, _, _) => drop = Task.Run(work);
        host.InstallMods = files => (bool)Native.Call(modPage.GetType(), "Install", null, modHost, files, false)!;
        host.CreateCrashAnalyzer = () => throw new InvalidOperationException("The recognized Mod fell through to crash-report import.");
        var controller = new LegacyMainWindowController<FormMain.PageStackData, ModMinecraft.McInstance, ModAnimation.AniData>(new LegacyMainWindowView(), host);
        void Drop(params string[] paths) {
            controller.FileDrag(paths);
            VisualAssetChecks.Pump(() => drop?.IsCompleted == true, "The background drag handler did not return.");
            drop!.GetAwaiter().GetResult();
        }
        Native.Check(!host.InstallMods([incoming, incoming + ".txt"]) && modeChecks == 0, "A mixed batch was admitted by its first extension.");
        Drop(incoming, disabled);
        VisualAssetChecks.Pump(() => refreshes == 1, "The Mod installation did not refresh its list.");
        foreach (var (source, name) in new[] { (incoming, "drag.fixture.jar"), (disabled, "drag.second.jar") }) {
            Native.Check(File.ReadAllBytes(Path.Combine(mods, name)).SequenceEqual(File.ReadAllBytes(source)),
                "Dragged Mod bytes were not installed into the captured instance.");
        }
        Drop(incoming);
        Native.Check(overwritePrompts == 1 && commits == 1 && refreshes == 1, "Declining an overwrite still committed or refreshed.");
        string selected = Jar("picker.old.jar.OLD", "picker_fixture");
        Native.Set(modHost, "SelectInstallFiles", new Func<IEnumerable<string>>(() => new[] { selected }));
        Task? picker = null;
        Native.Set(modHost, "Background", new Action<Action, string, ThreadPriority>((action, _, _) => picker = Task.Run(action)));
        Native.Call(modPage.GetType(), "InstallClick", modPage);
        VisualAssetChecks.Pump(() => picker?.IsCompleted == true && refreshes == 2, "The file picker did not complete a background installation.");
        picker!.GetAwaiter().GetResult();
        Native.Check(modeChecks == 3 && commits == 2 && File.ReadAllBytes(Path.Combine(mods, "picker.old.jar")).SequenceEqual(File.ReadAllBytes(selected)) &&
            !ModMinecraft.McInstanceLock.IsLocked(owner), "The file picker changed the filename, double-confirmed policy, or leaked its lease.");
        // Replay the recovery failure tested on disk above. Only the still-open target should rescan.
        string failed = Jar("rollback.jar", "rollback_fixture");
        var current = (Func<ModMinecraft.McInstance>)Native.Get(modHost, "Instance")!;
        bool switched = false;
        try {
            Native.Set(modHost, "Instance", new Func<ModMinecraft.McInstance>(() => switched ? null! : current()));
            Native.Set(modHost, "WithModWriteLock", new Action<ModMinecraft.McInstance, Action>((_, _) => {
                switched = recoveryPrompts == 1;
                throw new AggregateException(Path.Combine(owner.PathIndie, ".pcl-local-install-fixture"),
                    new OperationCanceledException(), new IOException("External edit"));
            }));
            Drop(failed);
            VisualAssetChecks.Pump(() => recoveryPrompts == 1, "The incomplete rollback was silently canceled.");
            Native.Check(refreshes == 3, "The incomplete rollback left the active Mod page stale.");
            Drop(failed);
            VisualAssetChecks.Pump(() => recoveryPrompts == 2, "An off-page incomplete rollback hid the recovery path.");
            Native.Check(refreshes == 3, "An incomplete rollback refreshed a different instance.");
        } finally {
            Native.Set(modHost, "Instance", current);
            Native.Set(modHost, "WithModWriteLock", withLock);
        }
        expectConfirmation = true;
        main.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceOverall);
        Native.Check(main.PageCurrentSub == FormMain.PageSubType.InstanceOverall, "The drag-cancel fixture did not leave Mod management.");
        Drop(Jar("canceled.jar", "drag_canceled"));
        Native.Check(confirmations == 1 && !File.Exists(Path.Combine(mods, "canceled.jar")) && refreshes == 3,
            "Canceling a drop outside the Mod page installed a file or refreshed the loader.");
        Console.WriteLine("PASS native Mod drag: real background FileDrag, owning STA sidebar, batch byte-for-byte installation, UI refresh and cancellation.");
    }
}
