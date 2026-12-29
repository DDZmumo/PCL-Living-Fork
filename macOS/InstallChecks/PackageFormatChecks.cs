// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    private static void PackageFixture(string path, params (string Name,string Value)[] members) {
        using var output = File.Create(path);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var (name,value) in members) {
            using var stream = archive.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(value));
        }
    }
    private static async Task CheckPackageFormats(string root) {
        const string main = """{"formatVersion":1,"components":[{"uid":"net.minecraft","version":"1.21.1","important":true},{"uid":"org.lwjgl3","version":"3.3.3","dependencyOnly":true},{"uid":"net.fabricmc.intermediary","version":"1.21.1"},{"uid":"net.fabricmc.fabric-loader","version":"0.20.1"}]}""";
        const string mcbbs = """{"name":"MCBBS 样例","version":"1","addons":[{"id":"game","version":"1.21.1"},{"id":"fabric","version":"0.20.1"}],"launchInfo":{"javaArgument":"-javaagent:ignored"}}""";
        string path = Under(root,"source.zip");
        var request = new JObject {["root"] = root, ["archive"] = path};
        async Task<JObject> Preview() {
            request["action"] = "preview";
            return JObject.FromObject(await Modpack(request,default));
        }
        async Task Check(string id,string format) {
            var preview = await Preview();
            Require(preview.Value<string>("format") == format && preview.Value<string>("minecraft") == "1.21.1" &&
                preview.Value<string>("loader") == "Fabric 0.20.1", "Bad "+id+" preview: " + preview);
            request["action"] = "install"; request["digest"] = preview["digest"]; request["name"] = id;
            await Modpack(request,default);
            string folder = Under(root,"versions",id);
            var profile = ReadProfile(root,id);
            CheckFiles(root, profile, true);
            Require(File.ReadAllText(Under(folder,"config/sample.cfg")) == "setting" &&
                !File.Exists(Under(folder,"accounts.json")) && !File.Exists(Under(folder,"instance.cfg")) &&
                !File.Exists(Under(folder,"mmc-pack.json")) && !profile.Json.ToString().Contains("ignored") &&
                profile.Fabric=="0.20.1" && PackEngine().ReadManifest(folder)!["source"]!.Value<string>("format")==format,
                "Unsafe conversion or lost game files for "+id);
            if (format == "MultiMC / Prism") {
                var edit = new JObject {["root"]=root,["id"]=id,["action"]="status",["minecraft"]="1.21.1",["loader"]="vanilla"};
                var state = JObject.FromObject(await Components(edit,default));
                edit["signature"] = state["signature"];
                edit["action"] = "preview"; edit["preview"] = JObject.FromObject(await Components(edit,default))["preview"];
                edit["action"] = "apply";
                await Components(edit,default);
                Require(ReadProfile(root,id).Fabric == null && File.Exists(path) &&
                    PackEngine().ReadManifest(folder)!["source"]!["components"]!.Count()==4,
                    "Converted MMC instance lost provenance after component change.");
            }
        }
        foreach (string game in new[] {".minecraft","minecraft"}) {
            string prefix = game == "minecraft" ? "Prism 名称/" : "";
            PackageFixture(path,(prefix+"mmc-pack.json",main),(prefix+"instance.cfg","[General]\nname=Client\n"),
                (prefix+game+"/config/sample.cfg","setting"),(prefix+game+"/accounts.json","secret"));
            await Check(game=="minecraft"?"Prism":"MultiMC","MultiMC / Prism");
        }
        PackageFixture(path,("folder/modpack.json","""{"gameVersion":"1.21.1","name":"HMCL","version":"v1"}"""),
            ("folder/minecraft/pack.json","""{"patches":[{"id":"fabric","version":"0.20.1"}]}"""),
            ("folder/minecraft/config/sample.cfg","setting"));
        await Check("HMCL","HMCL");
        foreach (string metadata in new[] {"manifest.json","mcbbs.packmeta"}) {
            PackageFixture(path,("pkg/"+metadata,mcbbs),("pkg/overrides/config/sample.cfg","setting"));
            await Check("MCBBS-"+metadata,"MCBBS");
        }
        PackageFixture(path,("nested/manifest.json","""{"manifestType":"minecraftModpack","manifestVersion":1,"name":"CF","version":"v1","minecraft":{"version":"1.21.1","modLoaders":[{"id":"fabric-0.20.1"}]},"files":[]}"""),
            ("nested/overrides/config/sample.cfg","setting"));
        await Check("CurseForge-zip","CurseForge");
        PackageFixture(path,("nested/modrinth.index.json","""{"game":"minecraft","name":"MR","versionId":"v1","formatVersion":1,"dependencies":{"minecraft":"1.21.1","fabric-loader":"0.20.1"},"files":[]}"""),
            ("nested/overrides/config/sample.cfg","setting"));
        await Check("Modrinth-zip","Modrinth");
        PackageFixture(path,("mmc-pack.json",main),("minecraft/../escape","bad"));
        await Reject<InvalidDataException>(Preview);
        PackageFixture(path,("mmc-pack.json",main),("minecraft/config/a","1"),("minecraft/config/A","2"));
        await Reject<InvalidDataException>(Preview);
        PackageFixture(path,("mmc-pack.json",main.Replace("net.fabricmc.fabric-loader","net.unknown.loader")));
        await Reject<IOException>(Preview);
        PackageFixture(path,("mmc-pack.json",main),("minecraft/config/a","1"),(".minecraft/config/a","2"));
        await Reject<IOException>(Preview);
        PackageFixture(path,("mcbbs.packmeta",mcbbs),("overrides/config/test","x"),("overrides/config/test/file","x"));
        await Reject<InvalidDataException>(Preview);
        PackageFixture(path,("mcbbs.packmeta",mcbbs),("overrides/config/Café.cfg","a"),("overrides/config/Cafe\u0301.cfg","b"));
        await Reject<InvalidDataException>(Preview);
        PackageFixture(path,("mcbbs.packmeta",mcbbs),("overrides/config/first.cfg","1"),("overrides/Config/second.cfg","2"));
        await Reject<InvalidDataException>(Preview);
        var corrupt = JObject.Parse(mcbbs);
        corrupt["files"] = new JArray(new JObject {["type"]="addon",["path"]="config/sample.cfg",["hash"]=new string('0',40)});
        PackageFixture(path,("mcbbs.packmeta",corrupt.ToString()),("overrides/config/sample.cfg","changed"));
        request["digest"] = (await Preview())["digest"];
        request["name"] = "损坏的声明";
        request["action"] = "install";
        await Reject<InvalidDataException>(()=>Modpack(request,default));
        Require(!Path.Exists(Under(root,"versions/损坏的声明")), "Unverified MCBBS file published.");
        Console.WriteLine("MultiMC, Prism, HMCL, MCBBS, nested Modrinth and CurseForge imports, component edits and unsafe paths passed.");
    }
}
