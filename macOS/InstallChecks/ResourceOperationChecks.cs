// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckResourceOperations(string temporary) {
        string root = Directory.CreateDirectory(Under(temporary,"resource-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            string version = Directory.CreateDirectory(Under(root,"versions","Files")).FullName;
            File.WriteAllText(Under(version,"Files.json"),"{}");
            string Make(string relative) => Directory.CreateDirectory(Under(version,relative)).FullName;
            JObject Query(string kind) => new() {["root"]=root,["id"]="Files",["kind"]=kind};
            static JObject Pick(JObject request,string name) {
                var item = JObject.FromObject(LocalResources(request,default))["items"]!.Single(row=>row.Value<string>("id") == name);
                var result = (JObject)request.DeepClone();
                result["file"] = item["id"];
                result["stamp"] = item["stamp"];
                return result;
            }
            static void Change(JObject item,string next) {
                item["name"] = next;
                Require(JObject.FromObject(RenameResource(item,default)).Value<string>("id") == next,"Wrong renamed file.");
            }
            static JObject Component(string path) {
                var identity = DirectoryBinding.Capture(path);
                return new JObject {["file"]=Path.GetFileName(path),["device"]=identity.Device,["inode"]=identity.Inode};
            }
            string shots = Make("screenshots");
            var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a83sAAAAASUVORK5CYII=");
            File.WriteAllBytes(Under(shots,"day.png"),image);
            var screen = Pick(Query("screenshots"),"day.png");
            await Reject<IOException>(()=>Task.Run(()=>Change(screen,"../day.png")));
            await Reject<IOException>(()=>Task.Run(()=>Change(screen,"day.command")));
            Change(screen,"Day.png");
            Require(Directory.GetFiles(shots).Single() == Under(shots,"Day.png"),"Case-only rename failed.");
            if (CaseSensitive(shots)) {
                File.WriteAllBytes(Under(shots,"day.png"),image);
                var before = Pick(Query("screenshots"),"Day.png");
                await Reject<IOException>(()=>Task.Run(()=>Change(before,"day.png")));
                Require(Directory.GetFiles(shots).Length == 2,"Folded case-sensitive screenshots.");
            }
            var export = Query("screenshots");
            var output = DirectoryBinding.Capture(Make("export"));
            export["files"] = new JArray(Pick(export,"Day.png"));
            export["destination"] = new JObject {["root"]=output.Path,["device"]=output.Device,["inode"]=output.Inode};
            export["outputName"] = "另存图片.png";
            _ = await ExportResources(export,default);
            Require(File.ReadAllBytes(Under(output.Path,"另存图片.png")).SequenceEqual(image),"Single export bytes changed.");
            await Reject<IOException>(()=>ExportResources(export,default));
            export["outputName"]="other.command";
            await Reject<IOException>(()=>ExportResources(export,default));
            var inspect = Pick(Query("screenshots"),"Day.png");
            File.WriteAllText(Under(shots,"Day.png"),"changed");
            await Reject<IOException>(()=>Task.Run(()=>Change(inspect,"other.png")));
            export["files"] = new JArray(Pick(export,"Day.png"));
            export["openImage"] = true;
            await Reject<IOException>(()=>Task.FromResult(LocalFolder(export)));

            string packs = Make("resourcepacks");
            string locked = Under(packs,"one.zip.disabled");
            File.WriteAllText(locked,"zip");
            ResourceUpdateLocks.SetLocked([locked],true);
            var selected = Pick(Query("packs"),"one.zip.disabled");
            await Reject<IOException>(()=>Task.Run(()=>Change(selected,"other.zip")));
            Change(selected,"other.zip.disabled");
            Require(!ResourceUpdateLocks.IsLocked(locked) && ResourceUpdateLocks.IsLocked(Under(packs,"other.zip.disabled")),
                "Renaming a disabled file lost the update lock.");
            string world = Make("saves/World");
            File.WriteAllText(Under(world,"level.dat"),"level");
            Change(Pick(Query("worlds"),"World"),"新目录");
            Require(File.ReadAllText(Under(version,"saves/新目录/level.dat")) == "level","Renaming a folder changed game data.");

            string group = Make("schematics/家");
            string child = Make("schematics/家/红石");
            var nested = Query("schematics");
            nested["folders"] = new JArray(Component(group),Component(child));
            nested["source"] = Under(root,"machine.schem");
            File.WriteAllBytes(nested.Value<string>("source")!,[10,0,0,0]);
            _ = await LocalImport(nested,default);
            var machine = Pick(nested,"machine.schem");
            Change(machine,"电梯.schem");
            Require(File.Exists(Under(child,"电梯.schem")),"Nested import or rename wrote to parent.");
            var outside = Query("packs");
            outside["folders"] = nested["folders"]!.DeepClone();
            await Reject<IOException>(()=>Task.FromResult(LocalResources(outside,default)));
            Directory.Move(child,Under(group,"moved"));
            Directory.CreateDirectory(child);
            await Reject<IOException>(()=>Task.FromResult(LocalResources(nested,default)));
            Directory.Delete(child);
            Directory.CreateSymbolicLink(child,Under(group,"moved"));
            await Reject<IOException>(()=>Task.FromResult(LocalResources(nested,default)));
            Console.WriteLine("PASS resource rename, image open guard, Save As, update lock, nested schematic and stale folder checks (case-sensitive: "+
                              CaseSensitive(shots)+")");
        } finally {Directory.Delete(root,true);}
    }
}
