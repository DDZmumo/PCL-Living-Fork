// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class PlatformFixture {
        internal bool NoRange;
        internal int RangeCount;
        private HttpResponseMessage ReadRange(HttpRequestMessage request,byte[] contents) {
            Interlocked.Increment(ref RangeCount);
            if (NoRange) return new(HttpStatusCode.OK) {Content=new ByteArrayContent(contents)};
            var range = request.Headers.Range!.Ranges.Single();
            int first=(int)range.From!,last=(int)range.To!;
            var message = new HttpResponseMessage(HttpStatusCode.PartialContent) {
                Content=new ByteArrayContent(contents[first..(last+1)])
            };
            message.Content.Headers.ContentRange=new System.Net.Http.Headers.ContentRangeHeaderValue(first,last,contents.Length);
            return message;
        }

        internal void Archive(string project,string loader,string path) {
            Add(project);
            using var memory = new MemoryStream();
            using (var zip=new ZipArchive(memory,ZipArchiveMode.Create,true)) {
                zip.CreateEntry("pack.mcmeta");
                zip.CreateEntry(path);
            }
            var data = Files[project] = memory.ToArray();
            var version = Versions[project];
            version["loaders"] = new JArray(loader);
            version["files"] = new JArray(new JObject {
                ["primary"]=true,["size"]=data.Length,["filename"]=project+".zip",
                ["url"]=$"https://cdn.modrinth.com/data/{project}/versions/{project}v1/{project}.zip",
                ["hashes"]=new JObject {["sha512"]=Convert.ToHexStringLower(SHA512.HashData(data)),["sha1"]=Digest(data)}
            });
        }
    }

    private static async Task CheckReview(JObject template,string mods) {
        void Verify(bool ok,string label) {if (!ok) throw new IOException("Review fixture failed: "+label);}
        var review=(JObject)template.DeepClone();
        review["action"]="review";review["checkDependencies"]=true;review["checkCompatibility"]=true;
        review["requests"]=new JArray(new JObject {["project"]="example",["revision"]="examplev1"});
        async Task<JObject> Run(JObject request)=>JObject.FromObject(await CompleteDependencies(request,default));
        async Task Block(JObject request) {
            try {await Run(request);} catch (Exception e) when (e is IOException or InvalidDataException) {return;}
            throw new IOException("Expected refusal for stale approval.");
        }
        JObject Commit(JObject plan) {
            var install=(JObject)review.DeepClone();
            install["action"]="commit";
            install["confirmed"]=true;
            install["proof"]=plan["proof"];
            return install;
        }
        var report = await Run(review);
        Verify(report["files"]!.Count()==3 && Server.RangeCount>=3 &&
            report["files"]!.All(f=>!f.Value<bool>("unverified")) && !report["conflicts"]!.Any(),"real LF ranged declarations");
        Verify(!Directory.EnumerateFileSystemEntries(mods).Any(),"read-only preview");
        var commit = Commit(report);
        commit["confirmed"]=false;
        await Block(commit);
        commit["confirmed"]=true;
        string peer=Path.Combine(mods,"peer.jar");
        File.WriteAllBytes(peer,Server.Files["support"]);
        await Block(commit);
        var existing = await Run(review);
        Verify(existing["files"]!.Count(f=>f.Value<bool>("installed"))==1,"installed fingerprint");
        File.Delete(peer);
        Server.NoRange=true;
        var fallback=await Run(review);
        Verify(fallback["files"]!.All(f=>f.Value<bool>("unverified")),"range unavailable");
        Server.NoRange=false;
        Server.Corrupt=true;
        await Block(Commit(fallback));
        Verify(!Directory.EnumerateFileSystemEntries(mods).Any(),"corrupt staged files were published");
        Server.Corrupt=false;
        await Run(commit);
        Verify(Directory.EnumerateFiles(mods).Count()==3,"commit transitive");
        foreach (var p in Directory.EnumerateFiles(mods)) File.Delete(p);
        var primary=Commit(report);
        primary["primaryOnly"]=true;
        await Run(primary);
        Verify(Directory.EnumerateFiles(mods).Single().EndsWith("example.jar"),"primary only");
        File.Delete(Path.Combine(mods,"example.jar"));
        Server.Add("conflict",breaks:"example");
        string conflict=Path.Combine(mods,"conflict.jar");
        File.WriteAllBytes(conflict,Server.Files["conflict"]);
        var problematic=await Run(review);
        Verify(problematic["conflicts"]!.Any() && problematic["primaryConflicts"]!.Any(),"detected declared conflict before write");
        await Block(Commit(problematic));
        Verify(Directory.EnumerateFiles(mods).Single()==conflict,"preserved existing file after final conflict");
        File.Delete(conflict);
        Server.Add("unrelated",game:"1.19.2");
        review["requests"]=new JArray(new JObject {["project"]="example"},new JObject {["project"]="support"},new JObject {["project"]="unrelated"});
        var batch=await Run(review);
        Verify(batch["files"]!.Count()==3 && batch["skipped"]!.Count()==1,"batch incompatible skip and shared dependency");
        await Run(Commit(batch));
        Verify(Directory.EnumerateFiles(mods).Count()==3,"batch publication");
        foreach (var p in Directory.EnumerateFiles(mods)) File.Delete(p);
        Server.Archive("paper","minecraft","assets/a/t.txt");
        Server.Archive("clouds","minecraft","assets/b/t.txt");
        Server.Archive("light","iris","shaders/sky.fsh");
        foreach (var (kind,projects,folder) in new[] {
            ("resourcepack",new[]{"paper","clouds"},"resourcepacks"),("shader",new[]{"light"},"shaderpacks")
        }) {
            review["kind"]=kind;
            review["requests"]=new JArray(projects.Select(p=>new JObject {["project"]=p}));
            var files = await Run(review);
            Verify(files["files"]!.Count()==projects.Length,"archive preview "+kind);
            await Run(Commit(files));
            string path=Path.Combine(Path.GetDirectoryName(mods)!,folder);
            Verify(Directory.EnumerateFiles(path).Count()==projects.Length,"archive publication "+kind);
            await Block(Commit(files));
            Verify((await Run(review))["files"]!.All(item=>item.Value<bool>("installed")),"avoid overwrite "+kind);
        }
        string world = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(mods)!,"saves","Test")).FullName;
        File.WriteAllText(Path.Combine(world,"level.dat"),"unchanged");
        Server.Archive("datatest","datapack","data/p/functions/intro.mcfunction");
        review["requests"]=new JArray(new JObject {["project"]="datatest"});
        review["kind"]="datapack";review["world"]="Test";
        var datapack=await Run(review);
        await Run(Commit(datapack));
        Verify(File.Exists(Path.Combine(world,"datapacks","datatest.zip")) &&
            File.ReadAllText(Path.Combine(world,"level.dat"))=="unchanged","targeted datapack only");
        Console.WriteLine("PASS read-only range inspection, dependency inventory, stale approvals, tamper cleanup, primary-only, batch mods, resources and shaders");
    }
}
