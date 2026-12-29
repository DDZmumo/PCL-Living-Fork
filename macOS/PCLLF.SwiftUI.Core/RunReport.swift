// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers
import Darwin

struct RunReport:Decodable {
    struct Analysis:Decodable {
        struct Finding:Decodable {
            let title,suggestion,target:String
            let details:[String]
            var pane:InstancePane? {
                switch target {
                case "mods":return .mods
                case "java":return .java
                case "setup":return .setup
                case "shaders":return .shaders
                case "packs":return .packs
                case "worlds":return .worlds
                case "overview":return .overview
                default:return nil
                }
            }
        }
        let findings:[Finding]
        let baseline,historyWarning:String?
        let changes:[String]
    }
    struct File:Identifiable,Decodable {
        let name,kind:String
        let size,modified:Int64
        var id:String {name}
        var time:Date {Date(timeIntervalSince1970:Double(modified)/1000)}
        enum CodingKeys:String,CodingKey {case name = "Name",kind = "Kind",size = "Size",modified = "Modified"}
    }
    let files:[File]
    let logs:String?
    let skipped:Int
    let archive:Data?
    let analysis:Analysis?

    // Stay below the core's 1 MiB JSON request limit even for escaped controls.
    // Output here is the already redacted console buffer, never raw JVM arguments.
    static func bounded(_ lines:[String])->String {
        var result:[String] = []
        var left = 820_000
        for line in lines.reversed() {
            let n = line.utf8.reduce(2) {$0 + ($1 < 32 ? 6 : $1 == 34 || $1 == 92 ? 2 : 1)}
            if n > left {
                result.append("［保留输出超过限制，仅包含最近的完整日志行。］")
                break
            }
            result.append(line)
            left -= n
        }
        return result.reversed().joined(separator:"\n")
    }

    static func read(run:GameRunRecord?,lines:[String],export:Bool,includeHistory:Bool=true) async throws -> RunReport {
        var fields:Parameters = ["game":run != nil,"export":export,"output":bounded(lines),"includeHistory":includeHistory]
        if let run {
            let versions = run.folder.deletingLastPathComponent()
            guard run.folder.lastPathComponent == run.id, versions.lastPathComponent == "versions" else {
                throw WorkbenchError("上次运行的实例目录与记录不一致。")
            }
            fields["id"] = run.id
            fields["version"] = run.version
            fields["root"] = versions.deletingLastPathComponent().path
            fields["gameVolume"] = run.volume ?? ""
            fields["shared"] = run.shared == true
            fields["started"] = Int64(run.started.timeIntervalSince1970*1000)
            if let end = run.ended {fields["ended"] = Int64(end.timeIntervalSince1970*1000)}
            if let code = run.code {fields["code"] = Int(code)}
            fields["manuallyStopped"] = run.manuallyStopped
            fields["crashed"] = run.crashed
            fields["reachedWindow"] = run.reachedWindow
            fields["interrupted"] = run.interrupted
            if run.interrupted && run.ended == nil {fields["root"] = nil}
        }
        do {
            return try await Core.call(.runReport,fields)
        } catch let error as WorkbenchError where run != nil && !lines.isEmpty {
            // A disconnected external disk must not suppress the current output.
            guard !Task.isCancelled else {throw CancellationError()}
            fields["root"] = nil
            let report:RunReport = try await Core.call(.runReport,fields)
            guard !report.files.isEmpty else {throw error}
            return .init(files:report.files,logs:nil,skipped:report.skipped+1,archive:report.archive,analysis:report.analysis)
        }
    }

    // The destination directory is pinned while the new file is written. Both
    // publication and cleanup use its descriptor, even after an external rename.
    static func publish(_ data:Data,to url:URL) throws {
        let name = url.lastPathComponent
        guard url.isFileURL, url.pathExtension.lowercased() == "zip",!name.utf8.contains(0) else {
            throw WorkbenchError("请以 .zip 格式保存。")
        }
        // Foundation may shorten /private/tmp back to /tmp, a symlink on macOS.
        guard let directory = realpath(url.deletingLastPathComponent().path,nil) else {
            throw WorkbenchError("无法访问保存目录。")
        }
        defer {free(directory)}
        let parent = open(directory,O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW_ANY)
        guard parent >= 0 else {throw WorkbenchError("无法访问保存目录。")}
        defer {close(parent)}
        let temporary = ".pcllf-export-"+UUID().uuidString
        let fd = openat(parent,temporary,O_WRONLY | O_CLOEXEC | O_CREAT | O_EXCL,0o600)
        guard fd >= 0 else {throw WorkbenchError("无法创建临时文件，请检查目录权限。")}
        let file = FileHandle(fileDescriptor:fd,closeOnDealloc:true)
        var published = false
        defer {if !published {_ = unlinkat(parent,temporary,0)}}
        try file.write(contentsOf:data)
        try file.synchronize()
        try file.close()
        guard renameatx_np(parent,temporary,parent,name,UInt32(RENAME_EXCL)) == 0 else {
            if errno == EEXIST {throw WorkbenchError("目标文件已存在，请使用新的文件名。")}
            throw WorkbenchError("无法保存压缩包，原文件已保留。")
        }
        published = true
    }
}

extension WorkbenchStore {
    func exportLogArchive(game:Bool,window:NSWindow? = nil) {
        guard !exportingLog,!preview else {return}
        let run = game ? lastRun:nil
        let lines = game ? output:taskHistory
        guard !game || run != nil else {show("暂无游戏运行记录。");return}
        let panel = NSSavePanel()
        panel.title = NativeText.localized(game ? "导出游戏日志":"导出启动器日志")
        panel.message = NativeText.localized("请使用新文件名。分享前请检查聊天、服务器地址及其他个人信息。")
        panel.allowedContentTypes = [.zip]
        panel.nameFieldStringValue = (game ? "Minecraft":"PCLLF")+"-"+Date.now.formatted(.iso8601.year().month().day())+"-"+String(UUID().uuidString.prefix(6))+".zip"
        guard panel.runModal() == .OK,let url = panel.url else {return}
        exportingLog = true
        Task {
            defer {exportingLog = false}
            do {
                let report = try await RunReport.read(run:run,lines:lines,export:true)
                guard let data = report.archive else {throw WorkbenchError("未生成压缩包。")}
                try await Task.detached(priority:.utility){try RunReport.publish(data,to:url)}.value
                NSWorkspace.shared.activateFileViewerSelecting([url])
                show(report.skipped == 0 ? "日志已导出":"日志已导出，部分超限或不可读的内容已略过。")
            } catch {
                if let window,window.isVisible {
                    let alert = NSAlert()
                    alert.messageText = NativeText.localized("无法导出日志")
                    alert.informativeText = NativeText.message(error.localizedDescription)
                    _ = await alert.beginSheetModal(for:window)
                } else {failure = Message(text:error.localizedDescription)}
            }
        }
    }
}
