// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

#if !WORKBENCH_CHECKS
@main @MainActor
final class Launcher:NSObject,NSApplicationDelegate,NSWindowDelegate {
    private let store = WorkbenchStore()
    private var window:NSWindow!
    static func main() {
        let application = NSApplication.shared
        let launcher = Launcher()
        application.setActivationPolicy(.regular)
        application.delegate = launcher
        withExtendedLifetime(launcher) {application.run()}
    }

    func applicationDidFinishLaunching(_ notification:Notification) {
        let frame = NSRect(x:0,y:0,width:1080,height:660)
        let w = NSWindow(contentRect:frame,styleMask:[.titled,.closable,.miniaturizable,.resizable,.fullSizeContentView],
                         backing:.buffered,defer:false)
        window = w
        w.title = "PCL Living Fork"
        w.isReleasedWhenClosed = false
        w.titleVisibility = .hidden
        w.titlebarAppearsTransparent = true
        w.isOpaque = false
        w.hasShadow = true
        w.backgroundColor = .clear
        w.isMovableByWindowBackground = true
        w.contentView = NSHostingView(rootView:WorkbenchView().environmentObject(store))
        w.contentMinSize = NSSize(width:950,height:560)
        w.setContentSize(frame.size)
        w.delegate = self
        w.center()
        w.setFrameAutosaveName("PCLLF.MainWindow")
        NSApp.mainMenu = makeMenu()
        w.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps:true)
    }

    private func makeMenu() -> NSMenu {
        let menu = NSMenu()
        func group(_ name:String) -> NSMenu {
            let sub = NSMenu(title:name)
            menu.addItem(withTitle:name,action:nil,keyEquivalent:"").submenu = sub
            return sub
        }
        func command(_ sub:NSMenu,_ name:String,_ key:String,_ tag:Int) {
            let item = sub.addItem(withTitle:name,action:#selector(choose(_:)),keyEquivalent:key)
            item.tag = tag
            item.target = self
        }
        let app = group("PCL Living Fork")
        command(app,"关于 PCL Living Fork","",80)
        command(app,"设置…",",",81)
        app.addItem(.separator())
        app.addItem(withTitle:"隐藏 PCL Living Fork",action:#selector(NSApplication.hide(_:)),keyEquivalent:"h")
        app.addItem(withTitle:"退出 PCL Living Fork",action:#selector(NSApplication.terminate(_:)),keyEquivalent:"q")
        let edit = group("编辑")
        for (label,key,action) in [("撤销","z","undo:"),("剪切","x","cut:"),("复制","c","copy:"),("粘贴","v","paste:"),("全选","a","selectAll:")] {
            edit.addItem(withTitle:label,action:NSSelectorFromString(action),keyEquivalent:key)
        }
        let game = group("游戏")
        command(game,"启动当前实例","\r",82)
        command(game,"选择实例…","o",83)
        command(game,"刷新实例","r",84)
        command(game,"账号管理…","7",85)
        let navigation = group("前往")
        for (index,section) in SectionID.allCases.enumerated() {command(navigation,section.rawValue,String(index+1),index)}
        navigation.addItem(.separator())
        command(navigation,"返回","[",86)
        command(navigation,"切换深浅色","d",87)
        navigation.items.last?.keyEquivalentModifierMask = [.command,.shift]
        let windows = group("窗口")
        windows.addItem(withTitle:"最小化",action:#selector(NSWindow.miniaturize(_:)),keyEquivalent:"m")
        windows.addItem(withTitle:"关闭",action:#selector(NSWindow.performClose(_:)),keyEquivalent:"w")
        NSApp.windowsMenu = windows
        return menu
    }

    @objc private func choose(_ sender:NSMenuItem) {
        guard window.attachedSheet == nil,store.panel == nil else {return}
        var tx = Transaction(animation:nil)
        tx.disablesAnimations = true
        withTransaction(tx) {
            switch sender.tag {
            case 80:store.nav.visit(.tools(.about))
            case 81:store.nav.visit(.settings(.launch))
            case 82:store.startButton()
            case 83:store.nav.visit(.home);store.nav.push(.library)
            case 84:if !store.locked {store.refresh()}
            case 85:store.panel = .accounts
            case 86:store.nav.back()
            case 87:
                let dark = store.settings.theme == .system ? window.effectiveAppearance.bestMatch(from:[.aqua,.darkAqua]) == .darkAqua : store.settings.theme == .dark
                store.settings.theme = dark ? .light:.dark
            default:if SectionID.allCases.indices.contains(sender.tag) {store.nav.visit(SectionID.allCases[sender.tag].landing)}
            }
        }
    }

    func windowShouldClose(_ sender:NSWindow) -> Bool {
        if store.locked {sender.miniaturize(nil);return false}
        return true
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender:NSApplication) -> Bool {true}
    func applicationShouldTerminate(_ sender:NSApplication) -> NSApplication.TerminateReply {
        guard store.locked else {return .terminateNow}
        window.deminiaturize(nil)
        window.makeKeyAndOrderFront(nil)
        store.show(store.running != nil ? "请先退出游戏，再关闭工作台。":"请在任务中心取消任务或等待任务完成。")
        return .terminateCancel
    }
}
#endif
