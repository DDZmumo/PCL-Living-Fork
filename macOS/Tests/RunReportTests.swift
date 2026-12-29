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
        let lines = ["live output","--password secret-two","refresh_token:","split-token",
                     "Environment: http://127.0.0.1:40402/https/session.example/forward",
                     "authlibinjector.yggdrasil.prefetched=private-value"]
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
              !["private-file","secret-one","secret-two","test-profile","old-data","split-header","split-token",
                "40402","session.example","private-value"].contains(where:text.contains)
        else {throw WorkbenchError("日志脱敏或 ZIP 完整性检查失败")}
        try fm.removeItem(at:latest)
        try fm.createSymbolicLink(at:latest,withDestinationURL:stale)
        let blocked = try await RunReport.read(run:run,lines:[],export:false)
        guard blocked.files.isEmpty else {throw WorkbenchError("读取了链接日志")}
        let launcher = try await RunReport.read(run:nil,lines:["示例任务"],export:true)
        guard launcher.archive != nil,launcher.files.count == 1 else {throw WorkbenchError("启动器归档失败")}
        try fm.removeItem(at:latest)
        try await diagnostics(&run,latest:latest)
        print("PASS game and launcher ZIP export, redaction, stale paths, symlinks and refusing overwrite")
    }

    private static func diagnostics(_ run:inout GameRunRecord,latest:URL) async throws {
        run.ended=Date()
        guard !run.needsDiagnostics,
              try await RunReport.read(run:run,lines:["登录服务暂不可用"],export:false).analysis == nil else {
            throw WorkbenchError("尚未创建游戏进程时不应误报崩溃")
        }
        let tests = [
            ("java.lang.OutOfMemoryError: heap space","内存不足","setup"),
            ("Found duplicate mods\nMod ID: 'sodium' from mod files:","重复模组","mods"),
            ("Missing or unsupported mandatory dependencies:\n\tmodA requires modB\n","缺少依赖","mods"),
            ("[ERROR] Mixin apply failed for mod testmix failed","Mixin","mods"),
            ("A potential solution has been determined:\n   - Install fabric-api\nmore","Fabric","mods"),
            ("Unsupported class file major version 61","Java","java"),
            ("[CHAT] java.lang.OutOfMemoryError","未找到",""),
            ("[Worker/INFO] no error","无法确定","history")
        ]
        run.crashed = true
        run.finish(1)
        guard run.needsDiagnostics else {throw WorkbenchError("未标记崩溃分析入口")}
        for (line,title,target) in tests {
            let report = try await RunReport.read(run:run,lines:[line],export:false)
            guard let finding = report.analysis?.findings.first, finding.title.contains(title), finding.target == target else {
                throw WorkbenchError("崩溃分析判定失败 · "+title)
            }
        }
        let crash = run.folder.appendingPathComponent("crash-reports/crash-2026-01-01_00.00.00-client.txt")
        try FileManager.default.createDirectory(at:crash.deletingLastPathComponent(),withIntermediateDirectories:true)
        try Data("Failed loading config file sample.toml of type CLIENT for modid sample".utf8).write(to:crash)
        try Data("The system is out of physical RAM or swap space".utf8).write(to:run.folder.appendingPathComponent("hs_err_pid456.log"))
        run.finish(1)
        let fatal = try await RunReport.read(run:run,lines:[],export:true)
        let findings = fatal.analysis?.findings ?? []
        guard findings.contains(where:{$0.target == "history" && $0.details.contains("sample.toml")}),
              findings.contains(where:{$0.title.contains("内存不足")}),fatal.archive != nil else {
            throw WorkbenchError("未联合分析 JVM 与崩溃报告")
        }
        run.manuallyStopped = true
        guard try await RunReport.read(run:run,lines:[],export:false).analysis == nil else {
            throw WorkbenchError("手动停止不应误报崩溃")
        }
        run.manuallyStopped = false
        run.crashed = false
        run.reachedWindow = true
        run.finish(0)
        guard try await RunReport.read(run:run,lines:[],export:false).analysis == nil else {
            throw WorkbenchError("正常退出不应误报崩溃")
        }
        run.shared = true
        let shared = run.folder.deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("logs")
        try FileManager.default.createDirectory(at:shared,withIntermediateDirectories:true)
        try Data("Unrecognized option: -XX:Fake".utf8).write(to:shared.appendingPathComponent(latest.lastPathComponent))
        run.finish(1)
        let common = try await RunReport.read(run:run,lines:[],export:false)
        guard common.files.count == 1,common.analysis?.findings.first?.title.contains("Java") == true else {
            throw WorkbenchError("共享游戏目录使用了其他实例的日志")
        }
        print("PASS LF crash analysis, suggestions, JVM + Minecraft, chat isolation and exit outcomes")
    }
}
