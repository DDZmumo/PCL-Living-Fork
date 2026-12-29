// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

// Same production controllers, with networking replaced by an in-memory catalog.
// These are metadata-only ZIP fixtures. No code is loaded from a JAR.
internal static partial class Host {
    private static readonly PlatformFixture Server = new();
    private static readonly HttpClient Net = new(Server);
    private static void Report(string name,double value) { _ = value + progressOffset; }
    private sealed partial class PlatformFixture:HttpMessageHandler {
        internal readonly Dictionary<string,byte[]> Files=[];
        internal readonly Dictionary<string,JObject> Versions=[];
        internal bool Corrupt;
        internal int Requests;
        internal Action? BeforeDownload;
        private static string Digest(byte[] data) => Convert.ToHexStringLower(SHA1.HashData(data));
        internal void Add(string name,string? dependency = null,string game = "1.21.1",string? breaks = null) {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes,ZipArchiveMode.Create,true)) {
                using var output = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
                output.Write(new JObject {
                    ["schemaVersion"]=1,["id"]=name,["version"]="1.0.0",["name"]=name,
                    ["depends"]=dependency==null ? new JObject() : new JObject { [dependency]=">=1.0" },
                    ["breaks"]=breaks==null ? new JObject():new JObject { [breaks]="*" }
                });
            }
            var data = Files[name] = bytes.ToArray();
            var version = name+"v1";
            var file = new {filename=name+".jar",url=$"https://cdn.modrinth.com/data/{name}/versions/{version}/{name}.jar",
                primary=true,size=data.Length,hashes=new {sha1=Digest(data),sha512=Convert.ToHexStringLower(SHA512.HashData(data))}};
            var raw = JObject.FromObject(new {id=version,name,project_id=name,version_number="1.0.0",status="listed",
                version_type="release",date_published="2026-06-01T12:30:00Z",downloads=14,game_versions=new[]{game},
                loaders=new[]{"fabric"},files=new[]{file},dependencies=new JArray()});
            if (dependency!=null) raw["dependencies"] = new JArray(new JObject {
                ["project_id"]=dependency,["dependency_type"]="required",
                ["version_id"]=dependency=="support" ? dependency+"v1":null
            });
            Versions[name]=raw;
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            if (Current != null) return await SendUpdate(request,token);
            Interlocked.Increment(ref Requests);
            var uri = request.RequestUri!;
            string[] parts = uri.AbsolutePath.Trim('/').Split('/');
            static HttpResponseMessage Json(JToken data)=>new() {Content=new StringContent(data.ToString())};
            if (uri.Host=="cdn.modrinth.com") {
                if (request.Headers.Range != null) return ReadRange(request,Files[parts[1]]);
                BeforeDownload?.Invoke();
                var contents=Files[parts[1]];
                return new() {Content=new ByteArrayContent(Corrupt ? new byte[contents.Length] : contents)};
            }
            if (uri.Host!="api.modrinth.com") throw new Exception("Unexpected source");
            if (parts[1]=="version_files") {
                var hashes = JObject.Parse(await request.Content!.ReadAsStringAsync(token))["hashes"]!.Values<string>().ToHashSet();
                var result = new JObject();
                foreach (var (name,data) in Files) if (hashes.Contains(Digest(data))) result[Digest(data)]=Versions[name];
                return Json(result);
            }
            string id=parts[2];
            if (parts[1]=="version") return Json(Versions[id[..^2]]);
            if (parts.Length==4) return Json(new JArray(Versions[id].DeepClone()));
            return Json(JObject.FromObject(new {id,title=id,slug=id,description="test",project_type="mod",downloads=100,
                updated="2026-06-01T12:30:00Z",client_side="required",loaders=new[]{"fabric"}}));
        }
    }

    private static async Task Main() {
        var root = Directory.CreateTempSubdirectory("mac-dependency-checks-");
        try {
            var input = new JObject {["root"]=root.FullName,["id"]="Local",["project"]="example",["revision"]="examplev1",
                ["loader"]="Fabric 0.16.14",["kind"]="mod",["version"]="1.21.1"};
            string instance = Directory.CreateDirectory(Under(Root(input),"versions/Local")).FullName;
            string mods=Directory.CreateDirectory(Under(instance,"mods")).FullName;
            File.WriteAllText(Under(instance,"Local.json"),"""{"id":"Local","clientVersion":"1.21.1","mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient","libraries":[{"name":"net.fabricmc:fabric-loader:0.16.14"}]}""");
            static void Check(bool valid,string label) {if (!valid) throw new Exception(label);}
            async Task Reject() {
                try {await CompleteDependencies(input,default);}
                catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException) {return;}
                throw new Exception("Unexpected write");
            }
            string FilePath(string name) => Under(mods,name+".jar");
            Server.Add("example","support");
            Server.Add("support","baseapi");
            Server.Add("baseapi","support");
            await Reject();
            Check(Server.Requests==0,"No consent");
            input["approved"]=true;
            await CheckCommunityNames(input,mods);
            await CheckReview(input,mods);
            Server.Corrupt=true;
            await Reject();
            Check(!Directory.EnumerateFileSystemEntries(mods).Any(),"Tamper cleanup");
            Server.Corrupt=false;
            Server.Add("support","baseapi","1.20.1");
            await Reject();
            Check(!Directory.EnumerateFileSystemEntries(mods).Any(),"Incompatible version");
            Server.Add("support","baseapi");
            File.WriteAllBytes(FilePath("support")+".disabled",Server.Files["support"]);
            await Reject();
            Check(!File.Exists(FilePath("example")),"Disabled provider");
            File.Delete(FilePath("support")+".disabled");
            Server.BeforeDownload=()=>{lock(Server.Files){if(!File.Exists(FilePath("held"))) File.WriteAllBytes(FilePath("held"),Server.Files["support"]);}};
            await Reject();
            Server.BeforeDownload=null;
            Check(Directory.EnumerateFiles(mods).Single()==FilePath("held"),"Concurrent modification");
            File.Delete(FilePath("held"));
            await CompleteDependencies(input,default);
            Check(Directory.EnumerateFiles(mods).Count()==3,"Required, pinned and cyclic dependencies");
            await CompleteDependencies(input,default);
            Check(Directory.EnumerateFiles(mods).Count()==3,"Reused verified files");
            File.Delete(FilePath("support"));
            input.Remove("project");
            await CompleteDependencies(input,default);
            Check(File.Exists(FilePath("support")),"Restored missing dependency");
            Check(!Directory.EnumerateDirectories(mods).Any(),"No staging leaks");
            await UpdateTests(input,instance);
            Console.WriteLine("PASS automatic dependencies: consent, transitive/pinned/cyclic plans, local hash lookup, disabled, incompatible, tampered and concurrent writes.");
        } finally {root.Delete(true);}
    }
}
