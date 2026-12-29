// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal void SetInstaller(bool neo, string pin, JObject profile, bool corrupt) {
            Add((neo ? NeoBase : ForgeBase) + "maven-metadata.xml",
                $"<metadata><versioning><versions><version>{(neo ? pin : "1.21.1-" + pin)}</version></versions></versioning></metadata>");
            Add(Promotions, """{"promos":{"1.21.1-recommended":"52.1.0"}}""");
            Add(FabricMeta + "1.21.1", """[{"loader":{"version":"0.20.1","stable":true}},{"loader":{"version":"0.19.0"}}]""");
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true)) {
                void Write(string name, JObject value) {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.Write(Encoding.UTF8.GetBytes(value.ToString()));
                }
                Write("install_profile.json", new JObject { ["version"] = profile["id"], ["minecraft"] = "1.21.1" });
                Write("version.json", profile);
            }
            var url = InstallerUrl("1.21.1", neo ? ModLoaders.NeoForge : ModLoaders.Forge, pin);
            data[url] = bytes.ToArray();
            Add(url + ".sha256", corrupt ? new string('0',64) : Convert.ToHexStringLower(SHA256.HashData(data[url])));
        }
    }

    private static async Task CheckWorldLaunch(string root, string java) {
        var scratch = Directory.CreateDirectory(Under(root, "quickplay")).FullName;
        var request = new JObject { ["root"] = root, ["id"] = "1.21.1", ["scratch"] = scratch, ["java"] = java,
            ["demo"] = false, ["player"] = "Player", ["uuid"] = Guid.NewGuid().ToString("N"), ["world"] = "../path" };
        await Reject<IOException>(() => Task.FromResult(Launch(request)));
        request["world"] = "我的 世界";
        await Reject<IOException>(() => Task.FromResult(Launch(request)));
        string saves = Under(root, "versions/1.21.1/saves");
        var folder = Directory.CreateDirectory(Under(saves, "我的 世界"));
        File.WriteAllText(Under(folder.FullName, "level.dat"), "data");
        request["demo"] = true;
        await Reject<IOException>(() => Task.FromResult(Launch(request)));
        request["demo"] = false;
        var args = JObject.FromObject(Launch(request))["arguments"]!.ToObject<string[]>()!;
        Require(args.Contains("--quickPlaySingleplayer") && args[Array.IndexOf(args, "--quickPlaySingleplayer")+1] == "我的 世界" &&
            !args.Contains("--quickPlayMultiplayer"), "World Quick Play mismatch");
        Console.WriteLine("Singleplayer Quick Play path and account checks passed.");
    }

    private static async Task CheckForge(string root, string java) {
        foreach (bool neo in new[] {false, true}) {
            string name = neo ? "NeoForge" : "Forge", id = name + " 测试", version = neo ? "21.1.269" : "52.1.0";
            string[] libs = neo ? ["cpw.mods:bootstraplauncher:2.0.2","net.neoforged.fancymodloader:loader:4.0.46"] :
                ["net.minecraftforge:bootstrap:2.1.8", "net.minecraftforge:forge:1.21.1-52.1.0:client",
                 "net.minecraftforge:forge:1.21.1-52.1.0:universal"];
            var values = new JObject {
                ["game"] = neo ? new JArray("--fml.neoForgeVersion",version,"--fml.mcVersion","1.21.1",
                    "--fml.neoFormVersion","20240808.144430","--launchTarget","forgeclient") : new JArray("--launchTarget","forge_client"),
                ["jvm"] = neo ? new JArray("-DlibraryDirectory=${library_directory}", "-p", "${library_directory}/"+LibraryPath(libs[0]),
                    "--add-modules","ALL-MODULE-PATH","--add-opens","java.base/java.util.jar=cpw.mods.securejarhandler")
                    : new JArray("-Djava.net.preferIPv6Addresses=system")
            };
            string key = name + "-fixture";
            var overlay = new JObject { ["id"] = key, ["inheritsFrom"] = "1.21.1", ["arguments"] = values,
                ["mainClass"] = neo ? BootstrapMain : ForgeMain,
                ["libraries"] = new JArray(libs.Select(l => new JObject { ["name"] = l })) };
            int calls = 0;
            Task FakeProcessor(string executable, string dir, string jar, CancellationToken _) {
                calls++;
                Require(executable == java && File.Exists(jar) && File.Exists(Under(dir,"versions/1.21.1/1.21.1.jar")) &&
                    File.Exists(Under(dir,"launcher_profiles.json")), "Incomplete private installer setup");
                foreach (string lib in libs.Concat(neo ? ["net.neoforged:neoforge:21.1.269:client",
                         "net.neoforged:neoforge:21.1.269:universal","net.minecraft:client:1.21.1-20240808.144430:extra"] : Array.Empty<string>())) {
                    string path = Under(dir, "libraries", LibraryPath(lib));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, lib);
                }
                Directory.CreateDirectory(Under(dir,"versions",key));
                File.WriteAllText(Under(dir,"versions",key,key+".json"), overlay.ToString());
                return Task.CompletedTask;
            }
            var input = new JObject { ["root"] = root, ["id"] = "1.21.1", ["java"] = java, ["name"] = id,
                ["loader"] = name.ToLowerInvariant(), ["loaderVersion"] = version };
            await Reject<IOException>(() => Install(input, default, FakeProcessor));
            Server.SetInstaller(neo, version, overlay, true);
            input["acceptInstaller"] = true;
            var save = new JObject {["root"]=root,["id"]="1.21.1",["component"]=name.ToLowerInvariant(),
                ["version"]=version,["name"]=name+" standalone.jar"};
            await Reject<InvalidDataException>(() => SaveComponentFile(save,default));
            await Reject<InvalidDataException>(() => Install(input, default, FakeProcessor));
            Require(calls == 0 && !Directory.Exists(Under(root,"versions",id)), "Unverified installer executed or published");
            Server.SetInstaller(neo, version, overlay, false);
            await SaveComponentFile(save,default);
            Require(File.Exists(Under(root,name+" standalone.jar")) && calls==0, "Standalone component should never run Java.");
            await Reject<IOException>(()=>SaveComponentFile(save,default));
            await Install(input, default, FakeProcessor);
            input["id"] = id;
            string path = Under(root,"versions",id,id+".json");
            File.Delete(path);
            var broken = JObject.FromObject(ScanProfiles(input, []))["instances"]!.Single(x => x.Value<string>("id") == id);
            Require(!broken.Value<bool>("ready") && broken.Value<string>("loader") == name + " " + version,
                "Damaged instance lost installer confirmation.");
            input["acceptInstaller"] = false;
            await Reject<IOException>(() => Repair(input, default, FakeProcessor));
            input["acceptInstaller"] = true;
            await Repair(input, default, FakeProcessor);
            var profile = ReadProfile(root,id);
            Require(profile.LoaderLabel == name + " " + version && calls == 2, "Loader repair or detection failed");
            var ready = JObject.FromObject(ScanProfiles(input, []))["instances"]!.Single(x => x.Value<string>("id") == id);
            Require(ready.Value<bool>("ready"), ready.Value<string>("reason")!);
            input["scratch"] = Directory.CreateDirectory(Under(root,"scratch-" + name)).FullName;
            input["player"] = "Player";
            input["uuid"] = Guid.Empty.ToString("N");
            var args = JObject.FromObject(Launch(input))["arguments"]!.ToObject<string[]>()!;
            Require(args.Contains(neo ? BootstrapMain : ForgeMain) && args.Contains(neo ? "forgeclient" : "forge_client") &&
                args.Contains("-p") == neo && args.All(a => !a.Contains("${library_directory}")), "Loader arguments incorrect");
            ((JArray)profile.Json["arguments"]!["jvm"]!).Add("-javaagent:/tmp/not-declared.jar");
            await Reject<IOException>(() => Task.FromResult(CheckFiles(root,profile,false)));
            await CheckForgePack(root, java, name, version, FakeProcessor);
            Console.WriteLine(name + " catalog, consent, checksum, simulated client install, repair and launch plan passed.");
        }
        var versions = await LoaderEntries("1.21.1","fabric",default);
        Require(versions.Count == 2 && versions[0].recommended, "Fabric version selection");
    }
}
