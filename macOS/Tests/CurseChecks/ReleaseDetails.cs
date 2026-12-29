// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private static HttpResponseMessage MockReleaseDetails(Uri uri) {
        Require(uri.AbsolutePath=="/v2/version/abcdef12","unexpected Modrinth version path");
        var data=new {
            id="abcdef12",project_id="Mod123",version_number="2.1",name="Demo 2.1",version_type="release",
            game_versions=new[]{"1.21.1"},status="listed",downloads=32,date_published=DateTime.UtcNow,
            changelog="Improved\n\n\nFixed",loaders=new[]{"fabric"},
            files=new[] {false,true}.Select(primary=>new {
                primary,filename=primary ? "demo.jar":"other.jar", size=4321,
                url="https://cdn.modrinth.com/data/Mod123/versions/abcdef12/demo.jar",
                hashes=new {sha512=new string(primary ? 'a':'b',128)}
            })
        };
        return new(HttpStatusCode.OK) {Content=new StringContent(JsonConvert.SerializeObject(data))};
    }

    private static async Task CheckReleaseDetails(JObject original,CancellationToken token,Func<Func<Task>,Task> reject) {
        var input=(JObject)original.DeepClone();
        input["action"]="releaseDetails";
        var cf=JObject.FromObject(await ResourceIndex(input,token));
        Require(cf.Value<string>("notes")=="A & B\n• Fix" && cf.Value<string>("digest")?.Length==40 &&
            cf.Value<string>("file")=="Demo 1.jar" && cf.Value<int>("downloads")==6,"CurseForge details");
        input["project"]="Mod123";
        input["revision"]="abcdef12";
        var mr=JObject.FromObject(await ResourceIndex(input,token));
        Require(mr.Value<string>("digest")==new string('a',128) && mr.Value<string>("notes")=="Improved\n\nFixed" &&
            mr.Value<string>("file")=="demo.jar" && mr.Value<string>("channel")=="正式版","Modrinth primary details");
        input["project"]="Other1";
        await reject(()=>ResourceIndex(input,token));
        input["revision"]="../oops";
        await reject(()=>ResourceIndex(input,token));
        Require(ReleaseNotes(null)=="" && ReleaseNotes(new string('x',65535)+"😀").Length<65600,"notes bounds");
        Console.WriteLine("PASS Modrinth and CurseForge release details, file identity, permission boundaries, plain text and size limits (mock HTTP)");
    }
}
