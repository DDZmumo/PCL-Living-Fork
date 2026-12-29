// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckGameCleanup(string root) {
        string folder = Directory.CreateDirectory(Under(root,"versions/Cleanup")).FullName;
        string Make(string name,bool recent = false) {
            string path = Under(folder,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,"{}");
            if (!recent) File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-40));
            return path;
        }
        string[] protectedFiles = [
            Make("Cleanup.json"),Make("saves/world/level.dat"),Make("logs/latest.log"),Make("logs/MyNotes.txt"),
            Make("logs/yesterday.log.gz",true),Make("crash-reports/keep.txt"),Make("hs_err_pid10.hprof"),
            Make("debug/important.json"),Make("Cleanup-natives/work.txt"),Make("mods/user.jar")
        ];
        string archived = Make("logs/2026-02-18-1.log.gz");
        string crash = Make("crash-reports/crash-2026-02-18-client.txt");
        string mixin = Make(".mixin.out/a/b/temp.class");
        string native = Make("Cleanup-natives/old.dylib");
        string linked = Under(folder,"logs/symlink.log");
        File.CreateSymbolicLink(linked,protectedFiles[1]);
        var request = new JObject {["root"]=root,["id"]="Cleanup",["days"]=30};
        var preview = JObject.FromObject(GameCleanup(request,default));
        Require(preview.Value<int>("skipped") >= 1 && preview["groups"]!.Count()==4 &&
            new[]{archived,crash,mixin,native}.All(File.Exists),"Incorrect game cleanup candidates.");
        var selected = preview["groups"]!.Where(g=>g.Value<string>("kind") is "logs" or "crash").ToArray();
        request["groups"] = new JArray(selected.Select(g=>g["id"]));
        request["action"] = "stage";
        await Reject<IOException>(()=>Task.FromResult(GameCleanup(request,default)));
        request["approved"] = true;
        File.AppendAllText(archived,"new lines");
        await Reject<IOException>(()=>Task.FromResult(GameCleanup(request,default)));
        Require(File.Exists(crash) && File.Exists(archived),"Stale cleanup moved a file.");
        File.SetLastWriteTimeUtc(archived,DateTime.UtcNow.AddDays(-40));
        request["action"] = "preview";
        preview = JObject.FromObject(GameCleanup(request,default));
        request["action"] = "stage";
        request["groups"] = new JArray(preview["groups"]!.Where(g=>g.Value<string>("kind") is "logs" or "crash")
            .Select(g=>g["id"]));
        await Reject<OperationCanceledException>(()=>Task.FromResult(GameCleanup(request,new CancellationToken(true))));
        var staged = JObject.FromObject(GameCleanup(request,default));
        string result = staged.Value<string>("path")!;
        Require(staged.Value<int>("count")==2 && !File.Exists(archived) && !File.Exists(crash) &&
            File.Exists(Under(result,Path.GetRelativePath(root,archived))) && File.Exists(Under(result,Path.GetRelativePath(root,crash))) &&
            File.Exists(native) && File.Exists(mixin) && protectedFiles.All(File.Exists) && new FileInfo(linked).LinkTarget != null,
            "Cleanup touched an unselected, recent, linked or personal file.");
        File.Delete(linked);
        Console.WriteLine("PASS game cleanup preview, dates, category choices, identity, stale plan and reversible staging");
    }
}
