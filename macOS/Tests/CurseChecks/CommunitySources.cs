// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        public int Mirrored;
        public bool CorruptMirror;
        public async Task<HttpResponseMessage> MirrorRequest(HttpRequestMessage request,CancellationToken token) {
            Interlocked.Increment(ref Mirrored);
            var uri=request.RequestUri!;
            Require(uri.IdnHost==CommunityMirror && uri.Scheme=="https" && uri.IsDefaultPort,"mirror address");
            Require(!request.Headers.Contains("x-api-key") && !request.Headers.Contains("Authorization") &&
                !request.ToString().Contains(Key) && (request.Content==null || !(await request.Content.ReadAsStringAsync(token)).Contains(Key)),
                "secret reached mirror");
            if (uri.AbsolutePath.StartsWith("/files/",StringComparison.Ordinal)) {
                byte[] bytes=CorruptMirror ? new byte[Payload.Length]:Payload;
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
            }
            var file=(JObject)File.DeepClone();
            file["isEarlyAccessContent"]=null;
            file["isServerPack"]=null;
            object data=uri.AbsolutePath switch {
                "/curseforge/v1/mods/43210"=>Project,
                "/curseforge/v1/mods/43210/files"=>new[]{file},
                "/curseforge/v1/mods/43210/files/1234567"=>file,
                "/curseforge/v1/mods"=>new[]{Project},
                _=>throw new InvalidOperationException("Unknown mirror route")
            };
            var result=JsonConvert.SerializeObject(new {data,pagination=new {totalCount=2}});
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(result)};
        }
    }

    static async Task CheckMirror(JObject original,CancellationToken token) {
        var input=(JObject)original.DeepClone();
        var before=communityMode;
        try {
            var source=new Uri("https://api.curseforge.com/v1/mods/43210");
            ConfigureTransfers(new JObject {["communitySource"]="direct"});
            Require(CommunityCandidates(source,true,HttpMethod.Get).All(p=>p.Item1==source.AbsoluteUri),"direct-only");
            foreach (var mode in new[]{"preferred","adaptive","mirror"}) {
                ConfigureTransfers(new JObject {["communitySource"]=mode});
                var first=CommunityCandidates(source,true,HttpMethod.Get).First();
                Require((new Uri(first.Item1).Host==CommunityMirror)==(mode=="mirror"),"LF order");
                Require(CommunityCandidates(source,false,HttpMethod.Post).All(i=>new Uri(i.Item1).Host==CommunityMirror),"keyless on public origin only");
            }
            int initial=Server.Mirrored;
            var direct=await CurseExact(input,"43210","1234567",token);
            Require(Server.Mirrored==initial+2 && direct.ProjectId=="43210","mirror without secrets");
            using var output=new MemoryStream();
            Server.CorruptMirror=true;
            await CurseDownload(direct,output,token);
            Require(output.ToArray().SequenceEqual(Server.Payload),"corrupt mirror rewound before verified official fallback");
            Server.CorruptMirror=false;
            input["curseForgeKey"]="";
            input["filePage"]=0;
            var firstPage=JObject.FromObject(await CurseResourceIndex(input,token));
            Require(firstPage["versions"]!.Count()==1 && firstPage.Value<int>("next")==1,"partial CF releases and nullable flags");
            input["filePage"]=1;
            var secondPage=JObject.FromObject(await CurseResourceIndex(input,token));
            Require(secondPage["next"]?.Type==JTokenType.Null,"last page");
            input["filePage"]=-1;
            try {await CurseResourceIndex(input,token);throw new Exception("expected cursor error");} catch(IOException) { }
            foreach (string url in new[]{"https://example.invalid/api.curseforge.com","https://api.curseforge.com@other.invalid/a",
                                        "http://api.modrinth.com/data","https://cdn.modrinth.com:1234/file.jar"}) {
                try {CommunityCandidates(new Uri(url),true,HttpMethod.Get);throw new Exception("accepted foreign origin");}
                catch(IOException) {}
            }
            Console.WriteLine("PASS 18/19 public MCIM routing, key isolation, nullable flags, filtered paging, corrupt mirror fallback and address checks");
        } finally {communityMode=before;Server.CorruptMirror=false;}
    }
}
