// SPDX-License-Identifier: MPL-2.0
#if WORKBENCH_CHECKS
import SwiftUI
import AppKit

@MainActor enum LiquidGlassChecks {
    private final class Sensor {var active:Bool?}
    static func run(_ directory:URL) async throws {
        _ = NSApplication.shared
        let folder = directory.appendingPathComponent("Liquid-"+UUID().uuidString)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:false)
        let store = WorkbenchStore(storage:ProfileStorage(directory:folder),service:AccountService(clientID:""))
        let sensor = Sensor()
        let window = WorkbenchWindow(frame:NSRect(x:0,y:0,width:1080,height:660))
        let view = NSHostingView(rootView:WorkbenchView().environmentObject(store)
            .onPreferenceChange(LiquidProbe.self) {sensor.active=$0})
        window.contentView = view
        defer {window.contentView=nil;try? FileManager.default.removeItem(at:folder)}
        func verify(_ expected:Bool,_ condition:String) async throws {
            window.layoutIfNeeded()
            for _ in 0..<100 {
                view.layoutSubtreeIfNeeded()
                if sensor.active == expected && !store.scanning && !store.readingAccounts {return}
                try await Task.sleep(for:.milliseconds(30))
            }
            throw WorkbenchError("Liquid Glass 检查失败 · "+condition)
        }
        let allowed = LiquidGlass.available && !NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency &&
            !NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast
        try await verify(allowed,"系统可用性")
        store.settings.liquidGlass = false
        try await verify(false,"手动关闭")
        store.settings.liquidGlass = true
        try await verify(allowed,"手动开启")
        store.settings.visualPreset = .performance
        try await verify(false,"性能模式")
        store.settings.visualPreset = .balanced
        try await verify(allowed,"恢复视觉效果")
        store.settings.material = false
        try await verify(false,"关闭磨砂")
        var enabled = Preferences()
        enabled.liquidGlass = true
        guard !LiquidGlass.allowsMaterial(enabled,reducedTransparency:true,increasedContrast:false),
              !LiquidGlass.allowsMaterial(enabled,reducedTransparency:false,increasedContrast:true) else {
            throw WorkbenchError("未遵循系统减少透明度或增强对比度")
        }
        print("PASS Liquid Glass live view selection, preference changes, performance and accessibility")
    }
}
#endif
