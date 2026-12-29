// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckOptiFabric(string root) {
        const string id = "Fabric 双组件";
        string path = Under(root,"bridge.jar");
        void Write(string loader) => PackageFixture(path,("fabric.mod.json",new JObject {
            ["schemaVersion"]=1,["id"]="optifabric",["version"]="1.0.0",["environment"]="client",
            ["depends"]=new JObject {["fabricloader"]=loader,["minecraft"]="1.21.1"}
        }.ToString()));
        var selection = new JObject {["id"]="1.21.1",["loader"]="optifabric",["loaderVersion"]="0.20.1",["file"]=path};
        Write(">=1.0.0");
        await Reject<IOException>(()=>LoaderVersions(selection,default));
        Write(">=0.16.0");
        var choice = JObject.FromObject(await LoaderVersions(selection,default))["versions"]!.Single();
        var install = new JObject {["root"]=root,["id"]="1.21.1",["loader"]="fabric",["loaderVersion"]="0.20.1",
            ["fabricApi"]="Fixture1",["optiFine"]=TestOptiFine,["name"]=id,["acceptInstaller"]=true,
            ["optiFabric"]=new JObject {["file"]=path,["digest"]=choice["digest"]}};
        string original = OptiFinePins.Value[TestOptiFine];
        try {
            OptiFinePins.Value[TestOptiFine]=Server.SetOptiFine(false);
            byte[] trusted = File.ReadAllBytes(path);
            Write(">=0.15.0");
            await Reject<IOException>(()=>Install(install,default));
            Require(!Directory.Exists(Under(root,"versions",id)), "Changed local bridge was installed.");
            File.WriteAllBytes(path,trusted);
            await Install(install,default);
            string folder = Under(root,"versions",id);
            var owned = OwnedComponents(folder);
            Require(owned?.OptiFabricVersion=="1.0.0" && owned.OptiFineEntry != null && owned.FabricApiVersion != null &&
                Directory.EnumerateFiles(Under(folder,"mods"),"*.jar").Count()==3,
                "Fabric API and OptiFabric must remain independently tracked.");
            var edit = new JObject {["root"]=root,["id"]=id,["action"]="status"};
            var snapshot = JObject.FromObject(await Components(edit,default));
            Require(snapshot.Value<string>("bridge")=="1.0.0" && snapshot["managed"]!.Count()==3,
                "Missing bridge in component inventory.");
            edit["minecraft"]="1.21.1";edit["loader"]="fabric";edit["loaderVersion"]="0.20.1";
            edit["signature"]=snapshot["signature"];edit["optiFine"]=TestOptiFine;edit["keepBridge"]=true;
            edit["acceptInstaller"]=true;
            edit["action"]="preview";edit["preview"]=JObject.FromObject(await Components(edit,default))["preview"];
            edit["action"]="apply";
            await Components(edit,default);
            Require(OwnedComponents(folder)?.FabricApiVersion==null && OwnedComponents(folder)?.OptiFabricVersion=="1.0.0" &&
                Directory.EnumerateFiles(Under(folder,"mods"),"*.jar").Count()==2,"Removal lost selected bridge.");
            await Repair(edit,default);
            var cfKey = Guid.NewGuid().ToString("N");
            const string source="https://edge.forgecdn.net/files/1234/567/optifabric-1.0.0.jar";
            string hash = Convert.ToHexStringLower(SHA1.HashData(trusted));
            var file = JObject.FromObject(new {
                id=1234567,gameId=432,modId=322385,isAvailable=true,fileName="optifabric-1.0.0.jar",displayName="OptiFabric 1.0",
                fileDate="2024-08-08T12:24:45Z",fileLength=trusted.Length,downloadCount=5,releaseType=1,downloadUrl=source,
                hashes=new[]{new {value=hash,algo=1}},gameVersions=new[]{"1.21.1","Fabric"},dependencies=Array.Empty<object>()
            });
            Server.Override=(url,_)=>{
                object? result = url switch {
                    CurseOrigin+"mods/"+OptiFabricProject => new {data=new {id=322385,gameId=432,classId=6,
                        isAvailable=true,allowModDistribution=true}},
                    CurseOrigin+"mods/"+OptiFabricProject+"/files/1234567" => new {data=file},
                    _ when url.StartsWith(CurseOrigin+"mods/"+OptiFabricProject+"/files?",StringComparison.Ordinal)
                        => new {data=new[]{file},pagination=new {totalCount=1}},
                    _ => null
                };
                if (url != source && result == null) return null;
                byte[] body = url==source ? trusted:Encoding.UTF8.GetBytes(JObject.FromObject(result!).ToString());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new ByteArrayContent(body)});
            };
            selection.Remove("file");
            selection["curseForgeKey"]=cfKey;
            var release=JObject.FromObject(await LoaderVersions(selection,default))["versions"]!.Single();
            Require(release.Value<string>("id")=="1234567" && release.Value<string>("digest")==hash,"OptiFabric platform filter.");
            install["name"]="平台 OptiFabric";install["curseForgeKey"]=cfKey;
            install["optiFabric"]=new JObject {["id"]=release["id"],["digest"]=hash};
            await Install(install,default);
            Require(OwnedComponents(Under(root,"versions/平台 OptiFabric"))?.OptiFabricVersion=="1.0.0",
                "Platform bridge was not verified.");
        } finally {
            Server.Override=null;
            OptiFinePins.Value[TestOptiFine]=original;
        }
        Console.WriteLine("PASS local and simulated CurseForge OptiFabric, Fabric API co-install, component edit, repair and tamper rejection");
    }
}
