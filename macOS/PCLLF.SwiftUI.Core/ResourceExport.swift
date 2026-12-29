// SPDX-License-Identifier: MPL-2.0
import AppKit
import Darwin
import SwiftUI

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
        guard canWrite,pane != .mods,!files.isEmpty else {return}
        let picker = NSOpenPanel()
        picker.title = "选择导出文件夹"
        picker.message = "文件按原名导出，文件夹分别压缩为 ZIP。同名文件不会被覆盖。"
        picker.prompt = "导出"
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
}
