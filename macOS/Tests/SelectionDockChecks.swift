// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

@MainActor enum SelectionDockChecks {
    private final class Events {
        var bounds = CGRect.zero
        var taps:[String] = []
    }

    static func run() async throws {
        func row(_ name:String,locked:Bool = false,directory:Bool = false)->ManagedEntry {
            let file = LocalInventory.Entry(id:name,detail:"",date:"",stamp:"s",directory:directory,size:10,icon:nil)
            let project = Project(id:"x",title:name,author:"",summary:"",kind:"mod",downloads:0)
            let match = ResourceMatches.Match(file:name,stamp:"s",current:"1",project:project,latest:"2",revision:"new")
            return ManagedEntry(file:file,mod:nil,world:nil,match:match,key:name,locked:locked,favorite:false)
        }
        let plain = row("a.jar"), locked = row("b.jar.disabled",locked:true)
        let single = SelectionBatch(files:[plain],kind:.mods,writable:true)
        let mixed = SelectionBatch(files:[plain,locked],kind:.mods,writable:true)
        let disabled = SelectionBatch(files:[locked],kind:.mods,writable:true)
        let check = WorkbenchTests.require
        let code = try FavoriteShareCode.encode(["P7dR8mSH","cf:43210"])
        let ids = try JSONDecoder().decode([String].self,from:Data(code.utf8))
        try check(Set(ids) == ["P7dR8mSH","43210"],"保留跨平台收藏编号")
        try check((try? FavoriteShareCode.encode(["123"])) == nil,"不导出会被误认的平台编号")
        try check(single.status == "已选择 1 个文件" && single.items.map(\.title) == ["更新","锁定","启用","禁用","删除"],"普通模组选择条")
        try check(single.items.filter(\.enabled).map(\.title) == ["更新","锁定","禁用","删除"],"已启用的 Mod 不能重复启用")
        try check(mixed.items.map(\.title) == ["更新","锁定","解锁","启用","禁用","删除"] && mixed.items.allSatisfy(\.enabled),"混合锁与启用状态")
        try check(disabled.items.filter(\.enabled).map(\.title) == ["解锁","启用","删除"],"已锁定文件与可用操作")
        try check(SelectionBatch(files:[plain],kind:.mods,writable:false).items.allSatisfy{!$0.enabled},"忙时不允许改动")
        let pack = SelectionBatch(files:[plain,locked],kind:.packs,writable:true)
        try check(pack.items.map(\.title) == ["更新","锁定","解锁","导出","删除"],"资源包操作条")
        let world = SelectionBatch(files:[row("world",directory:true)],kind:.worlds,writable:true)
        try check(world.items.map(\.title) == ["导出","删除"],"存档选择条")
        for key in ["Update","Lock","Unlock","Enable","Disable","Delete","Cancel"] {
            try check(SidebarGlyph.image(for:"Dock"+key) != nil,"选择栏图标 "+key)
        }
        for width:CGFloat in [720,558,370] {
            let log = Events()
            let actions = single.items.map {item in
                DockAction(item.title,item.symbol,enabled:item.enabled,danger:item.kind == .delete){log.taps.append(item.title)}
            }
            let dock = SelectionDock(status:single.status,count:1,actions:actions){log.taps.append("取消选择")}
                .background(GeometryReader {proxy in
                    Color.clear.onAppear {log.bounds = proxy.frame(in:.named("dock"))}
                        .onChange(of:proxy.frame(in:.named("dock"))) {log.bounds = $0}
                })
                .frame(width:width,height:72).coordinateSpace(name:"dock")
                .environment(\.workbench,WorkbenchStyle(dark:true,glass:false,motion:false,strength:0.86))
            let left = NSScreen.screens.map(\.frame.minX).min() ?? 0
            let window = WorkbenchWindow(frame:CGRect(x:left-1100,y:0,width:width,height:72))
            window.isMovableByWindowBackground = false
            let content = NSHostingView(rootView:dock)
            window.contentView = content
            window.orderBack(nil)
            defer {window.orderOut(nil);window.contentView=nil}
            window.layoutIfNeeded()
            try await Task.sleep(for:.milliseconds(160))
            let rect = log.bounds
            try check(abs(rect.midX-width/2)<1 && rect.width<width && abs(rect.height-44)<1,"单行居中，按钮不溢出 \(width) \(rect)")
            if width == 720 {try check(rect.width > 550 && rect.width < 625,"完整密度尺寸 \(rect)")}
            if width == 370 {try check(rect.width<260,"窄窗口显示图标")}
            func click(_ x:CGFloat) async throws {
                for type in [NSEvent.EventType.leftMouseDown,.leftMouseUp] {
                    let event = NSEvent.mouseEvent(with:type,location:NSPoint(x:x,y:36),modifierFlags:[],
                        timestamp:ProcessInfo.processInfo.systemUptime,windowNumber:window.windowNumber,
                        context:nil,eventNumber:1,clickCount:1,pressure:1)!
                    window.sendEvent(event)
                    try await Task.sleep(for:.milliseconds(45))
                }
            }
            if width == 370 {
                try await click(rect.maxX-7-15-9-3*30)
                try check(log.taps.isEmpty,"纯图标模式启用按钮禁用")
                try await click(rect.maxX-7-15-9-2*30)
                try check(log.taps == ["禁用"],"纯图标禁用操作可点")
            }
            try await click(rect.maxX-22)
            try check(log.taps.last == "取消选择","取消选择始终在最右侧")
            print("PASS dock",width,rect)
        }
        try await verifyScrollClearance()
    }

    private final class Visibility:ObservableObject {
        @Published var selected=false
    }
    private struct TallList:View {
        @ObservedObject var state:Visibility
        var body:some View {
            StackPage {
                Color.clear.frame(height:820)
                if state.selected {
                    Color.clear.frame(height:0)
                        .preference(key:ResourceDock.self,value:AnyView(Color.red.frame(width:250,height:44)))
                }
            }
        }
    }
    private static func verifyScrollClearance() async throws {
        let left=NSScreen.screens.map(\.frame.minX).min() ?? 0
        let window=WorkbenchWindow(frame:CGRect(x:left-1000,y:0,width:490,height:352))
        let state=Visibility()
        let view=NSHostingView(rootView:TallList(state:state))
        window.contentView=view
        window.setContentSize(.init(width:490,height:352))
        window.orderBack(nil)
        defer {window.orderOut(nil);window.contentView=nil}
        func scroll(_ parent:NSView)->NSScrollView? {
            if let found=parent as? NSScrollView {return found}
            for child in parent.subviews {if let found=scroll(child) {return found}}
            return nil
        }
        func height() async throws ->CGFloat {
            window.layoutIfNeeded()
            try await Task.sleep(for:.milliseconds(190))
            view.layoutSubtreeIfNeeded()
            guard let value=scroll(view) else {throw WorkbenchError("没有找到资源列表滚动区。")}
            return value.frame.height
        }
        let original=try await height()
        state.selected=true
        let reserved=try await height()
        state.selected=false
        let restored=try await height()
        try WorkbenchTests.require(abs(original-reserved-68)<1 && abs(restored-original)<1,
                                   "紧凑列表须为选择条留出 44 + 18 + 6 点，取消后恢复")
        print("PASS selection dock avoids the last row and restores the scroll viewport")
    }
}
