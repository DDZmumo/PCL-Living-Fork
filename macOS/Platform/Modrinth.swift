// SPDX-License-Identifier: MPL-2.0
import Foundation

struct ProjectHit: Codable, Identifiable, Hashable, Sendable {
    let id: String
    let title: String
    let author: String
    let summary: String
    let downloads: Int
    let kind: ResourceKind
    let icon: String
    var section = ""
    var versions:[String] = []
    var tags:[String] = []
    var platform = "Modrinth"
    var slug = ""
    var updated = ""
    var key:String {(platform == "CurseForge" ? "1:":"2:")+id}
    var group:String {section.word ?? (kind == .mod ? "ItemMod":kind == .pack ? "ItemResourcePack":"ItemShader")}
    var link:String {
        let type = group == "ItemPack" ? "modpack":group == "ItemDataPack" ? "datapack":kind.slug
        return platform == "CurseForge" ? "https://www.curseforge.com/projects/\(id)":"https://modrinth.com/\(type)/\(id)"
    }
}
struct Dependency: Sendable { let project:String;let version:String }
struct PackageFile: Identifiable, Sendable {
    let project:String
    let id:String
    let version:String
    let name:String
    let address:String
    let hash:String
    let size:Int
    let dependencies:[Dependency]
    init(_ result:Object,kind:ResourceKind,instance:Instance) throws {
        let list = result.list("files")
        let options = list.filter { $0.str("filename").lowercased().hasSuffix("." + kind.ext) }
        let supported = Set(kind.loaders(instance))
        guard identifier(result.str("id")),identifier(result.str("project_id")),
              result.strings("game_versions").contains(instance.base),
              !supported.isDisjoint(with:result.strings("loaders")),
              let selected = options.first(where:{$0.flag("primary")}) ?? options.first,
              safeName(selected.str("filename")), !selected.str("filename").hasPrefix("."),
              let source = URL(string:selected.str("url")),OriginPolicy.valid(source,hosts:["cdn.modrinth.com","cdn-raw.modrinth.com"]),
              selected.obj("hashes").str("sha512").count == 128,selected.obj("hashes").str("sha512").isHex,
              selected.num("size") > 0,selected.num("size") <= 536_870_912 else { throw Issue("未找到匹配该实例且带校验值的文件。") }
        project = result.str("project_id");id = result.str("id")
        version = result.str("version_number")
        name = selected.str("filename"); address = selected.str("url")
        hash = selected.obj("hashes").str("sha512").lowercased()
        size = selected.num("size")
        dependencies = result.list("dependencies").filter{ $0.str("dependency_type") == "required" }.map { Dependency(project:$0.str("project_id"),version:$0.str("version_id")) }
    }
}

struct ContentChange:Identifiable,Sendable {
    let package: PackageFile
    let previous: Resource?
    let oldHash: String
    var id:String { package.id }
}

struct ContentPlan:Identifiable,Sendable {
    let id = UUID()
    let target:Instance
    let kind:ResourceKind
    let changes:[ContentChange]
    let warnings:[String]
    var bytes:Int64 { changes.reduce(0){ $0 + Int64($1.package.size) } }
    func apply(layout:Layout,report:@escaping Report) async throws {
        guard !changes.isEmpty else { throw Issue("没有需要安装的文件。") }
        let folder = try target.game.confined(kind.directory)
        try folder.makeDir()
        let stage = try folder.confined(".pcllf-" + id.uuidString)
        try stage.makeDir()
        defer { try? fs.removeItem(at:stage) }
        let backup = try layout.backup.confined("resources/\(target.id.stableID)/\(timestamp())-" + id.uuidString)
        var jobs = [RemoteFile](), names = Set<String>()
        let locks = try LockStore(target.game)
        for change in changes {
            let p = change.package
            let dest = try folder.confined(p.name)
            guard names.insert(p.name.lowercased()).inserted, !locks.contains(kind.directory + "/" + p.name) else {
                throw Issue("\(p.name) 存在锁定或重名，已停止。")
            }
            if let old = change.previous {
                try old.validate(target.game)
                guard !old.disabled,!locks.contains(old.lockKey),old.file.up.standardizedFileURL.path == folder.standardizedFileURL.path else { throw Issue("资源已锁定、已禁用或不在主目录。") }
            }
            if dest.exists && dest.path != change.previous?.file.path { throw Issue("同名文件 \(p.name) 已存在，请在本地资源里检查。") }
            jobs.append(RemoteFile(p.address,try stage.confined(p.name),p.hash,p.size))
        }
        try await Batch.transfer(jobs,title:"下载与校验",full:true,network:true,report:Batch.scale(report,0,0.86))
        var installedIDs = Set<String>()
        if kind == .mod {
            let previous = Set(changes.compactMap{$0.previous?.id})
            let local = try Resources.scan(target.game,kind:.mod)
            for item in local where !previous.contains(item.id) {
                if let modID = item.metadata.id.word { installedIDs.insert(modID) }
            }
            for job in jobs {
                let zip = try ZipReader(job.local)
                let meta = ModMeta.read(zip)
                if let mid = meta.id.word, !installedIDs.insert(mid).inserted {
                    throw Issue("模组 \(mid) 已有副本，请在本地资源页检查更新或禁用的文件。")
                }
            }
        } else { for job in jobs { _ = try ZipReader(job.local) } }
        let latest = try LockStore(target.game)
        for change in changes {
            if let old = change.previous {
                try old.validate(target.game)
                guard !latest.contains(old.lockKey),try Digest.file(old.file,count:128) == change.oldHash else { throw Issue("本地资源有变化或被锁定，请重新检查。") }
            }
            if latest.contains(kind.directory + "/" + change.package.name) { throw Issue("目标已锁定，已停止更新。") }
        }
        try Task.checkCancellation()
        report("保存原文件并安装",0.9)
        var moved = [(from:URL,to:URL)](), installed = [URL]()
        do {
            for change in changes {
                if let old = change.previous {
                    try backup.makeDir()
                    let copy = try backup.confined(old.file.leaf)
                    try fs.moveItem(at:old.file,to:copy)
                    moved.append((old.file,copy))
                }
                let path = try folder.confined(change.package.name)
                try fs.moveItem(at:stage.plus(change.package.name),to:path)
                installed.append(path)
            }
        } catch {
            var failed = false
            for file in installed.reversed() {
                do { try fs.moveItem(at:file,to:stage.plus(file.leaf)) } catch { failed = true }
            }
            for item in moved.reversed() {
                do { try fs.moveItem(at:item.to,to:item.from) } catch { failed = true }
            }
            if failed { throw Issue("部分文件无法还原，请检查备份目录 \(backup.shortPath)。") }
            throw error
        }
        report("资源已安装",1)
    }
}

enum Modrinth {
    static let api = "https://api.modrinth.com/v2"
    static func search(_ query:String,kind:ResourceKind,entry:Instance,offset:Int = 0) async throws -> [ProjectHit] {
        if kind == .mod && entry.loader == .vanilla { throw Issue("原版不加载模组，请先选择 Fabric 等模组实例。") }
        var facets = [["project_type:"+kind.slug],["versions:"+entry.base]]
        if kind == .mod { facets.append(["categories:"+entry.loader.slug]) }
        let data = try await HTTP.json(api+"/search",params:["query":query.trimmed,"limit":"20","offset":String(offset),"facets":HTTP.literal(facets),"index":query.trimmed.isEmpty ? "downloads" : "relevance"])
        return data.list("hits").compactMap { hit -> ProjectHit? in
            guard identifier(hit.str("project_id")),hit.str("project_type") == kind.slug else { return nil }
            let icon = hit.str("icon_url")
            return ProjectHit(id:hit.str("project_id"),title:hit.str("title"),author:hit.str("author"),summary:hit.str("description"),
                              downloads:hit.num("downloads"),kind:kind,icon:icon)
        }
    }
    static func resolve(_ dep:Dependency,entry:Instance,kind:ResourceKind) async throws -> PackageFile {
        if identifier(dep.version) {
            let details = try await HTTP.json(api+"/version/"+dep.version)
            let file = try PackageFile(details,kind:kind,instance:entry)
            guard dep.project.isEmpty || file.project == dep.project else { throw Issue("前置项目不匹配。") }
            return file
        }
        guard identifier(dep.project) else { throw Issue("前置项目缺少版本标识。") }
        let list = try await HTTP.list(api+"/project/\(dep.project)/version",
                                       params:["loaders":HTTP.literal(kind.loaders(entry)),"game_versions":HTTP.literal([entry.base])])
        let stable = list.filter{ $0.str("version_type") == "release" }
        guard let chosen = (stable + list).compactMap({ try? PackageFile($0,kind:kind,instance:entry) }).first,
              chosen.project == dep.project else { throw Issue("没有适配 \(entry.base) 的可安装版本。") }
        return chosen
    }
    static func plan(_ hit:ProjectHit,entry:Instance,report:@escaping Report) async throws -> ContentPlan {
        var seen = [String:String](), files = [ContentChange](), warnings = [String]()
        var queue = [Dependency(project:hit.id,version:"")]
        let game = entry.game
        let locks = try LockStore(game)
        let localMods = hit.kind == .mod ? try Resources.scan(game,kind:.mod) : []
        while !queue.isEmpty {
            try Task.checkCancellation()
            guard files.count <= 40, queue.count < 128 else { throw Issue("依赖过多，请先到项目页检查。") }
            let dep = queue.removeFirst()
            if let current = seen[dep.project] {
                if !dep.version.isEmpty && current != dep.version { throw Issue("多个模组要求不同的前置版本，请分开检查。") }
                continue
            }
            report("匹配兼容版本与前置 · \(seen.count+1)",min(0.90,Double(seen.count+1)/Double(seen.count+queue.count+2)))
            let package = try await resolve(dep,entry:entry,kind:hit.kind)
            if seen[package.project] != nil { continue }
            seen[package.project] = package.id
            let relative = hit.kind.directory + "/" + package.name
            let dest = try game.confined(relative)
            if dest.exists, try Digest.file(dest,count:128) == package.hash {
                warnings.append("\(package.name) 已安装")
                continue
            }
            if locks.contains(relative) { throw Issue("目标文件 \(package.name) 已锁定。") }
            if dest.exists { throw Issue("已存在同名文件，请到资源页检查更新。") }
            if hit.kind == .mod && localMods.contains(where: { $0.disabled && $0.original.lowercased() == package.name.lowercased() }) {
                throw Issue("前置或模组 \(package.name) 已被禁用，请先到资源页确认。")
            }
            files.append(ContentChange(package:package,previous:nil,oldHash:""))
            if hit.kind == .mod { queue += package.dependencies }
            else if !package.dependencies.isEmpty { warnings.append("请到项目页面核对所需的附加资源。") }
        }
        guard !files.isEmpty else { throw Issue("当前已安装相同版本。") }
        return ContentPlan(target:entry,kind:hit.kind,changes:files,warnings:warnings)
    }
    static func updates(_ items:[Resource],entry:Instance,kind:ResourceKind,report:@escaping Report) async throws -> [String:ContentChange] {
        let candidates = items.filter { $0.kind == kind && !$0.locked && !$0.disabled && !$0.file.folder && $0.size <= 536_870_912 && $0.file.up.leaf == kind.directory }
        var hashes:[String:Resource] = [:], changes:[String:ContentChange] = [:]
        let locks = try LockStore(entry.game)
        for (i,item) in candidates.enumerated() {
            try Task.checkCancellation()
            if locks.contains(item.lockKey) { continue }
            try item.validate(entry.game)
            hashes[try Digest.file(item.file,count:128)] = item
            report("计算文件指纹 · \(i+1) / \(candidates.count)",Double(i+1)/Double(candidates.count)*0.6)
        }
        let keys = Array(hashes.keys)
        for start in stride(from:0,to:keys.count,by:100) {
            let batch = Array(keys[start..<min(start+100,keys.count)])
            let common:Object = ["hashes":batch,"algorithm":"sha512"]
            var payload = common
            payload["loaders"] = kind.loaders(entry);payload["game_versions"] = [entry.base]
            report("查询 Modrinth 兼容更新",0.65+0.3*Double(start)/Double(keys.count))
            let latest = try await HTTP.json(api+"/version_files/update",post:payload)
            let installed = try await HTTP.json(api+"/version_files",post:common)
            for (key,value) in latest {
                guard let item = hashes[key],let row = value as? Object,
                      let next = try? PackageFile(row,kind:kind,instance:entry), next.hash != key,
                      !row.list("files").contains(where:{$0.obj("hashes").str("sha512") == key}),
                      installed.obj(key).str("project_id") == next.project,
                      installed.obj(key).str("date_published") < row.str("date_published"),
                      !locks.contains(kind.directory + "/" + next.name) else { continue }
                changes[item.id] = ContentChange(package:next,previous:item,oldHash:key)
            }
        }
        report("检查完成",1)
        return changes
    }
}

