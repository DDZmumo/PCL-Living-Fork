// SPDX-License-Identifier: MPL-2.0
import Foundation

// Per-instance values never copy login identities, private paths outside Java, or global folders.
struct InstanceOptions:Codable,Equatable,Sendable {
    var ram:Int, width:Int, height:Int
    var launchAutoRam:Bool, fullScreen:Bool, closeOnLaunch:Bool
    var autoRepair:Bool
    var customJVMArguments:String
    var garbageCollector:Int
    init(_ p:Preferences) {
        ram = p.ram;width = p.width;height = p.height
        launchAutoRam = p.launchAutoRam
        fullScreen = p.fullScreen;closeOnLaunch = p.closeOnLaunch
        autoRepair = p.autoRepair;customJVMArguments = p.customJVMArguments
        garbageCollector = p.garbageCollector
    }
    func apply(_ p:inout Preferences){
        p.ram = max(1024,min(Preferences.maxRAM,ram))
        p.width = max(640,min(width,7680));p.height = max(480,min(height,4320))
        p.launchAutoRam = launchAutoRam
        p.fullScreen = fullScreen;p.closeOnLaunch = closeOnLaunch
        p.autoRepair = autoRepair;p.customJVMArguments = customJVMArguments;p.garbageCollector = garbageCollector
    }
}
extension Preferences {
    func forInstance(_ id:String?) -> Self {
        guard let id else {return self}
        var value = self
        perInstance[id]?.apply(&value)
        if let java = instanceJava[id] {value.customJava = java}
        return value
    }
    func isolated(loader:Loader,type:String) -> Bool {
        guard isolation else {return false}
        switch isolationMode {
        case 1:return loader != .vanilla
        case 2:return type != "release"
        case 3:return loader != .vanilla || type != "release"
        default:return true
        }
    }
    // PageSetupLaunch defines the default for new installations. Existing versions
    // keep their own game folders, even after that default has been changed.
    mutating func rememberFolders(_ items:[Instance]) {
        for item in items where item.origin == .owned && instanceIsolation[item.id] == nil {
            instanceIsolation[item.id] = item.versionFolder.standardizedFileURL.path == item.game.standardizedFileURL.path
        }
    }
    func javaArguments(major:Int) throws -> [String] {
        var values:[String] = []
        switch garbageCollector {
        case 0 where major >= 17:values = ["-XX:+UseZGC"]
        case 1 where major >= 21:values = major <= 23 ? ["-XX:+UseZGC","-XX:+ZGenerational"]:["-XX:+UseZGC"]
        case 2:values = ["-XX:+UseG1GC"]
        case 3:values = ["-XX:+UseG1GC","-XX:MaxGCPauseMillis=100","-XX:+ParallelRefProcEnabled"]
        default: break
        }
        guard customJVMArguments.utf8.count <= 4096 else {throw Issue("虚拟机参数过长。")}
        for substring in customJVMArguments.split(whereSeparator:\.isWhitespace) {
            let arg = String(substring)
            guard arg.range(of:#"^(-XX:[+-]?[A-Za-z][a-zA-Z0-9]+(=[0-9]+[kKmMgG]?)?|-Xss[0-9]+[kKmMgG]?|-D[a-zA-Z0-9._-]+=[a-zA-Z0-9._-]+|-ea|-da)$"#,options:.regularExpression) != nil else {
                throw Issue("请检查 Java 虚拟机参数。支持常规 -XX 内存选项、-Xss、-D 属性和断言开关。")
            }
            values.append(arg)
        }
        return values
    }
}
