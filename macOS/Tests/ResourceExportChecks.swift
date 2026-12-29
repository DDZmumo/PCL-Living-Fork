// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum ResourceExportChecks {
    static func run(_ directory:URL) async throws {
        let files = FileManager.default
        let root = directory.appendingPathComponent("导出-"+UUID().uuidString)
        let instance = root.appendingPathComponent("versions/Local")
        let packs = instance.appendingPathComponent("resourcepacks")
        let source = packs.appendingPathComponent("冬日")
        let nested = source.appendingPathComponent("assets/sub")
        let item = packs.appendingPathComponent("test.zip")
        let target = root.appendingPathComponent("output")
        try files.createDirectory(at:nested,withIntermediateDirectories:true)
        defer {try? files.removeItem(at:root)}
        try files.createDirectory(at:target,withIntermediateDirectories:false)
        try Data("{}".utf8).write(to:instance.appendingPathComponent("Local.json"))
        let contents = Data("test".utf8)
        try contents.write(to:nested.appendingPathComponent("test.txt"))
        try contents.write(to:item)
        let request:Parameters = ["root":root.path,"id":"Local","kind":"packs"]
        let list:LocalInventory = try await Core.call(.localResources,request)
        try WorkbenchTests.require(list.items.count == 2,"文件和目录都可选")
        var input = request
        input["files"] = list.items.map {["file":$0.id,"stamp":$0.stamp]}
        func export(_ output:URL) async throws -> PublishedFile {
            input["destination"] = try ResourceExport.destination(output)
            return try await Core.call(.resourceExport,input)
        }
        func reject(_ output:URL,_ reason:String) async throws {
            var blocked = false
            do {_ = try await export(output)} catch is WorkbenchError {blocked = true}
            try WorkbenchTests.require(blocked,reason)
        }
        try await reject(nested,"拒绝向源目录内导出")
        let link = nested.appendingPathComponent("linked.txt")
        try files.createSymbolicLink(at:link,withDestinationURL:item)
        try await reject(target,"拒绝导出嵌套链接")
        try WorkbenchTests.require(try files.contentsOfDirectory(atPath:target.path).isEmpty,"失败清理暂存项")
        try files.removeItem(at:link)
        let result = try await export(target)
        let copied = target.appendingPathComponent("test.zip")
        let archive = target.appendingPathComponent("冬日.zip")
        let bytes = try Data(contentsOf:copied)
        try WorkbenchTests.require(result.id == "2" && bytes == contents,"批量导出原始文件")
        let read = Process(),pipe = Pipe()
        read.executableURL = URL(fileURLWithPath:"/usr/bin/unzip")
        read.arguments = ["-p",archive.path,"assets/sub/test.txt"]
        read.standardOutput = pipe
        try read.run()
        read.waitUntilExit()
        try WorkbenchTests.require(read.terminationStatus == 0 && pipe.fileHandleForReading.readDataToEndOfFile() == contents,"ZIP 保留目录结构和内容")
        try files.removeItem(at:archive)
        try await reject(target,"同名冲突拒绝整批")
        try WorkbenchTests.require(!files.fileExists(atPath:archive.path),"冲突时不导出其余项")
        try files.removeItem(at:copied)
        try Data("changed".utf8).write(to:item)
        try await reject(target,"拒绝过期输入")
        print("PASS resource export, ZIP contents, link rejection, stale selection, recursion and collisions")
    }
}
