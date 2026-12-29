// SPDX-License-Identifier: MPL-2.0
// Installer integration test. All game files belong to the local test operator.
// The disposable game tree never points at an existing user's instance.
import Foundation

extension Smoke {
    static func forgeTests(_ fixtures:URL,run:Bool,versions:[String]) async throws {
        guard let path = ProcessInfo.processInfo.environment["PCLLF_FORGE_FIXTURES"] else {throw Issue("Missing loader fixture root")}
        let store = URL(fileURLWithPath:path,isDirectory:true)
        let available = JVM.detect(Layout(fixtures.plus("Network")))
        for version in versions {
            do {
                try await forgeTest(fixtures,store,version,available,run)
            } catch { print("Failed version",version);throw error }
        }
        guard !versions.isEmpty else {throw Issue("Specify at least one loader fixture")}
        print("PASS",versions.count,"isolated loader installations")
    }
    static func forgeTest(_ fixtures:URL,_ store:URL,_ version:String,_ available:[JVM],_ run:Bool) async throws {
        guard identifier(version) else {throw Issue("Invalid build ID")}
        let jar = try store.confined(version+".jar")
        let sha = try String(contentsOf:store.confined(version+".jar.sha1"),encoding:.utf8).trimmed
        guard sha.count==40,try Digest.file(jar)==sha else {throw Issue("Installer digest mismatch")}
        let spec = try parseObject(ZipReader(jar).read("install_profile.json"))
        let mc = spec.str("minecraft")
        let oldNeo = spec.list("libraries").contains{$0.str("name").hasPrefix("net.neoforged:forge:")}
        let kind:Loader = oldNeo || !version.hasPrefix(mc+"-") ? .neo:.forge
        let catalogName = oldNeo ? "neo-forge.xml":(kind == .neo ? "neo.xml":"forge.xml")
        let choices = try await ForgeRelease.versions(kind,mc,metadata:Data(contentsOf:store.confined(catalogName)))
        guard let row = choices.first(where:{$0.id==version}) else {throw Issue("No matching LF catalog result")}
        let selected = try ForgeRelease(kind,mc,row.version)
        let profile = try ForgeProfile(selected,archive:jar)
        guard selected.fileVersion==version,let game = fixtures.children().filter({$0.leaf.hasPrefix("Run-\(mc)-") && !$0.isLink})
            .map({$0.plus("game")}).first(where:{$0.plus("versions/\(mc)/\(mc).jar").exists}) else {
            throw Issue("Missing local base version")
        }
        let home = fs.temporaryDirectory.plus("PCLLF 本地安装 "+UUID().uuidString)
        let layout = Layout(home)
        try layout.prepare()
        defer {try? fs.removeItem(at:home)}
        let original = try VersionInfo.read(root:game,name:mc)
        let origin = try InstallPlan(version:original,root:game)
        guard let java = available.first(where:{$0.major==original.java}) else {throw Issue("Missing Java \(original.java)")}
        let metaFile = try game.confined("versions/\(mc)/\(mc).json")
        // The prepared client may use an older revision of the mutable asset
        // index. Reflect that local revision in a private replay catalog.
        var manifest = try fixtures.confined("manifest.json").json()
        var versions = manifest.list("versions")
        guard let index = versions.firstIndex(where:{$0.str("id")==mc}) else {throw Issue("No matching test manifest entry")}
        let url = versions[index].str("url")
        versions[index]["sha1"] = try Digest.file(metaFile)
        manifest["versions"] = versions
        let list = try home.confined("manifest.json")
        try list.writeJSON(manifest)
        var files:[String:URL] = [Installer.manifest:list,url:metaFile,selected.address:jar,
                                  selected.address+".sha1":try store.confined(version+".jar.sha1"),
                                  origin.gameJar.address:origin.gameJar.local]
        let metadataFile = try store.confined(catalogName)
        files[ForgeRelease.repository(kind,mc)+"/maven-metadata.xml"]=metadataFile
        for item in origin.libs {files[item.address]=item.local}
        try fs.copyItem(at:game.confined("assets"),to:layout.game.confined("assets"))
        for art in profile.libraries.values where !art.str("url").isEmpty {
            let path = art.str("path")
            if profile.zip.members["maven/"+path] == nil {
                files[art.str("url")] = try store.confined("cache/"+art.str("sha1"))
            }
        }
        let maps = original.json.obj("downloads").obj("client_mappings")
        if let hash = maps.str("sha1").word {files[maps.str("url")]=try store.confined("cache/"+hash)}
        if let log = origin.logConfig {files[log.address]=log.local}
        var prefs = Preferences()
        prefs.usePrism=false;prefs.showInstalled=false;prefs.autoRepair=false;prefs.autoJava=false
        prefs.customJava=java.id;prefs.width=854;prefs.height=480
        prefs.isolation=true
        print("Installing",version,choices.count,"matching versions with Java",java.major)
        let packMode = CommandLine.arguments.contains("--pack")
        let title:String = try await HTTP.$fixtures.withValue(files) {
            let catalog = try await Installer.catalogue(layout)
            guard let item = catalog.first(where:{$0.id==mc}) else {throw Issue("Missing base release")}
            let rows = try await ForgeRelease.versions(kind,mc)
            guard rows==choices else {throw Issue("Version list mismatch")}
            if packMode {
                let pack = try makePack(home,selected)
                let key = try await pack.install(layout,prefs:prefs,report:{_,_ in})
                let folder = try layout.game.confined("versions/"+pack.instanceName)
                let config = try folder.confined("config/fixture.txt")
                guard key==layout.game.path+"/"+pack.instanceName,
                      try String(contentsOf:config,encoding:.utf8)=="client config" else {throw Issue("Import did not publish the client overrides")}
                print("Verified .mrpack import",kind.rawValue)
                return pack.instanceName
            }
            let key = try await Installer.install(item,loader:kind,forge:row.version,layout:layout,preferences:prefs,report:{_,_ in})
            let title = mc+"-"+kind.rawValue+"-"+row.version
            guard key==layout.game.path+"/"+title else {throw Issue("Install did not publish the expected instance")}
            return title
        }
        prefs.installedInstances.insert(layout.game.path+"/"+title)
        prefs.instanceIsolation[layout.game.path+"/"+title] = true
        guard let scanned = Library.scan(layout,prefs:prefs,allowSystem:false).first(where:{$0.name==title}) else {throw Issue("Missing installed instance")}
        let meta = try await CoreBridge.identify([scanned])
        let entry = scanned.enriched(meta[scanned.id])
        guard entry.usable,entry.origin == .owned,entry.loader==kind,entry.loaderVersion==row.version,entry.game.inside(home),entry.base==mc else {
            throw Issue("Unexpected instance identity \(entry.formattedLoader) \(entry.base) \(entry.problem)")
        }
        let installed = try InstallPlan(version:VersionInfo.read(root:layout.game,name:title),root:layout.game)
        try await installed.ensure(network:false,full:true,report:{_,_ in})
        print("Verified",version,"sidecars",installed.sidecars.count,"classpath",installed.classpath.count)
        guard let patch = installed.sidecars.first(where:{$0.local.leaf.contains("patched") || $0.local.leaf.hasSuffix("-client.jar")}),
              patch.local.inside(home) else {throw Issue("No client patch")}
        if CommandLine.arguments.contains("--repair") {
            guard installed.client.inside(home),installed.gameJar.good(true) else {throw Issue("Missing private test client")}
            try fs.moveItem(at:installed.client,to:home.plus("missing-client.jar"))
            try fs.moveItem(at:patch.local,to:home.plus("missing.jar"))
            guard (try? installed.checkSidecars(full:true))==nil else {throw Issue("Missing patch not detected")}
            // Only re-check trusted metadata during repair. The original
            // client inputs must be reusable after the old stage is gone.
            let retained = files.filter { [Installer.manifest,url,selected.address+".sha1"].contains($0.key) }
            try await HTTP.$fixtures.withValue(retained) {
                try await Installer.repair(entry,layout:layout,preferences:prefs,report:{_,_ in})
            }
            let updated = try InstallPlan(version:VersionInfo.read(root:layout.game,name:title),root:layout.game)
            try await updated.ensure(network:false,full:true,report:{_,_ in})
            guard updated.gameJar.good(true) else {throw Issue("Client cache did not recover the original client")}
            print("Recovered client and repaired missing patch",patch.local.leaf)
        }
        guard layout.cache.children(hidden:true).allSatisfy({!$0.leaf.hasPrefix("process-")}) else {throw Issue("Processor scratch remains")}
        try "soundCategory_master:0.0\nsoundCategory_music:0.0\nlang:zh_cn\n".write(to:entry.game.plus("options.txt"),atomically:true,encoding:.utf8)
        let spec2 = try await Launch.prepare(entry,layout:layout,prefs:prefs,session:.trial,report:{_,_ in})
        guard spec2.args.contains("--demo"),spec2.args.contains("-XstartOnFirstThread"),spec2.game.inside(home),
              JVM.supportsArm(spec2.binary),!spec2.args.contains("--server"),!spec2.args.contains("--quickPlaySingleplayer") else {throw Issue("Invalid launch plan")}
        if run {try await exercise(spec2,home:home)}
        else {try fs.removeItem(at:spec2.scratch)}
    }
    static func makePack(_ home:URL,_ selected:ForgeRelease)throws -> PackPreview {
        let source = try home.confined("synthetic")
        try source.makeDir()
        let file = try home.confined("test.mrpack")
        let manifest:Object = ["game":"minecraft","formatVersion":1,"name":"测试 [pack]","versionId":"1.0",
                               "dependencies":["minecraft":selected.minecraft,selected.loader.slug:selected.version],"files":[] as [Object]]
        try source.plus("modrinth.index.json").writeJSON(manifest)
        let override = try source.confined("client-overrides/config/fixture.txt")
        try override.up.makeDir()
        try Data("client config".utf8).write(to:override)
        let zip = Process()
        zip.executableURL=URL(fileURLWithPath:"/usr/bin/zip")
        zip.arguments=["-q","-r",file.path,"modrinth.index.json","client-overrides"]
        zip.currentDirectoryURL=source
        try zip.run()
        zip.waitUntilExit()
        guard zip.terminationStatus==0 else {throw Issue("Could not make pack fixture")}
        return try PackPreview.inspect(file)
    }
}
