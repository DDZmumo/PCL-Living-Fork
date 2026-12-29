// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Mac;

internal static partial class Host {
    // Same bundled upstream build and digest as LF LocalSkinLaunchSupport.
    // The version JSON, user JVM template and login server cannot choose an agent.
    private const string AgentHash = "9c7f4343e6c82034958ffb48c14a2cb0c85928be7283103ce17da00c6d5a7b10";

    static partial void ApplyAccountLaunch(JObject input, string native, List<string> jvm, List<string> game, CancellationToken token) {
        string? kind = input.Value<string>("accountProvider");
        if (kind == null && input["accountEndpoint"] == null && input["accountMetadata"] == null) return;
        token.ThrowIfCancellationRequested();
        string address = input.Value<string>("accountEndpoint") ?? "";
        string metadata = input.Value<string>("accountMetadata") ?? "";
        if (metadata.Length is < 2 or > 65536 || !Guid.TryParseExact(input.Value<string>("uuid"),"N",out var profile) ||
            profile == Guid.Empty || input.Value<string>("clientId") != "0" || input.Value<string>("xuid") != "0")
            throw new IOException("账号会话与启动计划不一致。");
        var document = JObject.Parse(metadata, new JsonLoadSettings {DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error});
        if (document["meta"] is not JObject || metadata.Contains(AccessPlaceholder,StringComparison.Ordinal))
            throw new IOException("账号会话的验证信息无效。");
        if (kind == "offlineSkin") {
            if (input.Value<bool?>("demo") != true || !game.Contains("--demo") || !game.Contains("--disableMultiplayer") ||
                !game.Contains("--disableChat") || !AuthlibEndpoint.TryParse(address,out var uri) ||
                uri.Scheme != Uri.UriSchemeHttp || uri.Host != "127.0.0.1" || uri.Port < 1024 ||
                uri.AbsoluteUri != address || uri.AbsolutePath.Length != 34 || !address.EndsWith('/') ||
                !Guid.TryParseExact(uri.AbsolutePath[1..^1],"N",out var scope) || scope == Guid.Empty ||
                document["skinDomains"] is not JArray {Count:1} domains || domains[0].Value<string>() != "127.0.0.1")
                throw new IOException("离线外观仅支持本次试玩的本地服务。");
        } else if (kind == "external") {
            if (AccountOperations.SecureSite(address).AbsoluteUri.TrimEnd('/') != address ||
                input.Value<string>("approvedServer") != address)
                throw new IOException("外置登录接收方与已确认的地址不一致。");
        } else throw new IOException("账号类型无效。");
        if (native.Contains('=') || jvm.Any(x => x.StartsWith("-javaagent:",StringComparison.OrdinalIgnoreCase) ||
            x.StartsWith("-Dauthlibinjector.",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("验证组件的临时路径无效或存在重复的认证参数。");

        using var source = typeof(LocalYggdrasilServer).Assembly.GetManifestResourceStream(@"Launch\authlib-injector.jar")
            ?? throw new IOException("启动器缺少内置验证组件。");
        if (source.Length is < 1 or > MmcRuntimeAuthenticationSupport.MaximumAgentBytes)
            throw new IOException("内置验证组件大小异常。");
        var bytes = new byte[(int)source.Length];
        source.ReadExactly(bytes);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != AgentHash)
            throw new IOException("内置验证组件校验失败。");
        string path = Under(native, LegacyAuthenticationAgentSources.SkinSiteAgentFile);
        token.ThrowIfCancellationRequested();
        var options = new FileStreamOptions {Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None};
        if (OperatingSystem.IsMacOS()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var output = new FileStream(path,options)) {
            output.Write(bytes);
            output.Flush(true);
        }
        jvm.InsertRange(0, new[] {
            "-javaagent:" + path + "=" + address,
            "-Dauthlibinjector.side=client", "-Dauthlibinjector.noLogFile=true",
            "-Dauthlibinjector.yggdrasil.prefetched=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(metadata))
        });
    }

    // The Swift launcher owns the JVM. Start the loopback service before the
    // plan, hand it the exact child PID after Process.run(), and close stdin
    // without sending a PID on cancellation. No image or token enters argv.
    static async Task<int> RunMacSkinService() {
        try {
            Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
            var request = await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25));
            if (request is not { Length: >0 and <=32768 }) return 1;
            var input = JObject.Parse(request);
            BindDirectory(input);
            string root = Root(input);
            string name = input.Value<string>("player") ?? "";
            if (name.Length is <1 or >16 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                !Guid.TryParseExact(input.Value<string>("uuid"),"N",out Guid id)) return 1;
            if (id == Guid.Empty) id = Guid.Parse(OfflinePlayerUuid.GetDefault(name));
            OfflineSkinTextures? textures;
            using (var fileLock = SkinLease(root,CancellationToken.None)) {
                var library = new SkinLibraryStore(Under(root,"SkinLibrary"),Png.Decode);
                textures = library.ReadOfflineTextures(name);
            }
            if (textures == null) {Console.WriteLine("{\"available\":false}");return 0;}
            await using var server = new LocalYggdrasilServer(new(name,id,textures));
            var created = DateTime.UtcNow.AddSeconds(-2);
            Console.WriteLine(JsonConvert.SerializeObject(new {
                available = true, uuid = id.ToString("N"), address = server.Endpoint.Address.AbsoluteUri,
                metadata = server.Endpoint.Metadata
            }));
            await Console.Out.FlushAsync();
            string? reply = await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(30));
            if (!int.TryParse(reply,NumberStyles.None,CultureInfo.InvariantCulture,out int pid) || pid <= 1 || pid == Environment.ProcessId)
                return 0;
            using var process = Process.GetProcessById(pid);
            if (process.HasExited || process.StartTime.ToUniversalTime() < created) return 0;
            await process.WaitForExitAsync();
            return 0;
        } catch (Exception e) when (e is not OutOfMemoryException) {
            // Do not return private filesystem paths or any partial request.
            return 1;
        }
    }
}
