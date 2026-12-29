// SPDX-License-Identifier: MPL-2.0
import Foundation

// Only this bundle's first-party, signed window adapter is eligible. Neither
// a game profile nor the custom JVM editor can select an agent or a path.
enum GameWindowBridge {
    static func options(title:String,maximize:Bool) throws -> String {
        guard title.utf16.count <= 256,title.rangeOfCharacter(from:.controlCharacters) == nil else {
            throw WorkbenchError("游戏窗口标题过长或含有控制字符。")
        }
        return (maximize ? "1,":"0,") + Data(title.utf8).base64EncodedString()
    }

    static func apply(_ plan:LaunchPlan,title:String,maximize:Bool) throws -> LaunchPlan {
        guard !title.isEmpty || maximize else {return plan}
        let adapter = Package.resources.appendingPathComponent("GameWindow.dylib")
        let info = try? adapter.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey])
        guard info?.isRegularFile == true,info?.isSymbolicLink == false,
              !adapter.path.contains("="),adapter.path.rangeOfCharacter(from:.controlCharacters) == nil else {
            throw WorkbenchError("无法加载启动器内置的窗口组件，请检查应用包，或关闭标题与最大化设置。")
        }
        let argument = "-agentpath:"+adapter.path+"="+(try options(title:title,maximize:maximize))
        return LaunchPlan(java:plan.java,workingDirectory:plan.workingDirectory,scratch:plan.scratch,
                          arguments:[argument]+plan.arguments,legacyJava8:plan.legacyJava8)
    }
}
