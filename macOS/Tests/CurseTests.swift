// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum CurseTests {
    static func run(_ directory:URL) async throws {
        func check(_ value:Bool,_ label:String)throws {
            guard value else {throw WorkbenchError("CurseForge 检查未通过 · "+label)}
        }
        let old = Project(id:"123",title:"Fixture",author:"Test",summary:"",kind:"mod",downloads:0)
        var curse = Project(id:"cf:123",title:"Fixture",author:"Test",summary:"",kind:"mod",downloads:0)
        curse.website = "https://www.curseforge.com/minecraft/mc-mods/demo"
        try check(!old.isCurseForge && old.webURL?.host == "modrinth.com","旧资源标识兼容")
        try check(curse.isCurseForge && curse.webURL?.host == "www.curseforge.com","项目官网")
        var prefs = Preferences()
        prefs.projects = [old,curse]
        let bytes = try JSONEncoder().encode(prefs)
        let saved = try JSONDecoder().decode(Preferences.self,from:bytes)
        try check(Set(saved.projects.map(\.id)).count==2,"平台收藏隔离")
        let fake = "mock-" + UUID().uuidString
        var request:Parameters = ["project":old.id]
        try CurseAccess.attach(to:&request,using:{throw WorkbenchError("意外读取凭据")})
        try check(request["curseForgeKey"] == nil,"未向其他平台注入密钥")
        for value in [["source":"curseforge"],["project":"cf:123"],["cursePack":true]] as [Parameters] {
            var cf = value
            var rejected=false
            do {try CurseAccess.attach(to:&cf,using:{nil})}
            catch {rejected=error.localizedDescription.contains("CurseForge")}
            try check(rejected,"未配置时明确拒绝")
            try CurseAccess.attach(to:&cf,using:{fake})
            try check(cf["curseForgeKey"] as? String == fake,"已注入当前操作")
        }
        request["useCurseForge"] = true
        try CurseAccess.attach(to:&request,using:{nil})
        try check(request["curseForgeKey"] == nil,"无密钥时仍可执行主线其他资源操作")
        try check(!String(decoding:bytes,as:UTF8.self).contains(fake),"不持久化密钥")
        let data = Data(#"{"id":"123","number":"1.0","channel":"release","games":["1.21.1"],"loaders":["fabric"],"date":"2025-01-01","size":256,"required":[],"file":"demo.jar","sha1":"1111111111111111111111111111111111111111"}"#.utf8)
        let version = try JSONDecoder().decode(ResourceRelease.self,from:data)
        try check(version.sha1?.count == 40 && version.sha512 == nil,"平台文件摘要")
        let value=try CurseAccess.localValue(Data((fake+"\n").utf8))
        try check(value==fake && (try? CurseAccess.localValue(Data((fake+"\nextra").utf8)))==nil &&
                  (try? CurseAccess.localValue(Data(repeating:65,count:515)))==nil,"只允许通过受限标准输入提供本机密钥")
        defer {CommunitySource.use(nil)}
        for source in CommunitySource.allCases {
            CommunitySource.use(source)
            var cf:Parameters=["project":"cf:123"]
            CommunitySource.attach(.resourceIndex,to:&cf)
            try check(CommunitySource.canUseMirror(cf)==(source != .direct),"仅使用官方源开关")
            if source != .direct {
                try CurseAccess.attach(to:&cf,using:{nil})
                try check(cf["curseForgeKey"] == nil,"无密钥时使用公开资源")
            }
            var unrelated=Parameters()
            CommunitySource.attach(.account,to:&unrelated)
            try check(unrelated.isEmpty,"不影响账号或其他接口")
        }
        let page=ReleasePage(versions:[version,version],next:50,kinds:nil)
        let entries=try page.append(to:[],at:0)
        let args=ReleasePage.request(curse,game:"1.21.1",cursor:50)
        try check(entries.count==1 && args["filePage"] as? Int==50 && args["version"] as? String=="1.21.1" &&
                  (try? page.append(to:entries,at:50))==nil,"CF 按目标游戏筛选、翻页去重及拒绝循环游标")
        func candidate(_ primary:Bool,unverified:Bool=false)->InstallReviewResult.File {
            .init(project:primary ? curse.id:"cf:321",name:"样例",revision:version.id,file:"mod.jar",
                  version:"1.0",channel:"release",digest:version.sha1!,size:256,primary:primary,installed:false,unverified:unverified)
        }
        func fast(_ dependency:InstallReviewResult.File,missing:Bool=false,conflict:Bool=false,
                  incomplete:Bool=false,project:String=curse.id)->Bool {
            let plan=InstallReviewResult(proof:"f",files:[candidate(true),dependency],
                conflicts:conflict ? ["不可用"]:[],primaryConflicts:[],skipped:[],
                missing:missing ? [.init(project:"cf:999",reason:"无可用版本")]:[],incomplete:incomplete)
            return plan.automatic(for:version,project:project)
        }
        try check(fast(candidate(false)) && !fast(candidate(false,unverified:true)) &&
                  !fast(candidate(false),missing:true) && !fast(candidate(false),conflict:true) &&
                  !fast(candidate(false),incomplete:true) && !fast(candidate(false),project:"cf:000"),
                  "自动前置仅接受来源、摘要及相容性完全核对的单个项目")
        print("PASS CurseForge source selection, favorites, missing credential errors and isolated key injection (mock)")
        print("PASS 18/21 source preferences, local build input, cursor paging, duplicate suppression and mandatory dependency guards")
    }
}
