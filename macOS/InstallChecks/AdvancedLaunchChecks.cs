// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

// Exercise the production host in a temporary library. The fixture's Mach-O
// headers and JAR markers are deliberately nonfunctional and never executed.
internal static partial class Host {
    private static async Task CheckLaunchSettings(string root, string java, string id) {
        var request = new JObject {
            ["root"] = root, ["id"] = id, ["java"] = java, ["demo"] = true,
            ["player"] = "Player", ["uuid"] = Guid.Empty.ToString("N")
        };
        string version = VersionDirectory(request);
        var shared = (JObject)request.DeepClone();
        shared["shared"] = true;
        Require(InstanceDirectory(request) == version && InstanceDirectory(shared) == root &&
            VersionDirectory(shared) == version, "Version ownership changed with isolation.");
        static string[] Plan(JObject input) {
            input["scratch"] = Directory.CreateDirectory(Under(Root(input), ".plan-"+Guid.NewGuid().ToString("N"))).FullName;
            var plan = JObject.FromObject(Launch(input));
            Require(plan.Value<string>("workingDirectory") == InstanceDirectory(input), "Wrong process working directory.");
            return plan["arguments"]!.ToObject<string[]>()!;
        }
        static string Flag(string[] args, string key) => args[args.Select((arg,i) => (arg,i)).Single(x => x.arg == key).i + 1];
        foreach (var input in new[] {request,shared,request}) {
            var args = Plan(input);
            Require(Flag(args,"--version") == id && Flag(args,"--gameDir") == InstanceDirectory(input) &&
                Flag(args,"-cp").EndsWith(Under(version,id+".jar"),StringComparison.Ordinal),
                "The game folder must never replace the selected version.");
        }
        var custom = (JObject)request.DeepClone();
        var settings = new JObject {
            ["confirmed"] = true, ["jvm"] = new JArray("-Dtest.label=你好 世界","-Xms512m","-XX:+UseStringDeduplication"),
            ["game"] = new JArray("--checkGlErrors","--myModFlag","two words","--disableChat"),
            ["information"] = "个人设置", ["collector"] = "generational", ["fullscreen"] = true
        };
        custom["advanced"] = settings;
        var tuned = Plan(custom);
        Require(tuned.Contains("-Dtest.label=你好 世界") && tuned.Contains("-Xms512m") && tuned.Contains("-XX:+UseZGC") &&
            tuned.Contains("-XX:+ZGenerational") && tuned.Contains("--fullscreen") && Flag(tuned,"--versionType") == "个人设置" &&
            Flag(tuned,"--myModFlag") == "two words" && tuned.Count(s=>s=="--disableChat") == 1 &&
            tuned.Count(s=>s=="--demo") == 1 && tuned.Contains("--disableMultiplayer"), "Custom arguments or demo protections lost.");
        Require(CollectorArguments("generational",17,4096).Contains("-XX:+UseG1GC") &&
            CollectorArguments("zgc",17,4096).Contains("-XX:+UseZGC") &&
            CollectorArguments("zgc",25,8192).Contains("-XX:+UseCompactObjectHeaders") &&
            !CollectorArguments("zgc",25,8192).Contains("-XX:+ZGenerational") &&
            CollectorArguments("tunedG1",21,2048).Contains("-XX:G1HeapRegionSize=8M") &&
            CollectorArguments("tunedG1",17,4096).Contains("-XX:G1HeapRegionSize=16M") &&
            CollectorArguments("g1",17,4096).Contains("-XX:G1HeapRegionSize=32M") &&
            !CollectorArguments("tunedG1",21,4096,true).Any() && !CollectorArguments("system",21,4096).Any(),
            "GC compatibility rules changed.");
        foreach (string jvm in new[] {"-javaagent:foreign.jar","-agentpath:/tmp/foreign","-cp","@args","-jar",
            "-Xmx500g","-XX:OnError=run","-Djava.library.path=elsewhere","-Dauthlibinjector.side=server",
            "-Dlog4j.configurationFile=untrusted","-XX:+UseZGC","-Dmy.accessToken=private"}) {
            var unsafeSettings = (JObject)settings.DeepClone();
            unsafeSettings["jvm"] = new JArray(jvm);
            await Reject<IOException>(()=>Task.FromResult(CheckLaunchOptions(unsafeSettings)));
        }
        foreach (string arg in new[] {"--accessToken=fake","--acc","--gameDir","--version","--demo=false","--clientId",
            "--quickPlayMultiplayer","--proxyPass","--userType","--tweakClass","--launchTarget","--fml.foo","@args","-Dfake"}) {
            var unsafeSettings = (JObject)settings.DeepClone();
            unsafeSettings["game"] = new JArray(arg);
            await Reject<IOException>(()=>Task.FromResult(CheckLaunchOptions(unsafeSettings)));
        }
        settings["confirmed"] = false;
        await Reject<IOException>(()=>Task.FromResult(Plan(custom)));
        var manifest = Under(version,id+".json");
        string original = File.ReadAllText(manifest);
        try {
            var profile = JObject.Parse(original);
            profile["advanced"] = new JObject {["confirmed"]=true,["jvm"]=new JArray("-Dimported=invalid")};
            File.WriteAllText(manifest,profile.ToString());
            Require(!Plan(request).Contains("-Dimported=invalid"),"Imported advanced settings must be ignored.");
            ((JArray)profile["arguments"]!["jvm"]!).Add("-Dimported=invalid");
            File.WriteAllText(manifest,profile.ToString());
            await Reject<IOException>(()=>Task.FromResult(Plan(request)));
        } finally {File.WriteAllText(manifest,original);}
        Console.WriteLine("PASS user JVM/game arguments, GC compatibility, full screen, custom information, auth and import boundaries");
        string map = Directory.CreateDirectory(Under(root,"saves","shared-world")).FullName;
        File.WriteAllText(Under(map,"level.dat"),"fixture");
        string mods = Directory.CreateDirectory(Under(root,"mods")).FullName;
        File.WriteAllText(Under(mods,"root.jar.disabled"),"shared");
        File.WriteAllText(Under(root,"options.txt"),"key_key.forward:key.keyboard.f\n");
        File.WriteAllText(Under(version,"options.txt"),"key_key.forward:key.keyboard.w\n");
        File.WriteAllText(Under(root,"private.txt"),"must not be copied");
        var stats = JObject.FromObject(InstanceStats(shared,default));
        Require(stats.Value<int>("saves") == 1 && stats.Value<int>("mods") == 1, "Shared inventory missing.");
        shared["kind"] = "mods";
        var files = JObject.FromObject(LocalResources(shared,default));
        Require(files.Value<string>("folder") == mods && files["items"]!.Single().Value<string>("id") == "root.jar.disabled",
            "Shared mods list used the version folder.");
        var details = JObject.FromObject(InspectInstance(shared,default));
        Require(details["worlds"]!.Single().Value<string>("id") == "shared-world","Shared saves list used the version folder.");
        var current = JObject.FromObject(Bindings(shared,default));
        Require(current["rows"]!.First!.Value<string>("display") == "F","Bindings must follow the current game folder.");
        var change = (JObject)shared.DeepClone();
        change["stamp"] = current["stamp"];
        change["key"] = "key_key.forward";
        change["value"] = "key.keyboard.g";
        change["commit"] = true;
        _ = BindKey(change,default);
        Require(File.ReadAllText(Under(root,"options.txt")).Contains("keyboard.g") &&
            File.ReadAllText(Under(version,"options.txt")).Contains("keyboard.w") &&
            File.Exists(Under(root,".workbench/.shared/keybindings.lock")), "Wrong settings lock or changed isolated bindings.");

        var sync = new JObject {["root"]=root,["source"]=id,["sourceShared"]=true,["target"]="1.21.1",["targetShared"]=true};
        await Reject<IOException>(()=>Task.FromResult(SyncOptions(sync,default)));
        sync["targetShared"] = false;
        File.WriteAllText(Under(root,"versions/1.21.1/options.txt"),"key_key.forward:key.keyboard.z\n");
        var preview = JObject.FromObject(SyncOptions(sync,default));
        Require(preview["rows"]!.Single().Value<string>("after") == "key.keyboard.g", "Wrong source for game settings.");
        shared["name"] = "共享目录的独立副本";
        shared["saves"] = true;
        var copy = JObject.FromObject(await CloneInstance(shared,default));
        string clone = Under(root,"versions",copy.Value<string>("id")!);
        Require(File.Exists(Under(clone,"mods/root.jar.disabled")) && !File.Exists(Under(clone,"mods/test.jar")) &&
            File.Exists(Under(clone,"saves/shared-world/level.dat")) && !File.Exists(Under(clone,"private.txt")) &&
            !Directory.Exists(Under(clone,"versions")) && File.Exists(Under(clone,Path.GetFileName(clone)+".json")),
            "A clone must include only the version and selected game data.");
        var invalid = (JObject)shared.DeepClone();
        invalid["id"] = "missing";
        await Reject<IOException>(()=>Task.FromResult(InstanceStats(invalid,default)));
        Console.WriteLine("PASS isolation switch, launch root, version ownership, inventory, keybindings, settings and bounded clone");
    }
}
