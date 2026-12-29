// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal JObject PackDownload(string path, string contents, string client = "required") {
            var url = "https://cdn.modrinth.com/data/PackTest/versions/v1/" + Path.GetFileName(path);
            var bytes = data[url] = Encoding.UTF8.GetBytes(contents);
            return JObject.FromObject(new {
                path, fileSize = bytes.Length, env = new { client }, downloads = new[] { url },
                hashes = new {
                    sha1 = Convert.ToHexStringLower(SHA1.HashData(bytes)),
                    sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes))
                }
            });
        }
    }

    private static async Task CheckForgePack(string root, string java, string loader, string pin, ForgeProcessor processor) {
        string name = "整合包 " + loader, file = Under(root, name + ".mrpack");
        var index = new JObject {
            ["game"] = "minecraft", ["formatVersion"] = 1, ["name"] = name, ["versionId"] = "v2",
            ["dependencies"] = new JObject { ["minecraft"] = "1.21.1", [loader.ToLowerInvariant()] = pin },
            ["files"] = new JArray(Server.PackDownload("mods/example.jar", "example"))
        };
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create)) {
            using var entry = zip.CreateEntry("modrinth.index.json").Open();
            entry.Write(Encoding.UTF8.GetBytes(index.ToString()));
        }
        var request = new JObject { ["archive"] = file, ["action"] = "preview" };
        var pack = JObject.FromObject(await Modpack(request, default, processor));
        request["action"] = "install";
        request["digest"] = pack["digest"];
        request["name"] = name;
        request["java"] = java;
        request["acceptInstaller"] = true;
        request["root"] = root;
        await Modpack(request, default, processor);
        Require(ReadProfile(root, name).LoaderLabel == loader + " " + pin &&
            File.ReadAllText(Under(root, "versions", name, "mods/example.jar")) == "example",
            "Forge pack loader or bundled files lost during installation.");
        Console.WriteLine($"Modrinth simulated {loader} pack import passed.");
    }

    private static async Task CheckModpack(string root) {
        string archive = Under(root, "演示 包.mrpack");
        var required = Server.PackDownload("mods/primary.jar", "primary");
        var optional = Server.PackDownload("mods/optional.jar", "optional", "optional");
        var server = Server.PackDownload("mods/server.jar", "server", "unsupported");
        var dependencies = new JObject { ["minecraft"] = "1.21.1", ["fabric-loader"] = "0.20.1" };
        var files = new JArray(required, optional, server);
        var index = new JObject {
            ["formatVersion"] = 1, ["game"] = "minecraft", ["name"] = "演示包", ["versionId"] = "v1",
            ["files"] = files, ["dependencies"] = dependencies
        };
        void Write(string extra = "overrides/default.txt", bool link = false) {
            using var stream = File.Create(archive);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            void Entry(string name, string contents, bool linked = false) {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                if (linked) entry.ExternalAttributes = unchecked((int)0xa1ff0000);
                using var output = entry.Open();
                output.Write(Encoding.UTF8.GetBytes(contents));
            }
            Entry("modrinth.index.json", index.ToString());
            Entry("client-overrides/config/设置.txt", "client");
            Entry("overrides/config/设置.txt", "shared");
            Entry("server-overrides/ignore.txt", "server");
            Entry(extra, "extra", link);
        }
        var request = new JObject { ["archive"] = archive, ["action"] = "preview" };
        async Task<JObject> Preview() => JObject.FromObject(await Modpack(request, default));
        Write();
        var info = await Preview();
        Require(info.Value<string>("loader") == "Fabric 0.20.1" && info.Value<int>("required") == 1 &&
            info.Value<int>("overrides") == 2 && info["optional"]!.Single().ToString() == "mods/optional.jar",
            "Incorrect pack selection details.");
        var install = new JObject {
            ["root"] = root, ["archive"] = archive, ["digest"] = info["digest"], ["action"] = "install",
            ["name"] = "客户端整合包", ["optional"] = info["optional"]
        };
        await Modpack(install, default);
        string folder = Under(root, "versions/客户端整合包");
        Require(ReadProfile(root, "客户端整合包").Fabric == "0.20.1" &&
            File.ReadAllText(Under(folder, "config/设置.txt")) == "client" &&
            File.ReadAllText(Under(folder, "default.txt")) == "extra" &&
            File.ReadAllText(Under(folder, "mods/primary.jar")) == "primary" &&
            File.ReadAllText(Under(folder, "mods/optional.jar")) == "optional" &&
            !File.Exists(Under(folder, "mods/server.jar")) && !File.Exists(Under(folder, "ignore.txt")),
            "Pack import lost game pin, download selection or layer order.");
        var manifest = JObject.Parse(File.ReadAllText(Under(folder, "PCL/ModpackOrigin.json")));
        Require(manifest["files"]!["mods/primary.jar"]!.Value<string>("hash") == "sha1:" + required["hashes"]!["sha1"] &&
            manifest["files"]!["mods/optional.jar"]!.Value<bool>("optional"), "Missing author metadata.");
        await Reject<IOException>(() => Modpack(install, default));
        install["name"] = "失败的导入";
        Write("overrides/changed.json");
        await Reject<IOException>(() => Modpack(install, default));
        Write("overrides/../../escape");
        await Reject<IOException>(Preview);
        Write("overrides/PCL/config.json");
        await Reject<InvalidDataException>(Preview);
        Write("overrides/config/link", link: true);
        await Reject<InvalidDataException>(Preview);

        Write();
        byte[] damaged = File.ReadAllBytes(archive);
        int offset = damaged.AsSpan().IndexOf("演示包"u8);
        Require(offset >= 0, "Cannot find the uncompressed test index.");
        damaged[offset + 2] ^= 1;
        File.WriteAllBytes(archive, damaged);
        await Reject<InvalidDataException>(Preview);
        var trusted = required["downloads"]!;
        required["downloads"] = new JArray("https://cdn.modrinth.com.invalid/data/x/versions/1/file.jar");
        Write();
        await Reject<InvalidDataException>(Preview);
        required["downloads"] = trusted;
        required["hashes"]!["sha512"] = new string('0', 128);
        Write();
        install["digest"] = (await Preview())["digest"];
        await Reject<InvalidDataException>(() => Modpack(install, default));
        files.RemoveAll();
        files.Add(optional);
        dependencies.Remove("fabric-loader");
        Write();
        install["digest"] = (await Preview())["digest"];
        install["optional"] = new JArray();
        using var stop = new CancellationTokenSource();
        Server.CancelClient = stop;
        try { await Reject<OperationCanceledException>(() => Modpack(install, stop.Token)); }
        finally { Server.CancelClient = null; }
        Require(progressOffset == 0 && !Path.Exists(Under(root, "versions/失败的导入")) && File.Exists(archive) &&
            !Directory.EnumerateDirectories(Under(root, "versions"), ".pcl-modpack-*").Any(),
            "A canceled or failed pack was published, leaked staging or removed its input.");
        install["name"] = "原版整合包";
        await Modpack(install, default);
        Require(ReadProfile(root, "原版整合包").Fabric == null &&
            !File.Exists(Under(root, "versions/原版整合包/mods/optional.jar")), "Optional pack selection was ignored.");
        foreach (var (loader, version) in new[] { ("forge", "52.0.1"), ("neoforge", "21.1.80") }) {
            dependencies[loader] = version;
            Write();
            var plan = await Preview();
            Require(plan.Value<bool>("requiresInstaller") && plan.Value<string>("loader")!.EndsWith(version),
                    "Loader pin or installer consent was missing.");
            install["digest"] = plan["digest"];
            install["name"] = "未确认安装器";
            try {
                await Modpack(install, default);
                throw new InvalidOperationException("Unapproved installer invocation was permitted.");
            } catch (IOException error) when (error.Message.Contains("确认")) { }
            dependencies.Remove(loader);
        }
        Console.WriteLine("Modrinth local pack preview, import, hash, isolation and cancellation checks passed.");
    }
}
