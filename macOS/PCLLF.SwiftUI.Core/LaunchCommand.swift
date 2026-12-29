// SPDX-License-Identifier: MPL-2.0
import Foundation
import CryptoKit
import Darwin

struct LaunchCommand:Codable,Equatable {
    let path:String
    private let identity:Identity
    var arguments = ""
    var wait = true

    private struct Identity:Codable,Equatable {
        let device:Int32
        let inode:UInt64
        let hash:Data
    }

    static func absolutePath(_ url:URL)->String {
        let path = url.standardizedFileURL.path
        if path.hasPrefix("/var/") || path.hasPrefix("/tmp/") {return "/private"+path}
        return path
    }

    init(selecting url:URL,root:URL) throws {
        path = Self.absolutePath(url)
        identity = try Self.measure(path,root:root)
    }

    private static func measure(_ path:String,root:URL) throws -> Identity {
        let filename = URL(fileURLWithPath:path).lastPathComponent.lowercased()
        guard path.hasPrefix("/"),path.rangeOfCharacter(from:.controlCharacters) == nil,
              !path.hasPrefix(absolutePath(root)+"/"),
              !["sh","bash","dash","zsh","ksh","fish","osascript","env","xargs","perl","ruby","node","java","jshell"].contains(filename),
              !filename.hasPrefix("python") else {
            throw WorkbenchError("请直接选择游戏目录之外的可执行文件。不能选择命令解释器或在游戏目录内执行脚本。")
        }
        let descriptor = open(path,O_RDONLY | O_CLOEXEC | O_NOFOLLOW_ANY | O_NONBLOCK)
        guard descriptor >= 0 else {throw WorkbenchError("启动前命令指定的文件已移动、不可读或包含链接。请重新选择。")}
        let file = FileHandle(fileDescriptor:descriptor,closeOnDealloc:true)
        defer {try? file.close()}
        var info = stat()
        guard fstat(descriptor,&info) == 0,info.st_mode & S_IFMT == S_IFREG,info.st_mode & 0o022 == 0,
              info.st_size > 0,info.st_size <= 64 * 1024 * 1024,access(path,X_OK) == 0 else {
            throw WorkbenchError("请选择不超过 64 MiB 的可执行文件，且不能允许其他用户或群组修改。")
        }
        var hash = SHA256()
        var count = 0
        while let bytes = try file.read(upToCount:65536),!bytes.isEmpty {
            try Task.checkCancellation()
            count += bytes.count
            guard count <= info.st_size else {throw WorkbenchError("读取期间命令文件已变更。")}
            hash.update(data:bytes)
        }
        guard count == info.st_size else {throw WorkbenchError("读取期间命令文件已变更。")}
        return Identity(device:info.st_dev,inode:info.st_ino,hash:Data(hash.finalize()))
    }

    func checkIdentity(root:URL) throws {
        guard try Self.measure(path,root:root) == identity else {
            throw WorkbenchError("启动前命令指定的文件已被替换或修改。请重新选择并确认。")
        }
    }

    func values(_ markers:[String:String]) throws -> [String] {
        try LaunchText.arguments(arguments).map {text in
            // No downloaded names or login fields are substituted into a
            // program invocation. Directory markers must occupy a whole value.
            if text.contains("{") || text.contains("}") {
                guard ["{minecraft}","{version_path}","{version_indie}","{java}"].contains(text),
                      let path = markers[text],path.hasPrefix("/") else {
                    throw WorkbenchError("启动前命令只能将目录标记用作单独的参数。")
                }
                return path
            }
            return text
        }
    }

    func run(root:URL,markers:[String:String]) async throws {
        let values = try values(markers)
        try checkIdentity(root:root)
        try Task.checkCancellation()
        let process = Process()
        process.executableURL = URL(fileURLWithPath:path)
        process.arguments = values
        process.currentDirectoryURL = root
        var environment = ProcessInfo.processInfo.environment.filter {["HOME","USER","LOGNAME","LANG","LC_CTYPE"].contains($0.key)}
        environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin"
        process.environment = environment
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        do {try process.run()} catch {throw WorkbenchError("无法运行已确认的启动前命令。请检查文件及其执行权限。")}
        guard wait else {return}
        do {
            while process.isRunning {try await Task.sleep(for:.milliseconds(75))}
        } catch {
            if process.isRunning {
                process.terminate()
                Task.detached {
                    try? await Task.sleep(for:.seconds(2))
                    if process.isRunning {_ = kill(process.processIdentifier,SIGKILL)}
                }
            }
            throw CancellationError()
        }
        guard process.terminationStatus == 0 else {
            throw WorkbenchError("启动前命令执行失败（退出码 \(process.terminationStatus)），已停止启动。")
        }
    }
}
