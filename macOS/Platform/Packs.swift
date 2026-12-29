// SPDX-License-Identifier: MPL-2.0
import Foundation

struct PackAsset:Sendable {
    let path:String
    let address:String
    let hash:String
    let bytes:Int
}
struct PackPreview:Identifiable,Sendable {
    let id:String
    let name:String
    let version:String
    let base:String
    let loader:Loader
    let loaderVersion:String
    let source:URL
    let downloads:[PackAsset]
    let overrides:[String:String]
    let optional:Int
    var instanceName:String {
        let title = String(name.map { (String($0).rangeOfCharacter(from:CharacterSet.alphanumerics.union(CharacterSet(charactersIn:"-_ "))) != nil && safeName(String($0))) ? $0 : "_" }.prefix(28)).trimmed
        return "\(base) · \(title.word ?? "Modrinth")-\(id.prefix(7))"
    }
    static func acceptable(_ path:String) -> Bool {
        let parts = path.components(separatedBy:"/")
        guard path.utf8.count < 1024,parts.count <= 24,parts.allSatisfy({safeName($0) && !$0.hasPrefix(".")}),let first = parts.first else { return false }
        let ext = (path as NSString).pathExtension.lowercased()
        if parts.count == 1 {return ["options.txt","icon.png"].contains(first)}
        if first == "mods" { return ["jar","disabled"].contains(ext) }
        if first == "PCL" { return path == "PCL/ResourceUpdateLocks.json" }
        guard ["resourcepacks","shaderpacks","config","defaultconfigs","kubejs","scripts","patchouli_books","global_packs","datapacks","resources","fancymenu","automodpack","configureddefaults"].contains(first) else { return false }
        return !["dylib","exe","command","sh","zsh","bat","ps1","app","pkg","scpt","so","dmg","dll","jar","webloc"].contains(ext)
    }
    static func inspect(_ file:URL) throws -> PackPreview {
        let zip = try ZipReader(file)
        let doc = try parseObject(zip.read("modrinth.index.json",limit:8_388_608))
        guard doc.num("formatVersion") == 1, doc.str("game") == "minecraft", let name = doc.str("name").word,
              let files = doc["files"] as? [Object],files.count<=3000 else { throw Issue("无法识别这个 Modrinth 整合包。") }
        let deps = doc.obj("dependencies")
        let keys = deps.keys.filter{$0 != "minecraft"}
        guard identifier(deps.str("minecraft")),keys.count<=1 else {throw Issue("游戏或加载器依赖不明确。")}
        let loader:Loader,loaderVersion:String
        if let key = keys.first {
            switch key {
            case "fabric-loader":loader = .fabric
            case "forge":loader = .forge
            case "neoforge":loader = .neo
            default:throw Issue("整合包需要暂不支持的加载器。")
            }
            loaderVersion=deps.str(key)
            guard identifier(loaderVersion) else {throw Issue("整合包加载器版本无效。")}
            if loader.forgelike {_ = try ForgeRelease(loader,deps.str("minecraft"),loaderVersion)}
        } else {loader = .vanilla;loaderVersion=""}
        var jobs = [PackAsset](), names = Set<String>(), skipped = 0
        var total = 0
        for row in files {
            let requirement = row.obj("env").str("client")
            if requirement == "unsupported" {continue}
            if requirement == "optional" {skipped += 1;continue}
            let key = row.str("path")
            let hash = row.obj("hashes").str("sha512")
            let size = row.num("fileSize")
            guard acceptable(key),names.insert(key.lowercased()).inserted,hash.count == 128,hash.isHex,
                  (1...536_870_912).contains(size), let address = row.strings("downloads").first(where:{
                      guard let url = URL(string:$0) else {return false}
                      return OriginPolicy.valid(url,hosts:["cdn.modrinth.com","cdn-raw.modrinth.com"])
                  }) else { throw Issue("包内条目不受支持或缺少 Modrinth 校验来源 · \(String(key.prefix(100)))") }
            total += size
            jobs.append(PackAsset(path:key,address:address,hash:hash,bytes:size))
        }
        guard total <= 6*1024*1024*1024 else { throw Issue("整合包下载量超过 6 GB。") }
        var overlays = [String:String](),expanded = 0
        for root in ["overrides/","client-overrides/"] {
            for (key,member) in zip.members where key.hasPrefix(root) {
                let dest = String(key.dropFirst(root.count))
                if dest == ".DS_Store" || dest.hasSuffix("/.DS_Store") {continue}
                expanded += member.length
                guard !member.symlink,member.length <= 134_217_728,expanded <= 1_073_741_824,
                      acceptable(dest),overlays.count < 8000 else {throw Issue("覆盖文件路径、类型或大小不受支持 · \(String(dest.prefix(120)))")}
                if let old = overlays[dest.lowercased()],old.hasPrefix(root) { throw Issue("整合包内出现同名文件。") }
                overlays[dest.lowercased()] = key
            }
        }
        let map = Dictionary(uniqueKeysWithValues:overlays.values.map { (String($0.drop(while:{$0 != "/"}).dropFirst()),$0) })
        return PackPreview(id:try Digest.calculate(zip.data,count:64),name:String(name.prefix(80)),version:String(doc.str("versionId").prefix(60)),
                           base:deps.str("minecraft"),loader:loader,loaderVersion:loaderVersion,source:file,downloads:jobs,
                           overrides:map,optional:skipped)
    }
    func install(_ layout:Layout,prefs:Preferences,report:@escaping Report) async throws -> String {
        guard prefs.isolation else { throw Issue("导入整合包前请开启版本隔离。") }
        try layout.prepare()
        let zip = try ZipReader(source)
        guard try Digest.calculate(zip.data,count:64) == id else { throw Issue("整合包已改变，请重新选择。") }
        let folder = try layout.game.confined("versions/" + instanceName)
        guard !folder.exists else {throw Issue("该整合包已经安装。")}
        let stage = try layout.game.confined("versions/.pack-" + UUID().uuidString)
        guard !stage.exists else {throw Issue("无法准备临时安装目录。")}
        try stage.makeDir()
        defer { if stage.exists && !stage.isLink && stage.inside(layout.game) {try? fs.removeItem(at:stage)} }
        let catalog = try await Installer.catalogue(layout)
        guard let release = catalog.first(where:{ $0.id == base && $0.compatible }) else { throw Issue("整合包所需的游戏版本不支持 Apple 芯片。") }
        let original = try await Installer.buildProfile(release,loader:loader.forgelike ? .vanilla:loader,fabric:loader == .fabric ? loaderVersion:"")
        var json = original.json
        json["id"] = instanceName;json["jar"] = instanceName
        json["pcllfPack"] = true
        let version = VersionInfo.info(json,name:instanceName)
        let selected = loader.forgelike ? try ForgeRelease(loader,base,loaderVersion):nil
        let prepared = try await Installer.prepare(version,forge:selected,stage:stage,layout:layout,
                                                   preferences:prefs,report:Batch.scale(report,0,0.64))
        let files = try downloads.map{ RemoteFile($0.address,try stage.confined($0.path),$0.hash,$0.bytes) }
        try await Batch.transfer(files,title:"安装整合包",full:true,network:true,report:Batch.scale(report,0.64,0.95))
        for (path,key) in overrides {
            try Task.checkCancellation()
            let file = try stage.confined(path)
            try file.up.makeDir()
            let data = try zip.read(key,limit:134_217_728)
            try data.write(to:file,options:.atomic)
        }
        try Task.checkCancellation()
        try stage.confined(instanceName+".json").writeJSON(prepared.json)
        try stage.commit(to:folder)
        return layout.game.path + "/" + instanceName
    }
}

enum PrismExport {
    static func write(_ item:Instance,layout:Layout,resources:Bool,report:@escaping Report) throws -> URL {
        guard item.origin != .prism, [.vanilla,.fabric,.forge,.neo].contains(item.loader),identifier(item.base),
              item.loader == .vanilla || identifier(item.loaderVersion) else { throw Issue("当前加载器不支持导出或没有可识别的版本。") }
        let dest = try layout.home.confined("exports")
        try dest.makeDir()
        let stage = try dest.confined(".export-" + UUID().uuidString)
        try stage.makeDir()
        defer {try? fs.removeItem(at:stage)}
        let game = try stage.confined(".minecraft")
        try game.makeDir()
        let nick = item.name.components(separatedBy:.newlines).joined(separator:" ")
        var components:[[String:Any]] = [["uid":"net.minecraft","version":item.base,"important":true]]
        if item.loader == .fabric {
            components.append(["uid":"net.fabricmc.intermediary","version":item.base,"dependencyOnly":true])
            components.append(["uid":"net.fabricmc.fabric-loader","version":item.loaderVersion])
        } else if item.loader.forgelike {
            let prefix = item.base+"-"
            let version = item.loaderVersion.hasPrefix(prefix) ? String(item.loaderVersion.dropFirst(prefix.count)):item.loaderVersion
            guard identifier(version) else {throw Issue("无法识别加载器版本。")}
            components.append(["uid":item.loader == .neo ? "net.neoforged":"net.minecraftforge","version":version])
        }
        try stage.plus("mmc-pack.json").writeJSON(["formatVersion":1,"components":components] as Object)
        try "InstanceType=OneSix\nname=\(nick)\niconKey=default\n".write(to:stage.plus("instance.cfg"),atomically:true,encoding:.utf8)
        var allowed = [String](), bytes:Int64 = 0
        if resources {
            for kind in ResourceKind.allCases {
                let rows = try Resources.scan(item.game,kind:kind)
                for file in rows where !file.disabled && !file.file.folder && file.file.up.leaf == kind.directory {
                    try Task.checkCancellation()
                    try file.validate(item.game)
                    let out = try game.confined(file.relative)
                    bytes += file.size
                    guard bytes < 500*1024*1024 else { throw Issue("所选资源超过 500 MB，请只导出版本信息。") }
                    try out.up.makeDir()
                    try fs.copyItem(at:file.file,to:out)
                    allowed.append(".minecraft/" + file.relative)
                }
            }
        }
        report("创建 Prism 实例包",0.6)
        let archive = stage.plus("instance.zip")
        let command = Process()
        command.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
        command.currentDirectoryURL = stage
        command.arguments = ["-0","-q","-X","-r",archive.path,"instance.cfg","mmc-pack.json",".minecraft"]
        command.environment = ["PATH":"/usr/bin:/bin","LANG":"en_US.UTF-8"]
        let exit = ChildExit()
        try Task.checkCancellation()
        try exit.start(command)
        let deadline = ProcessInfo.processInfo.systemUptime+300
        while !exit.wait(0.2) {
            if Task.isCancelled || ProcessInfo.processInfo.systemUptime>=deadline {
                exit.cancel()
                _ = exit.wait(2)
                try Task.checkCancellation()
                throw Issue("导出实例包超时。")
            }
        }
        try Task.checkCancellation()
        guard command.terminationStatus == 0,Set(try ZipReader(archive).members.keys) == Set(allowed + ["instance.cfg","mmc-pack.json"]) else {
            throw Issue("实例包内容与预期不符，无法导出。")
        }
        let result = try dest.confined("PCLLF-\(item.base)-\(timestamp()).zip")
        try fs.moveItem(at:archive,to:result)
        report("导出完成",1)
        return result
    }
}

