// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;
internal static partial class Host {
    private sealed class LocalLobbyFixture:HttpMessageHandler {
        internal List<string> Requests {get;}=[];
        internal string State="waiting";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var uri=request.RequestUri!;
            Require(uri.Host=="127.0.0.1","Only the current session endpoint may be contacted.");
            Requests.Add(uri.PathAndQuery);
            if (uri.AbsolutePath=="/state/scanning") State="host-scanning";
            if (uri.AbsolutePath=="/state/guesting") State="guest-ok";
            if (uri.AbsolutePath=="/state/ide") State="waiting";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content=new StringContent(new JObject {
                    ["state"]=State,["index"]=Requests.Count,["room"]="U/example",["url"]="127.0.0.1:45678",
                    ["profiles"]=new JArray(new JObject{["name"]="A",["kind"]="guest",["vendor"]="Test"})
                }.ToString())
            });
        }
    }
    private static async Task CheckLobby() {
        var api=new LocalLobbyFixture();
        using var client=new HttpClient(api){BaseAddress=new Uri("http://127.0.0.1:9999/")};
        async Task<JObject> Call(string action,string code="")=>JObject.FromObject(await TCRoom(client,
            new JObject{["action"]=action,["player"]="Test 扉",["code"]=code},default));
        Require((await Call("host")).Value<string>("state")=="host-scanning","host request");
        api.State="host-ok";
        Require((await Call("state")).Value<string>("room")=="U/example","host code");
        Require((await Call("leave")).Value<string>("state")=="waiting","leave");
        var guest=await Call("join","U/a+b&player=test");
        Require(guest.Value<string>("address")=="127.0.0.1:45678" && guest["players"]![0]!.Value<string>("name")=="A","forwarder and members");
        Require(api.Requests.Any(url=>url.Contains("room=U%2Fa%2Bb%26player%3Dtest&player=Test%20")),"room and player escaping");
        await Reject<IOException>(()=>Call("join",""));
        await Reject<IOException>(()=>Call("join","X\nY"));
        await Reject<IOException>(()=>Call("join",new string('a',513)));
        api.State="unknown";
        await Reject<IOException>(()=>Call("state"));
        Console.WriteLine("PASS 09 Terracotta host, join, leave, room, members, query escaping and invalid states (controlled HTTP)");
    }
}
