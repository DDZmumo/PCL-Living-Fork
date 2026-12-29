// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private static void CheckHistoryMove(string root) {
        string source = Under(root,"versions","Before"), dest = Under(root,"versions","After");
        Directory.CreateDirectory(Under(source,"saves","W"));
        File.WriteAllText(Under(source,"saves/W/level.dat"),"world");
        File.WriteAllText(Under(source,"Before.json"),"""{"id":"Before","clientVersion":"1.21.4","libraries":[]}""");
        File.WriteAllText(Under(source,"Before.jar"),"client");
        var input = new JObject {["root"]=root,["id"]="Before"};
        var token = CancellationToken.None;
        string world = Backups(root,source).CaptureWorld(source,"W","手动备份",0,token);
        string point = NewHistory(input).CaptureInstance(source,"manual",token);
        ValidateInstanceRelocation(root,"Before",root,"After");
        PublishDirectory(source,dest);
        File.Move(Under(dest,"Before.json"),Under(dest,"After.json"));
        File.Move(Under(dest,"Before.jar"),Under(dest,"After.jar"));
        try {
            RelocateInstanceHistory(root,"Before",root,"After",new CancellationToken(true));
            throw new Exception("Canceled history move succeeded");
        } catch(OperationCanceledException) {}
        if (Path.Exists(Under(root,".workbench/After")) || !Directory.Exists(Under(root,".workbench/Before")))
            throw new Exception("Canceled relocation moved original data");
        RelocateInstanceHistory(root,"Before",root,"After",token);
        input["id"]="After";
        var history=NewHistory(input);
        var migrated=history.Points(dest).Single();
        if (migrated.Value<string>("id")!=point || migrated.Value<string>("gameRoot")!=dest ||
            migrated["files"]?["v/Before.jar"]!=null || migrated["files"]?["v/After.jar"]==null)
            throw new Exception("Migrated version name invalid");
        string file=history.FindArchiveObject(dest,migrated["files"]?["v/After.json"]?.ToString())!;
        if (JObject.Parse(File.ReadAllText(file)).Value<string>("id")!="After")
            throw new Exception("Old version id embedded in relocated manifest");
        var engine=Backups(root,dest);
        if (engine.Metadata(dest,world).Value<string>("gameFolder") != dest)
            throw new Exception("Moved world backup has stale target");
        File.WriteAllText(Under(dest,"After.jar"),"different");
        history.Restore(dest,dest,root,point,token);
        if (File.Exists(Under(dest,"Before.jar")) || File.ReadAllText(Under(dest,"After.jar"))!="client")
            throw new Exception("Wrong client restored after move");
        Console.WriteLine("PASS environment and world backup relocation, cancellation, retargeted manifest and restore");
    }
}
