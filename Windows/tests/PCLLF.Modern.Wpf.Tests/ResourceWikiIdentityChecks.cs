// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public License,
// v. 2.0. If a copy of the MPL was not distributed with this file, You can obtain
// one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Modern.Wpf.Tests;
internal static class ResourceWikiIdentityChecks {
    private static ResourceProjectServices Services()=>new(){StoreCache=_=>{},MirrorUrl=s=>s,AllDrops=()=>new List<int>(),ImageRoot=()=>"",Info=_=>{}};
    private static JObject Metadata(string id,string slug,string name,ResourcePlatforms platform=ResourcePlatforms.Modrinth)=>new(){
        ["Tags"]=new JArray(),["Platform"]=(int)platform,["Types"]=(int)ResourceTypes.Mod,["Id"]=id,["Slug"]=slug,["RawName"]=name,
        ["Description"]="fixture",["Website"]="https://example.invalid/"+id,["LastUpdate"]=new DateTime(2026,11,13),["DownloadCount"]=100,["Drops"]=new JArray()};
    private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    internal static void Run() {
        var errors=new List<Exception>();
        foreach(var item in new (string Name,Action Run)[]{("wiki name/platform identity",Names),("wiki blank identity",Blank),("Chinese search stale slug",Search),("version-specific search loader labels",LoaderLabels),("generic wiki collisions and transfer guards",Generic),("wiki ranking ties and query isolation",Ranking)})
            try{item.Run();Console.WriteLine("PASS "+item.Name);}catch(Exception e){Console.Error.WriteLine("FAIL "+item.Name+": "+e.Message);errors.Add(e);}
        if(errors.Count>0)throw new AggregateException(errors);
    }
    private static void Names() {
        var home=new ResourceProjectModel(Metadata("uJT3ahxz","youkaishomecoming","Youkai's Homecoming"),Services());
        var feast=new ResourceProjectModel(Metadata("Ohy0TgO2","gensokyo-delight-youkais-feasts","Gensokyo Delight ~ Youkais' Feasts"),Services());
        Check(home.WikiId==13185&&home.TranslatedName.Contains("归家")&&!home.TranslatedName.Contains("飨宴"),"Stale Modrinth slug relabeled Homecoming as Feasts.");
        Check(feast.WikiId==21200&&feast.TranslatedName.Contains("飨宴"),"Actual Feasts project lost its verified translation.");
        Check(home.Id=="uJT3ahxz"&&feast.Id=="Ohy0TgO2"&&!home.Equals(feast),"Project identities changed during translation.");
        var cached=new ResourceProjectModel(home.ToJson(),Services());Check(cached.WikiId==13185&&cached.RawName==home.RawName,"Cache restored the stale wiki association.");
        var cfHome=new ResourceProjectModel(Metadata("957437","youkais-homecoming","Gensokyo Delight ~ Youkai's Homecoming",ResourcePlatforms.CurseForge),Services());
        var cfFeast=new ResourceProjectModel(Metadata("1309991","gensokyo-delight-youkais-feasts","Gensokyo Delight ~ Youkais' Feasts",ResourcePlatforms.CurseForge),Services());
        Check(cfHome.WikiId==13185&&cfFeast.WikiId==21200,"Actual CurseForge branding prefix lost project separation.");
        foreach(var item in new[]{("jei","Just Enough Items (JEI)",459),("modmenu","Mod Menu",1675),("sodium","Sodium",2785),("lithium","Lithium",2292)})
            Check(new ResourceProjectModel(Metadata("Sample"+item.Item3,item.Item1,item.Item2),Services()).WikiId==item.Item3,"Existing popular project translation regressed: "+item.Item1);
    }
    private static void Blank() {
        var empty=new ResourceProjectModel(Metadata("UnrelatedP",null,"Unrelated Project"),Services());
        Check(empty.WikiId==0&&empty.TranslatedName=="Unrelated Project","Missing slugs matched missing-platform database fields.");
    }
    private static void Generic() {
        var alpha=new WikiEntry{Id=11,ChineseName="甲项目 (Alpha Project)",Slugs=new(){{ResourcePlatforms.CurseForge,"alpha-project"}}};
        var beta=new WikiEntry{Id=22,ChineseName="乙项目 (Beta Project)",Slugs=new(){{ResourcePlatforms.Modrinth,"alpha-project"}}};
        var entries=new List<WikiEntry>{alpha,beta};var services=Services();services.WikiEntries=()=>entries;
        ResourceProjectModel Create(string id,string slug,string title,ResourcePlatforms platform,int drop) {
            var data=Metadata(id,slug,title,platform);data["Drops"]=new JArray(drop);return new ResourceProjectModel(data,services);
        }
        var cf=Create("CF1","alpha-project","Alpha Project",ResourcePlatforms.CurseForge,120);
        var mr=Create("MR2","alpha-project","Beta Project",ResourcePlatforms.Modrinth,121);
        Check(cf.WikiId==11&&mr.WikiId==22&&!cf.IsLike(mr),"Same slug/description across providers conflated distinct project names.");
        var unrelated=Create("MR3","other-slug","Alpha Project",ResourcePlatforms.Modrinth,121);
        Check(unrelated.WikiId==0&&!cf.IsLike(unrelated)&&unrelated.WikiId==0,"Similarity transferred a wiki label to an unrelated slug.");
        var moved=Create("MR4","alphaproject","Alpha Project (Fabric)",ResourcePlatforms.Modrinth,121);
        Check(moved.WikiId==11,"Separator/platform suffix differences lost independently matching names.");
        entries.Add(new(){Id=31,ChineseName="重复甲 (Duplicate Project)",Slugs=new(){{ResourcePlatforms.Modrinth,"duplicate"}}});
        entries.Add(new(){Id=32,ChineseName="重复乙 (Duplicate Project)",Slugs=new(){{ResourcePlatforms.Modrinth,"duplicate"}}});
        var ambiguous=Create("MR5","duplicate","Duplicate Project",ResourcePlatforms.Modrinth,121);
        Check(ambiguous.WikiId==0&&ambiguous.TranslatedName=="Duplicate Project","Ambiguous wiki rows were arbitrarily bound.");
        var unnamed = new WikiEntry { Id = 61, Slugs = new() { [ResourcePlatforms.Modrinth] = "same-entry" } };
        var named = new WikiEntry { Id = 62, ChineseName = "有名 (Named)", Slugs = new() {
            [ResourcePlatforms.CurseForge] = "same-entry", [ResourcePlatforms.Modrinth] = "same-entry" } };
        var alias = new WikiEntry { Id = 62, ChineseName = named.ChineseName, Slugs = named.Slugs };
        entries.AddRange(new[] { unnamed, named, alias });
        Check(ReferenceEquals(ResourceWikiIdentity.Resolve(entries, ResourcePlatforms.Modrinth, "same-entry", "Named"), named),
            "An unnamed collision or a second alias of the same ID replaced the first named exact match.");
        Check(ReferenceEquals(ResourceWikiIdentity.Resolve(entries, ResourcePlatforms.Modrinth, "sameentry", "Named"), named),
            "A shared provider slug or an alias with the same ID made the folded lookup ambiguous.");
        Check(ReferenceEquals(ResourceWikiIdentity.Resolve(entries, ResourcePlatforms.Modrinth, "same-entry", "Other"), unnamed) &&
            ResourceWikiIdentity.Resolve(entries, ResourcePlatforms.Modrinth, "sameentry", "Other") is null,
            "An unnamed candidate must match only its exact platform slug.");
        var nested=new WikiEntry{Id=41,ChineseName="嵌套 (Nested Project (Extra))",Slugs=new(){{ResourcePlatforms.Modrinth,"nested"}}};entries.Add(nested);
        Check(Create("MR6","nested","Nested Project (Extra)",ResourcePlatforms.Modrinth,121).WikiId==41,"Balanced original-name parentheses were truncated.");
        var acronym=new WikiEntry{Id=51,ChineseName="普通工具 (Generic Utility Toolkit)",Slugs=new(){{ResourcePlatforms.Modrinth,"generic"}}};entries.Add(acronym);
        Check(Create("MR7","generic","[GUT] Generic Utility Toolkit",ResourcePlatforms.Modrinth,121).WikiId==51,"A verified acronym prefix lost its project name.");
        Check(Create("MR8","generic","Generic Utility Toolkit (Different Edition)",ResourcePlatforms.Modrinth,121).WikiId==0,"Meaningful name differences were discarded as decoration.");
        Check(Create("MR9","generic","Brand ~ Generic Utility Toolkit",ResourcePlatforms.Modrinth,121).WikiId==51,"A separated platform branding prefix lost the original name.");
    }
    // Exercise the local matcher before provider ranking or network requests can
    // hide an ordering change. A later query must not modify an earlier result.
    private static void Ranking() {
        var matcher = typeof(WikiEntry).Assembly.GetType("PCLCS.ResourceSearchMatching", true);
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        var make = matcher.GetMethod("WikiEntries", methods);
        var search = matcher.GetMethod("Search", methods).MakeGenericMethod(typeof(WikiEntry));
        static WikiEntry Wiki(int id, string label) => new() {
            Id = id, ChineseName = label, Slugs = new() { [ResourcePlatforms.Modrinth] = "map-" + id }
        };
        var rows = new[] { Wiki(3, "路标"), Wiki(2, "地 图"), Wiki(1, "地图"), Wiki(4, "地铁") };
        var index = make.Invoke(null, new object[] { rows, ResourcePlatforms.Modrinth, (Func<string,string>)(s => s) });
        object[] Matches(string text, int fuzzy) => ((System.Collections.IEnumerable)search.Invoke(null,
            new object[] { index, text, fuzzy, -1d })).Cast<object>().ToArray();
        static T Read<T>(object result, string name) => (T)result.GetType().InvokeMember(name,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.GetProperty | BindingFlags.GetField,
            null, result, null);
        static int Id(object result) => Read<WikiEntry>(result, "Item").Id;
        var first = Matches("地 图", 1);
        Check(first.Select(Id).SequenceEqual(new[] { 2, 1, 4 }), "Exact ties lost source order or consumed the fuzzy quota.");
        double score = Read<double>(first[0], "Similarity");
        Check(score > 0 && score == Read<double>(first[1], "Similarity"), "Space removal changed the score.");
        Check(Matches("路标", 0).Select(Id).SequenceEqual(new[] { 3 }), "Zero fuzzy quota suppressed an exact match.");
        Check(Read<bool>(first[0], "AbsoluteRight") && score == Read<double>(first[0], "Similarity"),
            "The second query overwrote the first query's score.");
        Check(Matches("MAP-1", 0).Select(Id).SequenceEqual(new[] { 1 }), "Ordinal case-insensitive slug search changed.");
    }
    private static void LoaderLabels() {
        var data = Metadata("AANobbMI", "sodium", "Sodium");
        data["ModLoaders"] = (int)(ModLoaders.Fabric | ModLoaders.NeoForge);
        var sodium = new ResourceProjectModel(data, Services());
        // ToJson stamps each serialization with the current wall clock.
        var before = sodium.ToJson();
        before.Remove("CacheTime");
        var api = new ResourceProjectModel(Metadata("P7dR8mSH", "fabric-api", "Fabric API"), Services());
        var cf = new ResourceProjectModel(Metadata("12345", "sample", "Sample", ResourcePlatforms.CurseForge), Services());
        var page = new[] { sodium, api, cf, sodium };
        var request = new ResourceSearchRequestData<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(
            ResourceTypes.Mod, new(), 15) { GameVersion = "1.20.1" };
        int calls = 0;
        bool fail = false, cancel = false, stopped = false;
        string url = "";
        static JObject File(string id, string version, string loader) => new() {
            ["project_id"] = id, ["game_versions"] = new JArray(version), ["loaders"] = new JArray(loader)
        };
        var engine = new ResourceSearchEngine<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(new() {
            Warn = (_, _) => { },
            Request = address => {
                calls++;
                url = Uri.UnescapeDataString(address);
                if (fail) throw new TimeoutException();
                stopped = cancel;
                return new JArray(File("AANobbMI", "1.20.1", "quilt"), File("AANobbMI", "1.20.1", "fabric"),
                    File("AANobbMI", "1.21.1", "neoforge"), File("P7dR8mSH", "1.20.1", "fabric"), File("unrelated", "1.20.1", "forge"));
            }
        });
        IReadOnlyDictionary<string, string> Load() => engine.PageLoaderLabels(request, page, () => stopped);
        var labels = Load();
        Check(calls == 1 && url.Contains("/v2/versions?") && url.Contains("project_ids=[\"AANobbMI\",\"P7dR8mSH\"]") &&
            url.Contains("game_versions=[\"1.20.1\"]") && labels.Count == 2 && labels["AANobbMI"] == "Fabric / Quilt" &&
            labels["P7dR8mSH"] == "Fabric", "Incorrect batch, loader union, version or platform isolation.");
        Check(Load().Count == 2 && calls == 1, "The same search repeated a cached batch.");
        var after = sodium.ToJson();
        after.Remove("CacheTime");
        Check(JToken.DeepEquals(before, after), "Search changed shared project data.");
        request.GameVersion = "1.21.1";
        fail = true;
        Check(Load().Count == 0 && calls == 2, "Failed version check reused unrelated loader labels.");
        fail = false; cancel = true;
        Check(Load().Count == 0 && calls == 3, "Canceled search published labels.");
        cancel = stopped = false;
        Check(Load()["AANobbMI"] == "NeoForge" && calls == 4, "Canceled result was cached or retry failed.");
        request.Type = ResourceTypes.ModPack;
        Check(Load().Count == 0, "Non-Mod list changed.");
        request.Type = ResourceTypes.Mod;
        request.ModLoaders = ModLoaders.Fabric;
        Check(Load().Count == 0, "Hidden loader labels triggered lookup.");
        request.GameVersion = null; request.ModLoaders = ModLoaders.None;
        Check(Load().Count == 0 && calls == 4, "Unfiltered search triggered lookup.");
    }

    private static void Search() {
        var home=Metadata("uJT3ahxz","youkaishomecoming","Youkai's Homecoming");
        var feast=Metadata("Ohy0TgO2","gensokyo-delight-youkais-feasts","Gensokyo Delight ~ Youkais' Feasts");
        foreach(var term in new[]{("妖怪们的飨宴","Ohy0TgO2"),("妖怪们的归家","uJT3ahxz")}) {
        var requestErrors=new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var requests=new System.Collections.Concurrent.ConcurrentBag<string>();
        var engine=new ResourceSearchEngine<ResourceProjectModel,ResourceSearchResultData<ResourceProjectModel>>(new(){
            CreateProject=j=>new ResourceProjectModel(j,Services()),WikiEntries=()=>WikiEntry.All.Value,SimplifyChinese=s=>s,
            Info=_=>{},Warning=_=>{},Warn=(error,_)=>requestErrors.Add(error),
            StartThread=(action,name)=>{var thread=new Thread(()=>action());thread.Name=name;thread.Start();return thread;},
            Request=url=>{requests.Add(url);return url.Contains("/projects?")?new JArray(home.DeepClone()):new JObject{
                ["total_hits"]=2,["hits"]=url.Contains("query=youkaishomecoming")?new JArray(home.DeepClone()):new JArray(home.DeepClone(),feast.DeepClone())};}
        });
        var storage=new ResourceSearchResultData<ResourceProjectModel>();
        var request=new ResourceSearchRequestData<ResourceProjectModel,ResourceSearchResultData<ResourceProjectModel>>(ResourceTypes.Mod,storage,1){Sources=ResourcePlatforms.Modrinth,SearchText=term.Item1};
        double progress=0;engine.Run(request,new(){IsCanceled=()=>false,Progress=()=>progress,SetProgress=v=>progress=v});
        Check(requestErrors.IsEmpty,"Search used unexpected requests or failed internally.");
        Check(storage.Results.Count>0&&storage.Results[0].Id==term.Item2,"Stale/missing platform slug changed Chinese search identity: "+term.Item1+" / "+string.Join(";",requests));
        }
    }
}
