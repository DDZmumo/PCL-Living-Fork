// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string TestOptiFine = "OptiFine_1.21.1_HD_U_J1.jar";

    private static byte[] MakeOptiFineArchive(params (string Name,byte[] Data)[] files) {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes,ZipArchiveMode.Create,true)) {
            foreach (var file in files) {
                using var stream = zip.CreateEntry(file.Name).Open();
                stream.Write(file.Data);
            }
        }
        return bytes.ToArray();
    }

    private sealed partial class Fixture {
        internal string SetOptiFine(bool corrupt) {
            // The LF parser checks minimum count, filename/date/Forge alignment.
            string html = string.Concat(Enumerable.Range(0,11).Select(index =>
                $"<a href=\"adloadx?f=OptiFine_1.21.1_HD_U_J{index}.jar\">Mirror</a>"+
                "<td class='colForge'>Forge 52.0.16</td><td class='colDate'>24.09.2024</td>"));
            Add(OptiFineSite+"downloads",html);
            Add(OptiFineSite+"adloadx?f="+TestOptiFine,"<a href='downloadx?f="+TestOptiFine+"&x=fixture'>Download</a>");
            byte[] wrapper = MakeOptiFineArchive(("net/minecraft/launchwrapper/Launch.class","mock"u8.ToArray()));
            byte[] jar = MakeOptiFineArchive(("optifine/Patcher.class","mock"u8.ToArray()),("launchwrapper-of.txt","2.3"u8.ToArray()),
                ("launchwrapper-of-2.3.jar",wrapper));
            data[OptiFineSite+"downloadx?f="+TestOptiFine+"&x=fixture"] = corrupt ? "mismatch"u8.ToArray():jar;
            return Digest(jar);
        }
    }

    private static async Task CheckOptiFine(string root,string java) {
        const string id = "独立 Opti 测试";
        var input = new JObject { ["root"]=root, ["id"]="1.21.1", ["java"]=java, ["loader"]="vanilla",
            ["optiFine"]=TestOptiFine, ["name"]=id };
        string expected = OptiFinePins.Value[TestOptiFine];
        Require(expected == "24a20f949a719480523669669a4e5e7339df6186","Wrong LF OptiFine checksum table.");
        var calls = 0;
        Task FakePatch(string executable,string workspace,string installer,CancellationToken token) {
            calls++;
            Require(executable == java && File.Exists(installer) &&
                    File.ReadAllText(Under(workspace,"client.jar")) == "client","Unprepared OptiFine workspace.");
            File.WriteAllBytes(Under(workspace,"patched.jar"),
                MakeOptiFineArchive(("optifine/OptiFineTweaker.class",Encoding.UTF8.GetBytes("mock-"+calls))));
            return Task.CompletedTask;
        }
        Task InstallSample() => Install(input,default,RunInstaller,FakePatch);
        try {
            await Reject<IOException>(InstallSample);
            input["acceptInstaller"] = true;
            _ = Server.SetOptiFine(true);
            var choices = JObject.FromObject(await LoaderVersions(new JObject {["id"]="1.21.1",["loader"]="optifine"},default));
            Require(choices["versions"]!.Single()["forge"]!.ToString() == "52.0.16","OptiFine catalog lost Forge requirement.");
            await Reject<InvalidDataException>(InstallSample);
            Require(calls == 0 && !Directory.Exists(Under(root,"versions",id)),"Unverified OptiFine published.");
            var save = new JObject {["root"]=root,["id"]="1.21.1",["component"]="optifine",
                ["version"]=TestOptiFine,["name"]="OptiFine standalone.jar"};
            await Reject<InvalidDataException>(()=>SaveComponentFile(save,default));
            OptiFinePins.Value[TestOptiFine] = Server.SetOptiFine(false);
            await SaveComponentFile(save,default);
            Require(File.Exists(Under(root,"OptiFine standalone.jar")) && calls==0, "OptiFine save unexpectedly ran a processor.");
            await Reject<IOException>(()=>SaveComponentFile(save,default));
            await Reject<IOException>(() => ResolveOptiFine(input,"1.21.1",ModLoaders.Forge,"52.0.15",TestOptiFine,default));
            await Reject<IOException>(() => ResolveOptiFine(input,"1.21.1",ModLoaders.Fabric,"0.16.14",TestOptiFine,default));
            var mod = await ResolveOptiFine(input,"1.21.1",ModLoaders.Forge,"52.0.16",TestOptiFine,default);
            Require(mod!.Java == null,"OptiFine should be installed as a mod for compatible Forge.");
            string forgeStage = "versions/optifine-forge-test";
            Directory.CreateDirectory(Under(root,forgeStage));
            var file = await InstallOptiFine(root,forgeStage,"optifine-forge-test",new JObject(),mod,FakePatch,default);
            Require(file?.Component == "OptiFine" && calls == 0 && File.Exists(Under(root,forgeStage,"mods",TestOptiFine)),
                "Forge mod placement or execution error.");
            File.WriteAllText(Under(root,forgeStage,"mods",TestOptiFine),"user change");
            await Reject<IOException>(()=>InstallOptiFine(root,forgeStage,"optifine-forge-test",new JObject(),mod,FakePatch,default));
            await InstallSample();
            input["id"] = id;
            string profilePath = Under(root,"versions",id,id+".json");
            var profile = ReadProfile(root,id);
            Require(profile.LoaderLabel == "OptiFine J1" && calls == 1,"OptiFine loader detection failed: "+profile.LoaderLabel);
            string cp = CheckFiles(root,profile,true).Classpath;
            Require(cp.Contains("launchwrapper-of-2.3") && cp.Contains("OptiFine-1.21.1_HD_U_J1"),"Missing OptiFine libraries.");
            File.Delete(profilePath);
            input["acceptInstaller"] = false;
            await Reject<IOException>(() => Repair(input,default,RunInstaller,FakePatch));
            input["acceptInstaller"] = true;
            await Repair(input,default,RunInstaller,FakePatch);
            Require(calls == 2 && File.Exists(profilePath),"OptiFine repair failed.");
            input["scratch"] = Directory.CreateDirectory(Under(root,"of-scratch")).FullName;
            input["player"] = "Player";
            input["uuid"] = Guid.Empty.ToString("N");
            var launch = JObject.FromObject(Launch(input))["arguments"]!.ToObject<string[]>()!;
            Require(launch.Contains(OptiFineMain) && launch.Contains(OptiFineTweaker),"Wrong OptiFine entry.");
            profile.Json["arguments"]!["game"]!.Last!.Replace("untrusted.Tweaker");
            await Reject<IOException>(() => Task.FromResult(CheckFiles(root,profile,false)));
            Console.WriteLine("OptiFine LF pin, catalog, consent, patch isolation, Forge mod, repair and launch template passed.");
        } finally {OptiFinePins.Value[TestOptiFine] = expected;}
    }
}
