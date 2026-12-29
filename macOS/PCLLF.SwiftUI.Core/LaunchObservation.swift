// SPDX-License-Identifier: MPL-2.0
import Foundation
import CoreGraphics

// Mirrors PCLCS LegacyWatcher.GameLog/ProgressUpdate for the process whose
// output we own. Watch all complete records before the bounded UI queue.
struct LaunchObservation:Sendable,Equatable {
    private(set) var level = 0
    private(set) var crashed = false
    var ready:Bool {level == 5 && !crashed}
    var fraction:Double {ready ? 0.95 : Double(min(3,level))/3*0.9}
    var caption:String {
        ["等待游戏窗口出现","已出现日志输出","游戏用户已设置","LWJGL 版本已确认","OpenAL 已加载","材质已加载"][level]
    }
    mutating func read(_ line:String) {
        guard !line.isEmpty,!line.contains("[CHAT]") else {return}
        if line.contains("Crash report saved to") || line.contains("This crash report has been saved to:") ||
            line.contains("Could not save crash report to") || line.contains("/ERROR]: Unable to launch") ||
            line.contains("An exception was thrown, the game will display an error screen and halt.") {
            crashed = true
        }
        if level < 1 {level = 1}
        if level < 2 && line.contains("Setting user:") {level = 2}
        else if level < 3 && line.range(of:"lwjgl version",options:.caseInsensitive) != nil {level = 3}
        else if level < 4 && (line.contains("OpenAL initialized") || line.contains("Starting up SoundSystem")) {level = 4}
        else if level < 5 && ((line.contains("Created") && line.contains("textures") && line.contains("-atlas")) ||
                             line.contains("Found animation info")) {level = 5}
    }
    static func isGameTitle(_ title:String) -> Bool {
        let name = title.trimmingCharacters(in:.whitespacesAndNewlines).lowercased()
        return name.hasPrefix("minecraft") && !name.contains("launcher") && !name.contains("console") &&
               !name.contains("hidden utility window")
    }
    static func hasWindow(pid:Int32,windowTitle:String? = nil) -> Bool {
        // Query metadata only. macOS may withhold window titles. Do not ask
        // for screen recording permission: wait for the game log in that case.
        guard pid > 0,let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly,.excludeDesktopElements],
                                                            kCGNullWindowID) as? [[String:Any]] else {return false}
        return list.contains { window in
            guard let owner = window[kCGWindowOwnerPID as String] as? NSNumber,owner.int32Value == pid,
                  (window[kCGWindowLayer as String] as? NSNumber)?.intValue == 0,
                  let name = window[kCGWindowName as String] as? String else {return false}
            return isGameTitle(name) || (!name.isEmpty && name == windowTitle)
        }
    }
}
