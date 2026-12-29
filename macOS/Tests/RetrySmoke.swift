// SPDX-License-Identifier: MPL-2.0
// End-to-end installation from a closed set of the operator's own local files.
// First lose a required library, retry without any client download, then repair
// a corrupt same-size client. The original sample is only used for reading.
import Foundation

extension Smoke {
    static func retries(_ fixtures:URL,run:Bool,versions:[String]) async throws {
        guard !versions.isEmpty else {throw Issue("Specify at least one test version")}
        let available = JVM.detect(Layout(fixtures.plus("Network")))
        for name in versions {
            try await retry(name,fixtures:fixtures,available:available,run:run)
        }
        print("PASS",versions.count,"isolated install retries")
    }

    static func retry(_ name:String,fixtures:URL,available:[JVM],run:Bool) async throws {
        let parts = name.components(separatedBy:"-Fabric-")
        guard (1...2).contains(parts.count),parts.allSatisfy(identifier) else {throw Issue("Invalid fixture version")}
        let mc = parts[0], loader:Loader = parts.count==2 ? .fabric:.vanilla
        let fabric = parts.count==2 ? parts[1]:""
        guard let game = fixtures.children().filter({$0.leaf.hasPrefix("Run-\(mc)-") && !$0.isLink})
            .map({$0.plus("game")}).first(where:{$0.plus("versions/\(mc)/\(mc).jar").exists && $0.inside(fixtures)}) else {
            throw Issue("Missing base version "+mc)
        }
        let original = try VersionInfo.read(root:game,name:mc)
        let source = try InstallPlan(version:original,root:game)
        guard let java = available.first(where:{$0.major==original.java}),let blocked=source.libs.first else {throw Issue("Incomplete sample")}
        let meta = try game.confined("versions/\(mc)/\(mc).json")
        let release = Release(id:mc,type:"release",date:"2025-01-01",url:"https://piston-meta.mojang.com/test/\(mc).json",sha1:try Digest.file(meta))
        let home = fs.temporaryDirectory.plus("PCLLF 断网测试 "+UUID().uuidString)
        let layout = Layout(home)
        try layout.prepare()
        defer {try? fs.removeItem(at:home)}
        var prefs = Preferences()
        prefs.usePrism=false;prefs.showInstalled=false;prefs.autoRepair=false;prefs.autoJava=false
        prefs.customJava=java.id;prefs.width=854;prefs.height=480;prefs.isolation=true
        var files = [release.url:meta,source.gameJar.address:source.client,source.index.address:source.index.local]
        if let log=source.logConfig {files[log.address]=log.local}
        for lib in source.libs {files[lib.address]=lib.local}
        for asset in try InstallPlan.assets(root:game,index:source.index.local.json(48*1024*1024)) {
            files[asset.address]=asset.local
        }
        if loader == .fabric {
            let store = try fixtures.confined("Fabric")
            let profile = try store.confined(mc+"-"+fabric+".json")
            files["https://meta.fabricmc.net/v2/versions/loader/\(mc)/\(fabric)/profile/json"]=profile
            for item in try profile.json().list("libraries") {
                let path = try InstallPlan.artifactPath(item.str("name"))
                let url = item.str("url") + (item.str("url").hasSuffix("/") ? "":"/") + path
                files[url] = try store.confined("libraries/"+path)
                files[url+".sha1"] = try store.confined("libraries/"+path+".sha1")
            }
        }
        print("Testing retry",name,java.label,files.count,"local responses")
        func install(_ responses:[String:URL]) async throws -> String {
            try await HTTP.$fixtures.withValue(responses) {
                try await Installer.install(release,loader:loader,fabric:fabric,layout:layout,preferences:prefs,report:{_,_ in})
            }
        }
        files[blocked.address]=nil
        var interrupted=false
        do {_ = try await install(files)}
        catch let e as Issue {
            guard e.reason.contains("No local fixture"),e.reason.contains(blocked.local.leaf) else {throw e}
            interrupted=true
        }
        guard interrupted,layout.game.plus("versions").children(hidden:true).isEmpty,
              try VerifiedDownloads(layout).cached(source.gameJar).good(true) else {throw Issue("Partial installation leaked through")}
        files[blocked.address]=blocked.local
        files[source.gameJar.address]=nil
        let id = try await install(files)
        prefs.installedInstances.insert(id)
        prefs.instanceIsolation[id] = true
        let entries = Library.scan(layout,prefs:prefs,allowSystem:false)
        guard entries.count==1,let row=entries.first,row.id==id,row.name==name,row.game.inside(home) else {throw Issue("Invalid publication")}
        let metadata = try await CoreBridge.identify([row])
        let entry = row.enriched(metadata[id])
        guard entry.origin == .owned,entry.usable,entry.base==mc,entry.loader==loader else {throw Issue("Wrong instance identity")}
        let plan = try InstallPlan(version:VersionInfo.read(root:layout.game,name:name),root:layout.game)
        try await plan.ensure(network:false,full:true,report:{_,_ in})
        guard plan.client.inside(home),!plan.client.isLink,plan.gameJar.good(true) else {throw Issue("Invalid private client")}
        let stream = try FileHandle(forWritingTo:plan.client)
        try stream.write(contentsOf:Data([0,0,0,0]))
        try stream.close()
        guard !plan.gameJar.good(true),plan.gameJar.good(false) else {throw Issue("Expected digest mismatch")}
        try await HTTP.$fixtures.withValue([:]) {
            try await Installer.repair(entry,layout:layout,preferences:prefs,report:{_,_ in})
        }
        guard plan.gameJar.good(true),source.gameJar.good(true) else {throw Issue("Full repair failed")}
        print("PASS missing library, retry without client transfer, cache repair",name)
        try entry.game.makeDir()
        try "soundCategory_master:0.0\nsoundCategory_music:0.0\nlang:zh_cn\n".write(to:entry.game.plus("options.txt"),atomically:true,encoding:.utf8)
        let spec = try await Launch.prepare(entry,layout:layout,prefs:prefs,session:.trial,report:{_,_ in})
        guard spec.args.contains("--demo"),spec.args.contains("--disableChat"),spec.args.contains("--disableMultiplayer"),
              !spec.args.contains("--server"),!spec.args.contains("--quickPlaySingleplayer"),spec.game.inside(home) else {throw Issue("Invalid trial scope")}
        if run {try await exercise(spec,home:home)}
        else {try fs.removeItem(at:spec.scratch)}
    }
}
