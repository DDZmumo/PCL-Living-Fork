// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const long JavaArchiveLimit = 768L << 20;

    // JavaRuntimeCatalog verifies that the release belongs to this vendor.
    // Net disables redirects, so whitelist CDNs for the two release links
    // that hand off an exact asset or checksum file to another host.
    private sealed class RuntimeTransport:HttpMessageHandler {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            Uri current = request.RequestUri ?? throw new IOException("缺少 Java 下载地址。");
            string origin = current.IdnHost;
            for (int hop=0;hop<5;hop++) {
                if (request.Method != HttpMethod.Get || current.Scheme != Uri.UriSchemeHttps || !current.IsDefaultPort ||
                    current.UserInfo.Length != 0 || current.Fragment.Length != 0 ||
                    !PermittedHost(origin,current.IdnHost,hop))
                    throw new IOException("Java 下载指向了未经确认的来源。");
                var reply = await Net.GetAsync(current,HttpCompletionOption.ResponseHeadersRead,token);
                if (reply.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return reply;
                using (reply) {
                    if (reply.Headers.Location is not Uri next) throw new IOException("Java 发行版的下载地址无效。");
                    current = next.IsAbsoluteUri ? next : new Uri(current,next);
                }
            }
            throw new IOException("Java 发行版的下载地址重定向过多。");
        }
        private static bool PermittedHost(string origin,string host,int hop) {
            if (hop == 0) return host is "api.foojay.io" or "api.github.com" or "github.com" or "aka.ms" or
                "cdn.azul.com" or "corretto.aws";
            return origin switch {
                "github.com" => host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or
                    "github-releases.githubusercontent.com",
                "aka.ms" => host is "download.visualstudio.microsoft.com" or "download.microsoft.com",
                _ => false
            };
        }
    }

    private static Task<IReadOnlyList<JavaRuntimePackage>> MacPackages(JObject input,JavaRuntimeCatalog catalog,CancellationToken token) =>
        catalog.SearchMacArchivesAsync(input.Value<int>("major"),input.Value<string>("architecture") ?? "arm64",
            input.Value<string>("distribution"),input.Value<string>("packageType"),token);

    private static async Task<object> RuntimeCatalog(JObject input,CancellationToken token) {
        using var client = new HttpClient(new RuntimeTransport());
        var packages = await MacPackages(input,new JavaRuntimeCatalog(client),token);
        return new { packages = packages.Select(p=>new {
            id = p.Id, major = p.MajorVersion, version = p.Version, file = p.FileName, size = p.Size,
            distribution = p.Distribution, title = JavaRuntimeCatalog.Distributions[p.Distribution],
            architecture = p.Architecture, packageType = p.PackageType
        }) };
    }

    private static async Task<object> RuntimePackage(JObject input,CancellationToken token) {
        if (input["approved"]?.Type != JTokenType.Boolean || !input.Value<bool>("approved"))
            throw new IOException("请先确认所选 Java 发行版。");
        string root = Root(input);
        using var client = new HttpClient(new RuntimeTransport());
        var catalog = new JavaRuntimeCatalog(client);
        Report("核对 Java 发行版",0.02);
        // The UI carries the selected identity, never a download URL or a
        // checksum. Re-query before download to reject stale catalogue rows.
        var list = await MacPackages(input,catalog,token);
        var package = list.FirstOrDefault(p=>p.Id == input.Value<string>("id") && p.FileName == input.Value<string>("file") &&
            p.Version == input.Value<string>("version") && p.Size == input.Value<long>("size"))
            ?? throw new IOException("Java 安装包信息已更新，请重新搜索。");
        var archive = await catalog.ResolveMacArchiveAsync(package,token);
        string destination = Under(root,$"java-{package.MajorVersion}-{package.Id}");
        if (Path.Exists(destination)) throw new IOException("此 Java 的安装目录已存在。请刷新本机列表或先移除旧副本。");
        string stage = Under(root,".pcl-java-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var identity = DirectoryBinding.Capture(stage);
        try {
            string path = Under(stage,".package.tar.gz");
            TransferMetrics.BeginBatch(1);
            await DownloadJavaArchive(client,package,archive,path,token);
            TransferMetrics.FileDone();
            identity.Verify();
            Report("验证并解包 Java",0.78);
            await ExtractJavaArchive(stage,path,package,token);
            File.Delete(path);
            var receipt = new JObject { ["schema"]=1,["package"]=JObject.FromObject(package),
                ["checksum"]=archive.Sha512 ?? archive.Sha256 };
            await File.WriteAllTextAsync(Under(stage,".pcl-runtime.json"),receipt.ToString(),token);
            token.ThrowIfCancellationRequested();
            identity.Verify();
            PublishDirectory(stage,destination);
            Report("Java 安装完成",1);
            return new { path = Under(destination,RuntimeJava) };
        } finally {
            boundDirectory?.Verify();
            if (Directory.Exists(stage)) {identity.Verify();Directory.Delete(stage,true);}
        }
    }

    private static async Task DownloadJavaArchive(HttpClient client,JavaRuntimePackage package,JavaRuntimeArchive archive,
        string target,CancellationToken token) {
        string digest = archive.Sha512 ?? archive.Sha256;
        if (package.Size is < 0 or > JavaArchiveLimit || digest.Length != (archive.Sha512 == null ? 64 : 128) ||
            !digest.All(char.IsAsciiHexDigit)) throw new InvalidDataException("Java 安装包的校验值或大小无效。");
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(timeout);
        using var slot = new TransferMetrics.DownloadSlot();
        using var reply = await client.GetAsync(archive.DownloadUri,HttpCompletionOption.ResponseHeadersRead,idle.Token);
        reply.EnsureSuccessStatusCode();
        long expected = package.Size > 0 ? package.Size : reply.Content.Headers.ContentLength ?? 0;
        if (expected > JavaArchiveLimit || reply.Content.Headers.ContentLength is long length && length != expected)
            throw new InvalidDataException("Java 下载文件的大小与目录不一致。");
        using var hash = IncrementalHash.CreateHash(archive.Sha512 == null ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA512);
        await using var source = await reply.Content.ReadAsStreamAsync(idle.Token);
        await using var output = new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        byte[] buffer = new byte[65536];
        long next = 0;
        while (true) {
            idle.CancelAfter(timeout);
            int count = await source.ReadAsync(buffer,idle.Token);
            if (count == 0) break;
            await MeterFileDownload(count,idle,token);
            if (output.Position+count > (expected > 0 ? expected : JavaArchiveLimit))
                throw new InvalidDataException("Java 安装包超过下载限制。");
            hash.AppendData(buffer,0,count);
            await output.WriteAsync(buffer.AsMemory(0,count),token);
            TransferMetrics.Write(count);
            if (output.Position >= next) {
                next = output.Position + (1 << 20);
                Report("下载并校验 Java",expected > 0 ? 0.06 + 0.7*output.Position/expected : 0.06);
            }
        }
        if (expected > 0 && output.Position != expected || !Convert.ToHexString(hash.GetHashAndReset())
                .Equals(digest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Java 安装包校验失败，未安装。");
    }

    // Return only an identity-checked package directory. Swift sends that
    // directory to the macOS Trash after checking the same identity again.
    private static object ManagedRuntimeLocation(JObject input) {
        string root = Root(input);
        string java = input.Value<string>("path") ?? "";
        var current = ReadRuntime(java);
        if (current == null || current.path != java || current.stamp != input.Value<string>("stamp"))
            throw new IOException("Java 文件已移动或修改，请刷新后重新选择。");
        string bundle = Path.GetRelativePath(root,java).Split('/')[0];
        var pattern = Regex.Match(bundle,@"\Ajava-(\d{1,2})-([a-f0-9]{32}|[a-f0-9]{40}(?:-[a-f0-9]{32})?)\z");
        if (!pattern.Success || int.Parse(pattern.Groups[1].Value) != current.major ||
            java != Under(root,bundle,RuntimeJava))
            throw new IOException("只能卸载工作台安装的 Java。");
        string folder = Under(root,bundle);
        if (pattern.Groups[2].Length == 32) {
            var receipt = new FileInfo(Under(folder,".pcl-runtime.json"));
            if (!receipt.Exists || receipt.Length is 0 or > 16384 ||
                InstallJson(File.ReadAllText(receipt.FullName))["package"]?.Value<string>("Id") != pattern.Groups[2].Value)
                throw new IOException("无法验证此 Java 的安装记录，未卸载。");
        }
        if (Directory.EnumerateFileSystemEntries(folder).Any(p=>Path.GetFileName(p) is not ("jre.bundle" or ".pcl-runtime.json" or ".DS_Store")))
            throw new IOException("此 Java 目录含有其他文件，请先检查目录。");
        var file = DirectoryBinding.Capture(folder);
        return new { path = folder, device = file.Device, inode = file.Inode };
    }
}
