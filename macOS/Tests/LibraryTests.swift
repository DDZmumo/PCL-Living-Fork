// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor
enum LibraryTests {
    private static func check(_ ok: Bool, _ message: String) throws {
        if !ok { throw WorkbenchError("实例管理测试失败（\(message)）") }
    }

    private static func jar(_ mods: URL, name: String, metadata: String) throws {
        let entry = mods.appendingPathComponent("fabric.mod.json")
        try Data(metadata.utf8).write(to: entry)
        defer { try? FileManager.default.removeItem(at: entry) }
        let zip = Process()
        zip.currentDirectoryURL = mods
        zip.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        zip.arguments = ["-q", "-X", name, entry.lastPathComponent]
        zip.environment = ["PATH": "/usr/bin:/bin"]
        try zip.run()
        zip.waitUntilExit()
        try check(zip.terminationStatus == 0, "生成测试模组")
    }

    static func run(_ directory: URL) async throws {
        let files = FileManager.default
        let scope = directory.appendingPathComponent("测试实例 \(UUID().uuidString)")
        let root = scope.appendingPathComponent(".minecraft")
        let instance = root.appendingPathComponent("versions/Local")
        let saves = instance.appendingPathComponent("saves")
        let world = saves.appendingPathComponent("World 1")
        let mods = instance.appendingPathComponent("mods")
        try files.createDirectory(at: scope, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: scope) }
        try files.createDirectory(at: world.appendingPathComponent("region"), withIntermediateDirectories: true)
        try files.createDirectory(at: mods, withIntermediateDirectories: true)
        let profile = """
        {"id":"Local","clientVersion":"1.21.1","libraries":[{"name":"net.fabricmc:fabric-loader:0.16.14"}]}
        """
        try Data(profile.utf8).write(to: instance.appendingPathComponent("Local.json"))

        // Gzip NBT fixture with Data.LevelName, Version.Name, LastPlayed and WorldGenSettings.seed.
        let level = Data(base64Encoded: "H4sIAAAAAAAC/+NiYOBiYHFJLEnkYOD0SS1LzfFLzE1lYHs2d9+zedO5GNjDUouKM/PzOBhYIBKGekaGeoYMLAxcPonFJQE5iZWpKQwMjN3nn2YATRIIzy/KSXFPzQtOLSnJzEsvZmFgKU5NTfkPAs7zNjEwMAAA9wCWY3IAAAA=")!
        try level.write(to: world.appendingPathComponent("level.dat"))
        let region = "region/r.0.0.mca"
        try Data([1, 2]).write(to: world.appendingPathComponent(region))
        let sensitive = try root.resourceValues(forKeys:[.volumeSupportsCaseSensitiveNamesKey]).volumeSupportsCaseSensitiveNames == true
        let distinct = ["data/A.dat","data/a.dat","Data/A.dat","SESSION.LOCK"]
        if sensitive {
            for (index, name) in distinct.enumerated() {
                let file = world.appendingPathComponent(name)
                try files.createDirectory(at:file.deletingLastPathComponent(),withIntermediateDirectories:true)
                try Data([UInt8(index)]).write(to:file)
            }
        }
        try Data([1]).write(to:world.appendingPathComponent("session.lock"))
        try jar(mods, name: "support.jar", metadata: """
        {"schemaVersion":1,"id":"support","version":"2.0.0"}
        """)
        try jar(mods, name: "consumer.jar", metadata: """
        {"schemaVersion":1,"id":"consumer","version":"1.0.0","depends":{"support":">=2.0","fabricloader":">=0.15"}}
        """)

        func request(_ fields: [String: any Sendable] = [:]) -> [String: any Sendable] {
            var value = fields
            value["root"] = root.path
            value["id"] = "Local"
            return value
        }
        func inspect() async throws -> Details { try await Core.call(.inspect, request()) }
        let initial = try await inspect()
        let first = initial.worlds.first
        try check(initial.worlds.count == 1 && first?.id == "World 1" && first?.name == "松林" &&
                  first?.version == "1.21.1" && first?.seed == "-12345678", "读取世界元数据")
        try check(first?.metadata?.mode == nil && first?.metadata?.day == nil, "旧存档不推测缺失的游戏模式或游戏日")
        try await worldDetails(saves:saves,request:request())
        struct Recent:Decodable {
            struct Info:Decodable {let name,id:String}
            let world:Info?
        }
        let recent:Recent = try await Core.call(.recentWorld,request())
        try check(recent.world?.name == "松林" && recent.world?.id == "World 1","主页读取最近存档")
        let duplicate:PublishedFile = try await Core.call(.clone,request(["name":"副本 1","saves":true]))
        let cloned = root.appendingPathComponent("versions/"+duplicate.id)
        try check(try Data(contentsOf:cloned.appendingPathComponent("saves/World 1/level.dat")) == level,"克隆保留存档")
        try check(files.fileExists(atPath:cloned.appendingPathComponent("副本 1.json").path) &&
                  files.fileExists(atPath:cloned.appendingPathComponent("mods/consumer.jar").path),"克隆版本文件与模组")
        if sensitive {
            for (index, name) in distinct.enumerated() where name.hasSuffix(".dat") {
                try check(try Data(contentsOf:cloned.appendingPathComponent("saves/World 1/"+name)) == Data([UInt8(index)]),"克隆区分大小写的文件")
            }
        }
        var collision = false
        do {let _:PublishedFile = try await Core.call(.clone,request(["name":duplicate.id]))}
        catch is WorkbenchError {collision = true}
        try check(collision,"克隆不覆盖已有实例")
        let point: PublishedFile = try await Core.call(.backup, request(["world": "World 1"]))
        let saved = try await inspect()
        try check(saved.backups.count == 1 && saved.backups[0].id == point.id && saved.backups[0].size > 0, "列出备份")
        try Data([3, 4]).write(to: world.appendingPathComponent(region))
        let restored: PublishedFile = try await Core.call(.restore, request(["point": point.id]))
        let copy = saves.appendingPathComponent(restored.id)
        let after = try await inspect()
        try check(Set(after.worlds.map(\.id)) == ["World 1", restored.id] && restored.id != "World 1", "恢复到新存档")
        try check(try Data(contentsOf: copy.appendingPathComponent("level.dat")) == level, "恢复世界数据")
        try check(try Data(contentsOf: copy.appendingPathComponent(region)) == Data([1, 2]), "恢复备份时的区块")
        try check(try Data(contentsOf: world.appendingPathComponent(region)) == Data([3, 4]), "保留原世界后续修改")
        try check(!files.fileExists(atPath:copy.appendingPathComponent("session.lock").path),"不恢复锁文件")
        if sensitive {
            for (index, name) in distinct.enumerated() {
                try check(try Data(contentsOf:copy.appendingPathComponent(name)) == Data([UInt8(index)]),"恢复区分大小写的文件 "+name)
            }
        }

        func toggle(_ mod: Details.Mod) async throws {
            let _: PublishedFile = try await Core.call(.toggle, request(["file": mod.id, "size": mod.size, "stamp": mod.stamp]))
        }
        func dependencies() async throws -> Dependents { try await Core.call(.dependencies, request()) }
        let complete = try await dependencies()
        try check(complete.count == 2 && complete.errors.isEmpty, "跨模组依赖")
        guard let original = initial.mods.first(where: { $0.id == "support.jar" && $0.enabled }) else {
            throw WorkbenchError("未识别测试模组")
        }
        try files.setAttributes([.modificationDate: Date(timeIntervalSince1970: 1_600_000_000)],
                                ofItemAtPath: mods.appendingPathComponent(original.id).path)
        var rejected = false
        do { try await toggle(original) } catch is WorkbenchError { rejected = true }
        try check(rejected, "拒绝过期操作")
        guard let fresh = try await inspect().mods.first(where: { $0.id == original.id && $0.enabled }) else {
            throw WorkbenchError("过期操作改动了模组")
        }
        try await toggle(fresh)
        let missing = try await dependencies()
        try check(missing.count == 1 && missing.errors.contains { $0.contains("support.jar.disabled") }, "识别已禁用的前置")
        guard let disabled = try await inspect().mods.first(where: { $0.id == "support.jar.disabled" && !$0.enabled }) else {
            throw WorkbenchError("无法读取禁用状态")
        }
        try await toggle(disabled)
        let enabled = try await dependencies()
        try check(enabled.count == 2 && enabled.errors.isEmpty, "恢复模组依赖")
        for stem in [String(repeating:"a",count:116),String(repeating:"测",count:65)] {
            let name = stem+".jar"
            try Data("test".utf8).write(to:mods.appendingPathComponent(name))
            guard let file = try await inspect().mods.first(where:{$0.id == name}) else {throw WorkbenchError("长文件名未识别")}
            try await toggle(file)
            guard let off = try await inspect().mods.first(where:{$0.id == name+".disabled"}) else {throw WorkbenchError("长文件名停用失败")}
            try await toggle(off)
            try check(files.fileExists(atPath:mods.appendingPathComponent(name).path),"长文件名模组重新启用")
        }
        if sensitive {
            let second = root.appendingPathComponent("versions/local")
            try files.createDirectory(at:second,withIntermediateDirectories:true)
            try Data(profile.utf8).write(to:second.appendingPathComponent("local.json"))
            let sibling:Details = try await Core.call(.inspect, ["root":root.path,"id":"local"])
            try check(sibling.backups.isEmpty,"大小写不同的实例不能共用备份")
            try check(try await inspect().backups.count == 1,"原实例仍能读取自己的备份")
        }
    }

    private static func worldDetails(saves:URL, request:Parameters) async throws {
        let files = FileManager.default
        let folder = saves.appendingPathComponent("新世界")
        let level = folder.appendingPathComponent("level.dat")
        try files.createDirectory(at:folder,withIntermediateDirectories:false)
        defer {try? files.removeItem(at:folder)}
        // Gzip NBT. Includes modern spawn, a negative fractional player position,
        // a seed near Int64.min and Time above JavaScript's exact integer range.
        let fixture = Data(base64Encoded:"H4sIAAAAAAAC/0VQzUrDQBCemNj8FKGgD+DRkwcFUU+FRnpRKbbYo06zUxPc7Ibd2JibPob6FoJ48OLL6GvUSSo6sDszOx/f981GABF4MZYYQHhKC5LnmBN0vt/ev15fIvAvydhMqwC8duDtHezuOxCMFRY21aUDLgRDnkzqggDAcSCKs/k8S+5kWQMjUzQi0Ya4Dqdoz7QQJBi2gVLqaqDzHJWwjgd+jPUkyxsWjo9HD7y23W5714VuY/PXD0AvjWDdFlixt1AwULXvm3mmKDE4L4/1gkyljRRdcAttG5LlcnnIecBnxov3ps14SGpMZZmpG8ualkg8rDzwLtAZSazJsEb8p7H1r1GmdKWIbxOCO9K206h87qwI+v3rVb44euJ4Zrqw2WGEya0NwT9ROJMkAoasgb9AlUmJ4NM95oVs/uEH1RNSd54BAAA=")!
        try fixture.write(to:level)
        let reply:Details = try await Core.call(.inspect,request)
        guard let world = reply.worlds.first(where:{$0.id == "新世界"}),let data = world.metadata else {
            throw WorkbenchError("缺少世界详情")
        }
        try check(world.name == "海岛" && world.played.isEmpty && world.seed == "-9223372036854775807","缺少最后游玩时间时不显示伪日期，保留完整种子")
        try check(data.mode == "创造" && data.difficulty == "和平" && data.day == 2 && data.ticks == 9007199254740995,"游戏模式、难度、游戏日与累计刻数")
        try check(data.dataVersion == 4200 && data.snapshot == true && data.hardcore == false && data.commands == true && data.modded == true && data.packs == 2,"存档设置及数据包数量")
        try check(data.spawn == "-200, 67, 98" && data.spawnDimension == "主世界" && data.player == "-13, 72" && data.playerDimension == "下界","出生点、玩家位置和维度")
        let fields = Dictionary(uniqueKeysWithValues:world.fields.map{($0.id,$0)})
        try check(fields["世界种子"]?.copy == world.seed && fields["玩家位置 X/Z"]?.copy == data.player &&
                  fields["游戏版本"]?.value == "26.3（快照）" && fields["最后游玩"] == nil && world.summary.contains("第 2 天"),"世界详情、复制内容与摘要")
        try Data([0,1]).write(to:level)
        let unreadable:Details = try await Core.call(.inspect,request)
        let damaged = unreadable.worlds.first(where:{$0.id == "新世界"})
        try check(damaged?.name == "新世界" && damaged?.metadata == nil,"损坏元数据回退到存档目录名")
        try files.removeItem(at:level)
        try files.createSymbolicLink(at:level,withDestinationURL:saves.appendingPathComponent("World 1/level.dat"))
        let safe:Details = try await Core.call(.inspect,request)
        try check(safe.worlds.map(\.id) == ["World 1"],"忽略链接文件且保留正常世界")
        print("PASS world details, positions, seed, metadata fallback and linked file isolation")
    }
}
