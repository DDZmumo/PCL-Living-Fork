// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor enum PresentationChecks {
    final class State:ObservableObject {
        @Published var checked = false
        @Published var selection = 0
        @Published var clicks = 0
    }
    static func run(_ bridge:SchematicModel,out:URL) async throws {
        let check = WorkbenchTests.require
        try check(RowSelection(visible:[],selected:[]) == .none &&
                  RowSelection(visible:["one","two"],selected:["one"]) == .partial &&
                  RowSelection(visible:["one"],selected:["one"]) == .all,"资源选择的三种状态")
        var prefs = Preferences()
        prefs.hiddenNavigation = [Preferences.navigationKey(SettingsPane.launch),Preferences.navigationKey(SectionID.download)]
        let saved = try JSONDecoder().decode(Preferences.self,from:JSONEncoder().encode(prefs))
        let first = saved.sidebar(SettingsPane.self).first
        try check(first?.item == .java && first?.heading == "游戏","隐藏首行后保留组标题")
        try check(!saved.isVisible(SectionID.download) && saved.isVisible(SettingsPane.appearance),"导航显隐与恢复设置入口")
        let start = ScrollFade(offset:-12,remaining:600)
        let half = ScrollFade(offset:40,remaining:40)
        try check(start.top==0 && start.bottom==1 && half.top==0.5 && half.bottom==0.5,"滚动渐隐距离和回弹")
        let stops = half.mask(height:94).stops
        try check(stops.count==18 && stops.first?.location==0 && stops.last?.location==1 &&
                  stops.map(\.location)==stops.map(\.location).sorted(),"紧凑窗口边缘渐隐")
        try check(bridge.palette.count>=7 && bridge.dimensions=="17 × 9 × 13","投影尺寸和材料")
        let width:CGFloat = 510, height:CGFloat = 404
        let origin = (NSScreen.screens.map(\.frame.minX).min() ?? 0)-width-128
        let window = WorkbenchWindow(frame:NSRect(x:origin,y:0,width:width,height:height))
        defer {window.orderOut(nil);window.contentView = nil}
        let palette = WorkbenchStyle(dark:false,glass:true,motion:false,strength:0.86)
        let sample = VStack(alignment:.leading,spacing:12) {
            Label("山谷廊桥.schem",systemImage:"cube.transparent").font(.headline)
            SchematicContents(model:bridge)
        }.padding(20).frame(width:width,height:height).background(palette.paper)
            .foregroundStyle(palette.ink).environment(\.workbench,palette).environment(\.colorScheme,.light)
        let view = NSHostingView(rootView:sample)
        window.contentView = view
        window.orderBack(nil)
        window.layoutIfNeeded()
        try await Task.sleep(for:.milliseconds(500))
        view.layoutSubtreeIfNeeded()
        guard let bitmap = view.bitmapImageRepForCachingDisplay(in:view.bounds) else {throw WorkbenchError("无法取得投影视图")}
        view.cacheDisplay(in:view.bounds,to:bitmap)
        let folder = out.appendingPathComponent("Previews")
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
        let image = bitmap.representation(using:.png,properties:[:]) ?? Data()
        try check(image.count > 12000,"投影视图非空")
        try image.write(to:folder.appendingPathComponent("schematic-preview.png"))
        let state = State()
        let panel = NSHostingView(rootView:ControlPanel(state:state).environment(\.workbench,palette))
        window.contentView = panel
        window.setContentSize(.init(width:360,height:160))
        window.layoutIfNeeded()
        try await Task.sleep(for:.milliseconds(180))
        func click(_ x:CGFloat,_ y:CGFloat) async throws {
            let position = panel.convert(NSPoint(x:x,y:panel.isFlipped ? y:panel.bounds.height-y),to:nil)
            for type in [NSEvent.EventType.leftMouseDown,.leftMouseUp] {
                guard let event = NSEvent.mouseEvent(with:type,location:position,modifierFlags:[],
                                                      timestamp:ProcessInfo.processInfo.systemUptime,
                                                      windowNumber:window.windowNumber,context:nil,eventNumber:1,
                                                      clickCount:1,pressure:type == .leftMouseDown ? 1:0)
                else {throw WorkbenchError("无法创建测试窗口事件")}
                window.sendEvent(event)
            }
            try await Task.sleep(for:.milliseconds(90))
        }
        try await click(90,40)
        try check(state.checked,"复选框点击")
        try await click(270,40)
        try check(state.clicks==1,"普通按钮执行一次")
        try await click(270,120)
        try check(state.selection==1,"分段选择点击")
        try await click(90,40)
        try await click(270,40)
        try check(!state.checked && state.clicks==1,"取消勾选和禁用按钮拦截")
        print("PASS native checkbox, segmented selection, disabled actions, scroll edges and schematic Canvas")
    }

    private struct ControlPanel:View {
        @ObservedObject var state:State
        var body:some View {
            VStack(spacing:0) {
                HStack(spacing:0) {
                    Toggle("测试选项",isOn:$state.checked).toggleStyle(WorkbenchCheckBox()).frame(width:180)
                    Action(title:"执行"){state.clicks += 1}.disabled(!state.checked).frame(width:180)
                }.frame(height:80)
                WorkbenchSegments(title:"页面",selection:$state.selection,entries:[(0,"详情"),(1,"材料")])
                    .frame(width:360,height:80)
            }
        }
    }
}
