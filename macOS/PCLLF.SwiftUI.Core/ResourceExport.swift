// SPDX-License-Identifier: MPL-2.0
import AppKit
import Darwin
import SwiftUI
import UniformTypeIdentifiers

enum ResourceExport {
    static func destination(_ folder:URL) throws -> Parameters {
        var info = stat()
        guard folder.isFileURL,lstat(folder.path,&info) == 0,info.st_mode & S_IFMT == S_IFDIR else {
            throw WorkbenchError("请选择有效的导出文件夹。")
        }
        return ["root":folder.path,"device":UInt32(bitPattern:info.st_dev),"inode":info.st_ino]
    }
}

extension ManagedResources {
    func exportSelection(_ files:[ManagedEntry]) {
        guard canWrite,!files.isEmpty else {return}
        if files.count == 1,let item = files.first {saveAs(item);return}
        guard pane != .mods else {return}
        let picker = NSOpenPanel()
        picker.title = NativeText.localized("选择导出文件夹")
        picker.message = NativeText.localized("文件按原名导出，文件夹分别压缩为 ZIP。同名文件不会被覆盖。")
        picker.prompt = NativeText.localized("导出")
        picker.canChooseDirectories = true
        picker.canChooseFiles = false
        picker.canCreateDirectories = true
        picker.allowsMultipleSelection = false
        guard picker.runModal() == .OK,let folder = picker.url,scope.writable(store) else {return}
        var input = scope.input
        input["files"] = files.map(\.selection)
        do {input["destination"] = try ResourceExport.destination(folder.resolvingSymlinksInPath())}
        catch {store.failure = Message(text:error.localizedDescription);return}
        store.perform("导出 \(files.count) 项资源") {update in
            let result:PublishedFile = try await Core.call(.resourceExport,input,report:update)
            return "已导出 \(result.id) 项到 "+folder.lastPathComponent
        }
    }
    private func saveAs(_ entry:ManagedEntry) {
        detail = nil
        let panel = NSSavePanel()
        panel.title = NativeText.format("另存{0}",NativeText.localized(noun))
        panel.nameFieldStringValue = entry.id+(entry.file.directory ? ".zip":"")
        let suffix = (panel.nameFieldStringValue as NSString).pathExtension
        if let type = UTType(filenameExtension:suffix) {panel.allowedContentTypes = [type]}
        panel.message = NativeText.localized(entry.file.directory ? "会将文件夹内容保存为 ZIP，不覆盖已有文件。":
            "请保留扩展名。已有同名文件时会停止保存。")
        guard panel.runModal() == .OK,let url = panel.url,scope.writable(store) else {return}
        var input = scope.input
        input["files"] = [entry.selection]
        input["outputName"] = url.lastPathComponent
        do {input["destination"] = try ResourceExport.destination(url.deletingLastPathComponent())}
        catch {store.failure = Message(text:error.localizedDescription);return}
        store.perform("另存"+noun){update in
            let _:PublishedFile = try await Core.call(.resourceExport,input,report:update)
            NSWorkspace.shared.activateFileViewerSelecting([url])
            return "已另存为 "+url.lastPathComponent
        }
    }
}
