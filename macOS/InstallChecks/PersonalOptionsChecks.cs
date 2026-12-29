// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    static async Task CheckPersonalTemplate(string root) {
        string support = Directory.CreateDirectory(Under(Path.GetDirectoryName(root)!,"profile")).FullName;
        string Folder(string id) => Under(root,"versions",id);
        string Setup(string id,string? options) {
            string path = Directory.CreateDirectory(Folder(id)).FullName;
            File.WriteAllText(Under(path,id+".json"),new JObject {["id"]=id,["clientVersion"]="1.21.1"}.ToString());
            string file = Under(path,"options.txt");
            if (options != null) File.WriteAllText(file,options);
            return file;
        }
        var request = new JObject {["root"]=root,["profileRoot"]=support,["enabled"]=true,["writeBack"]=true};
        JObject Call(string operation,string id,JObject? fields=null) {
            var input = (JObject)request.DeepClone();
            input["action"] = operation;
            input["id"] = id;
            if (fields != null) input.Merge(fields);
            return JObject.FromObject(PersonalOptions(input,default));
        }
        static JToken Row(JObject result,string key) => result["rows"]!.Single(item=>item.Value<string>("id")==key);
        static JObject Confirm(JObject plan) => new() {["stamp"]=plan["stamp"],["confirmed"]=true};
        const string one = "模板源",two = "设置目标",first = "新建实例";
        const string key = "key_key.forward";
        Setup(one,"version:3955\nkey_key.forward:key.keyboard.k\nfov:0.5\nbobView:false\nlang:fr_fr\nkey_mod.something:custom\n");
        const string before = "version:3955\r\nkey_key.forward:key.keyboard.w\r\nfov:0\r\nbobView:true\r\nlang:zh_cn\r\nkey_mod.something:keep\r\n";
        string target = Setup(two,before);
        var seen = Call("preview",one);
        await Reject<IOException>(()=>Task.FromResult(Call("import",one)));
        var imported = Call("import",one,Confirm(seen));
        Require(Row(imported,key).Value<string>("saved")=="key.keyboard.k" && Row(imported,"fov").Value<string>("saved")=="90" &&
            !imported.ToString().Contains("fr_fr") && !imported.ToString().Contains("key_mod.something"),"Unexpected global settings.");
        var preview = Call("preview",two);
        Require(Row(preview,key).Value<bool>("changed") && File.ReadAllText(target)==before,"Settings preview modified target.");
        request["keys"] = new JArray(key,"fov");
        request["enabled"] = false;
        Require(Call("prepare",two)["session"]?.Type == JTokenType.Null && File.ReadAllText(target)==before,"Excluded instance changed.");
        request["enabled"] = true;
        var session = Call("prepare",two)["session"];
        string prepared = File.ReadAllText(target);
        Require(prepared.Contains("key.keyboard.k\r\n") && prepared.Contains("bobView:true\r\n") &&
            prepared.Contains("key_mod.something:keep\r\n") && prepared.Contains("lang:zh_cn") &&
            File.ReadAllText(target+".pcl-backup")==before && session?["baseline"]?[key]?.ToString()=="key.keyboard.k",
            "Personal settings failed to preserve unselected keys or backup.");
        await Reject<IOException>(()=>Task.FromResult(Call("apply",two,Confirm(preview))));
        var edit = Confirm(Call("preview",one));
        edit["changes"] = new JObject {[key]="key.keyboard.h"};
        _ = Call("edit",one,edit);
        File.WriteAllText(target,prepared.Replace("key.keyboard.k","key.keyboard.g").Replace("fov:0.5","fov:0.25"));
        var capture = new JObject {["session"]=session};
        await Reject<IOException>(()=>Task.FromResult(Call("capture",one,capture)));
        Require(Call("capture",two,capture).Value<int>("conflicts")==1,"Concurrent edits must preserve a three-way conflict.");
        var pending = Call("preview",two);
        Require(Row(pending,key)["conflict"]?.Value<string>("game") == "G" &&
            Row(pending,key)["conflict"]?.Value<string>("profile") == "H" &&
            Row(pending,"fov").Value<string>("saved") == "80","Unexpected conflict values or loss of an independent setting.");
        _ = Call("prepare",two);
        Require(File.ReadAllText(target).Contains("key.keyboard.g"),"A pending conflict was silently overwritten.");
        var resolve = Confirm(Call("preview",two));
        resolve["key"] = key;
        resolve["useGame"] = true;
        var resolved = Call("resolve",two,resolve);
        Require(Row(resolved,key).Value<string>("saved") == "key.keyboard.g" &&
            Row(resolved,key)["conflict"]?.Type == JTokenType.Null,"Failed to resolve a personal setting.");
        var local = Confirm(resolved);
        local["changes"] = new JObject {[key]="key.keyboard.f"};
        var changed = Call("editLocal",two,local);
        Require(Row(changed,key).Value<string>("local")=="key.keyboard.f","Local settings edit failed.");
        var back = Call("writeBack",two,Confirm(changed));
        Require(Row(back,key).Value<string>("saved")=="key.keyboard.f","Manual writeback failed.");
        _ = Call("apply",one,Confirm(Call("preview",one)));
        Require(File.ReadAllText(Under(Folder(one),"options.txt")).Contains("key.keyboard.f"),"Manual settings transfer failed.");
        string initial = Setup(first,null);
        var defaults = Directory.CreateDirectory(Under(Folder(first),"config/yosbr")).FullName;
        File.WriteAllText(Under(defaults,"options.txt"),"lang:fr_fr\nbobView:false\n");
        request["writeBack"] = false;
        var result = Call("prepare",first);
        Require(result["session"]?.Type == JTokenType.Null && File.ReadAllText(initial).Contains("key.keyboard.f") &&
            File.ReadAllText(initial).Contains("lang:fr_fr"),"First launch lost pack defaults or enabled writeback.");
        var stale = Confirm(Call("preview",two));
        stale["changes"] = new JObject {["lang"]="en_us"};
        await Reject<IOException>(()=>Task.FromResult(Call("edit",two,stale)));
        File.Delete(initial);
        File.CreateSymbolicLink(initial,target);
        await Reject<IOException>(()=>Task.FromResult(Call("prepare",first)));
        File.Delete(initial);
        Console.WriteLine("PASS persistent personal template, selection, automatic merge, two-way capture, conflict, first launch and stale guards");
    }
}
