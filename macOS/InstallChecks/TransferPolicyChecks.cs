// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal Func<string,CancellationToken,Task<HttpResponseMessage>?>? Override;
    }

    private static async Task CheckTransferPolicy(string root) {
        const string official = "https://piston-data.mojang.com/v1/objects/sample/client.jar";
        const string mirror = "https://bmclapi2.bangbang93.com/v1/objects/sample/client.jar";
        byte[] bytes = new byte[65_536];
        string digest = Convert.ToHexStringLower(SHA1.HashData(bytes));
        static JObject Policy(string files,string catalog,int threads=0,int kib=0) => new() {
            ["transfers"]=new JObject {["files"]=files,["catalog"]=catalog,["threads"]=threads,["limitKiB"]=kib}
        };
        static Task<HttpResponseMessage> Reply(byte[] payload) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new ByteArrayContent(payload) });
        try {
            var seen = new List<string>();
            Server.Override = (url,token) => {
                seen.Add(url);
                if (url == MirrorCatalog) return Reply("not-json"u8.ToArray());
                if (url == mirror) return Reply("truncated"u8.ToArray());
                if (url == official) return Reply(bytes);
                return null;
            };
            ConfigureTransfers(Policy("mirror","mirror",3));
            Require(TransferParallelism(8)==3,"Custom per-task concurrency ignored.");
            _ = await Catalog(new JObject(),default);
            Require(seen.SequenceEqual([MirrorCatalog,VersionManifest]),"Invalid mirror catalog did not fall back.");
            seen.Clear();
            _ = await InstallCatalog(default);
            Require(seen.SequenceEqual([VersionManifest]),"Mirrored metadata became authority for executable files.");
            seen.Clear();
            using (var result = new MemoryStream()) {
                await FetchInstallFile(official,result,bytes.Length,default,digest,bytes.Length);
                Require(seen.SequenceEqual([mirror,official]) && result.ToArray().SequenceEqual(bytes),
                    "Bad mirror payload did not recover from official source.");
            }
            Require(InstallCandidates(InstallAddress(official),false,false).Length==1 &&
                InstallCandidates(InstallAddress(FabricMeta+"1.21.1"),true,false).Length==1 &&
                InstallCandidates(InstallAddress("https://libraries.minecraft.net/x.jar"),true,false).Length==3,
                "Unexpected mirror, checksum or source mapping.");
            var redirect = new Uri("https://node.example/download/"+digest+"?s=test&e=1");
            Require(MirrorRedirect(new(mirror),new(mirror),redirect,digest,false)==digest,"BMCL signed node was not recognized.");
            foreach (string unsafeHop in new[]{"http://node.example/download/"+digest+"?s=test&e=1",
                "https://127.0.0.1/download/"+digest+"?s=test&e=1","https://node.example/download/"+new string('0',40)+"?s=x&e=1",
                "https://user@node.example/download/"+digest+"?s=x&e=1","https://node.example/other"}) {
                await Reject<InvalidDataException>(()=>Task.FromResult(MirrorRedirect(new(mirror),new(mirror),new(unsafeHop),digest,false)));
            }
            foreach (string blocked in new[] {"0.0.0.0","127.0.0.1","192.168.1.1","169.254.169.254","10.0.0.1","::1","fc00::1","fe80::1","::ffff:127.0.0.1"})
                Require(!PublicMirrorAddress(IPAddress.Parse(blocked)) && !SyntheticAddress(IPAddress.Parse(blocked)), "Private mirror address accepted.");
            ConfigureTransfers(Policy("adaptive","official"));
            Require(TransferTooSlow(TimeSpan.FromSeconds(9),8192,4_000_000) &&
                !TransferTooSlow(TimeSpan.FromSeconds(9),8192,9000),"Streaming slow source decision.");
            seen.Clear();
            Server.Override = (url,ct) => {
                seen.Add(url);
                if (url==official) return Task.FromException<HttpResponseMessage>(new TaskCanceledException("simulated idle timeout"));
                if (url==mirror) return Reply(bytes);
                throw new InvalidOperationException("Unexpected URI");
            };
            using (var result = new MemoryStream()) {
                await FetchInstallFile(official,result,bytes.Length,default,digest,bytes.Length);
                Require(seen.SequenceEqual([official,mirror]) && result.ToArray().SequenceEqual(bytes),
                    "Slow primary did not switch to verified mirror.");
            }
            ConfigureTransfers(Policy("official","official",2,256));
            Server.Override = (url,ct) => url==official ? Reply(bytes):throw new InvalidOperationException("Used a disabled mirror.");
            var clock=Stopwatch.StartNew();
            async Task Save(string name) {
                await using var stream = File.Create(Under(root,name));
                await FetchInstallFile(official,stream,bytes.Length,default,digest,bytes.Length);
            }
            await Task.WhenAll(Save("speed1"),Save("speed2"));
            Require(clock.ElapsedMilliseconds>=450 && !TransferTooSlow(TimeSpan.FromSeconds(15),2048,5_000_000),
                "Concurrent workers bypassed the task-wide bandwidth limit.");
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
            await Reject<OperationCanceledException>(()=>LimitDownload(2_000_000,stop.Token));
            await Reject<IOException>(()=>Task.Run(()=>ConfigureTransfers(Policy("custom","official"))));
        } finally {
            Server.Override=null;
            ConfigureTransfers(new JObject());
        }
        Console.WriteLine("PASS source ordering, trusted metadata, invalid mirror recovery, slow switch, parallel limit and cancellation");
    }
}
