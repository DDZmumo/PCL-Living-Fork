// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckFirstLanguage(string root) {
        var support = Directory.CreateDirectory(Under(Path.GetDirectoryName(root)!,"语言偏好")).FullName;
        string Create(string id,string version="1.21.1") {
            string folder = Directory.CreateDirectory(Under(root,"versions",id)).FullName;
            File.WriteAllText(Under(folder,id+".json"),new JObject {["id"]=version,["clientVersion"]=version}.ToString());
            return folder;
        }
        object Prepare(string id,bool enabled=true) => PersonalOptions(new JObject {
            ["action"]="prepare",["root"]=root,["profileRoot"]=support,["id"]=id,["enabled"]=false,["firstChinese"]=enabled
        },default);
        static string? Language(string path) => PersonalOptionsRules.Parse(File.ReadAllText(path)).GetValueOrDefault("lang");
        string modern = Under(Create("语言现代"),"options.txt");
        _ = Prepare("语言现代");
        Require(Language(modern)=="zh_cn","Missing modern default language.");
        File.WriteAllText(modern,"lang:fr_fr\nkey_key.forward:key.keyboard.q\n");
        _ = Prepare("语言现代");
        Require(File.ReadAllText(modern)=="lang:fr_fr\nkey_key.forward:key.keyboard.q\n",
            "Default language replaced the user's explicit language.");
        string classic = Under(Create("语言旧版","1.10.2"),"options.txt");
        _ = Prepare("语言旧版");
        Require(Language(classic)=="zh_CN","Legacy language capitalization.");
        string english = Under(Create("英文"),"options.txt");
        _ = Prepare("英文",false);
        Require(Language(english)=="en_us","Disabled automatic Chinese must use the vanilla default.");
        string mixed = Create("模板语言");
        string template=Under(Directory.CreateDirectory(Under(mixed,"config/yosbr")).FullName,"options.txt");
        File.WriteAllText(template,"lang:none\nfov:0.8\n");
        _ = Prepare("模板语言");
        Require(Language(template)=="zh_cn" && File.ReadAllText(template).Contains("fov:0.8") &&
            !File.Exists(Under(mixed,"options.txt")) && File.Exists(template+".pcl-backup"),
            "YOSBR was bypassed or overwritten without a backup.");
        string protectedFile=Under(root,"no-follow.txt");
        File.WriteAllText(protectedFile,"sensitive");
        File.CreateSymbolicLink(Under(Create("语言链接"),"options.txt"),protectedFile);
        await Reject<IOException>(()=>Task.FromResult(Prepare("语言链接")));
        Require(File.ReadAllText(protectedFile)=="sensitive","Followed an options symlink.");
        Console.WriteLine("PASS first-run language, old locale case, original settings, YOSBR, disabled policy and link refusal");
    }
}
