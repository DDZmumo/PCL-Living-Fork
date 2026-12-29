// SPDX-License-Identifier: MPL-2.0
import Foundation

enum RunReportTests {
    static func run(_ folder:URL) async throws {
        let fm = FileManager.default
        let root = folder.appendingPathComponent("日志测试 "+UUID().uuidString)
        let instance = root.appendingPathComponent("versions/Game")
        let logs = instance.appendingPathComponent("logs")
        try fm.createDirectory(at:logs,withIntermediateDirectories:true)
        defer {try? fm.removeItem(at:root)}
        try Data("{}".utf8).write(to:instance.appendingPathComponent("Game.json"))
        let stale = logs.appendingPathComponent("debug.log")
        try Data("old-data".utf8).write(to:stale)
        try fm.setAttributes([.modificationDate:Date(timeIntervalSince1970:100)],ofItemAtPath:stale.path)
        var run = GameRunRecord(id:"Game",folder:instance,version:"1.21.4")
        run.started = Date().addingTimeInterval(-5)
        let latest = logs.appendingPathComponent("latest.log")
        try Data("stored log\n/Users/test-profile/log\naccess_token=secret-one\nAuthorization: Bearer other\n  split-header\n".utf8).write(to:latest)
        try Data("private-file".utf8).write(to:logs.appendingPathComponent("unrelated.log"))
        let lines = ["live output","--password secret-two","refresh_token:","split-token"]
        let packet = try await RunReport.read(run:run,lines:lines,export:true)
        guard let zip = packet.archive,packet.files.count == 2 else {throw WorkbenchError("日志筛选范围错误")}
        let url = root.appendingPathComponent("游戏日志.zip")
        try RunReport.publish(zip,to:url)
        do {
            try RunReport.publish(Data(),to:url)
            throw WorkbenchError("意外覆盖日志压缩包")
        } catch let error as WorkbenchError where error.localizedDescription.contains("已存在") {}
        guard try Data(contentsOf:url) == zip else {throw WorkbenchError("日志文件已被覆盖")}
        let tool = Process()
        tool.executableURL = URL(fileURLWithPath:"/usr/bin/unzip")
        tool.arguments = ["-p",url.path]
        let output = Pipe()
        tool.standardOutput = output
        try tool.run()
        let text = String(decoding:output.fileHandleForReading.readDataToEndOfFile(),as:UTF8.self)
        tool.waitUntilExit()
        guard tool.terminationStatus == 0,text.contains("live output"),text.contains("stored log"),
              !["private-file","secret-one","secret-two","test-profile","old-data","split-header","split-token"].contains(where:text.contains)
        else {throw WorkbenchError("日志脱敏或 ZIP 完整性检查失败")}
        try fm.removeItem(at:latest)
        try fm.createSymbolicLink(at:latest,withDestinationURL:stale)
        let blocked = try await RunReport.read(run:run,lines:[],export:false)
        guard blocked.files.isEmpty else {throw WorkbenchError("读取了链接日志")}
        let launcher = try await RunReport.read(run:nil,lines:["示例任务"],export:true)
        guard launcher.archive != nil,launcher.files.count == 1 else {throw WorkbenchError("启动器归档失败")}
        print("PASS game and launcher ZIP export, redaction, stale paths, symlinks and refusing overwrite")
    }
}
