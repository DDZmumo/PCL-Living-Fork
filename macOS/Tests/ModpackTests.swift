// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum ModpackTests {
    static func run(_ folder: URL) async throws {
        let files = FileManager.default
        let root = folder.appendingPathComponent("整合包验收 " + UUID().uuidString)
        try files.createDirectory(at:root.appendingPathComponent("overrides/config"),withIntermediateDirectories:true)
        defer { try? files.removeItem(at:root) }
        let path = root.appendingPathComponent("fixture.mrpack")
        let manifest = root.appendingPathComponent("modrinth.index.json")
        func make(_ loader: String, _ pin: String = "0.20.1") throws {
            let index: [String:Any] = [
                "formatVersion":1, "game":"minecraft", "name":"示例整合包", "versionId":"1.0", "files":[],
                "dependencies":["minecraft":"1.21.1", loader:pin]
            ]
            try JSONSerialization.data(withJSONObject:index).write(to:manifest)
            try Data("setting".utf8).write(to:root.appendingPathComponent("overrides/config/demo.txt"))
            if files.fileExists(atPath:path.path) {try files.removeItem(at:path)}
            let zip = Process()
            zip.currentDirectoryURL = root
            zip.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
            zip.arguments = ["-q","-X",path.lastPathComponent,manifest.lastPathComponent,"overrides/config/demo.txt"]
            zip.environment = ["PATH":"/usr/bin:/bin"]
            try zip.run()
            zip.waitUntilExit()
            guard zip.terminationStatus == 0 else {throw WorkbenchError("无法创建测试整合包。")}
        }
        func rejected(_ input: Parameters, message: String) async throws {
            do {
                let _: PublishedFile = try await Core.call(.modpack,input)
            } catch let error as WorkbenchError where error.localizedDescription.contains(message) { return }
            throw WorkbenchError("缺少整合包保护检查：" + message)
        }
        try make("fabric-loader")
        let preview: Parameters = ["archive":path.path,"action":"preview"]
        let info: ModpackPreview = try await Core.call(.modpack,preview)
        guard info.title == "示例整合包", info.version == "1.0", info.loader == "Fabric 0.20.1",
              info.minecraft == "1.21.1", info.overrides == 1, info.required == 0, info.optional.isEmpty, info.digest.count == 64,
              !files.fileExists(atPath:root.appendingPathComponent("versions").path) else {
            throw WorkbenchError("整合包预览不正确或写入了实例文件。")
        }
        let occupied = root.appendingPathComponent("versions/同名实例")
        try files.createDirectory(at:occupied,withIntermediateDirectories:true)
        var install: Parameters = ["action":"install","root":root.path,"archive":path.path,"digest":info.digest,"name":"同名实例"]
        try await rejected(install,message:"同名")
        install["digest"] = "old"
        try await rejected(install,message:"变化")
        try make("neoforge","21.1.80")
        let neo: ModpackPreview = try await Core.call(.modpack,preview)
        guard neo.requiresInstaller && neo.loader == "NeoForge 21.1.80" else {throw WorkbenchError("加载器确认提示缺失。")}
        install["digest"] = neo.digest
        install["name"] = "未确认"
        try await rejected(install,message:"确认")
        try make("unknown-loader")
        try await rejected(preview,message:"加载器")
        guard try files.contentsOfDirectory(atPath:occupied.path).isEmpty, files.fileExists(atPath:path.path) else {
            throw WorkbenchError("整合包测试期间改动了现有实例或原文件。")
        }
        var lease: PackLease? = try PackLease(title:"测试整合包")
        let temporary = lease!.folder
        let invalid: Parameters = ["root":temporary.path, "project":"../invalid", "revision":"abc"]
        do {
            let _: PublishedFile = try await Core.call(.packFile,invalid)
            throw WorkbenchError("不应接受无效项目编号。")
        } catch let failure as WorkbenchError where failure.localizedDescription.contains("编号无效") {}
        try files.copyItem(at:path,to:lease!.file)
        try Data().write(to:temporary.appendingPathComponent(".download.part"))
        lease = nil
        guard !files.fileExists(atPath:temporary.path), files.fileExists(atPath:path.path) else {
            throw WorkbenchError("整合包临时缓存清理失败。")
        }
        print("PASS .mrpack preview, stale confirmation, unsupported loader and existing instance")
    }
}
