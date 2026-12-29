// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.Worker;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record VanillaFile(string Local,string Relative,string Hash,string Cache,Uri Official);
    private sealed record VanillaPlan(string Client,JavaHome Java,VanillaFile[] Files,VanillaFile[] Missing);
    private sealed record VanillaCheck(bool ready,string? message,string[] missing,string? approval);
    private sealed record VanillaResult(int Generated=0,int Hits=0,string? Notice=null,string? Client=null);
    private sealed class WorkerLease(Process process):IDisposable {
        public void Dispose() {
            try {if (!process.HasExited) process.Kill();}
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) {}
        }
    }

    private static bool MatchesVanilla(string file,string expected,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var info=new FileInfo(file);
        if (!info.Exists || info.LinkTarget!=null || info.Length is <=0 or >536870912) return false;
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA1.HashData(stream)).Equals(expected,StringComparison.OrdinalIgnoreCase);
    }

    private static VanillaPlan LocalVanilla(PreviewWorld world,JObject input,CancellationToken token) {
        world.Verify();
        if (world.Actual!=null || world.Forecast==null || WorldGenRuntime.Requirements(world.Version) is not { } setup)
            throw new IOException("此版本只能预测地形。");
        if (input["root"]==null) throw new IOException("请先选择已安装原版客户端的游戏目录。");
        string root=Root(input),version=world.Version;
        string Standard(string id) => Under(root,"versions",Name(id),id+".jar");
        var candidates=new List<string> {Standard(version)};
        if (input.Value<string>("id") is {Length:>0} id && id!=version) {
            candidates.Add(Standard(id));
            // A local profile may refer to a separately installed vanilla JAR.
            // No metadata from it is used to launch Java or resolve dependencies.
            try {candidates.Add(Standard(ReadProfile(root,id).Jar));}
            catch (Exception e) when (e is IOException or InvalidDataException or Newtonsoft.Json.JsonException) {}
        }
        var client=candidates.Distinct().FirstOrDefault(file=>MatchesVanilla(file,setup.Client,token)) ??
            throw new IOException($"未找到校验通过的 {version} 原版客户端。请先安装该版本。");
        var java=InstalledJava().FirstOrDefault(j=>j.architecture=="arm64" && j.major>=setup.Java && !j.openJ9) ??
            throw new IOException($"原版生成需要本机的 Apple 芯片版 Java {setup.Java} 或更高版本。");
        var files=new List<VanillaFile>();
        var missing=new List<VanillaFile>();
        void Inspect(string source,string relative,string hash,string url) {
            string cache=Under(world.Storage,"WorldExplorer","Runtime",hash);
            string local=MatchesVanilla(source,hash,token) ? source:cache;
            var file=new VanillaFile(local,relative,hash,cache,new Uri(url));
            if (local==cache && !MatchesVanilla(cache,hash,token)) missing.Add(file);
            files.Add(file);
        }
        foreach (var lib in setup.Libraries)
            Inspect(Under(root,"libraries",lib.Path),"libraries/"+lib.Path,lib.Sha1,"https://libraries.minecraft.net/"+lib.Path);
        if (setup.Mapping is {Length:40} mapping)
            Inspect(Under(Path.GetDirectoryName(client)!,"client_mappings.txt"),"versions/"+version+"/client_mappings.txt",
                mapping,"https://piston-data.mojang.com/v1/objects/"+mapping+"/client.txt");
        return new(client,new(java.path,java.major),files.ToArray(),missing.ToArray());
    }

    // Only this separately confirmed operation may access the network. The
    // target, digest and component list come from the embedded vanilla index.
    private static async Task<VanillaCheck> InspectVanilla(PreviewWorld world,JObject input,bool install,CancellationToken token) {
        VanillaPlan plan;
        try {plan=LocalVanilla(world,input,token);}
        catch (IOException e) when (!install) {return new(false,e.Message,[],null);}
        if (plan.Missing.Length==0) return new(true,null,[],null);
        string approval=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            world.Version+"/"+string.Join("/",plan.Missing.Select(f=>f.Hash)))));
        if (!install) return new(false,$"原版生成还需要 {plan.Missing.Length} 个官方支持文件。",
            plan.Missing.Select(f=>f.Official.Host+" / "+Path.GetFileName(f.Relative)).ToArray(),approval);
        if (!input.Value<bool>("confirmed") || input.Value<string>("approval")!=approval ||
            input.Value<string>("expected")!=world.Key)
            throw new IOException("所需支持文件已经变化，请重新检查并确认。");
        long remaining=384L<<20;
        byte[] buffer=new byte[65536];
        for (int i=0;i<plan.Missing.Length;i++) {
            var file=plan.Missing[i];
            world.Verify();
            Report($"正在补齐原版支持文件 {i+1} / {plan.Missing.Length}",i/(double)plan.Missing.Length);
            using var response=await Net.GetAsync(file.Official,HttpCompletionOption.ResponseHeadersRead,token);
            response.EnsureSuccessStatusCode();
            long limit=Math.Min(64L<<20,remaining);
            if (response.Content.Headers.ContentLength>limit) throw new IOException("原版支持文件超出大小限制。");
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
            await using var stream=await response.Content.ReadAsStreamAsync(token);
            string cache=Under(world.Storage,"WorldExplorer","Runtime",file.Hash);
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            string pending=cache+"."+Guid.NewGuid().ToString("N")+".part";
            try {
                await using (var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    while (true) {
                        idle.CancelAfter(TimeSpan.FromSeconds(35));
                        int size=await stream.ReadAsync(buffer,idle.Token);
                        if (size==0) break;
                        limit-=size;
                        remaining-=size;
                        if (limit<0) throw new IOException("原版支持文件超出大小限制。");
                        await MeterFileDownload(size,idle,token);
                        await output.WriteAsync(buffer.AsMemory(0,size),token);
                    }
                }
                if (!MatchesVanilla(pending,file.Hash,token)) throw new IOException("原版支持文件校验失败，请稍后重试。");
                world.Verify();
                File.Move(pending,Under(world.Storage,"WorldExplorer","Runtime",file.Hash),true);
            } finally {File.Delete(pending);}
        }
        return new(true,null,[],null);
    }

    private static async Task<VanillaResult> GenerateVanilla(PreviewWorld world,JObject input,WorldDimension dim,
        int left,int front,int chunks,ChunkColumnData?[] columns,CancellationToken token) {
        int count=0,hits=0;
        string? client=null;
        DirectoryInfo? scratch=null;
        try {
            Report("正在校验本机原版客户端和支持文件…",0.02);
            var plan=LocalVanilla(world,input,token);
            if (plan.Missing.Length>0) return new(Notice:"请先补齐原版支持文件。");
            client=plan.Client;
            // Execute only a private snapshot. ResolveAsync hashes the copied
            // inputs again before use, with no mutable game paths on -cp.
            scratch=Directory.CreateTempSubdirectory("PCLLF-world-input-");
            void Copy(string source,string relative) {
                token.ThrowIfCancellationRequested();
                var target=Under(scratch.FullName,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source,target);
            }
            Copy(client,"versions/"+world.Version+"/"+world.Version+".jar");
            foreach (var file in plan.Files) Copy(file.Local,file.Relative);
            var runtime=await WorldGenRuntime.ResolveAsync(scratch.FullName,world.Version,world.Forecast!.Seed,
                null,[plan.Java],token,allowDownload:false);
            if (runtime==null) return new(Notice:"原版客户端或支持库校验未通过。");
            string cache=Under(world.Storage,"WorldExplorer","Generated");
            var keys=new List<ChunkKey>();
            for (int z=0;z<chunks;z++) for (int x=0;x<chunks;x++) {
                int cx=left+x,cz=front+z;
                _=Under(cache,runtime.CacheKey,((int)dim).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    $"r.{cx>>5}.{cz>>5}",$"c.{cx}.{cz}.nbtz");
                keys.Add(new(dim,cx,cz));
            }
            keys=keys.OrderBy(k=>Math.Max(Math.Abs(k.ChunkX-left-chunks/2),Math.Abs(k.ChunkZ-front-chunks/2))).ToList();
            Report("正在准备原版地形，首次生成需要一些时间…",0.10);
            await using var worker=new HeadlessWorldGenClient(runtime,p=>new WorkerLease(p),cache);
            await foreach (var data in worker.GenerateAsync(keys,token)) {
                if (data.Fidelity!=ChunkFidelity.FullBlocks || data.Key.Dimension!=dim) continue;
                int index=(data.Key.ChunkZ-front)*chunks+data.Key.ChunkX-left;
                if ((uint)index>=columns.Length || columns[index]!=null) continue;
                columns[index]=data;
                hits=worker.CacheHits;
                count++;
                Report($"原版区块 {count} / {columns.Length}",0.10+count*0.78/columns.Length);
            }
            return new(count,hits,count==columns.Length ? null:worker.Status,client);
        } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            TimeoutException or System.ComponentModel.Win32Exception) {
            token.ThrowIfCancellationRequested();
            return new(count,hits,e is IOException ? e.Message:"原版生成进程暂时不可用。",client);
        } finally {
            if (scratch!=null && scratch.Exists && scratch.LinkTarget==null) {
                try {scratch.Delete(true);}
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) {}
            }
        }
    }
}
