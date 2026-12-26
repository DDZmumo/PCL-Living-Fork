// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Newtonsoft.Json.Linq;
using PCLCS;

internal static class ResourceDescriptionTranslationTests {
    internal static IEnumerable<(string Name,Action Run)> Cases() {
        yield return ("description translation validates MCIM identifiers per platform before caching", PlatformIdentifiers);
        yield return ("description translation caches by provider project and exact source text", IdentityCache);
        yield return ("description translation survives corrupt cache and rejects cross-project responses and canceled requests", FailureBoundaries);
    }
    private static void Check(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    private static void PlatformIdentifiers() {
        string root = Path.Combine(Path.GetTempPath(), "pcllf-description-" + Guid.NewGuid().ToString("N"));
        try {
            JObject response = new();
            var provider = new ResourceDescriptionTranslation((_, _) => response) { CacheDirectory = root };
            void Reject(ResourcePlatforms platform, JObject invalid) {
                response = invalid;
                response["translated"] = "错误译文";
                try { provider.Get(platform, "238222", "summary"); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException($"Accepted an invalid {platform} translation identity: {invalid}");
            }

            Reject(ResourcePlatforms.CurseForge, new JObject { ["project_id"] = "238222" });
            Reject(ResourcePlatforms.CurseForge, new JObject { ["modid"] = 248787, ["project_id"] = "238222" });
            Reject(ResourcePlatforms.CurseForge, new JObject { ["modid"] = 238222.0 });
            Reject(ResourcePlatforms.Modrinth, new JObject { ["modid"] = 238222 });
            Reject(ResourcePlatforms.Modrinth, new JObject { ["project_id"] = "other", ["modid"] = 238222 });
            Check(!Directory.Exists(root) || !Directory.EnumerateFiles(root).Any(), "Rejected translations reached the disk cache.");

            response = new JObject { ["modid"] = "238222", ["translated"] = "正确译文" };
            Check(provider.Get(ResourcePlatforms.CurseForge, "238222", "summary")?.Translated == "正确译文",
                "A string modid was rejected or an invalid response was cached.");
        } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static void IdentityCache() {
        string root=Path.Combine(Path.GetTempPath(),"pcllf-description-"+Guid.NewGuid().ToString("N"));
        try {
            int requests=0;
            var provider=new ResourceDescriptionTranslation((url,token)=>{
                requests++;
                if (url.EndsWith("/curseforge/123", StringComparison.Ordinal))
                    return new JObject { ["modid"] = 123, ["original"] = "English summary", ["translated"] = "CF 简介" };
                Check(url.EndsWith("/modrinth/123", StringComparison.Ordinal), "Unexpected description endpoint.");
                return new JObject{["project_id"]="123",["original"]="English summary",["translated"]="中文简介"};
            }){CacheDirectory=root};
            var first=provider.Get(ResourcePlatforms.Modrinth,"123","English summary");
            Check(first is {IsCurrent:true,Translated:"中文简介"}&&requests==1,"Public translation was not returned with its matching source.");
            provider.Get(ResourcePlatforms.Modrinth,"123","English summary");Check(requests==1,"Repeated clicks refetched the same translation.");
            var curseForge = provider.Get(ResourcePlatforms.CurseForge,"123","English summary");
            Check(curseForge is {IsCurrent:true,Translated:"CF 简介"} && requests==2,"CurseForge translation failed or shared the Modrinth cache.");
            var changed=provider.Get(ResourcePlatforms.Modrinth,"123","Updated summary");
            Check(requests==3&&changed is {IsCurrent:false,Original:"English summary"},"An old translation silently replaced the updated original.");
            var disk=new ResourceDescriptionTranslation((_,_)=>throw new IOException("offline")){CacheDirectory=root};
            Check(disk.Get(ResourcePlatforms.Modrinth,"123","English summary")?.Translated=="中文简介","A second session could not reuse the valid disk cache offline.");
            Check(disk.Get(ResourcePlatforms.CurseForge,"123","English summary")?.Translated=="CF 简介","CurseForge disk cache was lost or mixed with Modrinth.");
        } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    private static void FailureBoundaries() {
        string root=Path.Combine(Path.GetTempPath(),"pcllf-description-"+Guid.NewGuid().ToString("N"));
        try {
            int calls=0;
            var provider=new ResourceDescriptionTranslation((_,_)=>{calls++;return new JObject{["project_id"]="abc",["original"]="text",["translated"]="译文"};}){CacheDirectory=root};
            provider.Get(ResourcePlatforms.Modrinth,"abc","text");
            foreach(string file in Directory.GetFiles(root))File.WriteAllText(file,"{bad json");
            var fresh=new ResourceDescriptionTranslation((_,_)=>{calls++;return new JObject{["project_id"]="different",["translated"]="wrong"};}){CacheDirectory=root};
            bool rejected=false;try{fresh.Get(ResourcePlatforms.Modrinth,"abc","text");}catch(InvalidDataException){rejected=true;}
            Check(rejected&&calls==2,"A damaged cache hid the network failure or a different project's translation was accepted.");
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            bool stopped=false;try{fresh.Get(ResourcePlatforms.Modrinth,"abc","text",cancel.Token);}catch(OperationCanceledException){stopped=true;}
            Check(stopped&&calls==2,"A canceled description request still reached the provider.");
        } finally {if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
