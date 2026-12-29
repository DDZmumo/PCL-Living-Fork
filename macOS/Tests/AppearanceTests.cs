// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;

namespace PCLLF.Mac;

internal static partial class Host {
    internal static async Task CheckAppearances() {
        string root = Directory.CreateTempSubdirectory("PCLLF-account-checks-").FullName;
        try {
            using var source = typeof(Host).Assembly.GetManifestResourceStream("AvatarFixture.png")!;
            var png = new byte[(int)source.Length];
            await source.ReadExactlyAsync(png);
            var library = new SkinLibraryStore(Under(Root(new JObject {["root"]=root}),"SkinLibrary"),Png.Decode);
            var skin = library.ImportTexture("Local",png,model:SkinModel.Slim);
            const string ms = "https://api.minecraftservices.com/minecraft/profile";
            const string origin = "https://textures.minecraft.net/texture/";
            const string siteImage = "https://textures.example.invalid/example/alpha.png";
            const string credential = "SECRET-fixture-bearer";
            string skinUrl = origin+new string('a',64), capeUrl = origin+new string('b',64);
            var data = new {
                id = FirstRole, name = "Alpha",
                skins = new[] {new {url = skinUrl.Replace("https://","http://"),variant="SLIM",state="ACTIVE"}},
                capes = new[] {new {id="cape-1",alias="Official",url=capeUrl,state="INACTIVE"}}
            };
            var script = new LoginTransport();
            void Profile() => script.Expect("GET",ms,(request,body)=>{
                Require(request.Headers.Authorization?.Scheme == "Bearer" &&
                    request.Headers.Authorization.Parameter == credential && body.Length==0,"Microsoft bearer scope");
                return Reply(data);
            });
            var appearance = new JObject {["step"]="microsoftProfile",["expectedID"]=FirstRole,["approvedServer"]=ms,["accessToken"]=credential};
            Profile();
            var result = await RunOperation(script,appearance);
            Require(result["skin"]?.Value<string>("url")==skinUrl && result["skin"]?.Value<bool>("slim")==true &&
                result["capes"]?.Count()==1 && result["cape"]?.Type==JTokenType.Null,"profile, model, cape");
            appearance["step"]="uploadSkin";
            appearance["root"]=root;
            appearance["id"]=skin.Id;
            Profile();
            script.Expect("POST",ms+"/skins",(request,bytes)=>{
                string body = Encoding.Latin1.GetString(bytes);
                Require(request.Headers.Authorization?.Parameter==credential && request.Content?.Headers.ContentType?.MediaType=="multipart/form-data" &&
                    body.Contains("variant") && body.Contains("slim") && body.Contains("skin.png") && body.Contains("image/png") &&
                    bytes.AsSpan().IndexOf(png)>=0 && !body.Contains(root),"skin multipart");
                return Reply(data);
            });
            await RunOperation(script,appearance);
            script.Expect("GET",ms,(_,_)=>Reply(new {id=SecondRole,name="Beta"}));
            await RejectOperation(script,appearance,"其他账号");
            appearance["id"]="../wrong.png";
            await RejectOperation(script,appearance,"皮肤库");
            appearance.Remove("id");
            appearance.Remove("root");
            appearance["step"]="chooseCape";
            appearance["capeID"]="not-owned";
            Profile();
            await RejectOperation(script,appearance,"不属于");
            appearance["capeID"]="cape-1";
            Profile();
            script.Expect("PUT",ms+"/capes/active",(request,bytes)=>{
                Require(request.Headers.Authorization?.Parameter==credential &&
                    JObject.Parse(Encoding.UTF8.GetString(bytes)).Value<string>("capeId")=="cape-1","bound cape selection");
                return Reply(new {},204);
            });
            Require((await RunOperation(script,appearance))["cape"]?.Value<string>("url")==capeUrl,"activate cape");
            appearance["capeID"]="";
            Profile();
            script.Expect("DELETE",ms+"/capes/active",(request,bytes)=>{
                Require(request.Headers.Authorization?.Parameter==credential && bytes.Length==0,"hide cape");
                return Reply(new {},204);
            });
            Require((await RunOperation(script,appearance))["cape"]?.Type==JTokenType.Null,"clear active cape");
            appearance["approvedServer"]=TestSite;
            await RejectOperation(script,appearance,"官方外观");
            var address = TestSite+"/sessionserver/session/minecraft/profile/"+FirstRole;
            var site = new JObject {["step"]="siteProfile",["server"]=TestSite,["approvedServer"]=TestSite,["expectedID"]=FirstRole};
            script.Expect("GET",address,(request,body)=>{
                Require(request.Headers.Authorization == null && body.Length==0,"public profile anonymity");
                var payload = new {profileId=FirstRole,textures=new {
                    SKIN=new {url=siteImage,metadata=new {model="slim"}},CAPE=new {url=siteImage}
                }};
                return Reply(new {id=FirstRole,name="Alpha",properties=new[] {new {
                    name="textures",value=Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload)))
                }}});
            });
            var fromSite = await RunOperation(script,site);
            Require(fromSite["skin"]?.Value<string>("url")==siteImage && fromSite["skin"]?.Value<bool>("slim")==true &&
                fromSite["cape"]?.Value<string>("url")==siteImage,"Yggdrasil appearance");
            site["accessToken"]=credential;
            await RejectOperation(script,site,"数据无效");
            var image = new JObject {["step"]="importTexture",["url"]=siteImage,["name"]="Alpha",["root"]=root,["slim"]=true};
            await RejectOperation(script,image,"官方材质站");
            image["site"]=true;
            await RejectOperation(script,image,"完整下载地址");
            image["approvedTexture"]=siteImage;
            HttpResponseMessage Picture(HttpRequestMessage request,byte[] body) {
                Require(request.Headers.Authorization==null && body.Length==0,"anonymous PNG download");
                return new HttpResponseMessage {Content=new ByteArrayContent(png)};
            }
            script.Expect("GET",siteImage,Picture);
            var added = await RunOperation(script,image);
            var texture = library.ReadTexture(added.Value<string>("id")!);
            Require(texture.Model==SkinModel.Slim && texture.Png.AsSpan().SequenceEqual(png),"import site PNG");
            image["site"]=false;
            image["url"]=capeUrl;
            image["cape"]=true;
            script.Expect("GET",capeUrl,Picture);
            string saved = (await RunOperation(script,image)).Value<string>("id")!;
            Require(library.ReadTexture(saved,SkinTextureKind.Cape).Png.AsSpan().SequenceEqual(png),"import official cape");
            image["step"]="previewTexture";
            script.Expect("GET",capeUrl,(_,_)=>new HttpResponseMessage {Content=new ByteArrayContent(png[..33])});
            await RejectOperation(script,image,"PNG");
            script.Expect("GET",capeUrl,(_,_)=>Reply(new {error=credential},307));
            await RejectOperation(script,image,"重定向");
            script.Complete();
            Console.WriteLine("PASS official skin snapshot, multipart, owned capes, hide, site appearance, safe texture import and PNG rejection");
        } finally {Directory.Delete(root,recursive:true);}
    }
}
