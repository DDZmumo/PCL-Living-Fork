// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS.Applications;

namespace PCLLF.Mac;

internal static partial class Host {
    internal sealed partial class AccountOperations {
        private const string Official = "https://api.minecraftservices.com/minecraft/profile";
        private const string OfficialLogin = "请重新登录这个 Microsoft 账号。";
        private sealed record ImageLocation(string url, bool slim = false);
        private sealed record MicrosoftCape(string id,string name,bool active,ImageLocation? image);
        private sealed record Appearance(string id,string name,ImageLocation? skin,ImageLocation? cape,MicrosoftCape[] capes);

        private static Uri TextureAddress(string raw,bool official) {
            if (Uri.TryCreate(raw,UriKind.Absolute,out var address) && address.Host == "textures.minecraft.net" &&
                address.Scheme == Uri.UriSchemeHttp && address.IsDefaultPort && address.UserInfo.Length == 0)
                raw = new UriBuilder(address) {Scheme = Uri.UriSchemeHttps, Port = -1}.Uri.AbsoluteUri;
            var value = SecureSite(raw);
            if (official && (value.IdnHost != "textures.minecraft.net" || !value.IsDefaultPort ||
                !value.AbsolutePath.StartsWith("/texture/",StringComparison.Ordinal) || value.AbsolutePath.Length is <=9 or >160 ||
                value.AbsolutePath[9..].Any(c => !char.IsAsciiHexDigit(c))))
                throw new Failure("正版纹理地址不属于 Minecraft 官方材质站。");
            return value;
        }

        private static ImageLocation? Image(JObject? obj,bool official) {
            if (obj?.Value<string>("url") is not {Length:>0} address) return null;
            string? model = official ? obj.Value<string>("variant"):obj["metadata"]?.Value<string>("model");
            return new(TextureAddress(address,official).AbsoluteUri,"slim".Equals(model,StringComparison.OrdinalIgnoreCase));
        }

        private static Appearance MicrosoftAppearance(JObject profile, string expected) {
            if (UUID(profile.Value<string>("id")) != expected) throw new Failure("Minecraft 服务返回了其他账号的档案。");
            string name = Character(profile).name;
            var skins = profile["skins"] as JArray ?? [];
            var items = profile["capes"] as JArray ?? [];
            if (items.Count > 256 || skins.Count > 256) throw new Failure(BadReply);
            var worn = skins.OfType<JObject>().FirstOrDefault(x=>x.Value<string>("state") == "ACTIVE");
            var capes = items.OfType<JObject>().Select(c => {
                string id = Field(c,"id",128);
                if (id.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))) throw new Failure(BadReply);
                return new MicrosoftCape(id,SafeName(c.Value<string>("alias"),"披风"),c.Value<string>("state") == "ACTIVE",Image(c,true));
            }).ToArray();
            if (capes.DistinctBy(c=>c.id).Count() != capes.Length || capes.Count(c=>c.active)>1) throw new Failure(BadReply);
            return new(expected,name,Image(worn,true),capes.FirstOrDefault(c=>c.active)?.image,capes);
        }

        private static SkinLibraryStore Library(string root) => new(Under(root,"SkinLibrary"),Png.Decode);

        private async Task<object> ManageMicrosoft(JObject input,CancellationToken token) {
            if (input.Value<string>("approvedServer") != Official || input["server"] != null)
                throw new Failure("请先确认 Minecraft 官方外观服务的接收地址。");
            string expected = UUID(input.Value<string>("expectedID"));
            string accessToken = Credential(input,"accessToken");
            // Read the selected library entry before the network wait. Use this
            // decoded snapshot, never an arbitrary upload path from the client.
            SkinLibraryTexture? texture = null;
            string? step = input.Value<string>("step");
            if (step == "uploadSkin") {
                string root = Root(input);
                using var lease = SkinLease(root,token);
                try {texture = Library(root).ReadTexture(Field(input,"id",256));}
                catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) {
                    throw new Failure("皮肤库中的文件已变化或无法读取，请刷新后重试。");
                }
                if (texture.Png.Length > 24*1024) throw new Failure("正版皮肤不能超过 24 KB。");
            }
            using var current = await Request(HttpMethod.Get,new Uri(Official),token,bearer:accessToken);
            CheckStatus(current,OfficialLogin);
            var profile = MicrosoftAppearance(Parse(await ReadBytes(current,MaximumJson,token)),expected);
            token.ThrowIfCancellationRequested();
            if (step == "uploadSkin" && texture != null) {
                using var body = new MultipartFormDataContent();
                var png = new ByteArrayContent(texture.Png);
                png.Headers.ContentType = new("image/png");
                body.Add(new StringContent(texture.Model == SkinModel.Slim ? "slim":"classic"),"variant");
                body.Add(png,"file","skin.png");
                using var upload = await Request(HttpMethod.Post,new Uri(Official+"/skins"),token,body,accessToken);
                CheckStatus(upload,OfficialLogin);
                return MicrosoftAppearance(Parse(await ReadBytes(upload,MaximumJson,token)),expected);
            }
            if (step == "chooseCape") {
                string cape = input.Value<string>("capeID") ?? throw new Failure("请选择披风。");
                if (cape.Length > 0 && !profile.capes.Any(c => c.id == cape)) throw new Failure("该披风不属于当前账号，请刷新后重试。");
                using var update = await Request(cape.Length == 0 ? HttpMethod.Delete:HttpMethod.Put,new Uri(Official+"/capes/active"),token,
                    cape.Length == 0 ? null:Json(new {capeId = cape}),accessToken);
                CheckStatus(update,OfficialLogin);
                var choices = profile.capes.Select(c=>c with {active = c.id == cape}).ToArray();
                return profile with {capes = choices,cape = choices.FirstOrDefault(c=>c.active)?.image};
            }
            return profile;
        }

        private async Task<object> SiteAppearance(JObject input,CancellationToken token) {
            // The public session profile and its textures need no bearer.
            if (input["accessToken"] != null || input["clientToken"] != null) throw new Failure(BadReply);
            string server = Accepted(input);
            string id = UUID(input.Value<string>("expectedID"));
            using var response = await Request(HttpMethod.Get,new Uri(server+"/sessionserver/session/minecraft/profile/"+id),token);
            CheckStatus(response);
            if (response.StatusCode == System.Net.HttpStatusCode.NoContent) throw new Failure("站点尚未提供此角色的外观。");
            var profile = Parse(await ReadBytes(response,MaximumJson,token));
            var role = Character(profile);
            if (role.id != id) throw new Failure(Mismatch);
            var property = (profile["properties"] as JArray)?.OfType<JObject>().FirstOrDefault(p=>p.Value<string>("name")=="textures");
            if (property == null) return new Appearance(id,role.name,null,null,[]);
            var decoded = Parse(Convert.FromBase64String(Field(property,"value",MaximumJson)));
            if (decoded.Value<string>("profileId") is string saved && UUID(saved) != id) throw new Failure(Mismatch);
            var textures = decoded["textures"] as JObject;
            return new Appearance(id,role.name,Image(textures?["SKIN"] as JObject,false),Image(textures?["CAPE"] as JObject,false),[]);
        }

        private async Task<object> ReadTexture(JObject input,CancellationToken token) {
            if (input["accessToken"] != null || input["clientToken"] != null || input["password"] != null) throw new Failure(BadReply);
            bool site = input.Value<bool>("site"), save = input.Value<string>("step") == "importTexture";
            Uri address = TextureAddress(Field(input,"url",4096),!site);
            // Only official texture URLs support passive preview. The user must
            // confirm the full URL before a skin site's image can be imported.
            if (site && (!save || address.AbsoluteUri != input.Value<string>("approvedTexture")))
                throw new Failure("请先确认站点纹理的完整下载地址。");
            var kind = input.Value<bool>("cape") ? SkinTextureKind.Cape:SkinTextureKind.Skin;
            using var response = await Request(HttpMethod.Get,address,token);
            CheckStatus(response);
            byte[] bytes = await ReadBytes(response,SkinLibraryStore.MaximumTextureBytes,token);
            try {
                SkinLibraryStore.TextureSize(bytes,kind);
                Png.Decode(bytes);
            } catch (IOException) {throw new Failure("此纹理不是受支持的 PNG 皮肤或披风。");}
            if (!save) return new { data = bytes };
            token.ThrowIfCancellationRequested();
            string root = Root(input);
            using var lease = SkinLease(root,token);
            try {
                var entry = Library(root).ImportTexture(Field(input,"name",40),bytes,kind,
                    kind == SkinTextureKind.Skin && input.Value<bool>("slim") ? SkinModel.Slim:SkinModel.Classic);
                return new {id = entry.Id};
            } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) {
                throw new Failure("无法导入账号纹理，请检查皮肤库目录。");
            }
        }
    }
}
