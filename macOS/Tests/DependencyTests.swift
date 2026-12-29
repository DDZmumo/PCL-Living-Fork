// SPDX-License-Identifier: MPL-2.0
import Foundation

enum DependencyTests {
    static func run(_ directory:URL) async throws {
        let root = directory.appendingPathComponent("依赖图 "+UUID().uuidString)
        let files = FileManager.default
        let instance = root.appendingPathComponent("versions/Pack")
        let mods = instance.appendingPathComponent("mods")
        try files.createDirectory(at:mods,withIntermediateDirectories:true)
        defer {try? files.removeItem(at:root)}
        try Data(#"{"id":"Pack","clientVersion":"1.21.1","mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient","libraries":[{"name":"net.fabricmc:fabric-loader:0.16.14"}]}"#.utf8)
            .write(to:instance.appendingPathComponent("Pack.json"))
        func archive(_ name:String,_ json:String,extra:[String] = []) throws {
            let data = mods.appendingPathComponent("fabric.mod.json")
            try Data(json.utf8).write(to:data)
            defer {try? files.removeItem(at:data)}
            let zip = Process()
            zip.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
            zip.currentDirectoryURL = mods
            zip.arguments = ["-q","-X",name,data.lastPathComponent]+extra
            try zip.run()
            zip.waitUntilExit()
            guard zip.terminationStatus == 0 else {throw WorkbenchError("生成依赖测试文件失败")}
        }
        try archive("api.jar",#"{"schemaVersion":1,"id":"api","name":"示例 API","version":"1.2.0","description":"前置组件"}"#)
        try archive("test.jar",#"{"schemaVersion":1,"id":"consumer","name":"Test","version":"1.0","depends":{"api":">=1.0"},"suggests":{"other":"*"}} "#)
        func graph(_ extra:Parameters) async throws -> DependencyGraph {
            var query = extra
            query["id"] = "Pack"
            query["root"] = root.path
            return try await Core.call(.dependencies,query)
        }
        let built = try await graph(["rebuild":true])
        let cached = try await graph(["graph":true])
        let focused = try await graph(["file":"test.jar"])
        guard built.count == 2,built.indexPersisted,cached.indexHit,cached.errors.isEmpty,
              let api = cached.mods.first(where:{$0.id=="api.jar"}),
              cached.links?.contains(where:{$0.owner == "test.jar" && $0.provider == "api.jar" && $0.kind == "required"}) == true,
              api.name == "示例 API", api.version=="1.2.0",api.summary=="前置组件",api.dependents.first?.contains("Test") == true,
              focused.mods.count == 1, focused.mods.first?.requires.count == 1,
              focused.mods.first?.requires.first?.contains("满足") == true else {
            throw WorkbenchError("依赖索引、正向或反向依赖不一致。")
        }
        try files.moveItem(at:mods.appendingPathComponent("api.jar"),to:mods.appendingPathComponent("api.jar.disabled"))
        let changed = try await graph(["graph":true])
        guard !changed.errors.isEmpty && changed.mods.contains(where:{
            $0.id=="api.jar.disabled" && !$0.enabled && $0.dependents.contains(where:{$0.contains("未满足")})
        }) else {
            throw WorkbenchError("依赖索引未识别已禁用文件。")
        }
        guard changed.links?.contains(where:{$0.kind=="missing" && $0.owner=="test.jar" && $0.provider=="requirement:api"}) == true else {
            throw WorkbenchError("缺失前置未成为独立图节点")
        }
        try files.moveItem(at:mods.appendingPathComponent("api.jar.disabled"),to:mods.appendingPathComponent("api.jar"))
        try archive("duplicate.jar",#"{"schemaVersion":1,"id":"api","name":"Second API","version":"1.2.0"}"#)
        let duplicates = try await graph(["graph":true])
        guard duplicates.mods.filter({$0.duplicate == true}).count == 2,
              duplicates.links?.contains(where:{$0.kind == "duplicate"}) == true else {throw WorkbenchError("重复模组未成组标记")}
        try files.removeItem(at:mods.appendingPathComponent("duplicate.jar"))
        try archive("bad.jar",#"{"schemaVersion":1,"id":"badmod","version":"1.0","breaks":{"consumer":"*"}} "#)
        let conflicts = try await graph(["graph":true])
        guard conflicts.links?.contains(where:{$0.kind == "conflict" && $0.owner == "bad.jar" && $0.provider == "test.jar"}) == true else {
            throw WorkbenchError("缺少实际冲突节点")
        }
        try files.removeItem(at:mods.appendingPathComponent("bad.jar"))
        try files.createDirectory(at:mods.appendingPathComponent("META-INF/jars"),withIntermediateDirectories:true)
        let embedded = "META-INF/jars/shared.jar"
        try archive(embedded,#"{"schemaVersion":1,"id":"shared_library","version":"1.5.0"}"#)
        for bundle in ["bundle_one","bundle_two"] {
            let metadata = #"{"schemaVersion":1,"id":"\#(bundle)","version":"1.0","depends":{"shared_library":">=1"},"jars":[{"file":"META-INF/jars/shared.jar"}]}"#
            try archive(bundle+".jar",metadata,extra:[embedded])
        }
        try files.removeItem(at:mods.appendingPathComponent("META-INF"))
        try archive("external.jar",#"{"schemaVersion":1,"id":"external","version":"1.0","depends":{"shared_library":">=1"}}"#)
        let alternatives = try await graph(["graph":true])
        let candidates = alternatives.links?.filter{$0.kind=="alternative" && $0.owner=="external.jar" && $0.uncertain} ?? []
        guard Set(candidates.map(\.provider)) == ["bundle_one.jar","bundle_two.jar"] else {
            throw WorkbenchError("等价内嵌前置未标记为可替代来源")
        }
        var refused = false
        do {
            let _:PublishedFile = try await Core.call(.completeDependencies,["id":"Pack","root":root.path,"approved":false])
        } catch let error as WorkbenchError {refused = error.localizedDescription.contains("确认")}
        guard refused else {throw WorkbenchError("未确认的模组依赖写入请求未被拒绝。")}
        print("PASS 23 duplicate mods and dependency graph edges")
        print("PASS shared dependency index refresh, cached edges, reverse providers, disabled mods and consent")
    }
}
