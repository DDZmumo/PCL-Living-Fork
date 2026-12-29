// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static readonly Fixture Server = new();
    private static readonly HttpClient Net = new(Server);
    private static void Report(string title,double fraction) { Require(progressOffset >= 0 && progressOffset <= 1,"progress scale"); }
    private static void Require(bool condition,string reason) {
        if (!condition) throw new IOException("CurseForge check failed: " + reason);
    }

    private sealed partial class Fixture : HttpMessageHandler {
        internal readonly string Key = Guid.NewGuid().ToString();
        internal readonly byte[] Payload;
        internal readonly JObject File, Project;
        internal bool Fail, Corrupt, Redirect;
        internal int Searches;
        internal Fixture() {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer,ZipArchiveMode.Create,true))
                using (var entry = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
                    entry.Write("""{"schemaVersion":1,"id":"test_curse","version":"1.0.0"}""");
            Payload = buffer.ToArray();
            File = JObject.FromObject(new {
                id = 1234567, gameId = 432, modId = 43210, isAvailable = true, fileName = "Demo 1.jar", displayName = "Demo",
                fileDate=DateTime.UtcNow, fileLength=Payload.Length, downloadCount=6, releaseType=1,
                downloadUrl="https://edge.forgecdn.net/files/1234/567/Demo%201.jar",
                hashes=new[]{new {value=Convert.ToHexStringLower(SHA1.HashData(Payload)),algo=1}},
                gameVersions=new[]{"1.21.1","Fabric"},dependencies=new[]{new{modId=321,relationType=3}}
            });
            Project=JObject.FromObject(new {
                id=43210, gameId=432,classId=6, name="Demo", slug="demo",summary="CF sample",
                logo=new {}, links=new {websiteUrl="https://www.curseforge.com/minecraft/mc-mods/demo"},
                dateReleased=DateTime.UtcNow,downloadCount=10, latestFiles=new[]{File},latestFilesIndexes=Array.Empty<object>(),
                allowModDistribution=true,isAvailable=true
            });
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            var uri = request.RequestUri!;
            if (uri.IdnHost==CommunityMirror) return await MirrorRequest(request,token);
            if (CombinedMode) return Combined(request);
            if (StarMode) return Stars(request);
            if (MapMode) return MapPayload(request);
            if (uri.Host == "api.modrinth.com") {
                Require(!request.Headers.Contains("x-api-key"),"credential sent to Modrinth");
                return MockReleaseDetails(uri);
            }
            if (uri.Host == "edge.forgecdn.net") {
                Require(!request.Headers.Contains("x-api-key"),"CDN received API key");
                if (Redirect) {
                    var jump = new HttpResponseMessage(HttpStatusCode.Redirect);
                    jump.Headers.Location = new Uri("https://cdn.invalid/files/1234/567/Demo%201.jar");
                    return jump;
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Corrupt ? new byte[Payload.Length]:Payload) };
            }
            Require(uri.Host == "api.curseforge.com" && request.Headers.GetValues("x-api-key").Single()==Key,"wrong API host/header");
            if (Fail) return new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent(Key)};
            object data = uri.AbsolutePath switch {
                "/v1/mods/43210" => Project,
                "/v1/mods/43210/files" => new[] {File},
                "/v1/mods/43210/files/1234567" => File,
                "/v1/mods/43210/files/1234567/changelog" => "<p>A &amp; B</p><ul><li>Fix</li></ul>",
                "/v1/mods" => new[] {Project},
                "/v1/mods/files" => new[] {File},
                "/v1/mods/search" => Search(uri),
                "/v1/fingerprints/432" => Match(await request.Content!.ReadAsStringAsync(token)),
                _ => throw new InvalidOperationException("Unexpected API path")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(JsonConvert.SerializeObject(
                new {data,pagination=new {totalCount=uri.AbsolutePath.EndsWith("search") ? 60:1}}))};
        }
        private object Search(Uri uri) {
            int start=Searches++ * 50,limit=start==0 ? 50:10;
            Require(uri.Query.Contains("classId=6") && uri.Query.Contains("modLoaderType=4") &&
                uri.Query.Contains("pageSize="+limit) && (start==0 || uri.Query.Contains("index=50")),"search URL");
            return Enumerable.Range(start,limit).Select(i => {
                var hit=(JObject)Project.DeepClone();
                hit["id"]=43210+i;
                return hit;
            });
        }
        private object Match(string body) {
            var file=(JObject)File.DeepClone();
            file["fileFingerprint"]=JObject.Parse(body)["fingerprints"]!.First;
            return new {exactMatches=new[]{new{id=43210,file}}};
        }
    }

    private static async Task Main() {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct=stop.Token;
        var tmp=Directory.CreateTempSubdirectory("cf-test-");
        try {
            var input=JObject.FromObject(new {root=tmp.FullName,project="cf:43210",revision="1234567",kind="mod",source="curseforge",
                version="1.21.1",loader="Fabric",limit=60,curseForgeKey=Server.Key,query="Demo"});
            async Task Block(Func<Task> action) {
                try {await action();}
                catch(Exception ex) when(ex is IOException or InvalidDataException) {
                    Require(!ex.ToString().Contains(Server.Key),"credential in error");return;
                }
                throw new IOException("Expected refusal");
            }
            var search=JObject.FromObject(await SearchProjects(input,ct));
            Require(Server.Searches==2 && search["projects"]!.Count()==60 && search["projects"]![0]!["id"]!.ToString()=="cf:43210","source identity and paging");
            await CheckCombinedSearch(input,ct,Block);
            await CheckMirror(input,ct);
            await CheckStarNetwork(input,ct,Block);
            await CheckMapBatch(input,ct,Block);
            var sharing = (JObject)input.DeepClone();
            sharing["action"]="sharedProjects";
            sharing["ids"]=new JArray("cf:43210","cf:43211");
            var group=JObject.FromObject(await ResourceIndex(sharing,ct));
            Require(group["projects"]!.Count()==1 && group["projects"]!.First!.Value<string>("id")=="cf:43210","CF partial share resolution");
            await CheckReleaseDetails(input,ct,Block);
            var index=JObject.FromObject(await ResourceIndex(input,ct));
            var row=index["versions"]!.Single();
            Require(row["required"]!.Single()["project"]!.ToString()=="cf:321","dependency origin");
            var direct=await CurseExact(input,"43210","1234567",ct);
            Require(direct.ProjectId=="43210" && direct.ModLoaders==ModLoaders.Fabric,"exact file and loader");
            Require((await CurseCompatible(input,"43210","1.21.1","forge",ct)).Length==0,"wrong loader");
            input["file"]=row["file"];input["size"]=row["size"];input["sha1"]=row["sha1"];input["name"]="saved.jar";
            await SaveResource(input,ct);
            await Block(()=>SaveResource(input,ct));
            var local=await CurseInstalled(input,Path.Combine(tmp.FullName,"saved.jar"),ResourceTypes.Mod,ct);
            Require(local?.ProjectId=="43210","local fingerprint and SHA-1");
            input["name"]="invalid.jar";
            Server.Corrupt=true;
            await Block(()=>SaveResource(input,ct));
            Server.Corrupt=false;
            Server.Redirect=true;
            await Block(()=>SaveResource(input,ct));
            Server.Redirect=false;
            Server.Project["allowModDistribution"]=false;
            await Block(()=>SaveResource(input,ct));
            Server.Project["allowModDistribution"]=true;
            Server.File["downloadUrl"]=null;
            await Block(()=>SaveResource(input,ct));
            Server.File["downloadUrl"]="https://edge.forgecdn.net/files/1234/567/Demo%201.jar";
            Server.Fail=true;
            await Block(()=>ResourceIndex(input,ct));
            Server.Fail=false;
            Require(tmp.GetFiles().Length==1,"stale temporary files");
            using var buffer=new MemoryStream();
            using (var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
                using (var output=new StreamWriter(archive.CreateEntry("manifest.json").Open()))
                    output.Write("""{"manifestType":"minecraftModpack","manifestVersion":1,"name":"Demo","version":"1","minecraft":{"version":"1.21.1","modLoaders":[{"id":"fabric-0.16.14"}]},"files":[{"projectID":43210,"fileID":1234567,"required":true}]}""");
            buffer.Position=0;
            using var zip=new ZipArchive(buffer,ZipArchiveMode.Read,true);
            var pack=await ReadCursePack(input,zip,ct);
            var mod=pack.Files.Values.Single();
            Require(mod.Relative=="mods/Demo 1.jar","manifest binding");
            await SavePackFile(Root(input),mod,ct);
            Require(System.IO.File.ReadAllBytes(Path.Combine(tmp.FullName,mod.Relative!)).SequenceEqual(Server.Payload),"pack member");
            Console.WriteLine("PASS CurseForge search, paging, IDs, version, distribution policy, credentials, fingerprint, downloads and pack files (mock HTTP)");
        } finally {tmp.Delete(true);}
    }
}
