// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record ForgeInstall(ModLoaders Loader, string Game, string Version, string Url, string Java);
    private delegate Task ForgeProcessor(string java, string directory, string jar, CancellationToken token);

    private static void ConfirmInstaller(JObject request) {
        if (request["acceptInstaller"]?.Type != JTokenType.Boolean || !request.Value<bool>("acceptInstaller"))
            throw new IOException("请确认允许下载并运行加载器官方安装器。");
    }

    private static async Task<ForgeInstall?> PrepareInstaller(JObject input, JObject profile, ModLoaders loader,
        string? pin, CancellationToken token) {
        if (loader is not (ModLoaders.Forge or ModLoaders.NeoForge)) return null;
        ConfirmInstaller(input);
        string game = profile.Value<string>("clientVersion")!;
        var runtime = ParseProfile(game, game, profile);
        string executable = SelectJava(InstalledJava(), SelectedJava(input, input.Value<string>("id") ?? game), runtime.Java, null,
            forgeLike: true);
        var entries = await LoaderEntries(game, loader == ModLoaders.Forge ? "forge" : "neoforge", token);
        pin ??= entries.FirstOrDefault()?.version;
        if (pin == null || !entries.Any(e => e.version == pin))
            throw new IOException($"官方目录中没有匹配 Minecraft {game} 的 {loader} 版本。");
        return new(loader, game, pin, InstallerUrl(game, loader, pin), executable);
    }

    private static JObject InstallerDocument(ZipArchive installer, string name) {
        var entry = installer.Entries.SingleOrDefault(e => e.FullName == name);
        if (entry == null || entry.Length is <= 0 or > 4194304)
            throw new InvalidDataException("加载器官方安装包中的清单缺失或过大。");
        using var stream = new StreamReader(entry.Open());
        return InstallJson(stream.ReadToEnd()) as JObject ?? throw new InvalidDataException("安装器清单无效。");
    }

    private static async Task InstallForge(string root, string stage, string id, JObject profile,
        ForgeInstall plan, ForgeProcessor process, CancellationToken token) {
        // Only an artifact selected from the official index may become executable.
        // Neither an imported version JSON nor a pack can supply a processor URL.
        Report($"下载并校验 {plan.Loader} {plan.Version} 官方安装器", 0.66);
        var digest = (await InstallText(plan.Url + ".sha256", token, limit: 512)).Trim();
        if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("官方安装器缺少有效的 SHA-256 校验值。");
        var temp = Directory.CreateTempSubdirectory("pcl-loader-");
        var privateRoot = DirectoryBinding.Capture(temp.FullName);
        var instance = DirectoryBinding.Capture(Under(root, stage));
        try {
            string workspace = Root(new JObject { ["root"] = temp.FullName });
            string jar = Under(workspace, "installer.jar");
            TransferMetrics.BeginBatch(1);
            await using (var file = new FileStream(jar, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true)) {
                await FetchInstallFile(plan.Url, file, 64 * 1024 * 1024, token);
                file.Position = 0;
                if (!Convert.ToHexString(await SHA256.HashDataAsync(new TransferMetrics.Reader(file), token)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装器 SHA-256 校验失败，已停止执行。");
            }
            TransferMetrics.FileDone();
            JObject overlay, installer;
            using (var archive = ZipFile.OpenRead(jar)) {
                installer = InstallerDocument(archive, "install_profile.json");
                overlay = InstallerDocument(archive, "version.json");
            }
            if (installer.Value<string>("minecraft") != plan.Game || overlay.Value<string>("inheritsFrom") != plan.Game ||
                installer.Value<string>("version") != overlay.Value<string>("id") ||
                overlay["libraries"] is not JArray extra || overlay["arguments"] is not JObject arguments ||
                overlay.Value<string>("mainClass") is not (BootstrapMain or NeoMain or ForgeMain))
                throw new InvalidDataException("安装器与所选游戏版本不符。");
            string installed = Name(overlay.Value<string>("id") ?? "");
            // Install into a private, fresh Minecraft directory, never the user's
            // launcher profile. Reuse the verified vanilla client and metadata.
            string parent = Directory.CreateDirectory(Under(workspace, "versions", plan.Game)).FullName;
            var vanilla = (JObject)profile.DeepClone();
            vanilla["id"] = plan.Game;
            await File.WriteAllTextAsync(Under(parent, plan.Game + ".json"), vanilla.ToString(), token);
            FileTaskProgress.Copy(Under(root, stage, id + ".jar"), Under(parent, plan.Game + ".jar"), token, null);
            await File.WriteAllTextAsync(Under(workspace, "launcher_profiles.json"), """{"profiles":{},"settings":{},"version":3}""", token);
            ((JArray)profile["libraries"]!).Merge(extra);
            ((JObject)profile["arguments"]!).Merge(arguments);
            profile["mainClass"] = overlay["mainClass"];
            var combined = ParseProfile(id, id, profile);
            if (combined.Game.ModLoaders != plan.Loader || combined.Game.ModLoaderVersions[plan.Loader] != plan.Version)
                throw new InvalidDataException("安装器加载器版本不匹配。");
            string[] required = ForgeOutputs(combined).ToArray();
            Report($"运行 {plan.Loader} 官方客户端安装器", 0.73);
            privateRoot.Verify();
            instance.Verify();
            TransferMetrics.ExternalInstaller(true);
            try { await process(plan.Java, workspace, jar, token); }
            finally { TransferMetrics.ExternalInstaller(false); }
            token.ThrowIfCancellationRequested();
            privateRoot.Verify();
            instance.Verify();
            if (!File.Exists(Under(workspace, "versions", installed, installed + ".json")))
                throw new IOException("加载器未生成客户端版本清单，请检查 Java 版本或网络连接。");

            // Publish only Maven names required by the verified launch profile.
            // Never promote a server artifact, generated launcher settings, or
            // a relative path enumerated from the processor's working tree.
            Report("校验加载器和客户端补丁", 0.91);
            var artifacts = MacLibraries(overlay).ToDictionary(
                lib => lib.Value<string>("name")!.Split('@')[0], lib => lib["downloads"]!["artifact"]!);
            var outputs = new JObject();
            foreach (string name in required) {
                if (artifacts.ContainsKey(name)) continue;
                var declared = installer["libraries"]?.OfType<JObject>().FirstOrDefault(l => l.Value<string>("name")?.Split('@')[0] == name);
                var descriptor = (JObject?)declared?["downloads"]?["artifact"] ?? new JObject();
                foreach (string key in new[] {"PATCHED", "MC_EXTRA"}) {
                    if (installer["data"]?[key]?.Value<string>("client") == "[" + name + "]" &&
                        installer["data"]?[key + "_SHA"]?.Value<string>("client") is string checksum)
                        descriptor["sha1"] = checksum.Trim('\'');
                }
                artifacts[name] = descriptor;
            }
            TransferMetrics.BeginBatch(artifacts.Count);
            foreach (var (name, descriptor) in artifacts) {
                token.ThrowIfCancellationRequested();
                string relative = LibraryPath(name);
                string source = Under(workspace, "libraries", relative);
                if (new FileInfo(source) is not { Exists: true, Length: > 0 and <= 536870912 } file)
                    throw new IOException($"安装器未生成完整的 {Path.GetFileName(source)}。");
                await using var stream = File.OpenRead(source);
                string sha = Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream), token));
                if (descriptor.Value<long?>("size") is long size && size > 0 && size != file.Length ||
                    descriptor.Value<string>("sha1") is { Length: > 0 } expected && InstallDigest(expected) != sha)
                    throw new IOException($"加载器文件与官方清单不符（{file.Name}）。");
                if (required.Contains(name)) outputs[name] = new JObject { ["sha1"] = sha, ["size"] = file.Length };
                string target = Under(root, "libraries", relative);
                if (File.Exists(target)) {
                    await using var current = File.OpenRead(target);
                    if (current.Length == file.Length && Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(current), token)) == sha) {
                        TransferMetrics.FileDone();
                        continue;
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Under(root, "libraries", relative))!);
                string pending = Under(root, "libraries", Path.GetDirectoryName(relative)!, ".pcl-" + Guid.NewGuid().ToString("N") + ".part");
                try {
                    stream.Position = 0;
                    using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                        FileTaskProgress.CopyStream(stream, output, token);
                    token.ThrowIfCancellationRequested();
                    instance.Verify();
                    File.Move(pending, Under(root, "libraries", relative), true);
                    TransferMetrics.FileDone();
                } finally {
                    boundDirectory?.Verify();
                    File.Delete(pending);
                }
            }
            profile["pcllfForgeOutputs"] = outputs;
            CheckFiles(root, combined, verify: true, token, stage);
        } finally {
            privateRoot.Verify();
            temp.Delete(true);
        }
    }

    private static Task RunInstaller(string java, string directory, string jar, CancellationToken token) =>
        RunVerifiedJavaTool(java, directory, ["-jar", jar, "--installClient", directory], token);

    private static async Task RunVerifiedJavaTool(string java, string directory, string[] arguments, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        ProcessStartInfo info = new(java) {
            WorkingDirectory = directory, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string scratch = Directory.CreateDirectory(Under(directory, "tmp")).FullName;
        info.Environment.Clear();
        info.Environment["HOME"] = directory;
        info.Environment["TMPDIR"] = scratch;
        string bin = Path.GetDirectoryName(java)!;
        if (bin.Contains(Path.PathSeparator)) throw new IOException("Java 目录包含路径分隔符。");
        info.Environment["PATH"] = bin + ":/usr/bin:/bin:/usr/sbin:/sbin";
        info.Environment["LANG"] = "en_US.UTF-8";
        info.ArgumentList.Add("-Djava.awt.headless=true");
        info.ArgumentList.Add("-Duser.home=" + directory);
        info.ArgumentList.Add("-Djava.io.tmpdir=" + scratch);
        foreach (string value in arguments) info.ArgumentList.Add(value);
        using var child = Process.Start(info) ?? throw new IOException("无法启动加载器安装器。");
        child.StandardInput.Close();
        var output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
        var error = child.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        try {
            await child.WaitForExitAsync(limit.Token);
            await Task.WhenAll(output, error).WaitAsync(limit.Token);
        } catch (OperationCanceledException) {
            if (!child.HasExited) {
                try { child.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await child.WaitForExitAsync();
            }
            throw;
        }
        if (child.ExitCode != 0) throw new IOException($"加载器官方安装器退出（代码 {child.ExitCode}），请检查网络和 Java 版本。");
    }
}
