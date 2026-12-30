// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal JObject PackReleaseMetadata(string archive) {
            const string project = "MacPack", version = "Revision2";
            const string url = "https://cdn.modrinth.com/data/MacPack/versions/Revision2/second.mrpack";
            byte[] bytes = data[url] = File.ReadAllBytes(archive);
            var release = JObject.FromObject(new {
                id=version,project_id=project,status="listed",name="Online fixture",version_number="2",
                version_type="release",date_published="2024-11-01T01:02:03Z",downloads=23,
                game_versions=new[]{"1.21.1","1.21","1.20.6","1.20.1"},loaders=new[]{"fabric"},
                files=new[] {new {
                    filename="second.mrpack",url,primary=true,size=bytes.Length,
                    hashes=new {sha1=Digest(bytes),sha512=Convert.ToHexStringLower(SHA512.HashData(bytes))}
                }}
            });
            Add("https://api.modrinth.com/v2/project/"+project+"/version",new JArray(release).ToString());
            Add("https://api.modrinth.com/v2/version/"+version,release.ToString());
            return release;
        }
    }

    private static async Task CheckPackUpdate(string root) {
        const string id = "整包升级测试";
        string old = Under(root,"previous.mrpack"), next = Under(root,"next.mrpack");
        string Make(string version, bool fabric, params JObject[] files) {
            var dependencies = new JObject {["minecraft"]="1.21.1"};
            if (fabric) dependencies["fabric-loader"]="0.20.1";
            return new JObject {
                ["formatVersion"]=1,["game"]="minecraft",["name"]="升级测试",["versionId"]=version,
                ["dependencies"]=dependencies,["files"]=new JArray(files)
            }.ToString();
        }
        PackageFixture(old,("modrinth.index.json",Make("1",false)),
            ("overrides/config/demo.json","""{"conflict":1,"personal":1,"author":1}"""),
            ("overrides/config/local.cfg","old"),("overrides/config/obsolete.cfg","old"),
            ("overrides/saves/World/level.dat","keep"),("overrides/options.txt","fov:1"));
        var install = new JObject {["root"]=root,["name"]=id,["archive"]=old,["action"]="preview"};
        install["digest"] = JObject.FromObject(await Modpack(install,default))["digest"];
        install["action"]="install";
        await Modpack(install,default);
        string folder = Under(root,"versions",id);
        string data = Under(folder,"config/demo.json"), local = Under(folder,"config/local.cfg");
        string personal = """{"conflict":2,"personal":2,"author":1}""";
        File.WriteAllText(data,personal);
        File.WriteAllText(local,"personal");
        File.WriteAllText(Under(folder,"config/extra.cfg"),"personal extra");
        var remote = Server.PackDownload("config/remote.cfg","online");
        PackageFixture(next,("modrinth.index.json",Make("2",true,remote)),
            ("overrides/config/demo.json","""{"conflict":3,"personal":1,"author":3}"""),
            ("overrides/config/local.cfg","updated"),("overrides/config/new.cfg","new"),
            ("overrides/saves/World/level.dat","replace"),("overrides/options.txt","fov:2"));
        string cache = Directory.CreateDirectory(Under(root,"PCLLF-review-"+Guid.NewGuid().ToString("D"))).FullName;
        var identity = DirectoryBinding.Capture(cache);
        var input = new JObject {["root"]=root,["id"]=id,["archive"]=next,
            ["cache"]=new JObject {["root"]=cache,["device"]=identity.Device,["inode"]=identity.Inode}};
        async Task<JObject> Update(string action) {
            input["action"]=action;
            return JObject.FromObject(await PackUpdate(input,default));
        }
        Require(!(await Update("status")).Value<bool>("needsOriginal"), "Valid baseline not recognized.");
        var preview = await Update("preview");
        var changes = preview["changes"]!.OfType<JObject>().ToDictionary(row=>row["path"]!.ToString());
        Require(preview.Value<bool>("runtime") && !preview.Value<bool>("requiresInstaller") &&
            preview.Value<int>("skippedCount")==1 && changes["config/demo.json"]["keys"]!.Count()==1 &&
            changes["config/local.cfg"].Value<bool>("canChoose") && !changes["config/local.cfg"].Value<bool>("chosen") &&
            !changes["options.txt"].Value<bool>("chosen") && File.ReadAllText(data)==personal,
            "Lost merge, personal overrides, private save protection or runtime delta: "+preview);
        Require(ReadInstanceHistory(input).Length==0,"Preview wrote a live restore point.");
        input["proof"]=preview["proof"];
        await Reject<IOException>(()=>Update("apply"));
        input["approved"]=true;
        File.AppendAllText(local,"!");
        await Reject<IOException>(()=>Update("apply"));
        File.WriteAllText(local,"personal");
        input["choices"]=new JArray(new JObject {["id"]=changes["config/extra.cfg"]["id"],["chosen"]=true});
        await Reject<IOException>(()=>Update("apply"));
        input["choices"]=new JArray(new JObject {["id"]=changes["config/demo.json"]["id"],["keys"]=new JArray(0)});
        await Update("review");
        var result = await Update("apply");
        var merged = JObject.Parse(File.ReadAllText(data));
        Require(merged.Value<int>("conflict")==3 && merged.Value<int>("author")==3 && merged.Value<int>("personal")==2 &&
            File.ReadAllText(local)=="personal" && !File.Exists(Under(folder,"config/obsolete.cfg")) &&
            File.ReadAllText(Under(folder,"config/remote.cfg"))=="online" &&
            File.ReadAllText(Under(folder,"config/new.cfg"))=="new" && File.ReadAllText(Under(folder,"config/extra.cfg"))=="personal extra" &&
            File.ReadAllText(Under(folder,"saves/World/level.dat"))=="keep" && File.ReadAllText(Under(folder,"options.txt"))=="fov:1" &&
            ReadProfile(root,id).Fabric=="0.20.1" && (await Update("status")).Value<string>("version")=="2",
            "Pack update did not preserve personal files or apply the confirmed changes.");
        var restore = new JObject {["root"]=root,["id"]=id,["point"]=result["point"],["action"]="details"};
        var details = JObject.FromObject(InstanceHistory(restore,default));
        Require(details.Value<int>("changeCount")>=4,"Update history did not include the changes.");
        restore["proof"]=details["proof"];restore["action"]="restore";restore["approved"]=true;
        InstanceHistory(restore,default);
        Require(File.ReadAllText(data)==personal && !File.Exists(Under(folder,"config/new.cfg")) &&
            File.ReadAllText(Under(folder,"config/obsolete.cfg"))=="old" && ReadProfile(root,id).Fabric==null &&
            (await Update("status")).Value<string>("version")=="1","Restore point did not roll back package changes.");

        File.Delete(Under(folder,"PCL/ModpackOrigin.json"));
        Require((await Update("status")).Value<bool>("needsOriginal"),"Missing author baseline not detected.");
        await Reject<IOException>(()=>Update("preview"));
        input["original"]=next;
        await Reject<IOException>(()=>Update("preview"));
        input["original"]=old;
        input.Remove("choices");
        input.Remove("proof");
        preview = await Update("preview");
        Require(preview.Value<string>("version")=="2","Original package repair failed.");
        string blob = Directory.EnumerateFiles(cache,"*.blob").Single();
        File.WriteAllText(blob,"tampered");
        await Reject<IOException>(()=>Update("preview"));
        File.Delete(blob);
        var model = Server.PackReleaseMetadata(next);
        var search = new JObject {["project"]=model["project_id"]};
        var available = JObject.FromObject(await PackSearch(search,default))["versions"]!.Single();
        Require(available.Value<string>("minecraft")!.Split(", ").Contains("1.20.1"),
            "Pack details dropped a supported version after the first three labels.");
        string download = Directory.CreateDirectory(Under(root,"PCLLF-pack-"+Guid.NewGuid().ToString("D"))).FullName;
        search["revision"]=available["id"];search["sha512"]=available["sha512"];search["root"]=download;
        var archive = JObject.FromObject(await PackFile(search,default));
        input["archive"]=Under(download,archive["id"]!.ToString());
        input["project"]=model["project_id"]; input["revision"]=model["id"];
        input["proof"]=(await Update("preview"))["proof"];
        await Update("apply");
        var status = await Update("status");
        Require(status.Value<string>("project")=="MacPack" && status.Value<string>("revision")=="Revision2" &&
            !status.Value<bool>("needsOriginal"),"Missing verified platform origin.");
        input.Remove("original");
        input.Remove("project");
        input.Remove("revision");
        input["shared"]=true;
        await Reject<IOException>(()=>Update("preview"));
        Console.WriteLine("Local & online package upgrade, review, key merge, baseline recovery, component change and full rollback passed.");
    }
}
