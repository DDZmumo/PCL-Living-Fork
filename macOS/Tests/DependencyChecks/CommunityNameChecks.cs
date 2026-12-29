// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckCommunityNames(JObject input,string mods) {
        static void Check(bool condition,string failure) {
            if (!condition) throw new IOException("文件译名验证失败 · "+failure);
        }
        var wiki = ResourceWikiIdentity.Resolve(WikiEntry.All.Value,ResourcePlatforms.Modrinth,"create","Create");
        Check(wiki?.ChineseName?.StartsWith("机械动力")==true && ModTranslation("create","Create")=="机械动力",
            "内置译名或本地标题");
        Server.Add("create","support");
        var review=(JObject)input.DeepClone();
        review["action"]="review";
        review["checkDependencies"]=true;
        review["checkCompatibility"]=true;
        review["requests"]=new JArray(new JObject {["project"]="create",["revision"]="createv1"});
        review["resourceNames"]=new JObject {["create"]=new JObject {["slug"]="create",["wiki"]=wiki!.Id}};
        async Task<JObject> Call(JObject args) => JObject.FromObject(await CompleteDependencies(args,default));
        string[] expected=["【机械动力】create.jar","[机械动力] create.jar","机械动力-create.jar","create-机械动力.jar","create.jar"];
        for(int i=0;i<expected.Length;i++) {
            review["resourceNaming"]=i;
            var plan=await Call(review);
            var main=plan["files"]!.Single(item=>item.Value<bool>("primary"));
            Check(main.Value<string>("file")==expected[i] && plan["files"]!.Any(item=>item.Value<string>("file")=="support.jar"),"主文件或前置文件名");
            var commit=(JObject)review.DeepClone();
            commit["proof"]=plan["proof"];commit["confirmed"]=true;commit["action"]="commit";
            if(i==0) {
                commit["resourceNaming"]=4;
                try {await Call(commit);throw new InvalidOperationException("Stale proof accepted.");} catch(IOException){}
                commit["resourceNaming"]=i;
            }
            await Call(commit);
            string path=Under(mods,expected[i]);
            Check(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(Server.Files["create"]),"下载摘要或本地名称");
            Check((await Call(review))["files"]!.Single(f=>f.Value<bool>("primary")).Value<bool>("installed"),"译名后不能识别已安装版本");
            Check(MaintainTranslatedName(expected[i],"create.jar","next.jar","机械动力")==
                ResourceLeaf("next.jar","机械动力",i),"更新丢失原有命名规则");
            foreach (string file in Directory.GetFiles(mods)) File.Delete(file);
        }
        review["resourceNames"]!["create"]!["slug"]="../other";
        review["resourceNaming"]=1;
        Check(ResourceLeaf(review,"create","create.jar")=="create.jar","无效标签不得构造目标路径");
        Check(ResourceLeaf("known.jar",new string('中',100),1)=="known.jar","长文件名回退");
        Console.WriteLine("PASS five translated filenames, local mod title, preview proof, transitive files and hash-based re-identification");
    }
}
