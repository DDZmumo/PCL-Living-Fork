// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        public bool CombinedMode;
        public int ModrinthRequests,CurseRequests;
        private HttpResponseMessage Combined(HttpRequestMessage request) {
            var address = request.RequestUri!;
            var values = address.Query.TrimStart('?').Split('&').Select(p=>p.Split('=',2)).ToDictionary(p=>p[0],p=>p[1]);
            int Get(string key)=>int.Parse(values.GetValueOrDefault(key) ?? "0");
            object data;
            if (address.Host=="api.modrinth.com") {
                Interlocked.Increment(ref ModrinthRequests);
                Require(!request.Headers.Contains("x-api-key") && address.AbsolutePath=="/v2/search","Modrinth search leaked credentials");
                int start=Get("offset"),limit=Get("limit");
                data=new {
                    total_hits=20,
                    hits=Enumerable.Range(start,Math.Min(limit,20-start)).Select(i=>new {
                        project_id="Mr"+i,project_type="mod",slug=i==0?"demo":i==1?"sodium":"example"+i,title=i==0?"Demo":i==1?"Sodium":"Project "+i,
                        all_project_types=i==2 ? new[] {"mod","datapack"}:new[] {"mod"},
                        categories=new[]{"fabric","technology"},versions=new[]{"1.21.1","1.20.1"},
                        description="MR fixture",date_modified=DateTime.UtcNow,downloads=100+i,author="Tester"
                    })
                };
            } else {
                Interlocked.Increment(ref CurseRequests);
                Require(address.Host=="api.curseforge.com" && request.Headers.GetValues("x-api-key").Single()==Key,"CurseForge header");
                if (Fail) return new HttpResponseMessage(HttpStatusCode.Forbidden) {Content=new StringContent(Key)};
                int start=Get("index"),limit=Get("pageSize");
                data=new {
                    pagination=new {totalCount=21},
                    data=Enumerable.Range(start,Math.Min(limit,21-start)).Select(i=>{
                        var project=(JObject)Project.DeepClone();
                        project["id"]=43210+i;
                        project["categories"]=new JArray(new JObject {["id"]=6,["name"]="Library"});
                        if (i>0) {project["slug"]="cf"+i;project["name"]="Curse "+i;}
                        return project;
                    })
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(JsonConvert.SerializeObject(data))};
        }
    }

    static async Task CheckCombinedSearch(JObject original,CancellationToken token,Func<Func<Task>,Task> reject) {
        var input=(JObject)original.DeepClone();
        input["limit"]=15;
        input["source"]="all";
        input["query"]="";
        Server.CombinedMode=true;
        try {
            var projects = new List<JObject>();
            for (int page=0;page<5;page++) {
                var result=JObject.FromObject(await SearchProjects(input,token));
                Require(result["warning"]?.Type==JTokenType.Null,"partial search");
                projects.AddRange(result["projects"]!.OfType<JObject>());
                input["cursor"]=result["cursor"];
                if (!result.Value<bool>("more")) break;
            }
            Require(projects.Count==40 && projects.Select(p=>p.Value<string>("id")).Distinct().Count()==40,"provider cursors and LF de-duplication");
            Require(projects.Any(p=>p.Value<string>("alternateID")=="Mr0"),"alternate platform identity");
            Require(projects.Any(p=>p.Value<int?>("wikiID")==2785 && p.Value<string>("title")!.Contains("钠")),"embedded wiki identity");
            Require(projects.Any(p=>p["kinds"]!.Count()==2),"dual content type");
            Require(projects.Any(p=>p["verifiedPairs"] is JObject pairs && pairs["1.21.1"]!.Values<string>().Contains("fabric")),"file-level pairs");
            input.Remove("cursor");
            Server.Fail=true;
            var degraded=JObject.FromObject(await SearchProjects(input,token));
            Require(degraded["projects"]!.Count()==15 && degraded.Value<string>("warning")!.Contains("CurseForge") &&
                !degraded.ToString().Contains(Server.Key),"partial result and key redaction");
            Server.Fail=false;
            input["curseForgeKey"]="";
            int previous=Server.CurseRequests;
            var single=JObject.FromObject(await SearchProjects(input,token));
            Require(Server.CurseRequests==previous && single.Value<string>("warning")!.Contains("API Key"),"no-key fallback");
            input["cursor"]=new JObject {["curse"]=-1};
            await reject(()=>SearchProjects(input,token));
            Console.WriteLine("PASS LF combined catalog paging, de-duplication, aliases, Chinese wiki, dual types and partial provider results");
        } finally {Server.Fail=false;Server.CombinedMode=false;}
    }
}
