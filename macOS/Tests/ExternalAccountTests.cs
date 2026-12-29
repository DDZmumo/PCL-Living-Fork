// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;

namespace PCLLF.Mac;

// No default HTTP transport in this target. Unscripted traffic fails locally.
internal static partial class Host {
    private const string TestSite = "https://login.example.invalid/api/yggdrasil";
    private const string TestReceiver = "https://portal.example.invalid/";
    private const string FirstRole = "aaaaaaaaaaaa4aaabaaaaaaaaaaaaaaa";
    private const string SecondRole = "bbbbbbbbbbbb4bbb8bbbbbbbbbbbbbbb";
    private static readonly HttpClient Net = new(new LoginTransport());
    private static void Report(string title,double progress) { _ = progressOffset + progress; }

    private sealed class LoginTransport : HttpMessageHandler {
        internal readonly Queue<Func<HttpRequestMessage,byte[],HttpResponseMessage>> Steps = [];
        internal int Count;
        internal string? BadRequest;
        internal void Expect(string method,string address,Func<HttpRequestMessage,byte[],HttpResponseMessage> reply) {
            Steps.Enqueue((request,bytes) => {
                Require(request.Method.Method == method && request.RequestUri?.AbsoluteUri == address, "endpoint");
                Require(request.Headers.CacheControl?.NoStore == true,"no-store");
                return reply(request,bytes);
            });
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            Count++;
            var bytes = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(token);
            try {
                var result = Steps.Dequeue()(request,bytes);
                result.RequestMessage ??= request;
                return result;
            } catch (Exception error) {BadRequest = error.Message; throw;}
        }
        internal void Complete() => Require(BadRequest == null && Steps.Count == 0, "transport "+BadRequest);
    }

    private static HttpResponseMessage Reply(object body,int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(JsonConvert.SerializeObject(body),Encoding.UTF8,"application/json") };
    private static void Require(bool condition,string name) {
        if (!condition) throw new InvalidOperationException("Account fixture failed: "+name);
    }

    private static async Task<JObject> RunOperation(LoginTransport transport,JObject input,CancellationToken token = default) {
        using var client = new HttpClient(transport,disposeHandler:false);
        return JObject.FromObject(await new AccountOperations(client).Run(input,token));
    }

    private static async Task RejectOperation(LoginTransport transport,JObject input,string expected) {
        try {await RunOperation(transport,input);}
        catch (Exception e) {
            Require(e.Message.Contains(expected) && !e.Message.Contains("SECRET") && !e.Message.Contains("example.invalid"),
                "failure handling "+expected);
            transport.Complete();
            return;
        }
        throw new InvalidOperationException("Unexpected acceptance: "+expected);
    }

    internal static async Task CheckExternalAccounts() {
        const string secret = "SECRET-account-fixture";
        const string auth = TestSite+"/authserver/";
        var profileA = new {id=FirstRole,name="Alpha"}; var profileB = new {id=SecondRole,name="Beta"};
        var metadata = new {meta = new {serverName="测试站点",links=new { register="https://login.example.invalid/register" }}};
        var script = new LoginTransport();
        script.Expect("GET",TestReceiver,(request,body)=>{
            Require(body.Length == 0 && request.Headers.Authorization == null,"discovery leaked credentials");
            var response = Reply(new {});
            response.Headers.Add("X-Authlib-Injector-API-Location",TestSite);
            return response;
        });
        script.Expect("GET",TestSite,(request,body)=>{
            Require(body.Length == 0 && request.Headers.Authorization == null,"metadata leaked credentials");
            return Reply(metadata);
        });
        var info = await RunOperation(script,new JObject {
            ["step"]="discover",["server"]="authlib-injector:yggdrasil-server:"+Uri.EscapeDataString(TestReceiver)
        });
        Require(info.Value<string>("server")==TestSite && info.Value<string>("name")=="测试站点" && info.Value<string>("register")!=null,"discover");
        string client = "";
        var login = new JObject {["step"]="authenticate",["server"]=TestSite,["approvedServer"]=TestSite,
            ["username"]="user",["password"]=secret};
        var stale = (JObject)login.DeepClone();
        stale["approvedServer"] = TestReceiver;
        await RejectOperation(script,stale,"确认");
        foreach (string invalid in new[] {"http://login.example.invalid","https://user@host.invalid","https://bad.invalid?access=SECRET",
                     "https://bad.invalid/#forbidden","https://bad.invalid/%0d%0A"}) {
            var malformed = (JObject)login.DeepClone();
            malformed["server"] = malformed["approvedServer"] = invalid;
            await RejectOperation(script,malformed,"HTTPS");
        }
        Require(script.Count==2,"unapproved request");
        script.Expect("POST",auth+"authenticate",(request,body)=>{
            var data = JObject.Parse(Encoding.UTF8.GetString(body));
            client = data.Value<string>("clientToken")!;
            Require(client.Length==32 && data.Value<string>("password")==secret && data["agent"]?.Value<int>("version")==1 &&
                request.Headers.Authorization==null && data.Value<bool>("requestUser"),"login payload");
            return Reply(new {clientToken=client,accessToken=secret,availableProfiles=new[] {profileA,profileB}, selectedProfile=profileA});
        });
        var session = await RunOperation(script,login);
        Require(session["profiles"]?.Count()==2 && session.Value<string>("selectedID")==FirstRole &&
            session.Value<string>("clientToken")==client && session["password"]==null,"multiple roles");
        var select = new JObject { ["step"]="select",["server"]=TestSite,["approvedServer"]=TestSite,["selectedID"]=FirstRole,
            ["id"]=SecondRole,["name"]="Beta",["accessToken"]=secret,["clientToken"]=client };
        script.Expect("POST",auth+"refresh",(_,body)=>{
            var data = JObject.Parse(Encoding.UTF8.GetString(body));
            Require(data["selectedProfile"]?.Value<string>("id")==SecondRole && data["password"]==null,"switch selected role");
            return Reply(new {clientToken=client,accessToken="rotated",selectedProfile=profileB});
        });
        var selected = await RunOperation(script,select);
        Require(selected.Value<string>("selectedID")==SecondRole && selected.Value<string>("accessToken")=="rotated","refresh");
        select["accessToken"]="rotated";
        select["selectedID"]=SecondRole;
        select["launch"]=true;
        script.Expect("GET",TestSite,(request,body)=>{
            Require(body.Length == 0 && request.Headers.Authorization==null,"preflight metadata");
            return Reply(metadata);
        });
        script.Expect("POST",auth+"validate",(_,body)=>{
            Require(JObject.Parse(Encoding.UTF8.GetString(body)).Value<string>("accessToken")=="rotated","validate rotated");
            return Reply(new {},204);
        });
        var launch = await RunOperation(script,select);
        Require(launch.Value<string>("metadata")!.Contains("测试站点") && launch.Value<string>("accessToken")=="rotated","launch validate");
        select["launch"]=false;
        script.Expect("POST",auth+"validate",(_,_)=>Reply(new {errorMessage=secret},403));
        script.Expect("POST",auth+"refresh",(_,_)=>Reply(new {clientToken=client,accessToken="renewed",selectedProfile=profileB}));
        Require((await RunOperation(script,select)).Value<string>("accessToken")=="renewed","expired refresh");
        select["selectedID"]=null;
        script.Expect("POST",auth+"refresh",(_,_)=>Reply(new {clientToken=client,accessToken=secret,selectedProfile=profileA}));
        await RejectOperation(script,select,"所选角色");
        script.Expect("POST",auth+"refresh",(_,_)=>Reply(new {clientToken=secret,accessToken=secret,selectedProfile=profileB}));
        await RejectOperation(script,select,"会话");
        script.Expect("POST",auth+"authenticate",(_,_)=>Reply(new {errorMessage=secret},403));
        await RejectOperation(script,login,"密码");
        script.Expect("POST",auth+"authenticate",(_,_)=>Reply(new {errorMessage=secret},307));
        await RejectOperation(script,login,"重定向");
        script.Expect("POST",auth+"authenticate",(_,body)=>Reply(new {clientToken=JObject.Parse(Encoding.UTF8.GetString(body))["clientToken"],
            accessToken=secret,availableProfiles=new[] {profileA,profileA}}));
        await RejectOperation(script,login,"所选角色");
        script.Expect("POST",auth+"authenticate",(_,_)=>Reply(new {errorMessage=secret,content=new string('X',300000)}));
        await RejectOperation(script,login,"过大");
        select["step"]="invalidate";
        script.Expect("POST",auth+"invalidate",(_,_)=>Reply(new {},204));
        Require((await RunOperation(script,select)).Value<bool>("removed"),"invalidate");
        script.Complete();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try {await RunOperation(script,login,cancel.Token);throw new Exception("accepted cancelled account request");}
        catch (OperationCanceledException) {}
        script.Complete();
        Console.WriteLine("PASS Yggdrasil discovery, receiver binding, roles, validation, rotation, redirects, redaction, cancellation and logout");
    }
}
