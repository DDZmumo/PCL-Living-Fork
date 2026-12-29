// SPDX-License-Identifier: MPL-2.0
import Foundation

enum ResourceKind:String,Codable,CaseIterable,Identifiable,Sendable {
    case mod = "模组", pack = "资源包", shader = "光影包"
    var id:String { rawValue }
    var directory:String { switch self { case .mod:return "mods";case .pack:return "resourcepacks";case .shader:return "shaderpacks" } }
    var slug:String { switch self { case .mod:return "mod";case .pack:return "resourcepack";case .shader:return "shader" } }
    var icon:String { switch self { case .mod:return "puzzlepiece.extension";case .pack:return "shippingbox";case .shader:return "sun.max" } }
    var ext:String { self == .mod ? "jar" : "zip" }
    func loaders(_ instance:Instance) -> [String] {
        switch self { case .mod:return [instance.loader.slug]; case .pack:return ["minecraft"];case .shader:return ["iris","optifine"] }
    }
    func accepts(_ name:String) -> Bool {
        let n = name.lowercased()
        return n.hasSuffix("." + ext) || (self == .mod && (n.hasSuffix(".jar.disabled") || n.hasSuffix(".jar.old")))
    }
}

struct ModMeta:Sendable {
    var id = ""
    var name = ""
    var version = ""
    var loader: Loader?
    var requires = [String]()
    var provides = [String]()
    var breaks = [String]()
    var icon: Data?
    private static func toml(_ text:String,field:String) -> String {
        for line in text.split(separator:"\n") {
            let kv = line.split(separator:"=",maxSplits:1)
            if kv.count == 2 && String(kv[0]).trimmed == field {
                return String(kv[1]).trimmed.trimmingCharacters(in:CharacterSet(charactersIn:"\"'"))
            }
        }
        return ""
    }
    static func read(_ zip:ZipReader,depth:Int = 0) -> ModMeta {
        var out = ModMeta(), iconPath = ""
        if let data = try? zip.read("fabric.mod.json"), let metadata = try? parseObject(data) {
            out.loader = .fabric
            out.id = metadata.str("id")
            out.name = metadata.str("name")
            out.version = metadata.str("version")
            out.requires = Array(metadata.obj("depends").keys)
            out.provides = metadata.strings("provides")
            out.breaks = metadata.obj("breaks").compactMap { key,value in (value as? String) == "*" ? key : nil }
            iconPath = metadata.str("icon").word ?? metadata.obj("icon").values.compactMap{$0 as? String}.first ?? ""
            if depth == 0 {
                var remaining = 12*1024*1024
                for jar in metadata.list("jars").prefix(64) {
                    guard let info = zip.members[jar.str("file")], info.length <= remaining,
                          let nested = try? zip.read(jar.str("file"),limit:remaining) else { continue }
                    remaining -= info.length
                    guard let inner = try? ZipReader(data:nested) else { continue }
                    let bundled = read(inner,depth:1)
                    out.provides += [bundled.id] + bundled.provides
                }
            }
        } else if let data = try? zip.read("quilt.mod.json"),let loader = (try? parseObject(data))?.obj("quilt_loader") {
            out.loader = .quilt
            out.id = loader.str("id")
            out.version = loader.str("version")
            out.name = loader.obj("metadata").str("name")
            out.requires = loader.list("depends").filter { !$0.flag("optional") && $0["unless"] == nil }.map{$0.str("id")}
            iconPath = loader.obj("metadata").str("icon")
        } else {
            for (file,loader) in [("META-INF/neoforge.mods.toml",Loader.neo),("META-INF/mods.toml",Loader.forge)] {
                guard let bytes = try? zip.read(file),let text = String(data:bytes,encoding:.utf8) else { continue }
                out.id = toml(text,field:"modId")
                out.name = toml(text,field:"displayName")
                let ver = toml(text,field:"version")
                if !ver.hasPrefix("$") { out.version = ver }
                out.loader = loader;iconPath = toml(text,field:"logoFile")
                break
            }
        }
        if depth == 0 && iconPath.lowercased().hasSuffix(".png") {
            out.icon = try? zip.read(iconPath,limit:512*1024)
        }
        return out
    }
}

struct Resource: Identifiable,Sendable {
    let file:URL
    let kind:ResourceKind
    let relative:String
    let disabled:Bool
    let locked:Bool
    let metadata:ModMeta
    let size:Int64
    let changed:Date
    var notes:[String] = []
    var id:String { file.path }
    var title:String { metadata.name.word ?? original }
    var original:String { disabled ? file.deletingPathExtension().leaf : file.leaf }
    var searchable:String { title + " " + original + " " + metadata.id }
    var isDirectory:Bool { file.folder }
    var lockKey:String { (disabled ? (relative as NSString).deletingPathExtension : relative).replacingOccurrences(of:"/",with:"\\") }
    func validate(_ game:URL) throws {
        guard try game.confined(relative).standardizedFileURL == file.standardizedFileURL, file.exists, !file.isLink,
              file.modified == changed, file.bytes == size else { throw Issue("文件已改变，请刷新后重试。") }
    }
}

// PCL Living Fork v1.8.3 interoperability: a JSON string array of Windows-style
// game-relative paths. Retain keys for other folders and unknown future types.
struct LockStore {
    let url:URL
    var entries:[String]
    private let original:Data?
    static func normalized(_ key:String) -> String { key.replacingOccurrences(of:"/",with:"\\").lowercased() }
    init(_ game:URL) throws {
        url = try game.confined("PCL/ResourceUpdateLocks.json")
        if url.exists {
            guard url.bytes <= 8_388_608 else { throw Issue("更新锁文件过大，已停止修改。") }
            let raw = try Data(contentsOf:url)
            guard let keys = try? JSONDecoder().decode([String].self,from:raw) else { throw Issue("无法读取资源更新锁，已保护本地文件。请检查 PCL/ResourceUpdateLocks.json。") }
            original = raw
            entries = keys
        } else { entries = [];original = nil }
    }
    func contains(_ key:String) -> Bool {
        let k = Self.normalized(key)
        return entries.contains {Self.normalized($0) == k}
    }
    mutating func set(_ keys:[String],_ locked:Bool) throws {
        guard !keys.isEmpty else { return }
        let changed = Set(keys.map(Self.normalized))
        entries.removeAll { changed.contains(Self.normalized($0)) }
        if locked { entries += keys }
        try save()
    }
    mutating func move(_ key:String,to name:String) throws {
        guard contains(key) else { return }
        entries.removeAll {Self.normalized($0) == Self.normalized(key)}
        entries.append(name)
        try save()
    }
    private func save() throws {
        let now = url.exists ? try Data(contentsOf:url) : nil
        guard original == now, !url.isLink, !url.up.isLink else { throw Issue("更新锁文件已变化，请刷新后再试。") }
        let list = entries.sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }
        try url.writeJSON(list)
    }
}

enum Resources {
    static func scan(_ game:URL,kind:ResourceKind) throws -> [Resource] {
        let locks = try LockStore(game)
        let folder = try game.confined(kind.directory)
        let locked = Set(locks.entries.map(LockStore.normalized))
        var items = [Resource]()
        func add(_ url:URL,_ prefix:String) {
            guard !url.isLink,safeName(url.leaf), (!url.folder && kind.accepts(url.leaf)) || (kind != .mod && url.folder) else { return }
            let off = kind == .mod && ["disabled","old"].contains(url.pathExtension.lowercased())
            let relative = "\(prefix)/\(url.leaf)"
            let key = LockStore.normalized(off ? (relative as NSString).deletingPathExtension : relative)
            var meta = ModMeta()
            if !url.folder,let zip = try? ZipReader(url) {
                if kind == .mod { meta = ModMeta.read(zip) }
                else { meta.icon = try? zip.read("pack.png",limit:512*1024) }
            }
            items.append(Resource(file:url,kind:kind,relative:relative,disabled:off,locked:locked.contains(key),metadata:meta,size:url.bytes,changed:url.modified))
        }
        for url in folder.children() where !url.isLink {
            if kind == .mod && url.folder && url.leaf.hasPrefix("1.") && safeName(url.leaf) {
                for file in url.children() { add(file,kind.directory + "/" + url.leaf) }
            } else { add(url,kind.directory) }
        }
        return items.sorted { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
    }
    static func check(_ items:[Resource],loader:Loader) -> [Resource] {
        let active = items.filter { !$0.disabled }
        let known = Set(["minecraft","java","fabricloader","quilt_loader","forge","neoforge",""] + active.flatMap { [$0.metadata.id] + $0.metadata.provides })
        let groups = Dictionary(grouping:active,by:\.metadata.id)
        return items.map { original in
            var item = original
            guard original.kind == .mod, !original.disabled else { return item }
            if loader == .vanilla { item.notes.append("原版不会加载模组") }
            else if let mod = item.metadata.loader, mod != loader && !(loader == .quilt && mod == .fabric) { item.notes.append("声明为 \(mod.rawValue) 模组") }
            if let id = item.metadata.id.word,(groups[id]?.count ?? 0) > 1 { item.notes.append("重复 ID \(id)") }
            let missing = item.metadata.requires.filter{ !known.contains($0) }
            if !missing.isEmpty { item.notes.append("未找到前置 " + missing.sorted().joined(separator:"、")) }
            let conflict = item.metadata.breaks.filter(known.contains)
            if !conflict.isEmpty { item.notes.append("冲突 " + conflict.sorted().joined(separator:"、")) }
            return item
        }
    }
    static func lock(_ items:[Resource],game:URL,enabled:Bool) throws {
        for item in items { try item.validate(game) }
        var locks = try LockStore(game)
        try locks.set(items.map(\.lockKey),enabled)
    }
    static func toggle(_ item:Resource,game:URL) throws {
        guard item.kind == .mod else { throw Issue("仅支持切换模组状态。") }
        try item.validate(game)
        let destination = item.disabled ? item.file.deletingPathExtension() : item.file.appendingPathExtension("disabled")
        guard !destination.exists, !destination.isLink else { throw Issue("目标名称已存在。") }
        try fs.moveItem(at:item.file,to:destination)
    }
    static func rename(_ item:Resource,game:URL,name:String) throws {
        try item.validate(game)
        let name = name.trimmed
        guard item.kind != .mod,safeName(name), !name.hasPrefix("."),item.file.folder || item.kind.accepts(name) else { throw Issue("请输入有效的名称并保留原扩展名。") }
        if name == item.file.leaf { return }
        let destination = try game.confined(item.kind.directory + "/" + name)
        var locks = try LockStore(game)
        let key = item.kind.directory + "\\" + name
        guard !destination.exists,!locks.contains(key) else { throw Issue("目标名称已存在或已锁定。") }
        try fs.moveItem(at:item.file,to:destination)
        do { try locks.move(item.lockKey,to:key) }
        catch { try fs.moveItem(at:destination,to:item.file);throw error }
    }
    static func importFiles(_ files:[URL],game:URL,kind:ResourceKind) throws {
        let folder = try game.confined(kind.directory)
        let locks = try LockStore(game)
        var names = Set<String>()
        for file in files {
            guard safeName(file.leaf),!file.isLink,kind.accepts(file.leaf),!file.leaf.hasPrefix("."),!file.folder else { throw Issue("不支持文件 \(file.leaf)。") }
            let key = kind.directory + "/" + (file.pathExtension == kind.ext ? file.leaf : file.deletingPathExtension().leaf)
            guard names.insert(key.lowercased()).inserted,!locks.contains(key),!folder.plus(file.leaf).exists,!folder.plus(file.leaf).isLink else { throw Issue("\(file.leaf) 已存在或被锁定。") }
            _ = try ZipReader(file)
        }
        try folder.makeDir()
        var installed = [URL]()
        do {
            for file in files {
                let dest = try game.confined(kind.directory + "/" + file.leaf)
                try fs.copyItem(at:file,to:dest)
                installed.append(dest)
            }
        } catch {
            for dest in installed { try? fs.removeItem(at:dest) }
            throw error
        }
    }
}

