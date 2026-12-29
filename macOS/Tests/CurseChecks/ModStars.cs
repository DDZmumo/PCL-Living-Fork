// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal bool StarMode;
        private HttpResponseMessage Stars(HttpRequestMessage request) {
            var uri = request.RequestUri!;
            HttpResponseMessage Data(object value) => new(HttpStatusCode.OK) {Content=new StringContent(JsonConvert.SerializeObject(value))};
            if (uri.Host == "api.curseforge.com") {
                Require(request.Headers.GetValues("x-api-key").Single()==Key,"CF graph credentials");
                if (uri.AbsolutePath == "/v1/mods/43210") return Data(new {data=Project});
                if (uri.AbsolutePath == "/v1/mods/43210/files/1234567") return Data(new {data=File});
                if (uri.AbsolutePath == "/v1/mods/321") return Data(new {data=new {id=321,classId=6,gameId=432,name="Provider"}});
                if (uri.AbsolutePath == "/v1/mods/search") return Data(new {data=Array.Empty<object>()});
                throw new InvalidDataException("unexpected CF stars request");
            }
            Require(uri.Host == "api.modrinth.com" && !request.Headers.Contains("x-api-key"),"graph origin");
            static object Card(string id) => new {
                id,project_type="mod",title=id,description="test",slug=id.ToLowerInvariant(),updated=DateTime.UtcNow,downloads=100,
                game_versions=new[]{"1.21.1"},loaders=new[]{"fabric"},categories=new[]{"library"},latest_version=id+"1"
            };
            static object Declared(string provider,string pin,string kind="required") => new {
                project_id=provider,version_id=pin,dependency_type=kind
            };
            var core = new {
                id="Root1",project_id="Root",name="Root release",version_number="1.0",version_type="release",
                game_versions=new[]{"1.21.1"},loaders=new[]{"fabric"},status="listed",downloads=10,date_published=DateTime.UtcNow,
                dependencies=new[] {Declared("Provider","Provider1"),Declared("Optional","Optional1","optional")},
                files=new[] {new {primary=true,filename="test.jar",size=400,url="https://cdn.modrinth.com/data/Root/versions/Root1/test.jar",
                    hashes=new {sha512=new string('e',128)}}}
            };
            if (uri.AbsolutePath == "/v2/project/Root") return Data(Card("Root"));
            if (uri.AbsolutePath == "/v2/projects") return Data(new[] {Card("Root"),Card("Unrequested")});
            if (uri.AbsolutePath == "/v2/project/Provider") return Data(Card("Provider"));
            if (uri.AbsolutePath == "/v2/version/Root1") return Data(core);
            if (uri.AbsolutePath == "/v2/search") {
                if (Fail) return new(HttpStatusCode.Forbidden);
                return Data(new {total_hits=3,hits=new[]{Card("Addon"),Card("Shared"),Card("Unrelated")}});
            }
            if (uri.AbsolutePath == "/v2/versions") {
                static object Child(string owner,string dependency,string version) => new {
                    id=owner+"1",project_id=owner,game_versions=new[]{"1.21.1"},loaders=new[]{"fabric"},
                    dependencies=new[]{Declared(dependency,version)}
                };
                return Data(new[] {core,Child("Addon","Root","Root1"),Child("Shared","Provider","Provider1"),Child("Unrelated","Root","Root2")});
            }
            throw new InvalidDataException("unexpected Modrinth stars request");
        }
    }

    private static async Task CheckStarNetwork(JObject original,CancellationToken token,Func<Func<Task>,Task> block) {
        var request=(JObject)original.DeepClone();
        request["action"]="stars";
        request["sha1"]=Server.File["hashes"]!.First!["value"];
        Server.StarMode=true;
        try {
            var cf=JObject.FromObject(await ResourceIndex(request,token));
            Require(cf["nodes"]!.Any(n=>n.Value<string>("project")=="cf:321") && cf["links"]!.Count()==1,"CurseForge direct star");
            request["project"]="Root";
            request["revision"]="Root1";
            request["sha512"]=new string('e',128);
            var mr=JObject.FromObject(await ResourceIndex(request,token));
            Require(mr["nodes"]!.Count()==5 && mr["links"]!.Count()==4 &&
                mr["nodes"]!.Any(n=>n.Value<string>("name")=="Addon") &&
                mr["nodes"]!.Any(n=>n.Value<string>("name")=="Shared") &&
                !mr.ToString().Contains("Unrelated") &&
                mr["links"]!.Any(e=>e.Value<string>("kind")=="optional"),"pinned reverse edges, optional, shared, unrelated");
            Server.Fail=true;
            var fallback=JObject.FromObject(await ResourceIndex(request,token));
            Require(fallback.Value<bool>("incomplete") && fallback["links"]!.Count()==1,"direct dependency survives incomplete samples");
            request["sha512"]=new string('a',128);
            await block(()=>ResourceIndex(request,token));
            request["action"]="card";
            var card=JObject.FromObject(await ResourceIndex(request,token));
            Require(card.Value<string>("id")=="Root" && card.Value<string>("kind")=="mod","project card identity");
            request["action"]="sharedProjects";
            request["ids"]=new JArray("Root","Missing");
            request["source"]="modrinth";
            var group = JObject.FromObject(await ResourceIndex(request,token));
            Require(group["projects"]!.Count()==1 && group["projects"]!.First!.Value<string>("id")=="Root","resolve only requested shared IDs");
            request["ids"]=new JArray("Root","../blocked");
            await block(()=>ResourceIndex(request,token));
            Console.WriteLine("PASS Modrinth + CurseForge stars, exact version pins, reverse and optional edges, partial samples and identity");
        } finally {Server.Fail=false;Server.StarMode=false;}
    }
}
