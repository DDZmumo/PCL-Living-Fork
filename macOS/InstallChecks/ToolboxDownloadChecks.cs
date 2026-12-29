// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed class ManualFiles:HttpMessageHandler {
        public readonly byte[] Bytes = new byte[(3<<20)+17];
        public string Mode = "valid";
        public int Active,Peak,Requests;
        public Action? BeforeFile;
        public ManualFiles() {
            for (int i=0;i<Bytes.Length;i++) Bytes[i] = (byte)(i*31);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            Interlocked.Increment(ref Requests);
            Require(request.Headers.Authorization == null && !request.Headers.Contains("Cookie"),"Private headers exposed.");
            if (Mode == "redirect") return new HttpResponseMessage(HttpStatusCode.Redirect) {
                Headers = {Location = new Uri("https://127.0.0.1/file")}
            };
            if (request.Headers.Range?.Ranges.SingleOrDefault() is not {From:long start,To:long end} || Mode == "plain") {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) };
            }
            bool probe = start == 0 && end == 0;
            if (!probe) {
                Require(request.Headers.IfRange?.EntityTag?.Tag == "\"source\"","Ranges missing If-Range.");
                int current = Interlocked.Increment(ref Active);
                Peak = Math.Max(Peak,current);
                try {
                    Interlocked.Exchange(ref BeforeFile,null)?.Invoke();
                    await Task.Delay(30,token);
                } finally {Interlocked.Decrement(ref Active);}
            }
            var content = new ByteArrayContent(Bytes,(int)start,(int)(end-start+1));
            content.Headers.ContentRange = new ContentRangeHeaderValue(start,end,Bytes.Length);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content=content };
            if (Mode != "no-tag") response.Headers.ETag = new EntityTagHeaderValue(Mode == "replace" && !probe ? "\"changed\"":"\"source\"");
            return response;
        }
    }

    private static async Task CheckToolboxDownload(string root) {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        await CheckPageImages();
        string folder = Directory.CreateDirectory(Under(root,"手动下载")).FullName;
        var identity = DirectoryBinding.Capture(folder);
        var server = new ManualFiles();
        using var client = new HttpClient(server);
        var request = new JObject { ["root"]=folder,["device"]=identity.Device,["inode"]=identity.Inode,
            ["url"]="https://example.org/fixture.bin?content=1",["name"]="测试.bin",["approved"]=true,
            ["sha256"]=Convert.ToHexStringLower(SHA256.HashData(server.Bytes)),["transfers"]=new JObject {["threads"]=3} };
        string target = Under(folder,"测试.bin");
        async Task RejectDownload(JObject input) {
            try {await FileDownload(input,client,default);}
            catch (Exception e) when (e is IOException or ArgumentException or InvalidDataException) {return;}
            throw new Exception("Unexpected manual download.");
        }
        void Clean() => Require(!Directory.EnumerateFileSystemEntries(folder).Any(),"Temporary download file leaked.");
        ConfigureTransfers(request);
        try {
            foreach (var value in new[]{"http://example.org/demo","https://user:pass@example.org/","file:///tmp/name",
                     "https://localhost/","https://127.0.0.1/file","https://[::1]/file","https://machine.local/file"}) {
                var bad = (JObject)request.DeepClone();
                bad["url"] = value;
                await RejectDownload(bad);
            }
            foreach (var value in new[]{"../outside",".command"," bad ","a:b","dir\\child","a\u202etxt"}) {
                var bad = (JObject)request.DeepClone();
                bad["name"] = value;
                await RejectDownload(bad);
            }
            request["approved"] = false;
            await RejectDownload(request);
            request["approved"] = true;
            Require(server.Requests == 0,"Rejected targets must not make any HTTP request.");
            server.Mode = "redirect";
            await RejectDownload(request);
            Clean();
            server.Mode = "replace";
            await RejectDownload(request);
            Clean();
            server.Mode = "valid";
            using var cancelled = new CancellationTokenSource();
            server.BeforeFile = cancelled.Cancel;
            await Reject<OperationCanceledException>(()=>FileDownload(request,client,cancelled.Token));
            Clean();
            var stale = (JObject)request.DeepClone();
            stale["inode"] = identity.Inode+1;
            await RejectDownload(stale);
            var corrupt = (JObject)request.DeepClone();
            corrupt["sha256"] = new string('b',64);
            await RejectDownload(corrupt);
            Clean();
            server.BeforeFile = ()=>File.WriteAllText(target,"external");
            await RejectDownload(request);
            Require(File.ReadAllText(target) == "external","Concurrent target was replaced.");
            File.Delete(target);
            foreach (var mode in new[]{"valid","plain","no-tag"}) {
                server.Mode = mode;
                var result = JObject.FromObject(await FileDownload(request,client,default));
                Require(result.Value<int>("connections") == (mode == "valid" ? 3 : 1) &&
                    File.ReadAllBytes(target).SequenceEqual(server.Bytes) &&
                    (File.GetUnixFileMode(target) & UnixFileMode.UserExecute) == 0,
                    "Wrong download size, content or parallelism.");
                File.Delete(target);
                Clean();
            }
            Require(server.Peak is >= 2 and <= 3,"Expected concurrent bounded byte ranges.");
            Console.WriteLine("PASS toolbox file URL, DNS target, redirect and name guards, parallel ranges, ETag replacement, cancellation, serial fallback and exclusive save");
        } finally {ConfigureTransfers(new JObject());}
    }
}
