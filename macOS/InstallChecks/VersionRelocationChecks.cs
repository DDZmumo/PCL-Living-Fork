// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckCloneIdentity(string root) {
        const string game = "1.21.11";
        string source = Directory.CreateDirectory(Under(root,"versions",game)).FullName;
        string path = Under(source,game+".json");
        string original = new JObject {["id"]=game,["mainClass"]=VanillaMain,["libraries"]=new JArray()}.ToString();
        File.WriteAllText(path,original);
        File.WriteAllText(Under(source,game+".jar"),"client");
        foreach (string name in new[]{"中文副本","1.12.2"}) {
            var request = new JObject {["root"]=root,["id"]=game,["name"]=name};
            await CloneInstance(request,default);
            var copy = ReadProfile(root,name);
            Require(copy.Json.Value<string>("id")==name && copy.Jar==name && copy.Game.VanillaName==game &&
                copy.Json.Value<string>("clientVersion")==game && File.ReadAllText(path)==original,
                "A clone inherited its display name as the Minecraft version or changed the original.");
            var scan = JObject.FromObject(await PackExport(new JObject {["root"]=root,["id"]=name,
                ["action"]="scan",["format"]="mmc"},default));
            Require(scan.Value<string>("minecraft")==game,"Prism export lost the source version.");
        }
        var parent = new JObject {["root"]=root,["id"]=game};
        _ = CheckInstanceRemoval(parent,default); // Independent copies do not depend on their origin.
        string child = Directory.CreateDirectory(Under(root,"versions","Child")).FullName;
        string manifest = Under(child,"Child.json");
        void Reference(string key,string id) =>
            File.WriteAllText(manifest,new JObject {["id"]="Child",[key]=id}.ToString());
        Reference("inheritsFrom",game);
        await Reject<IOException>(()=>Task.FromResult(CheckInstanceRemoval(parent,default)));
        await CloneInstance(new JObject {["root"]=root,["id"]="Child",["name"]="ChildCopy"},default);
        var childCopy = JObject.Parse(File.ReadAllText(Under(root,"versions/ChildCopy/ChildCopy.json")));
        Require(childCopy.Value<string>("inheritsFrom")==game && childCopy["clientVersion"]==null &&
            ReadProfile(root,"ChildCopy").Game.VanillaName==game,"Inherited clone was flattened.");
        Reference("jar","中文副本");
        var jar = new JObject {["root"]=root,["id"]="中文副本"};
        await Reject<IOException>(()=>Task.FromResult(CheckInstanceRemoval(jar,default)));
        Reference("jar","Child");
        _ = CheckInstanceRemoval(jar,default);
        _ = CheckInstanceRemoval(new JObject {["root"]=root,["id"]="Child"},default);
        Require(File.ReadAllText(path)==original,"Dependency checks changed the parent.");
        Console.WriteLine("PASS cloned vanilla version, Prism export, inherited clone and removal guards for parent and JAR");
    }

    private static async Task CheckVersionRelocation(string root,string java) {
        await CheckCloneIdentity(Directory.CreateDirectory(Under(root,"clone-checks")).FullName);
        const string oldId = "共享目录的独立副本",renamed = "迁移实例",targetId = "已迁移的独立版本";
        string from = Under(root,"versions",oldId);
        string target = Under(root,"versions",renamed);
        string sourceHistory = Directory.CreateDirectory(Under(root,".workbench",oldId)).FullName;
        File.WriteAllText(Under(sourceHistory,"marker"),"owned");
        string manifest = Under(from,oldId+".json");
        var data = JObject.Parse(File.ReadAllText(manifest));
        data["jar"] = oldId;
        File.WriteAllText(manifest,data.ToString());
        Directory.CreateDirectory(Under(from,oldId+"-natives"));
        var request = new JObject {["root"]=root,["id"]=oldId,["name"]=renamed,["shared"]=true};
        JObject Preview() {
            request["action"]="preview";
            var result=JObject.FromObject(RelocateInstance(request,default));
            request["action"]="apply";
            request["approved"]=true;
            request["proof"]=result["proof"];
            return result;
        }
        async Task Refuse() => await Reject<IOException>(()=>Task.FromResult(RelocateInstance(request,default)));
        _ = Preview();
        var identity = DirectoryBinding.Capture(from);
        request["approved"]=false;
        await Refuse();
        request["approved"]=true;
        File.WriteAllText(manifest,data.ToString()+"\n");
        await Refuse();
        Require(Directory.Exists(from) && !Directory.Exists(target),"Stale rename was committed.");
        string dependent = Directory.CreateDirectory(Under(root,"versions/depends")).FullName;
        File.WriteAllText(Under(dependent,"depends.json"),new JObject {["inheritsFrom"]=oldId}.ToString());
        await Reject<IOException>(()=>Task.FromResult(Preview()));
        Directory.Delete(dependent,true);
        Directory.CreateDirectory(target);
        await Reject<IOException>(()=>Task.FromResult(Preview()));
        Directory.Delete(target);
        _ = Preview();
        string linked = Under(sourceHistory,"unsafe-member");
        File.CreateSymbolicLink(linked,Under(root,"options.txt"));
        await Refuse();
        Require(Directory.Exists(from) && File.Exists(manifest) && File.Exists(Under(from,oldId+".jar")) &&
            !File.Exists(Under(from,renamed+".json")) && !Directory.Exists(target),"History failure did not roll back rename.");
        File.Delete(linked);
        _ = Preview();
        _ = RelocateInstance(request,default);
        Require(!Directory.Exists(from) && DirectoryBinding.Capture(target) with {Path=from} == identity &&
            File.Exists(Under(target,renamed+".jar")) && Directory.Exists(Under(target,renamed+"-natives")) &&
            File.Exists(Under(root,".workbench",renamed,"marker")) && !Directory.Exists(sourceHistory) &&
            File.Exists(Under(root,"mods/root.jar.disabled")) && ReadProfile(root,renamed).Game.VanillaName == "1.21.1" &&
            ReadProfile(root,renamed).Jar == renamed,"Rename lost identity, base version, shared data or history.");
        _ = CheckFiles(root,ReadProfile(root,renamed),true);

        string? secondVolume = Environment.GetEnvironmentVariable("PCLLF_TEST_RELOCATION_VOLUME");
        string location = string.IsNullOrEmpty(secondVolume) ? Path.GetDirectoryName(root)! :
            Root(new JObject {["root"]=secondVolume});
        string other = Directory.CreateDirectory(Under(location,"另一游戏目录-"+Guid.NewGuid().ToString("N"))).FullName;
        var destination = DirectoryBinding.Capture(other);
        request["destination"] = new JObject {["root"]=other,["device"]=destination.Device,["inode"]=destination.Inode};
        request["id"] = renamed;
        request["name"] = targetId;
        await Reject<IOException>(()=>Task.FromResult(Preview()));
        request["shared"]=false;
        var move = Preview();
        Require(move.Value<int>("files") > 3 && move.Value<int>("libraries") >= 3 &&
            !Directory.EnumerateFileSystemEntries(other).Any(),"Move preview modified target or missed dependencies.");
        string options = Under(target,"options.txt");
        File.AppendAllText(options,"user.setting:unchanged\n");
        await Refuse();
        _ = Preview();
        await Reject<OperationCanceledException>(()=>Task.FromResult(RelocateInstance(request,new CancellationToken(true))));
        string alias = Under(target,"test-link");
        File.CreateSymbolicLink(alias,Under(root,"private.txt"));
        await Refuse();
        File.Delete(alias);
        Directory.CreateDirectory(Under(other,"versions"));
        Directory.CreateDirectory(Under(other,"assets/indexes"));
        var collision = Under(other,"assets/indexes/17.json");
        File.WriteAllText(collision,"keep");
        await Reject<IOException>(()=>Task.FromResult(Preview()));
        Require(File.ReadAllText(collision) == "keep" && Directory.Exists(target),"Existing support file was overwritten.");
        File.Delete(collision);
        _ = Preview();
        var result = JObject.FromObject(RelocateInstance(request,default));
        string moved = Under(other,"versions",targetId);
        string backup = result.Value<string>("retained")!;
        Require(!Directory.Exists(target) && Directory.Exists(backup) &&
            File.ReadAllText(Under(moved,"options.txt")) == File.ReadAllText(Under(backup,"options.txt")) &&
            File.Exists(Under(moved,"saves/shared-world/level.dat")) && File.Exists(Under(other,".workbench",targetId,"marker")) &&
            !File.Exists(Under(other,"private.txt")) && File.Exists(Under(backup,renamed+".json")),
            "Cross-library copy lost game data or original safety copy.");
        var args = new JObject {["root"]=other,["id"]=targetId,["java"]=java,["demo"]=true,
            ["player"]="Player",["uuid"]=Guid.Empty.ToString("N"),
            ["scratch"]=Directory.CreateDirectory(Under(other,"scratch")).FullName};
        Require(JObject.FromObject(Launch(args)).Value<string>("workingDirectory") == moved &&
            !Directory.EnumerateDirectories(Under(other,"versions"),".pcl-*").Any(),"Relocated game failed preflight.");
        Console.WriteLine("PASS folder rename, history rollback, dependency/identity guards, cross-library migration and launch plan");
        if (!string.IsNullOrEmpty(secondVolume)) {
            Require(DirectoryBinding.Capture(root).Device != destination.Device,"A second volume was requested but not used.");
            Console.WriteLine("PASS migration across physical volumes; case-sensitive target: "+CaseSensitive(other));
            destination.Verify();
            Directory.Delete(other,true);
        }
    }
}
