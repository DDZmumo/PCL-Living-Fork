// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // These are coordinates and pins only. No third-party native or game
    // executable is bundled. A local instance cannot select another library.
    private sealed record LegacyArtifact(string Coordinate, string Url, long Bytes, string Sha1, string Sha256) {
        internal string Relative => LibraryPath(Coordinate);
        internal JObject Library() => new() {
            ["name"] = Coordinate,
            ["downloads"] = new JObject {["artifact"] = new JObject {
                ["path"] = Relative, ["url"] = Url, ["sha1"] = Sha1, ["sha256"] = Sha256, ["size"] = Bytes
            }}
        };
    }

    // https://meta.prismlauncher.org/v1/org.lwjgl/2.9.4-nightly-20150209.json
    // The ARM selectors in that document are not interchangeable with Mojang's
    // Intel OS X natives. Bind all three extracted files to their package pins.
    private const string Lwjgl2Version = "2.9.4-nightly-20150209";
    private static readonly LegacyArtifact[] ArmNatives = [
        new("org.lwjgl.lwjgl:lwjgl-platform:"+Lwjgl2Version+":natives-macos-arm64",
            "https://github.com/MinecraftMachina/lwjgl/releases/download/2.9.4-20150209-mmachina.2/lwjgl-platform-2.9.4-nightly-20150209-natives-osx.jar",
            488316,"eff546c0b319d6ffc7a835652124c18089c67f36","a14379458c749872a1e183e88edceaab87c762328fb031481d98d0aaed5e6311"),
        new("net.java.jinput:jinput-platform:2.0.5:natives-macos-arm64",
            "https://raw.githubusercontent.com/r58Playz/jinput-m1/main/plugins/OSX/bin/jinput-platform-2.0.5.jar",
            10031,"5189eb40db3087fb11ca063b68fa4f4c20b199dd","571bdd9e576025f2a3d112da96e3152397bc6d95aa1788ea58164892010b4c6f")
    ];

    private static readonly LegacyArtifact[] LiteHelpers = [
        new("net.minecraft:launchwrapper:1.12","https://libraries.minecraft.net/net/minecraft/launchwrapper/1.12/launchwrapper-1.12.jar",
            32999,"111e7bea9c968cdb3d06ef4632bf7ff0824d0f36","57f402b626d16cc2705bf2a37add7adbb074f0ca3b3102fa6e23aa303dae682f"),
        new("net.minecraft:launchwrapper:1.11","https://libraries.minecraft.net/net/minecraft/launchwrapper/1.11/launchwrapper-1.11.jar",
            33143,"9c0592c6e1e9ea296a70948081bd4cc84dda1289","e74b65b8948446982a506a96176dd8baf4688237ba4903f56ca6f667b6c7ee42"),
        new("org.ow2.asm:asm-all:5.2","https://repo.maven.apache.org/maven2/org/ow2/asm/asm-all/5.2/asm-all-5.2.jar",
            247787,"2ea49e08b876bbd33e0a7ce75c8f371d29e1f10a","7fbffbc1db3422e2101689fd88df8384b15817b52b9b2b267b9f6d2511dc198d"),
        new("org.ow2.asm:asm-all:5.0.3","https://repo.maven.apache.org/maven2/org/ow2/asm/asm-all/5.0.3/asm-all-5.0.3.jar",
            241639,"4333508b8dd8ee72aa4e39afa713b3a74579b773","09d44e6adddaab9fd89ea3164c439f71c755769fa8d3a940352ab3d2003b98ff")
    ];

    // Matched against the historical versions.json used by
    // MinecraftDownloadCatalog.DlLiteLoaderListMain. Retain exact content
    // instead of following a mutable SNAPSHOT label or an old HTTP repository.
    private static readonly Dictionary<string,LegacyArtifact> LiteReleases = new() {
        ["1.12.2"] = Lite("1.12.2-SNAPSHOT",1680383,"d71bcab251d1b36e4827c8f7e7499596a1bd7c62","d7d6dbfb704e5e4393d4337c4af0ba21f680a6d42b36ddae4a2c7db59885d30e"),
        ["1.12.1"] = Lite("1.12.1-SNAPSHOT",1687807,"e4a4ca371083391192d5a2dc6b97d0a2996e083c","cf2b8f1cf7d20f5774b39bcaf96efe8448aac5aaed07b5230d449042b3c36a13"),
        ["1.12"] = Lite("1.12-SNAPSHOT",1687699,"58453a5f375b0e3efe19125e73014145673eca80","24fe09c49bb823a1685b4bc5f35f63c7a8c15e51e863dea5a3700f3cad3f08ad"),
        ["1.11.2"] = Lite("1.11.2-SNAPSHOT",1685422,"c76c4c716c8f727267f68f2dc4361fb580aaf9e6","f063b4c03bb01993bfbc5bda2e74a15e9a22a98933a61e9c823e2cc1f07f2a60"),
        ["1.11"] = Lite("1.11-SNAPSHOT",1577336,"8e89317041dd55feba1dadbd3e84f3940113fc68","07550fd53387aa79e7862574c34042024f94fe0a7a5f42b55ef956d15bbe1943"),
        ["1.10.2"] = Lite("1.10.2",1477661,"f88852339ad79b7d66cc7f3d5caaebfac7356dfe","06f81c56c5546de10b6c302173d533c56fac183729d21f46605e872d9a2e0623"),
        ["1.9.4"] = Lite("1.9.4",1404060,"00579b466fd7533fba0399cfb1731bd4f41e31cc","0107a237fd59f71f75141def6536971b61eac76110f2943d4e6311e85ea19f4d"),
        ["1.9"] = Lite("1.9-SNAPSHOT",1380321,"750390ec4e4bdd29be825918f5c8771f69f40755","a685eb2bacddbd84536c48e59df2dec2780510f4e77db835fa8b0ed2de65a605"),
        ["1.8.9"] = Lite("1.8.9-SNAPSHOT",1280555,"ba18ae3974825642845ef4891e72fe96644f5db0","63a5ee3e0bb633176458bcc7ba014df9f72ea185c86a23dfb81723ad29cc4b03")
    };
    private static LegacyArtifact Lite(string version,long bytes,string sha1,string sha256) =>
        new("com.mumfrey:liteloader:"+version,
            $"https://mirrors.ustc.edu.cn/bmclapi/com/mumfrey/liteloader/{version}/liteloader-{version}.jar",bytes,sha1,sha256);
    private static IEnumerable<LegacyArtifact> LiteFiles(string game) {
        if (!LiteReleases.TryGetValue(game,out var build)) throw new IOException("没有已核实的 LiteLoader 构建。");
        yield return LiteHelpers[game is "1.8.9" or "1.9" ? 1:0];
        yield return LiteHelpers[game == "1.12.2" ? 2:3];
        yield return build;
    }
    private static string? LitePin(string game) => LiteReleases.GetValueOrDefault(game)?.Coordinate.Split(':')[2];

    private static LegacyArtifact? LegacyPin(string url) =>
        ArmNatives.Concat(LiteHelpers).Concat(LiteReleases.Values).FirstOrDefault(p=>p.Url==url);

    private static async Task FetchLegacyArtifact(LegacyArtifact pin, Stream output,CancellationToken token) {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var slot = new TransferMetrics.DownloadSlot();
        Uri uri = new(pin.Url);
        TimeSpan timeout = TimeSpan.FromSeconds(45);
        for (int hop=0;hop<2;hop++) {
            idle.CancelAfter(timeout);
            using var response = await Net.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,idle.Token);
            if (hop==0 && uri.IdnHost=="github.com" && IsRedirect(response.StatusCode) &&
                response.Headers.Location is {IsAbsoluteUri:true} next && next.Scheme=="https" &&
                next.IsDefaultPort && next.UserInfo.Length==0 && next.Fragment.Length==0 &&
                next.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com") {
                uri = next;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length!=pin.Bytes)
                throw new InvalidDataException("兼容库大小与内置清单不符。");
            await using var source = await response.Content.ReadAsStreamAsync(idle.Token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[65536];
            long total = 0;
            while (true) {
                idle.CancelAfter(timeout);
                int count = await source.ReadAsync(buffer,idle.Token);
                if (count==0) break;
                if ((total+=count)>pin.Bytes) throw new InvalidDataException("兼容库超过声明大小。");
                await MeterFileDownload(count,idle,token);
                hash.AppendData(buffer,0,count);
                await output.WriteAsync(buffer.AsMemory(0,count),token);
                TransferMetrics.Write(count);
            }
            if (total!=pin.Bytes || Convert.ToHexStringLower(hash.GetHashAndReset())!=pin.Sha256)
                throw new InvalidDataException("旧版兼容库 SHA-256 校验失败。");
            return;
        }
        throw new IOException("兼容库下载地址无效。");
    }

    private static void VerifyLegacyLibraries(string root, MacProfile profile, string? native, CancellationToken token) {
        if (!profile.LegacyJava8) return;
        var coordinates = MacLibraries(profile.Json).Select(lib=>lib.Value<string>("name")).ToHashSet(StringComparer.Ordinal);
        IEnumerable<LegacyArtifact> pins = ArmNatives;
        if (profile.Game.ModLoaders == ModLoaders.LiteLoader) pins = pins.Concat(LiteFiles(profile.Game.VanillaName));
        foreach (var artifact in pins) {
            token.ThrowIfCancellationRequested();
            if (!coordinates.Contains(artifact.Coordinate))
                throw new IOException("缺少受支持的旧版兼容库，请先修复游戏。");
            if (native == null) continue;
            using var stream = ReportSource.Read(root,"libraries/"+artifact.Relative,long.MinValue,long.MaxValue,out _)
                ?? throw new IOException("无法读取已安装的旧版兼容库。");
            if (stream.Length != artifact.Bytes ||
                Convert.ToHexStringLower(SHA256.HashData(new TransferMetrics.Reader(stream))) != artifact.Sha256)
                throw new InvalidDataException("已安装的兼容库已变化，请修复游戏。");
            if (!ArmNatives.Contains(artifact)) continue;
            stream.Position = 0;
            using var zip = new ZipArchive(stream,ZipArchiveMode.Read);
            foreach (string leaf in artifact == ArmNatives[0] ? new[] {"liblwjgl.dylib","openal.dylib"} : ["libjinput-osx.jnilib"]) {
                token.ThrowIfCancellationRequested();
                var member = zip.GetEntry(leaf);
                if (member == null || member.Length is <=0 or > 4_194_304) throw new IOException("原生库文件不完整。");
                using var source = member.Open();
                using var target = new FileStream(Under(native,leaf),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                FileTaskProgress.CopyStream(source,target,token);
            }
        }
    }
}
