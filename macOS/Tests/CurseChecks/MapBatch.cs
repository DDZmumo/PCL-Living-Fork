// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal bool MapMode;
        internal byte[] MapZip = [];
        private HttpResponseMessage MapPayload(HttpRequestMessage request) {
            var address = request.RequestUri!;
            if (address.Host=="edge.forgecdn.net") {
                Require(!request.Headers.Contains("x-api-key"),"map CDN credential");
                return new HttpResponseMessage(HttpStatusCode.OK) {Content=new ByteArrayContent(MapZip)};
            }
            Require(address.Host=="api.curseforge.com" && request.Headers.GetValues("x-api-key").Single()==Key,"map API key");
            var file=(JObject)File.DeepClone();
            file["fileName"]="Demo 1.zip";
            file["fileLength"]=MapZip.Length;
            file["downloadUrl"]="https://edge.forgecdn.net/files/1234/567/Demo%201.zip";
            file["hashes"]!.First!["value"]=Convert.ToHexStringLower(SHA1.HashData(MapZip));
            var project=(JObject)Project.DeepClone();
            project["classId"]=17;
            object data=address.AbsolutePath.EndsWith("/files") ? new[] {file}:project;
            return new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(JsonConvert.SerializeObject(
                new {data,pagination=new {totalCount=1}}))};
        }
    }
    private static async Task CheckMapBatch(JObject original,CancellationToken token,Func<Func<Task>,Task> reject) {
        var input = (JObject)original.DeepClone();
        input["kind"]="map";input["loader"]="原版";input["id"]="MapTest";
        input["action"]="review";input["approved"]=true;
        input["requests"]=new JArray(new JObject {["project"]="cf:43210"});
        string instance=Directory.CreateDirectory(Under(Root(input),"versions/MapTest")).FullName;
        File.WriteAllText(Path.Combine(instance,"MapTest.json"),"""{"id":"MapTest","clientVersion":"1.21.1","mainClass":"net.minecraft.client.main.Main","libraries":[]}""");
        byte[] level=Convert.FromBase64String("H4sIAAAAAAAC/+NiYOBiYHFJLEnkYOD0SS1LzfFLzE1lYHs2d9+zedO5GNjDUouKM/PzOBhYIBKGekaGeoYMLAxcPonFJQE5iZWpKQwMjN3nn2YATRIIzy/KSXFPzQtOLSnJzEsvZmFgKU5NTfkPAs7zNjEwMAAA9wCWY3IAAAA=");
        using var bytes=new MemoryStream();
        using (var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true)) {
            using var file=zip.CreateEntry("world/level.dat").Open();
            file.Write(level);
        }
        Server.MapZip=bytes.ToArray();Server.MapMode=true;
        try {
            var review=JObject.FromObject(await CompleteDependencies(input,token));
            Require(review["files"]!.Count()==1 && !Directory.Exists(Path.Combine(instance,"saves")),"map read-only preview");
            input["proof"]=review["proof"];input["confirmed"]=true;input["action"]="commit";
            await CompleteDependencies(input,token);
            string installed=Path.Combine(instance,"saves","Demo 1","level.dat");
            Require(File.ReadAllBytes(installed).AsSpan().SequenceEqual(level),"map extracted to new world");
            await reject(()=>CompleteDependencies(input,token));
            Require(File.ReadAllBytes(installed).AsSpan().SequenceEqual(level),"existing map preserved");
            Console.WriteLine("PASS map preview, ZIP validation, Java level.dat import and no overwrite");
        } finally {Server.MapMode=false;}
    }
}
