// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;
internal static partial class Program {
    static void Within(string root, string file) {
        string relative = Path.GetRelativePath(root,file), current = root;
        if (Path.IsPathRooted(relative)) throw new IOException("无效的游戏目录。");
        foreach (var part in relative.Split(Path.DirectorySeparatorChar)) {
            if (part is "." or ".." or "") throw new IOException("该文件不在游戏目录中。");
            current = Path.Combine(current,part);
            if (new FileInfo(current).LinkTarget != null) throw new IOException("无法通过链接读取游戏设置。");
        }
    }
    static object GameOptions(JObject request) {
        var root = Absolute(request,"folder");
        var file = Path.Combine(root,"options.txt");
        Within(root,file);
        Within(root,file+".pcl-backup");
        string action = request.Value<string>("operation") ?? "read";
        var version = new McVersion(request.Value<string>("version") ?? "");
        bool modern = !version.Valid || version.Vanilla.Major >= 13;
        var bytes = PersonalOptionsFiles.Read(file);
        string text = bytes == null ? "" : PersonalOptionsRules.Decode(bytes);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes ?? []));
        if (request.Value<string>("expected") is string expected && hash != expected)
            throw new IOException("游戏设置已变化，请刷新后重试。");
        if (action == "bind") {
            var key = request.Value<string>("key") ?? "";
            string? previous = request.Value<string>("previous");
            var next = request.Value<string>("value") ?? "";
            if (key.Length > 1024 || key.IndexOfAny(['\r','\n',':','\0']) >= 0 ||
                next.Length > 256 || next.IndexOfAny(['\r','\n','\0']) >= 0)
                throw new IOException("按键格式无效。");
            var value = PersonalOptionsRules.BindingForVersion(next,modern) ?? throw new IOException("此版本不支持这个按键。");
            InstanceKeybindingFiles.Save(root,key,previous,value,new object(),()=>false,Within,_=>{});
            return new { saved = true };
        }
        if (action == "language") {
            Within(root,Path.Combine(root,"config","yosbr","options.txt"));
            PersonalOptionsFiles.ApplyDefaultLanguage(root,true,version,_=>{},()=>null);
            return new { saved = true };
        }
        if (action == "write") {
            var values = new JObject();
            foreach (var property in (request["values"] as JObject ?? new JObject()).Properties())
                values[property.Name] = PersonalOptionsCatalog.ValidateValue(property.Name,property.Value.ToString());
            if (!values.HasValues) throw new IOException("没有可保存的个人设置。");
            var keys = values.Properties().Select(p=>p.Name).ToHashSet();
            var next = bytes == null
                ? PersonalOptionsRules.MergeInitialText(text,values,modern,keys,_=>true,false)
                : PersonalOptionsRules.MergeText(text,values,modern,keys,_=>true,false);
            if (bytes == null) {
                if (modern && keys.Any(k=>k.StartsWith("key_"))) next = "version:1446\n"+next;
                PersonalOptionsFiles.CreateInitial(file,next,_=>{});
            } else PersonalOptionsFiles.ApplyMerged(file,bytes,text,next,_=>{});
            return new { saved = next != text };
        }
        if (action != "read") throw new ArgumentException("无法识别的设置操作。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(26));
        Within(root,Path.Combine(root,"mods"));
        var bindings = InstanceKeybindingReader.ReadBindings(root,timeout.Token,Within,(_,_)=>{},x=>x,()=>new())
            .Select(b=>new {b.Key,b.Name,b.Owners,b.Value,b.Normalized,b.SharedCount,b.Saved}).ToArray();
        var parsed = PersonalOptionsRules.Parse(text);
        Dictionary<string,string> entries = [];
        foreach (var entry in PersonalOptionsCatalog.Items) {
            if (!parsed.TryGetValue(entry.Key,out string? value)) continue;
            try {entries[entry.Key] = PersonalOptionsCatalog.ValidateValue(entry.Key,value);}
            catch (IOException) { /* unknown values remain untouched */ }
        }
        return new { hash,exists = bytes != null,entries,bindings,definitions = PersonalOptionsCatalog.Items };
    }
}
