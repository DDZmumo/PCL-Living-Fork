// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal void HostedPackFile(string path) {
            const string url = "https://cdn.modrinth.com/data/RemoteAsset/versions/First/example.jar";
            byte[] bytes = data[url] = File.ReadAllBytes(path);
            string hash = Digest(bytes);
            var payload = JObject.FromObject(new {
                id="First",project_id="RemoteAsset",status="listed",version_number="1",
                files=new[] { new {filename="example.jar",url,size=bytes.Length,primary=true,
                    hashes=new {sha1=hash,sha512=Convert.ToHexStringLower(SHA512.HashData(bytes))}}}
            });
            Add("https://api.modrinth.com/v2/version_files",new JObject { [hash]=payload }.ToString());
        }
    }

    private static async Task CheckPackExport(string root) {
        string instance = Under(root,"versions","Prism");
        var source = new JObject {["root"]=root,["id"]="Prism"};
        var restore = (JObject)source.DeepClone();
        restore["point"]=ReadInstanceHistory(source).First(point=>point.Value<string>("label")=="修改游戏组件前")["id"];
        restore["action"]="details";
        restore["proof"]=JObject.FromObject(InstanceHistory(restore,default))["proof"];
        restore["action"]="restore";restore["approved"]=true;
        InstanceHistory(restore,default);
        Require(ReadProfile(root,"Prism").Fabric=="0.20.1","Converted Prism runtime not restored.");
        Directory.CreateDirectory(Under(instance,"mods"));
        string jar = Under(instance,"mods/example.jar");
        PackageFixture(jar,("fabric.mod.json","""{"schemaVersion":1,"id":"sample","version":"1"}"""));
        Server.HostedPackFile(jar);
        File.WriteAllText(Under(instance,"config/accounts.json"),"secret");
        File.WriteAllText(Under(instance,"config/client.key"),"key");
        string external = Under(root,"private-credentials");
        File.WriteAllText(external,"do not export");
        File.CreateSymbolicLink(Under(instance,"config/link.cfg"),external);
        Directory.CreateDirectory(Under(instance,"saves/World"));
        File.WriteAllText(Under(instance,"saves/World/level.dat"),"world");
        string output = Directory.CreateDirectory(Under(root,"exported")).FullName;
        JObject Destination(string path) {
            var dir = DirectoryBinding.Capture(path);
            return new JObject {["root"]=path,["device"]=dir.Device,["inode"]=dir.Inode};
        }
        var args = new JObject {["root"]=root,["id"]="Prism",["action"]="scan",["destination"]=Destination(output),
            ["title"]="导出测试",["version"]="1.0",["author"]="Fixture",["summary"]="round trip"};
        async Task<JObject> Call(string action,CancellationToken ct = default) {
            args["action"] = action;
            return JObject.FromObject(await PackExport(args,ct));
        }
        var scan = await Call("scan");
        var files = scan["files"]!.OfType<JObject>().ToList();
        Require(files.Count==3 && files.All(file=>!file["path"]!.ToString().Contains("accounts")) &&
            scan.Value<int>("omitted")>=3, "Secret, link or unsupported export inclusion: "+scan);
        args["signature"]=scan["signature"];
        args["files"]=new JArray(files.Where(file=>file.Value<string>("group")!="saves").Select(file=>file.Value<int>("id")));
        foreach (string format in new[] {"mmc","mcbbs","curseforge","modrinth"}) {
            string name = "pack-"+format+(format=="modrinth"?".mrpack":".zip");
            args["format"]=format;args["name"]=name;
            args["hosted"]=format=="modrinth";
            var preview = await Call("preview");
            Require(preview.Value<int>("count")==2 && preview.Value<int>("references")== (format=="modrinth"?1:0),
                "Unexpected hosted export mapping.");
            args["proof"]=preview["proof"];args["approved"]=true;
            if (format=="mmc") {
                await Reject<IOException>(()=>Call("export"));
                args["includeLocal"]=true;
                args["destination"]=Destination(instance);
                await Reject<IOException>(()=>Call("export"));
                args["destination"]=Destination(output);
            }
            await Call("export");
            await Reject<IOException>(()=>Call("export"));
            string archive = Under(output,name);
            using (var zip = ZipFile.OpenRead(archive)) {
                Require(!zip.Entries.Any(entry=>new[] {"saves/","PCL/","assets/","libraries/","accounts.","link.cfg","client.key"}
                    .Any(segment=>entry.FullName.Contains(segment,StringComparison.OrdinalIgnoreCase))),
                    "Export contained a private file.");
                Require(zip.Entries.Any(entry=>entry.FullName.EndsWith("example.jar"))==(format!="modrinth"),
                    "Hosted files should be represented in the index only.");
            }
            string id = "回读-"+format;
            var request = new JObject {["root"]=root,["name"]=id,["archive"]=archive,["action"]="preview"};
            request["digest"]=JObject.FromObject(await Modpack(request,default))["digest"];
            request["action"]="install";
            await Modpack(request,default);
            string imported = Under(root,"versions",id);
            Require(ReadProfile(root,id).Fabric=="0.20.1" && File.ReadAllText(Under(imported,"config/sample.cfg"))=="setting" &&
                File.ReadAllBytes(Under(imported,"mods/example.jar")).SequenceEqual(File.ReadAllBytes(jar)),
                "Exported pack failed to round trip: "+format);
        }
        args["name"]="new.mrpack";
        File.WriteAllText(Under(instance,"config/sample.cfg"),"changed");
        await Reject<IOException>(()=>Call("export"));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Reject<OperationCanceledException>(()=>Call("scan",stop.Token));
        Require(Directory.EnumerateFiles(output).Count()==4 && File.ReadAllText(external)=="do not export",
            "Stale export published or external file changed.");
        Console.WriteLine("Prism component rollback, local exports, Modrinth links, four reimports, private files, links and overwrite checks passed.");
    }
}
