// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using PCLCS;
using PCLCS.Applications;
using System.Security.Cryptography;

internal static class ModFileInstallTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("mod download replaces the chosen identity regardless of version order or file age", ReplaceChosen);
        yield return ("mod download preserves unknown bundles other IDs disabled state and target conflicts", IdentityAndDisabled);
        yield return ("mod download cancellation restores files already moved into its private transaction", Rollback);
        yield return ("duplicate mods use platform-qualified projects and root IDs without names or nested aliases", Duplicates);
        yield return ("verified project identity supports renamed IDs while unrecognized incoming files retain originals", VerifiedProject);
        yield return ("concurrent mod downloads serialize commits and retain one selected version", ConcurrentCommits);
        yield return ("external file edits before commit stop replacement without losing those edits", ChangedFile);
        yield return ("explicit required dependency installation enables its matching disabled file", EnableDependency);
        yield return ("shared mod plans reject changed payloads, versions, directories and overlapping shell submissions", BatchAdmission);
        yield return ("mod prerequisites identify enabled files by verified bytes and reject stale proposals", Proposal);
        yield return ("local mod overwrite confirmation cannot authorize a replacement game directory", ReplacedDirectory);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Refused(Action action) {
        try { action(); } catch (IOException) { return; }
        throw new InvalidOperationException("Expected a stale mod download to be refused.");
    }
    private static void BatchAdmission() {
        using Fixture f = new();
        string version = Directory.CreateDirectory(Path.Combine(f.Root, "versions", "fixture")).FullName;
        string metadata = Path.Combine(version, "fixture.json");
        File.WriteAllText(metadata, """{"id":"fixture","mainClass":"old"}""");
        using var config = new InstanceConfigProvider(version);
        string missing = Path.Combine(version, "not-a-managed-game");
        Refused(() => new ModDownloadTarget(Path.Combine(missing, "mods"), version, missing));
        Check(!Directory.Exists(missing), "Planning recreated an absent ordinary game directory.");
        var target = new ModDownloadTarget(f.Mods, version, f.Root);
        string output = Path.Combine(f.Mods, "new.jar");
        Refused(() => target.ValidateFiles([output, output]));
        Refused(() => target.ValidateFiles([Path.Combine(f.Root, "outside.jar")]));
        var session = new LauncherSession();
        bool active = true;
        var jobs = new TaskApplicationService<object>(_ => new(123, "mod download", ApplicationTaskState.CancellationRequested, 1, active),
            _ => { }, () => session.Tasks);
        int starts = 0;
        session.StartInstallationBatch(jobs, new(), target.ReservationPaths, () => starts++);
        foreach (string path in target.ReservationPaths) {
            Refused(() => session.StartInstallation(jobs, new(), path, () => starts++));
            Check(session.Instances.IsLocked(path), "A canceled producer released a target before draining.");
        }
        Check(starts == 1 && session.TryBeginLaunch(new(version, f.Root)) == null, "Two shells admitted overlapping file work.");
        active = false;
        session.Tasks.Refresh();
        Check(!session.Instances.IsAnyLocked, "A drained batch retained the game directory.");
        string cache = Path.Combine(f.Root, "cache");
        using (var stage = new ModDownloadStage(cache)) {
            string payload = stage.Payload(0, output);
            File.WriteAllText(payload, "library|1");
            var file = new ModDownloadFile(output, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(payload))), 9, true);
            File.WriteAllText(payload, "library|2");
            Refused(() => target.Install(config, f.Install, payload, file, default));
            Check(!File.Exists(output), "An unverified cache entry reached mods.");
            File.WriteAllText(payload, "library|1");
            using (var switching = session.TrySwitch(ShellKind.Classic)!) {
                session.RecordInstalledMod(target.Install(config, f.Install, payload, file, default));
                Check(session.TakeInstallation(ShellKind.Modern) is null, "The previous shell consumed a pending mod result.");
                switching.Commit();
            }
            Check(session.TakeInstallation(ShellKind.Classic)?.InstalledMod?.Destination == output &&
                session.TakeInstallation(ShellKind.Classic) is null, "The confirmed mod result was lost or duplicated during handoff.");
            Check(File.ReadAllText(output) == "library|1", "The actual mod install did not publish the verified bytes.");
            File.WriteAllText(metadata, """{"id":"fixture","mainClass":"new"}""");
            Refused(() => target.Install(config, f.Install, payload, file, default));
            var moved = new ModDownloadTarget(f.Mods, version, f.Root);
            Directory.Move(f.Mods, f.Mods + "-old");
            Directory.CreateDirectory(f.Mods);
            Refused(() => moved.Install(config, f.Install, payload, file, default));
            Check(!Directory.EnumerateFileSystemEntries(f.Mods).Any(), "A changed directory received a prior proposal.");
        }
        Check(!Directory.EnumerateFileSystemEntries(cache).Any(), "Owned download cache did not drain.");
    }
    private static void Proposal() {
        using Fixture f = new();
        string cached = f.File("renamed.JAR", "library|1");
        string hash = Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(cached)));
        var known = new InstalledModHashes(f.Mods);
        Check(known.Contains(hash, default), "Did not recognize a renamed enabled JAR.");
        File.Move(cached, cached + ".disabled");
        Check(!new InstalledModHashes(f.Mods).Contains(hash, default), "The post-confirmation check trusted a disabled JAR.");
        ResourceProjectModel Project(string id) => new(new JObject {
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = id, ["Slug"] = id,
            ["RawName"] = id, ["LastUpdate"] = DateTime.UtcNow, ["DownloadCount"] = 1, ["Tags"] = new JArray()
        }, new() { StoreCache = _ => { } });
        ResourceVersionModel Version(string id) => new(new()) {
            ProjectId = id, Id = id + "-1", FileName = id + ".jar", DownloadUrls = ["https://example.invalid/fixture"],
            GameVersions = ["1.20.1"], ResourceType = ResourceTypes.Mod, ModLoaders = ModLoaders.Fabric,
            RequiredDependencyReferences = []
        };
        var root = Project("root");
        var primary = Version("root");
        primary.RequiredDependencyReferences = [new("lib", null)];
        var lib = Version("lib");
        var context = InstalledModHashes.Environment(primary, "1.20.1", ["forge", "fabricloader"]);
        Check(context.Loader == ModLoaders.Fabric && ModDownloadTarget.MatchesEnvironment(primary, context.Minecraft, context.Loader),
            "The shared environment lost compatible loaders.");
        var resolver = new ModDownloadDependencyResolver<ResourceVersionModel> {
            Project = (_, id, _) => Project(id), Versions = (_, _, _) => [lib]
        };
        var plan = resolver.Resolve(root, primary, context.Minecraft, context.Loader, default);
        string target = ModDownloadTarget.FileName(f.Mods, "root.jar");
        var files = ModDownloadProposal.Prepare(root, primary, target, plan);
        Check(files.Count == 2 && files[0].Dependency && files[0].Version == lib && !files[1].Dependency,
            "The execution plan did not preserve dependency-first order.");
        Refused(() => ModDownloadProposal.Prepare(root, Version("other"), target, plan));
        Refused(() => ModDownloadTarget.FileName(f.Mods, "..\\another.jar"));
        primary.Hash = "changed";
        Refused(() => ModDownloadProposal.Prepare(root, primary, target, plan));
        primary.Hash = null;
        lib.FileName = "root.jar";
        Refused(() => ModDownloadProposal.Prepare(root, primary, target, plan));
    }
    private static void ReplacedDirectory() {
        using Fixture f = new();
        string original = f.File("local.jar", "old");
        string source = f.File("local.jar", "new", false);
        bool commit = false;
        Refused(() => LocalModInstall.Install(f.Root, [source], _ => {
            Directory.Move(f.Mods, f.Mods + "-retained");
            Directory.CreateDirectory(f.Mods);
            File.WriteAllText(original, "old");
            return true;
        }, action => { commit = true; action(); }, File.Delete));
        Check(!commit && File.ReadAllText(original) == "old" && File.ReadAllText(source) == "new",
            "A confirmation applied to a newly-created directory with matching bytes.");
    }
    private static void EnableDependency() {
        using Fixture f = new(); string disabled = f.File("library.jar.disabled", "library|1");
        string incoming = f.File("incoming.jar", "library|2", false);
        var result = f.Install.Install(incoming, Path.Combine(f.Mods, "library.jar"), enable: true);
        Check(result.Destination.EndsWith("library.jar", StringComparison.Ordinal) && !File.Exists(disabled) &&
            File.ReadAllText(result.Destination) == "library|2", "Confirmed required dependency remained disabled.");
    }
    private sealed class Fixture : IDisposable {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "pcllf-mod-install-" + Guid.NewGuid().ToString("N"));
        internal readonly string Mods;
        internal readonly ModFileInstall Install = new((path, token) => {
            token.ThrowIfCancellationRequested(); string[] parts = System.IO.File.ReadAllText(path).Split('|');
            return parts[0] == "unknown" ? null : parts[0].Split(',');
        });
        internal Fixture() { Mods = Path.Combine(Root,"mods"); Directory.CreateDirectory(Mods); }
        internal string File(string name,string data,bool mod=true) {
            string path=Path.Combine(mod?Mods:Root,name); System.IO.File.WriteAllText(path,data);return path;
        }
        public void Dispose() { Directory.Delete(Root,true); }
    }
    private static void ReplaceChosen() {
        using Fixture f=new(); string old=f.File("library-v9.jar","library|9");
        f.File("library-v1.jar","library|1"); string other=f.File("unrelated.jar","other|1");
        File.SetCreationTimeUtc(old,DateTime.UtcNow.AddDays(1));
        string download=f.File("incoming.jar","library|2",false);
        var result=f.Install.Install(download,Path.Combine(f.Mods,"chosen-v2.jar"));
        Check(result.ReplacedFiles==2&&File.ReadAllText(result.Destination)=="library|2"&&File.ReadAllText(other)=="other|1",
            "Explicit downgrade kept an old/new version based on timestamps or removed another mod.");
        Check(Directory.GetFiles(f.Mods).Length==2&&Directory.GetDirectories(f.Mods).Length==0,"Successful install left stale mod versions or transaction backups.");
    }
    private static void IdentityAndDisabled() {
        using Fixture f=new(); f.File("same.jar.disabled","same|1"); f.File("bundle.jar","same,extra|1");
        string unknown=f.File("unknown.jar","unknown|same"); string download=f.File("incoming.jar","same|2",false);
        var result=f.Install.Install(download,Path.Combine(f.Mods,"same-v2.jar"));
        Check(result.Destination.EndsWith(".disabled")&&result.ReplacedFiles==1&&File.Exists(unknown)&&File.Exists(Path.Combine(f.Mods,"bundle.jar")),
            "Disabled state, unknown metadata or a larger multi-mod bundle was discarded.");
        string occupied=f.File("occupied.jar","different|1");
        bool refused=false;try{f.Install.Install(download,occupied);}catch(IOException){refused=true;}
        Check(refused&&File.ReadAllText(occupied)=="different|1"&&File.Exists(result.Destination),"An unrelated same-name target was overwritten.");
    }
    private static void Rollback() {
        using Fixture f=new(); string first=f.File("first.jar","same|1"),second=f.File("second.jar","same|2");
        string download=f.File("incoming.jar","same|3",false);using var cancel=new CancellationTokenSource();
        bool stopped=false;
        try { f.Install.Install(download,Path.Combine(f.Mods,"new.jar"),cancel.Token,(done,total)=> {
            if(Directory.GetDirectories(f.Mods,".pcl-mod-install-*").Length>0&&done==1)cancel.Cancel();
        }); } catch(OperationCanceledException){stopped=true;}
        Check(stopped&&File.ReadAllText(first)=="same|1"&&File.ReadAllText(second)=="same|2"&&Directory.GetFiles(f.Mods).Length==2&&Directory.GetDirectories(f.Mods).Length==0,
            "Canceled replacement lost original files or published the incoming version.");
    }
    private static void Duplicates() {
        string root=Path.GetTempPath(); string P(string name)=>Path.Combine(root,name);
        var files=new[]{
            new ModFileIdentity{Path=P("a.jar"),ProjectKey="CurseForge:123"},
            new ModFileIdentity{Path=P("b.jar"),ProjectKey="CurseForge:123"},
            new ModFileIdentity{Path=P("c.jar"),ProjectKey="Modrinth:123"},
            new ModFileIdentity{Path=P("d.jar"),RootIds=new[]{"library"}},
            new ModFileIdentity{Path=P("e.jar.disabled"),RootIds=new[]{"library"}},
            new ModFileIdentity{Path=P("unknown.jar")}
        };
        var duplicate=ModDuplicateRules.Find(files);
        Check(duplicate.SetEquals(new[]{P("a.jar"),P("b.jar"),P("d.jar"),P("e.jar.disabled")}),
            "Duplicate detection mixed platform IDs or inferred identity for unknown files.");
    }
    private static void VerifiedProject() {
        using Fixture f=new();string old=f.File("old.jar","old_id|1"),download=f.File("incoming.jar","new_id|2",false);
        var install=new ModFileInstall((path,_)=>File.ReadAllText(path).Split('|')[0].Split(','),(path,_)=>path==old);
        var result=install.Install(download,Path.Combine(f.Mods,"new.jar"));
        Check(result.ReplacedFiles==1&&!File.Exists(old),"An exact project proof could not bridge a root-ID rename.");
        string unknown=f.File("unknown-source.jar","unknown|3",false);
        var conservative=new ModFileInstall((path,_)=>path==unknown?null:new[]{"new_id"},(_,_)=>true);
        var saved=conservative.Install(unknown,Path.Combine(f.Mods,"unknown.jar"));
        Check(saved.ReplacedFiles==0&&File.Exists(result.Destination),"An unrecognized download deleted the known good version.");
    }
    private static void ConcurrentCommits() {
        using Fixture f=new();f.File("original.jar","same|1");string a=f.File("a.jar","same|2",false),b=f.File("b.jar","same|3",false);
        var first=Task.Run(()=>f.Install.Install(a,Path.Combine(f.Mods,"selected-a.jar")));
        var second=Task.Run(()=>f.Install.Install(b,Path.Combine(f.Mods,"selected-b.jar")));
        Task.WaitAll(first,second);
        Check(Directory.GetFiles(f.Mods).Length==1&&Directory.GetDirectories(f.Mods).Length==0,"Concurrent commits raced or left two active copies.");
    }
    private static void ChangedFile() {
        using Fixture f=new();string old=f.File("original.jar","same|1"),download=f.File("incoming.jar","same|2",false);bool edited=false,stopped=false;
        try { f.Install.Install(download,Path.Combine(f.Mods,"new.jar"),default,(done,total)=>{
            if(!edited){edited=true;File.WriteAllText(old,"other|external edit");}
        }); } catch(IOException){stopped=true;}
        Check(stopped&&File.ReadAllText(old)=="other|external edit"&&Directory.GetFiles(f.Mods).Length==1,"External edits were overwritten using an old identity check.");
    }
}
