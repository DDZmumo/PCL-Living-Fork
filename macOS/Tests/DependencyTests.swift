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
        func archive(_ name:String,_ json:String) throws {
            let data = mods.appendingPathComponent("fabric.mod.json")
            try Data(json.utf8).write(to:data)
            defer {try? files.removeItem(at:data)}
            let zip = Process()
            zip.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
            zip.currentDirectoryURL = mods
            zip.arguments = ["-q","-X",name,data.lastPathComponent]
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
        var refused = false
        do {
            let _:PublishedFile = try await Core.call(.completeDependencies,["id":"Pack","root":root.path,"approved":false])
        } catch let error as WorkbenchError {refused = error.localizedDescription.contains("确认")}
        guard refused else {throw WorkbenchError("未确认的模组依赖写入请求未被拒绝。")}
        print("PASS shared dependency index refresh, cached edges, reverse providers, disabled mods and consent")
    }
}
