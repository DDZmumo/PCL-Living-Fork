// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal void ApiMetadata(string loader) {
            const string name = "fabric-api-1.0.0+1.21.1.jar";
            const string source = "https://cdn.modrinth.com/data/P7dR8mSH/versions/Fixture1/" + name;
            using var content = new MemoryStream();
            using (var archive = new ZipArchive(content,ZipArchiveMode.Create,true)) {
                using var file = archive.CreateEntry("fabric.mod.json").Open();
                file.Write(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new {
                    schemaVersion=1,id="fabric-api",version="1.0.0+1.21.1",depends=new {fabricloader=loader}
                })));
            }
            var bytes = data[source] = content.ToArray();
            Add("https://api.modrinth.com/v2/project/P7dR8mSH/version?game_versions=%5B%221.21.1%22%5D&loaders=%5B%22fabric%22%5D",
                JsonConvert.SerializeObject(new[] {new {
                    id="Fixture1",project_id=FabricApiProject,status="listed",version_number="1.0.0+1.21.1",
                    name="Fabric API",version_type="release",date_published="2024-08-08T12:24:45Z",downloads=12,
                    loaders=new[] {"fabric"},game_versions=new[]{"1.21.1"},
                    files=new[] {new {
                        filename=name,url=source,size=bytes.Length,primary=true,
                        hashes=new {sha1=Digest(bytes),sha512=Convert.ToHexStringLower(SHA512.HashData(bytes))}
                    }}
                } }));
        }
    }

    private static async Task CheckVersionOptions(string root) {
        var export = new JObject {["root"]=root,["id"]="1.21.1",["name"]="本地副本.jar"};
        await SaveVersion(export,default);
        await Reject<IOException>(() => SaveVersion(export,default));
        Require(File.ReadAllText(Under(root,"本地副本.jar")) == "client","Vanilla JAR saved with wrong content.");
        var request = new JObject {["root"]=root,["id"]="1.21.1",["name"]="FabricApiTest",
            ["loader"]="fabric",["loaderVersion"]="0.20.1",["fabricApi"]="Fixture1"};
        Server.ApiMetadata(">=0.99.0");
        await Reject<IOException>(() => Install(request,default));
        Require(!Directory.Exists(Under(root,"versions/FabricApiTest")), "Incompatible API was published.");
        Server.ApiMetadata(">=0.20.0");
        await Install(request,default);
        string folder = Under(root,"versions/FabricApiTest");
        Require(OwnedComponents(folder)?.FabricApiVersion == "1.0.0+1.21.1" &&
            File.Exists(Under(folder,"mods/fabric-api-1.0.0+1.21.1.jar")), "Missing API or manifest.");
        request["loader"] = "vanilla";
        await Reject<InvalidDataException>(() => Install(request,default));
        Console.WriteLine("Save vanilla JAR, Fabric API version pin, loader compatibility and staged install passed.");
    }
}
