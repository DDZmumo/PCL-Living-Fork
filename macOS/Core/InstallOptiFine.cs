// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string OptiFineMain = "net.minecraft.launchwrapper.Launch";
    private const string OptiFineTweaker = "optifine.OptiFineTweaker";
    private const string OptiFineSite = "https://optifine.net/";
    private sealed record OptiFinePlan(MinecraftOptiFineEntryData Entry,string? Java,string Digest, MacJava[]? Candidates = null);

    // The mainline assembly embeds the release checksums. Never treat a digest
    // supplied by a saved instance, a third-party pack or a UI request as a pin.
    private static readonly Lazy<Dictionary<string,string>> OptiFinePins = new(() => {
        using var data = typeof(McVersion).Assembly.GetManifestResourceStream(@"Minecraft\OptiFineHashes.json")
            ?? throw new IOException("工作台核心缺少 OptiFine 校验表。");
        using var reader = new StreamReader(data);
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var item in ((JObject)InstallJson(reader.ReadToEnd())).Properties())
            result[item.Value.ToString()] = InstallDigest(item.Name);
        // These upstream files differ from the snapshot pinned by LF.
        // Do not execute it or silently accept the new bytes.
        result.Remove("OptiFine_1.21.11_HD_U_J9.jar");
        result.Remove("OptiFine_1.19.4_HD_U_I4.jar");
        // New official release after LF's snapshot. Pin its SHA-256 separately.
        result.TryAdd("OptiFine_26.3_HD_U_K3.jar","95d41c19e42d39fa54977432d2b075685116dfe8924cf1cb3de37518aca1df1a");
        return result;
    });

    private static async Task<MinecraftOptiFineEntryData[]> OptiFineEntries(string game,CancellationToken token) {
        var html = await InstallText(OptiFineSite+"downloads",token,limit:4*1024*1024);
        token.ThrowIfCancellationRequested();
        var source = new MinecraftDownloadSources(new MinecraftDownloadSourceHost {RetryRequest = _ => html});
        var catalog = new MinecraftDownloadCatalog<MinecraftOptiFineEntryData,MinecraftForgeVersionEntry,
            MinecraftNeoForgeEntry,MinecraftLiteLoaderEntryData>(source,new() { OptiFine = () => new() });
        try {
            return catalog.DlOptiFineListOfficialMain().Value
                .Where(o => o.Inherit == game && OptiFinePins.Value.ContainsKey(o.FileName))
                .DistinctBy(o => o.FileName).OrderBy(o => o.IsPreview).ToArray();
        } catch (Exception e) when (e is not OutOfMemoryException) {
            throw new InvalidDataException("无法读取 OptiFine 官方版本目录或内置校验表。",e);
        }
    }

    private static string OptiFineVersion(MinecraftOptiFineEntryData entry) =>
        entry.FileName.Replace("preview_","").Replace("OptiFine_","")[..^4];

    private static bool MatchesOptiFine(MinecraftOptiFineEntryData entry,ModLoaders loader,string? pin) => loader switch {
        ModLoaders.None => true,
        ModLoaders.Forge => pin != null && VersionTag(pin) && !string.IsNullOrWhiteSpace(entry.RequiredForgeVersion)
            && entry.MatchesForge(new MinecraftForgeVersionEntry(pin,null,entry.Inherit)),
        ModLoaders.NeoForge => pin != null && VersionTag(pin) && entry.MatchesNeoForge(new MinecraftNeoForgeEntry(pin)),
        _ => false
    };

    private static async Task<object> OptiFineVersions(string game,JObject input,CancellationToken token) {
        var loader = input.Value<string>("targetLoader") switch {
            null or "vanilla" => ModLoaders.None, "forge" => ModLoaders.Forge, "neoforge" => ModLoaders.NeoForge,
            "fabric" when input.Value<bool>("withOptiFabric") => ModLoaders.Fabric,
            _ => throw new IOException("不支持该 OptiFine 组合。")
        };
        var entries = await OptiFineEntries(game,token);
        return new {versions = entries.Select(o => new {
            file = o.FileName, version = OptiFineVersion(o).Split("_HD_U_").Last(),
            date = o.ReleaseTime, preview = o.IsPreview,
            forge = o.RequiredForgeVersion, neoForge = o.RequiredNeoForgeVersion,
            compatible = loader == ModLoaders.Fabric || MatchesOptiFine(o,loader,input.Value<string>("targetVersion"))
        })};
    }

    private static async Task<OptiFinePlan?> ResolveOptiFine(JObject input,string game,ModLoaders loader,string? pin,
        string? file,CancellationToken token,bool withOptiFabric = false) {
        if (file == null) return null;
        if (input["acceptInstaller"]?.Type != JTokenType.Boolean || !input.Value<bool>("acceptInstaller"))
            throw new IOException("请确认允许下载、校验并使用 OptiFine 官方安装包。");
        if (loader == ModLoaders.Fabric && !withOptiFabric) throw new IOException("请先选择兼容的 OptiFabric。");
        if (!OptiFinePins.Value.TryGetValue(file,out string? digest))
            throw new IOException("缺少可信的 OptiFine 校验值，请选择列表中的版本。");
        var entry = (await OptiFineEntries(game,token)).SingleOrDefault(e => e.FileName == file)
            ?? throw new IOException("所选 OptiFine 与游戏版本不符或已从官方目录移除。");
        if (loader != ModLoaders.Fabric && !MatchesOptiFine(entry,loader,pin))
            throw new IOException("OptiFine 官方目录未标记与所选加载器版本兼容。");
        var selected = loader == ModLoaders.None ? SelectedJava(input,input.Value<string>("id") ?? game) ?? "" : null;
        return new(entry,selected,digest,selected == "" ? InstalledJava(input) : null);
    }

    private static async Task FetchOptiFine(OptiFinePlan plan,string path,CancellationToken token) {
        string file = plan.Entry.FileName;
        string html = await InstallText(OptiFineSite+"adloadx?f="+file,token,limit:1024*1024);
        var match = Regex.Match(html,@"href=['""]downloadx\?f="+Regex.Escape(file)+@"&(?:amp;)?x=([0-9a-zA-Z_-]{1,128})['""]",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
        if (!match.Success) throw new IOException("OptiFine 官方下载链接不可用，请稍后重试。");
        TransferMetrics.BeginBatch(1);
        await using var stream = new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
        await FetchInstallFile(OptiFineSite+"downloadx?f="+file+"&x="+match.Groups[1].Value,stream,64L<<20,token);
        stream.Position = 0;
        if (!await OptiFineDigestMatches(stream,plan.Digest,token))
            throw new InvalidDataException("OptiFine 官方文件与内置校验值不一致，已停止安装。");
        TransferMetrics.FileDone();
    }

    private static async Task<bool> OptiFineDigestMatches(Stream stream,string expected,CancellationToken token) {
        var source = new TransferMetrics.Reader(stream);
        byte[] bytes = expected.Length == 64 ? await SHA256.HashDataAsync(source,token) : await SHA1.HashDataAsync(source,token);
        return expected.Equals(Convert.ToHexStringLower(bytes),StringComparison.Ordinal);
    }

    // The official installer calls this same processor. Restrict it to its
    // three explicit files instead of letting it edit the system launcher.
    private static Task PatchOptiFine(string java,string directory,string installer,CancellationToken token) =>
        RunVerifiedJavaTool(java,directory,["-cp",installer,"optifine.Patcher",
            Under(directory,"client.jar"),installer,Under(directory,"patched.jar")],token);

    private static async Task<McInstallManifest.ManagedFile?> InstallOptiFine(string root,string stage,string id,
        JObject profile,OptiFinePlan plan,ForgeProcessor patch,CancellationToken token) {
        string game = plan.Entry.Inherit;
        var folder = Under(root,stage);
        var instance = DirectoryBinding.Capture(folder);
        if (plan.Java == null) {
            // LF installs the unmodified official JAR as a mod for Forge/NeoForge.
            // Repair never overwrites a replacement or undoes a user's disable.
            string file = Under(folder,"mods",plan.Entry.FileName);
            if (File.Exists(Under(folder,"mods",plan.Entry.FileName+".disabled"))) return null;
            if (File.Exists(file)) {
                await using var existing = File.OpenRead(file);
                if (!await OptiFineDigestMatches(existing,plan.Digest,token))
                    throw new IOException("同名 OptiFine 文件已修改，未覆盖原文件。");
            } else {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string pending = Under(folder,"mods",".pcl-opti-"+Guid.NewGuid().ToString("N")+".part");
                try {
                    Report("下载并校验 OptiFine",0.97);
                    await FetchOptiFine(plan,pending,token);
                    instance.Verify();
                    token.ThrowIfCancellationRequested();
                    File.Move(pending,Under(folder,"mods",plan.Entry.FileName),false);
                } finally {
                    boundDirectory?.Verify();
                    instance.Verify();
                    File.Delete(pending);
                }
            }
            await using var verified = File.OpenRead(file);
            return new("mods/"+plan.Entry.FileName,Convert.ToHexStringLower(await SHA1.HashDataAsync(verified,token)),
                File.GetLastWriteTimeUtc(file),"OptiFine");
        }

        var java = SelectJava(plan.Candidates ?? [],plan.Java,ParseProfile(game,game,profile).Java,null);
        var temporary = Directory.CreateTempSubdirectory("pcl-optifine-");
        var privateFolder = DirectoryBinding.Capture(temporary.FullName);
        try {
            string workspace = Root(new JObject {["root"] = temporary.FullName});
            string installer = Under(workspace,"installer.jar");
            Report("下载并校验 OptiFine",0.66);
            await FetchOptiFine(plan,installer,token);
            string wrapper = Under(workspace,"wrapper.jar");
            string version;
            using (var archive = ZipFile.OpenRead(installer)) {
                if (archive.GetEntry("optifine/Patcher.class") == null ||
                    archive.GetEntry("launchwrapper-of.txt") is not {Length:>0 and <64} marker)
                    throw new InvalidDataException("安装器没有受支持的补丁入口。");
                using var reader = new StreamReader(marker.Open());
                version = (await reader.ReadToEndAsync(token)).Trim();
                if (!VersionTag(version) || archive.GetEntry("launchwrapper-of-"+version+".jar") is not
                        {Length:>0 and <4194304} entry)
                    throw new InvalidDataException("安装器内的启动库无效。");
                entry.ExtractToFile(wrapper);
            }
            FileTaskProgress.Copy(Under(folder,id+".jar"),Under(workspace,"client.jar"),token,null);
            Report("运行 OptiFine 官方补丁处理器",0.79);
            privateFolder.Verify();
            instance.Verify();
            TransferMetrics.ExternalInstaller(true);
            try {await patch(java,workspace,installer,token);}
            finally {TransferMetrics.ExternalInstaller(false);}
            privateFolder.Verify();
            instance.Verify();
            token.ThrowIfCancellationRequested();
            Report("校验 OptiFine 和启动库",0.95);
            var libraries = (JArray)profile["libraries"]!;
            libraries.Insert(0,await AddOptiFineLibrary(root,wrapper,"launchwrapper-of",version,"net/minecraft/launchwrapper/Launch.class",token));
            libraries.Insert(0,await AddOptiFineLibrary(root,Under(workspace,"patched.jar"),"OptiFine",OptiFineVersion(plan.Entry),
                "optifine/OptiFineTweaker.class",token));
            var arguments = (JArray)profile["arguments"]!["game"]!;
            arguments.Add("--tweakClass");
            arguments.Add(OptiFineTweaker);
            profile["mainClass"] = OptiFineMain;
            CheckFiles(root,ParseProfile(id,id,profile),true,token,stage);
            return null;
        } finally {
            privateFolder.Verify();
            temporary.Delete(true);
        }
    }

    // Patcher writes timestamps into its ZIP. Include the produced digest in
    // the classifier so a repair never invalidates another instance's hash.
    private static async Task<JObject> AddOptiFineLibrary(string root,string source,string artifact,string version,
        string required,CancellationToken token) {
        var info = new FileInfo(source);
        if (!info.Exists || info.LinkTarget != null || info.Length is <=0 or > 128L<<20)
            throw new InvalidDataException("OptiFine 未生成完整支持库。");
        using (var zip = ZipFile.OpenRead(source))
            if (zip.GetEntry(required) == null) throw new InvalidDataException("OptiFine 支持库缺少预期入口。");
        await using var stream = info.OpenRead();
        string hash = Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream),token));
        string coordinate = $"optifine:{artifact}:{version}:{hash}";
        string relative = LibraryPath(coordinate);
        string path = Under(root,"libraries",relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string pending = Under(root,"libraries",Path.GetDirectoryName(relative)!,".pcl-opti-"+Guid.NewGuid().ToString("N")+".part");
        try {
            stream.Position = 0;
            await using (var file = new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                FileTaskProgress.CopyStream(stream,file,token);
            token.ThrowIfCancellationRequested();
            File.Move(pending,Under(root,"libraries",relative),true);
        } finally {
            boundDirectory?.Verify();
            File.Delete(pending);
        }
        return new JObject {["name"]=coordinate,["downloads"]=new JObject {
            ["artifact"] = new JObject {["path"]=relative,["sha1"]=hash,["size"]=info.Length}
        }};
    }

    private static void ValidateOptiFineProfile(MacProfile profile,List<JObject> libraries) {
        var found = libraries.Where(lib => lib.Value<string>("name")!.StartsWith("optifine:",StringComparison.Ordinal)).ToList();
        var patch = found.FirstOrDefault(lib=>lib.Value<string>("name")!.StartsWith("optifine:OptiFine:",StringComparison.Ordinal));
        var wrapper = found.FirstOrDefault(lib=>lib.Value<string>("name")!.StartsWith("optifine:launchwrapper-of:",StringComparison.Ordinal));
        if (found.Count != 2 || patch == null || wrapper == null || !profile.Game.HasOptiFine ||
            !patch.Value<string>("name")!.Split(':')[2].StartsWith(profile.Game.VanillaName+"_HD_U_",StringComparison.Ordinal) ||
            !VersionTag(wrapper.Value<string>("name")!.Split(':')[2]) ||
            found.Any(lib => lib["downloads"]?["artifact"]?.Value<string>("sha1") is not {Length:40} hash ||
                            !hash.All(char.IsAsciiHexDigit) || !lib.Value<string>("name")!.EndsWith(":"+hash,StringComparison.Ordinal)))
            throw new IOException("OptiFine 启动库与工作台安装记录不一致。");
        var args = MacArguments(profile.Json,"game",false,false).ToArray();
        int index = Array.IndexOf(args,"--tweakClass");
        if (index < 0 || index != Array.LastIndexOf(args,"--tweakClass") || index+1 >= args.Length || args[index+1] != OptiFineTweaker)
            throw new IOException("OptiFine 启动参数无效。");
    }
}
