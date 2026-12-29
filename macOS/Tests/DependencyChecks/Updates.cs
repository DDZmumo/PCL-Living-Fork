// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class PlatformFixture {
        internal JObject? Current;
        internal JObject Latest=null!;
        internal byte[] Old=[],New=[];
        private string category="",loader="",filename="";
        internal void Prepare(string kind) {
            (category,loader,filename)=kind switch {
                "packs"=>("resourcepack","minecraft","texture.zip"),
                "shaders"=>("shader","iris","light.zip"),
                _=>("mod","fabric","new.jar")
            };
            (byte[] Bytes,JObject Metadata) Archive(int version) {
                using var buffer=new MemoryStream();
                using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true)) {
                    string path=kind switch {"packs"=>"pack.mcmeta","shaders"=>"shaders/test.fsh",_=>"fabric.mod.json"};
                    using var writer=new StreamWriter(zip.CreateEntry(path).Open());
                    writer.Write(new JObject {["schemaVersion"]=1,["id"]="testupdate",["version"]=version+".0.0",["name"]="test"});
                }
                var data=buffer.ToArray();
                string id="v"+version;
                var item= new {filename,url=$"https://cdn.modrinth.com/data/source/versions/{id}/{filename}",primary=true,
                    size=data.Length,hashes=new {sha1=Digest(data),sha512=Convert.ToHexStringLower(SHA512.HashData(data))}};
                return (data,JObject.FromObject(new {id,name="test",project_id="source",version_number=version+".0.0",
                    status="listed",version_type="release",date_published=$"2026-01-0{version}T12:00:00Z",
                    downloads=100,game_versions=new[]{"1.21.1"},loaders=new[]{loader},files=new[]{item},dependencies=new JArray()}));
            }
            (Old,Current)=Archive(1);
            (New,Latest)=Archive(2);
        }
        private async Task<HttpResponseMessage> SendUpdate(HttpRequestMessage request,CancellationToken token) {
            static HttpResponseMessage Json(JToken data)=>new() {Content=new StringContent(data.ToString())};
            string route=request.RequestUri!.AbsolutePath;
            if (route=="/v2/version_files" || route=="/v2/version_files/update_individual") {
                var hashes=JObject.Parse(await request.Content!.ReadAsStringAsync(token))["hashes"]!.Single();
                bool checkUpdate=route.EndsWith("individual");
                if ((checkUpdate?hashes["hash"]:hashes)?.ToString()!=Digest(Old)) return Json(new JObject());
                return Json(new JObject {[Digest(Old)]=checkUpdate ? Latest : Current});
            }
            if (route=="/v2/projects") return Json(JArray.FromObject(new[]{new{ id="source",title="Project",slug="project",
                description="test",project_type=category,downloads=100,updated="2026-06-01T12:30:00Z",client_side="required",
                loaders=new[]{loader}}}));
            if (route!="/data/source/versions/v2/"+filename) throw new Exception(route);
            BeforeDownload?.Invoke();
            return new() {Content=new ByteArrayContent(Corrupt ? new byte[New.Length] : New)};
        }
    }
    private static async Task UpdateTests(JObject template,string instance) {
        foreach (var (kind,folder,old,target) in new [] {
            ("mods","mods","old.jar","new.jar"),("packs","resourcepacks","old.zip.disabled","texture.zip.disabled"),
            ("shaders","shaderpacks","light.zip","light.zip"),("mods","mods","old.jar.disabled","new.jar.disabled")
        }) {
            var input=(JObject)template.DeepClone();
            input["kind"]=kind;
            Server.Prepare(kind);
            string dir=Directory.CreateDirectory(Under(instance,folder)).FullName;
            string file=Under(dir,old),destination=Under(dir,target);
            File.WriteAllBytes(file,Server.Old);
            string stamp=ResourceStamp(new FileInfo(file));
            input["files"]=new JArray(new JObject {["file"]=old,["stamp"]=stamp});
            input["file"]=old;
            input["stamp"]=stamp;
            input["revision"]="v2";
            input["project"]="source";
            async Task Reject() {
                try {await UpdateLocal(input,default);}
                catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException) {
                    if (!File.ReadAllBytes(file).SequenceEqual(Server.Old)) throw new Exception("Rejected update touched old bytes");
                    return;
                }
                throw new Exception("Unexpected update");
            }
            var result=JObject.FromObject(await Updates(input,default))["items"]!.Single();
            if (result["revision"]!.ToString()!="v2" || result["stamp"]!.ToString()!=stamp) throw new Exception("Lookup "+kind);
            if (old.EndsWith(".disabled")) {
                input["locked"]=true;
                SetResourceLock(input);
                if (!PCLCS.ResourceUpdateLocks.IsLocked(file) || !PCLCS.ResourceUpdateLocks.IsLocked(LockPath(file)))
                    throw new Exception("Different lock identities for the same resource");
                await Reject();
                var locked=JObject.FromObject(await Updates(input,default))["items"]!.Single();
                if (locked.Value<string>("revision")!=null) throw new Exception("Lock bypass");
                input["locked"]=false;
                SetResourceLock(input);
            }
            Server.Latest["version_type"]="beta";
            await Reject();
            Server.Latest["version_type"]="release";
            Server.Latest["version_number"]="0.8.0";
            await Reject();
            Server.Latest["version_number"]="2.0.0";
            Server.Corrupt=true;
            await Reject();
            Server.Corrupt=false;
            if (old!=target) {
                File.WriteAllText(destination,"unrelated");
                await Reject();
                if (File.ReadAllText(destination)!="unrelated") throw new Exception("Overwrote concurrent file");
                File.Delete(destination);
            }
            await UpdateLocal(input,default);
            if (!File.ReadAllBytes(destination).SequenceEqual(Server.New) ||
                !Directory.EnumerateFiles(Under(instance,"PCL/ResourceBackups"),old,SearchOption.AllDirectories)
                    .Any(path=>File.ReadAllBytes(path).SequenceEqual(Server.Old))) throw new Exception("Commit backup "+kind);
            File.Delete(destination);
        }
        Console.WriteLine("PASS online updates: exact hash, repeat validation, channel, downgrade, disabled, backup, occupied and same-name replacement.");
    }
}
