// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed partial class Fixture {
        internal Action AddLegacyProfiles() {
            var original = data[VersionManifest];
            var descriptor = JObject.Parse(System.Text.Encoding.UTF8.GetString(original));
            var template = JObject.Parse(System.Text.Encoding.UTF8.GetString(data["https://piston-meta.mojang.com/version.json"]));
            JObject Library(string name) {
                string path = LibraryPath(name);
                var file = JObject.FromObject(Add("https://libraries.minecraft.net/"+path,name));
                file["path"] = path;
                return new JObject {["name"]=name,["downloads"]=new JObject {["artifact"]=file}};
            }
            foreach (string game in new[] {"1.19","1.18.2","1.12.2","1.8.9"}) {
                var profile = (JObject)template.DeepClone();
                profile["id"]=game;
                var libraries = new JArray();
                profile["libraries"]=libraries;
                if (game=="1.19") {
                    foreach (string module in new[] {"lwjgl","lwjgl-glfw","lwjgl-openal","lwjgl-opengl","lwjgl-stb","lwjgl-jemalloc","lwjgl-tinyfd"}) {
                        libraries.Add(Library("org.lwjgl:"+module+":3.3.1"));
                        libraries.Add(Library("org.lwjgl:"+module+":3.3.1:natives-macos-arm64"));
                    }
                } else if (game=="1.18.2") {
                    libraries.Add(new JObject {["name"]="org.lwjgl:lwjgl:3.2.2",["natives"]=new JObject {["osx"]="natives-macos"}});
                } else {
                    profile.Remove("arguments");
                    profile["minecraftArguments"] = "--username ${auth_player_name} --version ${version_name} --gameDir ${game_directory} --assetsDir ${assets_root} --assetIndex ${assets_index_name} --uuid ${auth_uuid} --accessToken ${auth_access_token} --userProperties ${user_properties} --userType ${user_type}";
                    libraries.Add(Library("org.lwjgl.lwjgl:lwjgl:"+Lwjgl2Version));
                    libraries.Add(Library("org.lwjgl.lwjgl:lwjgl_util:"+Lwjgl2Version));
                    libraries.Add(new JObject {["name"]="org.lwjgl.lwjgl:lwjgl-platform:"+Lwjgl2Version,
                        ["natives"]=new JObject {["osx"]="natives-osx"}});
                }
                var entry = JObject.FromObject(Add("https://piston-meta.mojang.com/"+game+".json",profile.ToString()));
                entry["id"]=game;
                entry["type"]="release";
                entry["releaseTime"]=game=="1.19" ? "2022-06-07T00:00:00Z":"2021-01-01T00:00:00Z";
                ((JArray)descriptor["versions"]!).Add(entry);
            }
            Add(VersionManifest,descriptor.ToString());
            return ()=>data[VersionManifest]=original;
        }
    }

    private static async Task CheckLegacyProfiles(string root,string java) {
        var restore = Server.AddLegacyProfiles();
        try {
            var create = new JObject {["root"]=root,["id"]="1.18.2",["name"]="兼容模式"};
            await Install(create,default);
            var modern = ReadProfile(root,"兼容模式");
            CheckFiles(root,modern,true);
            Require(!modern.LegacyJava8 && modern.Java==17 && MacLibraries(modern.Json).Count()==14,
                "Old LWJGL 3 classifiers were retained or the native pairs are incomplete.");
            create["id"]="1.12.2";create["name"]="旧版本";
            await Reject<IOException>(()=>Install(create,default));
            Require(!Directory.Exists(Under(root,"versions/旧版本")),"Legacy libraries installed before consent.");
            foreach (string game in new[] {"1.8.9","1.12.2"}) {
                string? version=LitePin(game);
                var catalog = await LoaderEntries(game,"liteloader",default);
                Require(catalog.Single().version==version,"LiteLoader release pin missing.");
                var profile = await InstallProfile(game,game,false,null,default);
                AddLiteLoader(profile,game,version);
                var runtime = ParseProfile(game,game,profile);
                Require(runtime.LegacyJava8 && runtime.Java==8 && runtime.Game.ModLoaders==ModLoaders.LiteLoader &&
                    runtime.Game.ModLoaderVersions[ModLoaders.LiteLoader]==version,"LiteLoader discovery or Java policy mismatch.");
                VerifyLegacyLibraries(root,runtime,null,default);
                var files = new MacLaunchFiles(OptiFineMain,"sample","assets",null,"libraries");
                var args = MacGame(new JObject {["root"]=root,["id"]=game,["demo"]=true,["player"]="Player",["uuid"]=Guid.Empty.ToString("N")},
                    root,root,runtime,files);
                Require(args.Contains(LiteTweaker) && args.Contains("{}") && args.Contains("--demo") &&
                    !MacJvm(runtime,files,root,2048).Contains("-XstartOnFirstThread"),"LWJGL 2 launch arguments were not isolated.");
                await Reject<MissingJava>(()=>Task.FromResult(SelectJava([],java,runtime.Java,null)));
                ((JArray)profile["libraries"]!).Last!.Remove();
                await Reject<IOException>(()=>Task.Run(()=>VerifyLegacyLibraries(root,runtime,null,default)));
            }
            await Reject<IOException>(()=>Task.Run(()=>CheckLegacyChoice(new JObject {["acceptLegacy"]=true},
                "1.12.2",ModLoaders.LiteLoader,"1.9-SNAPSHOT")));
            Require((await LoaderEntries("1.18.2","liteloader",default)).Count==0,"Unexpected cross-version loader.");
        } finally {restore();}
        Console.WriteLine("PASS legacy profile migration, ARM64 pairs, Java 8 policy, LiteLoader pins and consent boundaries");
    }
}
