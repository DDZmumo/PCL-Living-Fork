// SPDX-License-Identifier: MPL-2.0
import Foundation

struct InstallPlan {
    let version: VersionInfo
    let root: URL
    let client: URL
    var libs: [RemoteFile] = []
    var sidecars: [RemoteFile] = []
    var index: RemoteFile
    var logConfig: RemoteFile?
    var gameJar: RemoteFile
    var classpath: [URL] { libs.map(\.local) + [client] }
    init(version:VersionInfo, root:URL, staging: URL? = nil) throws {
        if !version.unsupported.isEmpty { throw Issue(version.unsupported) }
        self.version = version
        self.root = root
        let jarName = version.jarName
        if let stage = staging { client = try stage.confined(jarName + ".jar") }
        else { client = try root.confined("versions/\(jarName)/\(jarName).jar") }
        guard !root.path.contains(":") else { throw Issue("游戏目录的名称里不能有冒号。") }
        gameJar = RemoteFile(version.json.obj("downloads").obj("client"),client).reusing("versions/\(version.base)/\(version.base).jar")
        let log = version.json.obj("logging").obj("client").obj("file")
        if !log.isEmpty {
            guard safeName(log.str("id")) else { throw Issue("日志文件名无效。") }
            let key = "assets/log_configs/\(log.str("id"))"
            logConfig = RemoteFile(log,try root.confined(key)).reusing(key)
        }
        let indexKey = "assets/indexes/\(version.assetID).json"
        index = RemoteFile(version.json.obj("assetIndex"),try root.confined(indexKey)).reusing(indexKey)
        let generated = version.json.list("pcllfSidecars")
        guard generated.count<=700 else {throw Issue("加载器附加文件过多。")}
        for item in generated {
            let path = item.str("path")
            let file = RemoteFile(item,try root.confined("libraries/"+path))
            guard file.fixed,file.address.isEmpty,file.size>0,path.hasSuffix(".jar") else {throw Issue("加载器附加文件无效。")}
            sidecars.append(file)
        }
        var paths = Set<String>()
        for library in version.libraries {
            let art = library.obj("downloads").obj("artifact")
            let raw = art.isEmpty ? library : art
            let path = try art.str("path").word ?? Self.artifactPath(library.str("name"))
            if !paths.insert(path).inserted { continue }
            let file = try root.confined("libraries/" + path)
            var address = art.str("url")
            if address.isEmpty && !sidecars.contains(where:{$0.local==file}) {
                var base = library.str("url").word ?? "https://libraries.minecraft.net/"
                if !base.hasSuffix("/") { base += "/" }
                address = base + path
            }
            let hash = raw.str("sha512").word ?? raw.str("sha256").word ?? raw.str("sha1")
            libs.append(RemoteFile(address,file,hash,raw.num("size")).reusing("libraries/"+path))
        }
        guard !libs.isEmpty else { throw Issue("版本没有可用的依赖库。") }
    }
    static func artifactPath(_ name:String) throws -> String {
        let fragments = name.components(separatedBy:"@")
        let parts = fragments[0].components(separatedBy:":")
        let ext = fragments.count == 2 ? fragments[1] : "jar"
        guard (3...4).contains(parts.count), parts.allSatisfy(identifier), identifier(ext), fragments.count <= 2 else {
            throw Issue("无法解析依赖名称 \(name)")
        }
        let classifier = parts.count == 4 ? "-" + parts[3] : ""
        let group = parts[0].replacingOccurrences(of:".",with:"/")
        return "\(group)/\(parts[1])/\(parts[2])/\(parts[1])-\(parts[2])\(classifier).\(ext)"
    }
    static func assets(root:URL,index:Object) throws -> [RemoteFile] {
        var result = [RemoteFile]()
        for entry in index.obj("objects").values {
            guard let info = entry as? Object else { throw Issue("资源索引包含损坏的记录。") }
            let hash = info.str("hash")
            guard hash.count == 40, hash.isHex else { throw Issue("资源缺少正确的校验值。") }
            let key = String(hash.prefix(2)) + "/" + hash
            result.append(RemoteFile("https://resources.download.minecraft.net/" + key, try root.confined("assets/objects/" + key), hash, info.num("size")).reusing("assets/objects/"+key))
        }
        guard !result.isEmpty else { throw Issue("资源索引为空，请尝试修复。") }
        return result
    }
    func checkSidecars(full:Bool) throws {
        for file in sidecars where !file.good(full) {
            throw Issue("加载器缺少或损坏的文件：\(file.local.leaf)。请在实例设置里点击「补全文件」。")
        }
    }
    func ensure(network: Bool,full: Bool,cache:Layout? = nil,report:@escaping Report) async throws {
        try checkSidecars(full:full)
        // Several official releases can share a mutable index id. For an external
        // read-only launch, use the locally installed revision and validate its entries.
        let installedIndex = !network && !full ? RemoteFile("", index.local) : index
        var main = [installedIndex] + (logConfig.map{[$0]} ?? []) + libs
        var progress = 0.0
        if network,let cache,VerifiedDownloads.accepts(gameJar) {
            if !gameJar.good(full) {
                try await VerifiedDownloads(cache).transfer([gameJar],title:"准备游戏客户端",network:true,report:Batch.scale(report,0,0.12))
                progress = 0.12
            }
        } else {main.insert(gameJar,at:0)}
        try await Batch.transfer(main,title: network ? "核对客户端与依赖" : "检查本地依赖", full:full,network:network,report:Batch.scale(report,progress,0.44))
        try Task.checkCancellation()
        report("读取资源索引",0.44)
        let objects = try Self.assets(root:root,index:index.local.json(48*1024*1024))
        try await Batch.transfer(objects,title:network ? "准备游戏资源" : "检查本地资源",full:full,network:network,report:Batch.scale(report,0.46,1))
    }
}

enum Installer {
    static let manifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"
    static func catalogue(_ layout:Layout, cachedOnly:Bool = false) async throws -> [Release] {
        let cache=try layout.cache.confined("manifest.json")
        if cachedOnly {
            guard let size=cache.residentSize,size>0,size<=16*1024*1024 else {throw Issue("本地版本列表不可用。")}
            return try await CoreBridge.releases(Data(contentsOf:cache))
        }
        // Wait briefly for the primary endpoint before starting the second
        // official one. Never take authoritative digests from a mirror.
        let alternate="https://launchermeta.mojang.com/mc/game/version_manifest_v2.json"
        return try await withThrowingTaskGroup(of:Data.self) { group in
            for address in [manifest,alternate] {
                group.addTask {
                    if address != manifest {try await Task.sleep(nanoseconds:900_000_000)}
                    let request=URLRequest(url:try HTTP.url(address),timeoutInterval:7)
                    return try await TransferReader.shared.read(request,limit:16*1024*1024)
                }
            }
            var last:Error=Issue("获取版本列表失败。")
            while let result=await group.nextResult() {
                do {
                    let data=try result.get()
                    let versions=try await CoreBridge.releases(data)
                    guard !versions.isEmpty else {throw Issue("版本列表为空。")}
                    try Task.checkCancellation()
                    group.cancelAll()
                    try layout.cache.makeDir()
                    try data.write(to:cache,options:.atomic)
                    return versions
                } catch {try Task.checkCancellation();last=error}
            }
            throw last
        }
    }
    static func fabricVersions(_ id:String) async throws -> [String] {
        guard identifier(id) else { throw Issue("版本名无效。") }
        let choices = try await HTTP.list("https://meta.fabricmc.net/v2/versions/loader/\(id)")
        return choices.map{$0.obj("loader")}.filter{$0.flag("stable")}.map{$0.str("version")}.filter(identifier)
    }
    static func buildProfile(_ release:Release,loader:Loader,fabric:String = "") async throws -> VersionInfo {
        guard release.compatible, identifier(release.id) else { throw Issue("请选择支持 M 系列的版本。") }
        let data=try await RemoteFile.download(HTTP.url(release.url),release.sha1,size:0,maximum:16*1024*1024)
        var meta = try parseObject(data)
        guard meta.str("id") == release.id, meta.str("mainClass") == "net.minecraft.client.main.Main" else {
            throw Issue("原版清单不匹配。")
        }
        var name = release.id
        if loader == .fabric {
            var target = fabric
            if target.isEmpty { target = try await fabricVersions(name).first ?? "" }
            guard identifier(target) else { throw Issue("该版本目前没有可用的 Fabric 稳定版。") }
            let child = try await HTTP.json("https://meta.fabricmc.net/v2/versions/loader/\(name)/\(target)/profile/json")
            guard child.str("inheritsFrom") == name, child.str("mainClass").hasPrefix("net.fabricmc.") else {
                throw Issue("Fabric 与游戏版本不匹配。")
            }
            name = name + "-Fabric-" + target
            meta = VersionInfo.merge(meta,child)
        } else if loader != .vanilla { throw Issue("下载页暂不提供该加载器。") }
        meta["id"] = name
        meta["jar"] = name
        meta["pcllfBase"] = release.id
        meta["type"] = release.type
        return VersionInfo.info(meta,name:name)
    }
    static func prepare(_ info:VersionInfo,forge selected:ForgeRelease?,stage:URL,layout:Layout,
                        preferences:Preferences,report:@escaping Report) async throws -> VersionInfo {
        let plan = try InstallPlan(version:info,root:layout.game,staging:stage)
        var vm:JVM?
        if selected != nil || preferences.autoJava && preferences.customJava.isEmpty {
            vm = try await JVM.select(info,layout:layout,prefs:preferences,report:Batch.scale(report,0,0.24))
        }
        try await plan.ensure(network:true,full:true,cache:layout,report:Batch.scale(report,0.24,selected == nil ? 1:0.68))
        if let selected = selected,let java = vm {
            report("校验 \(selected.loader.rawValue) 安装器",0.68)
            let profile = try ForgeProfile(selected,archive:await selected.installer(cache:layout.cache))
            return try await profile.apply(info,client:plan.client,java:java,layout:layout,network:true,repair:false,
                                           report:Batch.scale(report,0.69,1))
        }
        return info
    }
    static func install(_ release:Release, loader:Loader, fabric:String = "", forge:String = "", name custom:String = "", api:Bool = false, layout:Layout, preferences:Preferences,
                        report:@escaping Report) async throws -> String {
        try layout.prepare()
        report("获取版本清单",0.01)
        let selected = loader.forgelike ? try ForgeRelease(loader,release.id,forge):nil
        let base = try await buildProfile(release,loader:loader.forgelike ? .vanilla:loader,fabric:fabric)
        let title = custom.trimmed.word ?? (base.jarName+(selected == nil ? "":"-\(loader.rawValue)-\(forge)"))
        guard safeName(title),title.utf16.count <= 70,!title.hasPrefix("."),!title.contains("\n") else {throw Issue("版本名称无效。")}
        var json = base.json
        json["id"] = title
        json["jar"] = title
        var info = VersionInfo.info(json,name:title)
        if !info.unsupported.isEmpty { throw Issue(info.unsupported) }
        let name = info.jarName
        let destination = try layout.game.confined("versions/\(name)")
        guard !destination.exists else { throw Issue("\(name) 已存在。请在实例页选择它或执行文件修复。") }
        let temp = try layout.game.confined("versions/.install-"+UUID().uuidString)
        guard !temp.exists else {throw Issue("无法准备临时安装目录。")}
        try temp.makeDir()
        defer { if temp.exists && !temp.isLink && temp.inside(layout.game) {try? fs.removeItem(at:temp)} }
        info = try await prepare(info,forge:selected,stage:temp,layout:layout,preferences:preferences,report:Batch.scale(report,0.03,0.99))
        try Task.checkCancellation()
        if api && loader == .fabric {
            guard preferences.isolated(loader:loader,type:release.type) else {throw Issue("安装 Fabric API 需要开启版本隔离。")}
            let instance = Instance(root:layout.game,name:name,game:temp,base:release.id,loader:loader,loaderVersion:fabric,java:info.java,kind:release.type,origin:.owned)
            let file = try await Modrinth.resolve(Dependency(project:"P7dR8mSH",version:""),entry:instance,kind:.mod)
            report("下载 Fabric API",0.99)
            let job = RemoteFile(file.address,try temp.confined("mods/"+file.name),file.hash,file.size)
            try await job.load(true)
        }
        try Task.checkCancellation()
        try temp.confined(name + ".json").writeJSON(info.json)
        try temp.commit(to:destination)
        report("安装完成",1)
        return layout.game.path + "/" + name
    }
    static func repair(_ instance:Instance,layout:Layout,preferences:Preferences,report:@escaping Report) async throws {
        guard instance.origin != .prism else { throw Issue("请在 Prism 里修复此实例。") }
        let version = try VersionInfo.read(root:instance.root,name:instance.name)
        let plan = try InstallPlan(version:version,root:instance.root)
        var rebuilt = false
        if instance.origin == .owned,!plan.sidecars.isEmpty,version.loader.0.forgelike,
           (try? plan.checkSidecars(full:true)) == nil {
            // Re-fetch trusted Mojang and Maven inputs. Never execute processors
            // or read an installer URL supplied by an editable instance file.
            let selected = try ForgeRelease(version.loader.0,version.base,version.loader.1)
            report("核对原版清单",0.01)
            guard let official = try await catalogue(layout).first(where:{$0.id==selected.minecraft}) else {throw Issue("未找到原版清单。")}
            var raw = try await buildProfile(official,loader:.vanilla).json
            raw["id"] = instance.name
            raw["jar"] = instance.name
            let base = VersionInfo.info(raw,name:instance.name)
            let runtime = try await JVM.select(base,layout:layout,prefs:preferences,report:Batch.scale(report,0,0.15))
            let vanilla = try InstallPlan(version:base,root:instance.root)
            try await vanilla.ensure(network:true,full:true,cache:layout,report:Batch.scale(report,0.15,0.50))
            let profile = try ForgeProfile(selected,archive:await selected.installer(cache:layout.cache))
            let fixed = try await profile.apply(base,client:vanilla.client,java:runtime,layout:layout,network:true,repair:true,
                                                report:Batch.scale(report,0.50,0.90))
            try saveRepairedSidecars(fixed,into:instance,original:version)
            rebuilt = true
        }
        let current = rebuilt ? try InstallPlan(version:VersionInfo.read(root:instance.root,name:instance.name),root:instance.root):plan
        try await current.ensure(network:instance.origin == .owned,full:true,cache:layout,report:Batch.scale(report,rebuilt ? 0.90:0,1))
    }
    static func saveRepairedSidecars(_ fixed:VersionInfo,into instance:Instance,original:VersionInfo)throws {
        let url = try instance.root.confined("versions/\(instance.name)/\(instance.name).json")
        var json = try url.json()
        guard original.jarName==instance.name,original.base==fixed.base,original.loader==fixed.loader,
              json.str("pcllfLoader")==fixed.loader.0.slug,json.str("pcllfLoaderVersion")==fixed.loader.1,
              json.str("inheritsFrom").isEmpty else {throw Issue("实例配置发生变化，请重新检查。")}
        json["pcllfSidecars"] = fixed.json.list("pcllfSidecars")
        try url.writeJSON(json)
    }
}

