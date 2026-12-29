// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

/// A non-interactive build can have a different security session from the
/// signed application. Launch the very same bundle via Launch Services once.
/// Only a non-secret acknowledgement is written to disk. The credential is
/// passed through a private FIFO which is unlinked before the first byte.
enum LocalBuildSession {
    static let receiver="--receive-local-curseforge"
    private static let failure=WorkbenchError("请在已登录的 Mac 桌面会话中运行本地构建。")

    static func provision(_ value:String) throws {
        let bundle=Bundle.main.bundleURL
        guard bundle.pathExtension=="app",Bundle.main.bundleIdentifier=="org.pcllf.workbench.macos",
              Bundle.main.executableURL?.resolvingSymlinksInPath()==bundle
                .appendingPathComponent("Contents/MacOS/Workbench").resolvingSymlinksInPath()
        else {throw failure}

        let files=FileManager.default
        let folder=files.temporaryDirectory.appendingPathComponent("PCLLF-Build-"+UUID().uuidString,isDirectory:true)
        try files.createDirectory(at:folder,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        defer {try? files.removeItem(at:folder)}
        let pipe=folder.appendingPathComponent("input")
        let result=folder.appendingPathComponent("result")
        guard mkfifo(pipe.path,0o600)==0 else {throw failure}
        var expected=stat()
        guard lstat(pipe.path,&expected)==0,expected.st_mode & S_IFMT == S_IFIFO,expected.st_uid==getuid(),
              expected.st_mode & 0o077==0,expected.st_nlink==1 else {throw failure}

        let openApp=Process()
        openApp.executableURL=URL(fileURLWithPath:"/usr/bin/open")
        openApp.arguments=["-n","-g","-W","--stdin",pipe.path,"--stdout",result.path,
                           "--stderr","/dev/null",bundle.path,"--args",receiver]
        openApp.standardInput=FileHandle.nullDevice
        openApp.standardOutput=FileHandle.nullDevice
        openApp.standardError=FileHandle.nullDevice
        try openApp.run()
        defer {if openApp.isRunning {openApp.terminate()}}
        let deadline=ProcessInfo.processInfo.systemUptime+30
        var delivered=false
        while openApp.isRunning && ProcessInfo.processInfo.systemUptime<deadline {
            if !delivered {
                let descriptor=Darwin.open(pipe.path,O_WRONLY|O_CLOEXEC|O_NOFOLLOW|O_NONBLOCK)
                if descriptor>=0 {
                    defer {Darwin.close(descriptor)}
                    var opened=stat()
                    guard fstat(descriptor,&opened)==0,opened.st_dev==expected.st_dev,opened.st_ino==expected.st_ino,
                          opened.st_mode & S_IFMT == S_IFIFO,opened.st_nlink==1,
                          unlink(pipe.path)==0,fcntl(descriptor,F_SETNOSIGPIPE,1)==0 else {throw failure}
                    let bytes=Data(value.utf8)
                    guard bytes.withUnsafeBytes({Darwin.write(descriptor,$0.baseAddress,bytes.count)})==bytes.count
                    else {throw failure}
                    delivered=true
                } else if errno != ENXIO && errno != EINTR {throw failure}
            }
            Thread.sleep(forTimeInterval:0.05)
        }
        guard delivered,!openApp.isRunning,openApp.terminationStatus==0 else {throw failure}
        // Application shutdown and the acknowledgement can be observed in
        // either order. Always require an explicit verified read-back.
        for _ in 0..<40 {
            if (try? Data(contentsOf:result))==Data("Keychain OK\n".utf8) {return}
            Thread.sleep(forTimeInterval:0.05)
        }
        throw failure
    }
}
