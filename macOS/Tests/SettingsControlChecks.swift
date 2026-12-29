// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor enum SettingsControlChecks {
    // Exercise the inactive test window without activating the application.
    private final class Host:NSHostingView<Fixture> {
        override func acceptsFirstMouse(for event:NSEvent?) -> Bool {true}
    }
    private final class Values:ObservableObject {
        @Published var enabled = true
        @Published var switched = false
        @Published var number = 50.0
    }

    private struct Fixture:View {
        @ObservedObject var values:Values
        var body:some View {
            VStack(spacing:0) {
                Toggle("测试开关",isOn:$values.switched).labelsHidden().toggleStyle(GlassSwitch())
                    .frame(width:258,height:40)
                SettingsSlider(title:"测试滑动条",value:$values.number,range:0...100,step:1,display:"\(Int(values.number))")
                    .frame(width:258,height:38)
            }.disabled(!values.enabled)
                .environment(\.workbench,WorkbenchStyle(dark:false,glass:false,motion:false,strength:1))
        }
    }

    static func run() async throws {
        let vendors = JavaVendorGroup.groups([
            Runtime(path:"/a",version:"17",major:17,vendor:"Eclipse Adoptium"),
            Runtime(path:"/b",version:"25",major:25,vendor:"eclipse adoptium"),
            Runtime(path:"/c",version:"21",major:21),
            Runtime(path:"/d",version:"21",major:21,vendor:"Zulu")
        ])
        try WorkbenchTests.require(vendors.count == 3 && vendors.first?.items.map(\.major) == [25,17] &&
                                   vendors.last?.name == "未知供应商","按实际 Java 供应商合并版本和未知来源")
        let scale = SettingsSlider.Scale(range:1...41,step:2)
        try WorkbenchTests.require(scale.snap(6.4) == 7 && scale.snap(0) == 1 && scale.snap(90) == 41,"滑动条步进和边界")
        try WorkbenchTests.require(!SettingsSlider.Scale(range:0...0,step:1).valid,"空范围停用")
        try WorkbenchTests.require(GlassSwitch.progress(false,travel:10) == 0.5 &&
                                   !GlassSwitch.target(false,travel:5,vertical:0) &&
                                   !GlassSwitch.target(false,travel:0,vertical:18),"开关拖动、回弹和取消")

        _ = NSApplication.shared
        let values = Values()
        let left = NSScreen.screens.map(\.frame.minX).min() ?? 0
        let window = WorkbenchWindow(frame:NSRect(x:left-600,y:40,width:258,height:78))
        window.isMovableByWindowBackground = false
        let view = Host(rootView:Fixture(values:values))
        window.contentView = view
        window.orderBack(nil)
        defer {window.orderOut(nil);window.contentView = nil}
        func settle() async throws {
            window.layoutIfNeeded()
            try await Task.sleep(for:.milliseconds(50))
            view.layoutSubtreeIfNeeded()
        }
        // Events stay local to this offscreen test window.
        func mouse(_ type:NSEvent.EventType,_ x:CGFloat,_ y:CGFloat) async throws {
            let event = NSEvent.mouseEvent(with:type, location:NSPoint(x:x,y:y),modifierFlags:[],
                                           timestamp:ProcessInfo.processInfo.systemUptime,
                                           windowNumber:window.windowNumber,context:nil,eventNumber:0,clickCount:1,pressure:1)!
            window.sendEvent(event)
            try await settle()
        }
        try await settle()
        try await mouse(.leftMouseDown,129,58)
        try await mouse(.leftMouseUp,129,58)
        try WorkbenchTests.require(values.switched,"点击开关")
        try await mouse(.leftMouseDown,139,58)
        try await mouse(.leftMouseDragged,118,58)
        try WorkbenchTests.require(values.switched,"开关拖动期间不提前提交")
        try await mouse(.leftMouseUp,118,58)
        try WorkbenchTests.require(!values.switched,"开关拖动释放只提交一次")
        try await mouse(.leftMouseDown,107,19)
        try WorkbenchTests.require(values.number == 50,"按住滑块边缘不跳动")
        try await mouse(.leftMouseDragged,152,19)
        try await mouse(.leftMouseUp,152,19)
        try WorkbenchTests.require(values.number == 75,"拖动保持抓取偏移")
        try await mouse(.leftMouseDown,55,19)
        try await mouse(.leftMouseUp,55,19)
        try WorkbenchTests.require(values.number == 25,"点击轨道定位")
        values.enabled = false
        try await settle()
        try await mouse(.leftMouseDown,129,58)
        try await mouse(.leftMouseUp,129,58)
        try await mouse(.leftMouseDown,180,19)
        try await mouse(.leftMouseUp,180,19)
        try WorkbenchTests.require(!values.switched && values.number == 25,"禁用的控件保持原值")
        print("PASS SwiftUI switch and slider clicks, drag thresholds, thumb offset and disabled state")
    }
}
