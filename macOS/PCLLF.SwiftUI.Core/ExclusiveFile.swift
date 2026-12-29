// SPDX-License-Identifier: MPL-2.0
import Darwin
import Foundation

// Bind a save-panel target before any asynchronous verification or encoding.
// Publish only a new ordinary file in that directory, never overwrite a path
// that appeared while the operation was in progress.
struct ExclusiveFile {
    let url:URL
    private let directory:String
    private let device:dev_t
    private let inode:ino_t

    init(_ url:URL) throws {
        self.url = url
        directory = LaunchCommand.absolutePath(url.deletingLastPathComponent())
        let name = url.lastPathComponent
        guard url.isFileURL,!name.isEmpty,!name.hasPrefix("."),name.utf8.count <= 255,
              name.rangeOfCharacter(from:.controlCharacters) == nil else {throw WorkbenchError("文件名无效。")}
        let parent = open(directory,O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW_ANY)
        guard parent >= 0 else {throw WorkbenchError("保存目录已移走或包含链接。")}
        defer {close(parent)}
        var info = stat()
        guard fstat(parent,&info) == 0 else {throw WorkbenchError("无法检查保存目录。")}
        device = info.st_dev
        inode = info.st_ino
        guard fstatat(parent,name,&info,AT_SYMLINK_NOFOLLOW) == -1,errno == ENOENT else {
            throw WorkbenchError("目标位置已存在同名文件，请选择新的名称。")
        }
    }

    func publish(_ data:Data,executable:Bool = false) throws {
        let parent = open(directory,O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW_ANY)
        guard parent >= 0 else {throw WorkbenchError("保存目录不再可用。")}
        defer {close(parent)}
        var info = stat()
        guard fstat(parent,&info) == 0,info.st_dev == device,info.st_ino == inode else {
            throw WorkbenchError("保存目录在操作期间发生变化，已停止写入。")
        }
        let temp = ".pcl-save-"+UUID().uuidString
        let descriptor = openat(parent,temp,O_WRONLY | O_CLOEXEC | O_CREAT | O_EXCL,0o600)
        guard descriptor >= 0 else {throw WorkbenchError("无法在所选位置创建临时文件。")}
        var published = false
        defer {if !published {_ = unlinkat(parent,temp,0)}}
        let file = FileHandle(fileDescriptor:descriptor,closeOnDealloc:true)
        try file.write(contentsOf:data)
        if executable,fchmod(descriptor,0o700) != 0 {throw WorkbenchError("所选位置不支持可执行脚本。")}
        try file.synchronize()
        var onDisk = stat()
        guard fstat(descriptor,&info) == 0,fstatat(parent,temp,&onDisk,AT_SYMLINK_NOFOLLOW) == 0,
              onDisk.st_ino == info.st_ino,onDisk.st_size == data.count,onDisk.st_nlink == 1,
              onDisk.st_mode & S_IFMT == S_IFREG else {throw WorkbenchError("临时文件已发生变化。")}
        try file.close()
        try Task.checkCancellation()
        guard renameatx_np(parent,temp,parent,url.lastPathComponent,UInt32(RENAME_EXCL)) == 0 else {
            throw WorkbenchError("无法安全保存，可能已有同名文件。请使用新的名称。")
        }
        published = true
    }
}
