// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor public enum WorkbenchApplication {
    public static func run() {
        let arguments=Array(CommandLine.arguments.dropFirst())
        if arguments==["--verify-local-curseforge"] {
            guard (try? CurseAccess.verifyLocalBuild())==true else {exit(1)}
            print("Keychain OK")
            return
        }
        if arguments==["--configure-local-curseforge"] || arguments==[LocalBuildSession.receiver] {
            do {
                try CurseAccess.provisionLocalBuild(fromLoginSession:arguments==[LocalBuildSession.receiver])
                try FileHandle.standardOutput.write(contentsOf:Data("Keychain OK\n".utf8))
                return
            } catch {
                fputs("无法将本地构建的 CurseForge 凭据保存到钥匙串。\n",stderr)
                exit(1)
            }
        }
        let application = NSApplication.shared
        let launcher = Launcher()
        application.setActivationPolicy(.regular)
        application.delegate = launcher
        withExtendedLifetime(launcher) {application.run()}
    }
}

@MainActor
private final class Launcher:NSObject,NSApplicationDelegate,NSWindowDelegate {
    private let store = WorkbenchStore()
    private var window:WorkbenchWindow!
    private var retiring = false

    func applicationDidFinishLaunching(_ notification:Notification) {
        let frame = NSRect(x:0,y:0,width:1080,height:660)
        let w = WorkbenchWindow(frame:frame)
        window = w
        store.launcherWindow = w
        w.dismiss = { [weak store] in
            guard let store else {return false}
            if store.panel != nil {store.panel = nil;return true}
            if store.nav.accountsVisible || store.nav.canGoBack {store.goBack();return true}
            return false
        }
        w.contentView = NSHostingView(rootView:WorkbenchView().environmentObject(store))
        w.contentMinSize = NSSize(width:950,height:560)
        w.setContentSize(frame.size)
        w.delegate = self
        w.center()
        w.setFrameAutosaveName("PCLLF.MainWindow")
        NSApp.mainMenu = makeMenu()
        NotificationCenter.default.addObserver(self,selector:#selector(languageChanged(_:)),
                                               name:NativeText.changed,object:nil)
        if windowMotion {w.alphaValue = 0}
        w.makeKeyAndOrderFront(nil)
        if windowMotion {
            NSAnimationContext.runAnimationGroup {group in
                group.duration = 0.22
                w.animator().alphaValue = 1
            }
        }
        NSApp.activate(ignoringOtherApps:true)
    }

    @objc private func languageChanged(_ note:Notification) {
        NSApp.mainMenu = makeMenu()
    }
    private func makeMenu() -> NSMenu {
        let menu = NSMenu()
        func group(_ name:String) -> NSMenu {
            let title = NativeText.localized(name)
            let sub = NSMenu(title:title)
            menu.addItem(withTitle:title,action:nil,keyEquivalent:"").submenu = sub
            return sub
        }
        func command(_ sub:NSMenu,_ name:String,_ key:String,_ tag:Int) {
            let item = sub.addItem(withTitle:NativeText.localized(name),action:#selector(choose(_:)),keyEquivalent:key)
            item.tag = tag
            item.target = self
        }
        let app = group("PCL Living Fork")
        command(app,"关于 PCL Living Fork","",80)
        command(app,"设置…",",",81)
        command(app,"检查更新…","",91)
        app.addItem(.separator())
        app.addItem(withTitle:NativeText.localized("隐藏 PCL Living Fork"),action:#selector(NSApplication.hide(_:)),keyEquivalent:"h")
        app.addItem(withTitle:NativeText.localized("退出 PCL Living Fork"),action:#selector(NSApplication.terminate(_:)),keyEquivalent:"q")
        let edit = group("编辑")
        for (label,key,action) in [("撤销","z","undo:"),("剪切","x","cut:"),("复制","c","copy:"),("粘贴","v","paste:"),("全选","a","selectAll:")] {
            edit.addItem(withTitle:NativeText.localized(label),action:NSSelectorFromString(action),keyEquivalent:key)
        }
        let game = group("游戏")
        command(game,"启动当前实例","\r",82)
        command(game,"选择实例…","o",83)
        command(game,"刷新实例","r",84)
        command(game,"账号管理…","7",85)
        command(game,"任务管理","t",88)
        command(game,"游戏日志","l",89)
        let navigation = group("前往")
        for (index,section) in SectionID.allCases.enumerated() {command(navigation,section.rawValue,String(index+1),index)}
        navigation.addItem(.separator())
        command(navigation,"返回","[",86)
        command(navigation,"切换深浅色","d",87)
        navigation.items.last?.keyEquivalentModifierMask = [.command,.shift]
        let windows = group("窗口")
        windows.addItem(withTitle:NativeText.localized("最小化"),action:#selector(NSWindow.miniaturize(_:)),keyEquivalent:"m")
        windows.addItem(withTitle:NativeText.localized("关闭"),action:#selector(NSWindow.performClose(_:)),keyEquivalent:"w")
        let full = windows.addItem(withTitle:NativeText.localized("进入全屏"),action:#selector(NSWindow.toggleFullScreen(_:)),keyEquivalent:"f")
        full.keyEquivalentModifierMask = [.command,.control]
        NSApp.windowsMenu = windows
        return menu
    }

    @objc private func choose(_ sender:NSMenuItem) {
        guard NSApp.modalWindow == nil,window.attachedSheet == nil,store.panel == nil else {return}
        guard !store.guiding || sender.tag==87 else {return}
        if sender.tag != 87 && sender.tag != 89 {store.showLauncher()}
        if store.nav.accountsVisible && [82,84].contains(sender.tag) {return}
        var tx = Transaction(animation:nil)
        tx.disablesAnimations = true
        withTransaction(tx) {
            switch sender.tag {
            case 80:store.nav.visit(.tools(.about))
            case 91:store.nav.visit(.settings(.update));store.updateCenter.check(store)
            case 81:store.nav.visit(.settings(store.settings.isVisible(SectionID.preferences) && store.settings.isVisible(SettingsPane.launch) ? .launch:.appearance))
            case 82:store.startButton()
            case 83:store.nav.visit(.home);store.nav.push(.library)
            case 84:if !store.locked {store.refresh()}
            case 85:store.toggleAccounts()
            case 86:store.goBack()
            case 88:store.openTaskManager()
            case 89:store.openGameLog()
            case 87:
                let dark = store.settings.theme == .system ? window.effectiveAppearance.bestMatch(from:[.aqua,.darkAqua]) == .darkAqua : store.settings.theme == .dark
                store.settings.theme = dark ? .light:.dark
            default:if SectionID.allCases.indices.contains(sender.tag) {store.showSection(SectionID.allCases[sender.tag])}
            }
        }
    }

    private var windowMotion:Bool {
        store.settings.effects && store.settings.skipWindowMotion != true && store.settings.visualPreset != .performance &&
        !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion && !NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast
    }
    func windowDidExitFullScreen(_ notification:Notification) {window.finishedFullScreenExit(true)}
    func windowDidFailToExitFullScreen(_ window:NSWindow) {self.window.finishedFullScreenExit(false)}
    func windowShouldClose(_ sender:NSWindow) -> Bool {
        guard !retiring else {return false}
        if store.exportingLog {store.show("正在导出日志，请稍候。");return false}
        if store.locked {
            store.show(store.running == nil ? "任务正在进行，请先取消或等待结束。":"请先退出游戏，或将启动器最小化。")
            return false
        }
        guard windowMotion else {return true}
        retiring = true
        sender.ignoresMouseEvents = true
        NSAnimationContext.runAnimationGroup {group in
            group.duration = 0.16
            sender.animator().alphaValue = 0
        } completionHandler: { [weak self] in
            Task { @MainActor in
                guard let self else {return}
                if self.store.locked {
                    self.retiring = false
                    self.window.ignoresMouseEvents = false
                    self.window.alphaValue = 1
                } else {self.window.close()}
            }
        }
        return false
    }
    func windowWillClose(_ notification:Notification) {
        if notification.object as? NSWindow === window {store.closeGameLog()}
    }
    func applicationShouldHandleReopen(_ sender:NSApplication,hasVisibleWindows flag:Bool)->Bool {
        store.showLauncher()
        return false
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender:NSApplication) -> Bool {!store.locked}
    func applicationShouldTerminate(_ sender:NSApplication) -> NSApplication.TerminateReply {
        if store.exportingLog {store.showLauncher();store.show("正在导出日志，请稍候。");return .terminateCancel}
        guard store.locked else {return .terminateNow}
        window.deminiaturize(nil)
        window.makeKeyAndOrderFront(nil)
        store.show(store.running != nil ? "请先退出游戏，再关闭工作台。":"请在任务中心取消任务或等待任务完成。")
        return .terminateCancel
    }
}
