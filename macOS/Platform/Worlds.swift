// SPDX-License-Identifier: MPL-2.0
import Foundation

// Only selected scalar fields are retained. World files are never rewritten.
struct LevelSummary {
    var title = ""
    var gameVersion = ""
    var mode = ""
    var seed:String?
    var lastPlayed:Date?
    var hardcore = false
    var spawnX:Int?
    var spawnZ:Int?
}
struct NBTReader {
    let data:Data
    var offset = 0
    var remaining = 600_000
    var result = LevelSummary()
    var terrain = false
    var surface = [UInt64]()
    var floor = [UInt64]()
    var baseY:Int?
    var legacyLevel = false
    mutating func slice(_ length:Int) throws -> Data.SubSequence {
        guard length >= 0, length <= data.count - offset else { throw Issue("存档元数据不完整。") }
        defer { offset += length }
        return data[offset..<(offset+length)]
    }
    mutating func uint(_ size:Int) throws -> UInt64 { try slice(size).reduce(0) { ($0 << 8) | UInt64($1) } }
    mutating func string() throws -> String {
        let length = Int(try uint(2))
        return String(decoding:try slice(length),as:UTF8.self)
    }
    mutating func scan() throws -> LevelSummary {
        guard try uint(1) == 10 else { throw Issue("不是有效的世界文件。") }
        _ = try string()
        try tag(10,path:"",depth:0)
        return result
    }
    mutating func tag(_ type:Int,path:String,depth:Int) throws {
        guard depth < 64 && remaining > 0 else { throw Issue("存档层级过深。") }
        remaining -= 1
        switch type {
        case 1:
            let byte = try uint(1)
            if path == "/Data/hardcore" { result.hardcore = byte != 0 }
        case 2: _ = try slice(2)
        case 3:
            let v = Int(try uint(4))
            if path == "/Data/GameType", (0...3).contains(v) { result.mode = ["生存","创造","冒险","旁观"][v] }
            if path == "/Data/SpawnX" { result.spawnX = Int(Int32(truncatingIfNeeded:v)) }
            if path == "/Data/SpawnZ" { result.spawnZ = Int(Int32(truncatingIfNeeded:v)) }
            if terrain && (path == "/yPos" || path == "/y_pos") {
                let section = Int(Int32(truncatingIfNeeded:v))
                guard (-128...127).contains(section) else { throw Issue("区块高度无效。") }
                baseY = section * 16
            }
        case 4:
            let value = Int64(bitPattern:try uint(8))
            if path == "/Data/LastPlayed",value > 0,value < 32_503_680_000_000 { result.lastPlayed = Date(timeIntervalSince1970:Double(value)/1000) }
            if ["/Data/WorldGenSettings/seed","/Data/RandomSeed","/data/seed","/Data/seed","/seed"].contains(path) { result.seed = String(value) }
        case 5: _ = try slice(4)
        case 6: _ = try slice(8)
        case 7,11,12:
            let n = Int(try uint(4))
            if type == 11, n == 3, path == "/Data/spawn/pos" {
                result.spawnX = Int(Int32(truncatingIfNeeded:try uint(4)))
                _ = try slice(4)
                result.spawnZ = Int(Int32(truncatingIfNeeded:try uint(4)))
                return
            }
            if terrain, type == 12, n == 37, path.hasPrefix("/Heightmaps/") || path.hasPrefix("/Level/Heightmaps/") || path.hasPrefix("/heightmaps/") {
                let name = path.split(separator:"/").last?.uppercased() ?? ""
                switch name {
                case "WORLD_SURFACE", "WORLD_SURFACE_WG", "MOTION_BLOCKING":
                    if surface.isEmpty || name == "WORLD_SURFACE" {
                        surface = try (0..<n).map { _ in try uint(8) }
                        return
                    }
                case "OCEAN_FLOOR", "OCEAN_FLOOR_WG":
                    if floor.isEmpty || name == "OCEAN_FLOOR" {
                        floor = try (0..<n).map { _ in try uint(8) }
                        return
                    }
                default: break
                }
            }
            _ = try slice(n * (type == 7 ? 1 : type == 11 ? 4 : 8))
        case 8:
            if path == "#" { let n = Int(try uint(2)); _ = try slice(n);return }
            let text = try string()
            if path == "/Data/LevelName" { result.title = String(text.prefix(160)) }
            if path == "/Data/Version/Name" { result.gameVersion = String(text.prefix(40)) }
        case 9:
            let kind = Int(try uint(1)),count = Int(try uint(4))
            guard count <= remaining else { throw Issue("存档列表过大。") }
            if (1...6).contains(kind) { _ = try slice(count * [0,1,2,4,8,4,8][kind]);return }
            for _ in 0..<count { try tag(kind,path:"#",depth:depth+1) }
        case 10:
            if terrain && path == "/Level" { legacyLevel = true }
            while true {
                let subtype = Int(try uint(1))
                if subtype == 0 { return }
                if path == "#" || (terrain && !["","/Level","/Level/Heightmaps","/Heightmaps","/heightmaps"].contains(path)) {
                    let n = Int(try uint(2)); _ = try slice(n)
                    try tag(subtype,path:"#",depth:depth+1)
                    continue
                }
                let key = try string()
                let child = path == "#" || path.count > 128 || key.count > 64 ? "#" : path + "/" + key
                try tag(subtype,path:child,depth:depth+1)
            }
        default: throw Issue("存档包含未知数据类型。")
        }
    }
}

struct World:Identifiable,Sendable {
    let folder:URL
    let name:String
    let version:String
    let mode:String
    let seed:String?
    let played:Date
    let icon:Data?
    let backup:Bool
    let readable:Bool
    var id:String { folder.path }
    static func info(_ source:URL) throws -> LevelSummary {
        guard !source.isLink,source.bytes > 0,source.bytes <= 16*1024*1024 else { throw Issue("存档元数据不可用。") }
        let buffer = try Data(contentsOf:source)
        let unpacked = buffer.first == 31 ? try Compressed.inflate(buffer,window:31,limit:24*1024*1024) : buffer
        var reader = NBTReader(data:unpacked)
        return try reader.scan()
    }
    static func directory(_ entry:Instance,_ layout:Layout,backup:Bool) -> URL {
        backup ? layout.backup.plus("saves/\(entry.game.path.stableID)") : entry.game.plus("saves")
    }
    static func list(_ entry:Instance,layout:Layout,backup:Bool) -> [World] {
        let dir = directory(entry,layout,backup:backup)
        guard !dir.isLink else { return [] }
        return dir.children(hidden:true).compactMap { folder -> World? in
            guard folder.folder,!folder.isLink,!folder.leaf.hasPrefix("."),safeName(folder.leaf) else { return nil }
            let level = folder.plus("level.dat")
            guard level.exists,!level.isLink else { return nil }
            var summary = try? info(level)
            if summary != nil, summary?.seed == nil, let settings = try? folder.confined("data/minecraft/world_gen_settings.dat"),
               settings.exists, let seed = try? info(settings).seed { summary?.seed = seed }
            let image = folder.plus("icon.png")
            let icon = !image.isLink && (1...524288).contains(image.bytes) ? try? Data(contentsOf:image) : nil
            return World(folder:folder,name:summary?.title.word ?? folder.leaf,version:summary?.gameVersion ?? "",
                         mode:summary?.hardcore == true ? "极限" : summary?.mode ?? "",seed:summary?.seed,
                         played:backup ? folder.modified : summary?.lastPlayed ?? level.modified,
                         icon:icon,backup:backup,readable:summary != nil)
        }.sorted{ $0.played > $1.played }
    }
    func copy(_ entry:Instance,layout:Layout,report:@escaping Report) throws -> URL {
        let source = Self.directory(entry,layout,backup:backup)
        let target = Self.directory(entry,layout,backup:!backup)
        guard folder.up.standardizedFileURL.path == source.standardizedFileURL.path,
              !source.isLink,!folder.isLink,!target.isLink,folder.plus("level.dat").exists else { throw Issue("存档目录已变化，请刷新后重试。") }
        try target.makeDir()
        let temp = try target.confined(".partial-\(UUID().uuidString)")
        let label = backup ? "恢复" : "备份"
        let prefix = String(folder.leaf.prefix(42))
        let dest = try target.confined(prefix + "-" + label + "-" + timestamp())
        try temp.makeDir()
        defer { if temp.exists { try? fs.removeItem(at:temp) } }
        report("统计世界文件",0.01)
        var all = [(source:URL,dest:URL,bytes:Int64,stamp:Date)]()
        var total:Int64 = 0
        let fm = FileManager.default
        var failed:Error?
        guard let iter = fm.enumerator(at:folder,includingPropertiesForKeys:[.isRegularFileKey,.isSymbolicLinkKey,.isDirectoryKey],options:[],errorHandler:{ _,e in failed = e;return false }) else { throw Issue("无法遍历存档。") }
        for case let url as URL in iter {
            try Task.checkCancellation()
            if url.leaf == "session.lock" { continue }
            let flags = try url.resourceValues(forKeys:[.isDirectoryKey,.isSymbolicLinkKey,.isRegularFileKey])
            guard flags.isSymbolicLink != true else { throw Issue("存档含有符号链接，请在 Finder 中手动备份。") }
            let relative = String(url.path.dropFirst(folder.path.count+1))
            let output = try temp.confined(relative)
            if flags.isDirectory == true { try output.makeDir();continue }
            if flags.isRegularFile == true {
                guard all.count < 500_000,url.bytes >= 0 else { throw Issue("存档过大或有无法读取的文件。") }
                all.append((url,output,url.bytes,url.modified));total += url.bytes
            }
        }
        if let e = failed { throw e }
        var done:Int64 = 0
        for (index,row) in all.enumerated() {
            try Task.checkCancellation()
            guard !row.source.isLink,row.source.inside(folder) else { throw Issue("源文件位置已变化。") }
            try fs.copyItem(at:row.source,to:row.dest)
            guard !row.dest.isLink,row.dest.bytes == row.bytes else { throw Issue("存档复制不完整。") }
            done += row.bytes
            if index % max(1,all.count/100) == 0 { report("\(label)存档 · \(formatBytes(done))",Double(done)/Double(max(1,total))) }
        }
        guard temp.plus("level.dat").exists,all.allSatisfy({$0.source.modified == $0.stamp && $0.source.bytes == $0.bytes}) else { throw Issue("复制期间源存档发生变化，请退出游戏后重试。") }
        try temp.commit(to:dest)
        report("\(label)完成",1)
        return dest
    }
}

