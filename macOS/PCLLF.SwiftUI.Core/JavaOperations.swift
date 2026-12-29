// SPDX-License-Identifier: MPL-2.0
import AppKit
import Darwin

extension Runtime {
    var native:Bool {architecture == nil || architecture == "arm64"}
    var archLabel:String {native ? "ARM64":"Intel x64"}
    var kindLabel:String {(packageType ?? "jre").uppercased()}
    func managed(in runtime:URL)->Bool {
        let prefix = LaunchCommand.absolutePath(runtime)+"/"
        guard path.hasPrefix(prefix) else {return false}
        return String(path.dropFirst(prefix.count)).range(
            of:#"^java-[0-9]{1,2}-(?:[a-f0-9]{32}|[a-f0-9]{40}(?:-[a-f0-9]{32})?)/jre\.bundle/Contents/Home/bin/java$"#,
            options:.regularExpression) != nil
    }
}

extension Preferences {
    mutating func registerJava(_ item:Runtime,makeDefault:Bool) {
        var imports = javaImports ?? []
        if !imports.contains(item.path) {imports.append(item.path)}
        javaImports = imports
        javaHidden?.remove(item.path)
        if makeDefault && item.native {defaultJava = item.path}
    }
    mutating func removeJava(_ path:String,uninstalled:Bool) {
        if uninstalled {
            javaImports?.removeAll{$0 == path}
            javaHidden?.remove(path)
        } else {
            var ignored = javaHidden ?? []
            ignored.insert(path)
            javaHidden = ignored
        }
        javaPriority?.removeAll{$0 == path}
        if defaultJava == path {defaultJava = ""}
        for (key,var option) in overrides where option.java == path {
            option.java = nil
            overrides[key] = option == InstanceSettings() ? nil:option
        }
    }
    mutating func moveJava(_ item:Runtime,by offset:Int,available:[Runtime]) {
        var order = available.filter(\.native).map(\.path)
        guard let index = order.firstIndex(of:item.path),order.indices.contains(index+offset) else {return}
        order.swapAt(index,index+offset)
        let unavailable = (javaPriority ?? []).filter{!order.contains($0)}
        javaPriority = order+unavailable
    }
}

struct JavaRemoval:Decodable {
    let path:String
    let device:UInt32
    let inode:UInt64

    func target(_ item:Runtime,root:URL) throws -> URL {
        let folder = URL(fileURLWithPath:path,isDirectory:true)
        var info = stat()
        guard item.managed(in:root),LaunchCommand.absolutePath(folder.deletingLastPathComponent()) == LaunchCommand.absolutePath(root),
              item.path == path+"/jre.bundle/Contents/Home/bin/java",
              LaunchCommand.absolutePath(folder.resolvingSymlinksInPath()) == path,
              lstat(path,&info) == 0,info.st_mode & S_IFMT == S_IFDIR,info.st_ino == inode,
              UInt32(bitPattern:info.st_dev) == device else {
            throw WorkbenchError("运行环境的目录已更换，请重新扫描后再试。")
        }
        return folder
    }
}

extension WorkbenchStore {
    func importJava(_ file:URL) {
        guard !locked,!preview,!scanning else {return}
        let selected = LaunchCommand.absolutePath(file.resolvingSymlinksInPath())
        perform("验证 Java") { [self] _ in
            let runtime:Runtime = try await Core.call(.runtime,["action":"inspect","path":selected])
            let gameFolders = libraryFolders.map {folder in
                folder.path.isEmpty ? storage.defaultRoot:URL(fileURLWithPath:folder.path,isDirectory:true)
            }
            guard !gameFolders.contains(where:{runtime.path.hasPrefix(LaunchCommand.absolutePath($0)+"/versions/")}) else {
                throw WorkbenchError("不能从导入的游戏实例中选择 Java，请使用独立安装的运行环境。")
            }
            settings.registerJava(runtime,makeDefault:true)
            refresh()
            return runtime.native ? "已导入并选用 Java \(runtime.version)":"已导入 Intel Java，仅供管理，不会用于 ARM64 游戏"
        }
    }
    func removeJava(_ runtime:Runtime,uninstall:Bool) {
        guard !locked,!preview,!scanning,scan.runtimes.contains(where:{$0.id == runtime.id && $0.stamp == runtime.stamp}) else {return}
        if !uninstall {
            settings.removeJava(runtime.path,uninstalled:false)
            refresh()
            show("已从列表移除，磁盘文件已保留")
            return
        }
        guard let stamp = runtime.stamp,runtime.managed(in:storage.runtime) else {return}
        let root = storage.runtime
        perform("卸载 Java \(runtime.version)",cancellable:false) { [self] _ in
            let removal:JavaRemoval = try await Core.call(.runtime,[
                "root":root.path,"action":"removal","path":runtime.path,"stamp":stamp])
            let package = try removal.target(runtime,root:root)
            try FileManager.default.trashItem(at:package,resultingItemURL:nil)
            settings.removeJava(runtime.path,uninstalled:true)
            refresh()
            return "已将 Java \(runtime.version) 移到废纸篓"
        }
    }
    func downloadRuntime(_ package:JavaPackage) {
        guard !preview,!exclusiveBusy else {return}
        let root = storage.runtime
        perform("下载 "+package.title+" "+package.version,kind:.transfer,key:package.taskKey) { [self] report in
            let file:JavaLocation = try await Core.call(.runtime,package.request(root),report:report)
            let result:Runtime = try await Core.call(.runtime,["action":"inspect","path":file.path])
            settings.registerJava(result,makeDefault:false)
            refresh()
            return "已安装 \(package.title) \(package.version) · \(result.archLabel)"
        }
    }
}
