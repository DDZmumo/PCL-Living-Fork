// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

#if !PCLLF_TESTS
@MainActor final class Lifecycle:NSObject,NSApplicationDelegate {
    weak var desk:Desk?
    func applicationShouldTerminateAfterLastWindowClosed(_ sender:NSApplication) -> Bool { true }
    func applicationShouldTerminate(_ sender:NSApplication) -> NSApplication.TerminateReply {
        guard let desk = desk else { return .terminateNow }
        if desk.inGame {
            let alert = NSAlert()
            alert.messageText = "请先从游戏菜单退出"
            alert.informativeText = "启动器还在记录游戏进程。你可以先最小化窗口，游戏退出后再关闭启动器。"
            alert.runModal()
            return .terminateCancel
        }
        if desk.busy {
            guard desk.confirm("取消当前任务？","下载会停止，已校验文件将保留。文件替换期间请等待处理完成。",ok:"取消任务并退出") else { return .terminateCancel }
            desk.cancel()
            Task { @MainActor in
                while desk.busy { try? await Task.sleep(nanoseconds:150_000_000) }
                if !desk.inGame {await desk.lobby.shutdown()}
                sender.reply(toApplicationShouldTerminate:!desk.inGame)
            }
            return .terminateLater
        }
        if desk.lobby.active || !desk.lobby.isIdle {
            Task { @MainActor in
                await desk.lobby.shutdown()
                sender.reply(toApplicationShouldTerminate:true)
            }
            return .terminateLater
        }
        if desk.closingAt != nil {return .terminateLater}
        if !desk.preview && desk.prefs.uiAnimation && !desk.prefs.reduceClosing &&
            !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion &&
            !NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast &&
            (sender.mainWindow?.isVisible == true) && (sender.mainWindow?.isMiniaturized == false) {
            desk.closingAt = Date()
            let delay = classic.property("FarewellSpread")+classic.property("FarewellGrow")+0.06
            DispatchQueue.main.asyncAfter(deadline:.now()+delay) {
                let safe = !desk.inGame && !desk.busy
                if !safe {desk.closingAt = nil}
                sender.reply(toApplicationShouldTerminate:safe)
            }
            return .terminateLater
        }
        return .terminateNow
    }
}

final class MainWindowObserver:NSObject,NSWindowDelegate {
    weak var model:Desk?
    weak var original:NSWindowDelegate?
    func windowShouldClose(_ sender:NSWindow) -> Bool {
        if model?.inGame == true || model?.busy == true {
            sender.miniaturize(nil)
            return false
        }
        return original?.windowShouldClose?(sender) ?? true
    }
    override func responds(to selector:Selector!) -> Bool {
        super.responds(to:selector) || (original?.responds(to:selector) ?? false)
    }
    override func forwardingTarget(for selector:Selector!) -> Any? {
        if original?.responds(to:selector) == true { return original }
        return super.forwardingTarget(for:selector)
    }
}
struct WindowSetup:NSViewRepresentable {
    let desk:Desk
    func makeCoordinator() -> MainWindowObserver {MainWindowObserver()}
    func makeNSView(context:Context)->NSView {
        let view = NSView()
        let observer = context.coordinator
        DispatchQueue.main.async {
            guard let w = view.window else {return}
            w.title = "PCL Living Fork"
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.isMovableByWindowBackground = true
            w.backgroundColor = .clear
            w.isOpaque = false
            w.hasShadow = true
            for type in [NSWindow.ButtonType.closeButton,.miniaturizeButton,.zoomButton] {
                w.standardWindowButton(type)?.isHidden = true
            }
            w.minSize = NSSize(width:964,height:544)
            observer.model = desk
            observer.original = w.delegate
            w.delegate = observer
            #if CAPTURE
            Screenshots.start(w,model:desk)
            #endif
        }
        return view
    }
    func updateNSView(_ view:NSView,context:Context){}
}

@main
struct PCLLFApp:App {
    @NSApplicationDelegateAdaptor(Lifecycle.self) var appDelegate
    #if CAPTURE
    @StateObject private var model = Desk(layout:Layout(fs.temporaryDirectory.plus("PCLLF-Preview-"+UUID().uuidString)),preview:true)
    #else
    @StateObject private var model = Desk()
    #endif
    var body:some Scene {
        Window("PCL Living Fork",id:"main") {
            ClassicWindow().environmentObject(model)
                .background(WindowSetup(desk:model))
                .onAppear{appDelegate.desk = model}
                .onOpenURL{model.loadPack($0)}
        }.windowStyle(.hiddenTitleBar)
            .defaultSize(width:model.prefs.modern ? 1080:classic.property("WindowWidth")-16,height:model.prefs.modern ? 660:classic.property("WindowHeight")-16)
            .commands {
                CommandGroup(replacing:.appInfo) {
                    Button("关于PCL Living Fork"){model.change(.about)}
                }
                CommandGroup(replacing:.appSettings) {
                    Button("设置…"){model.change(.settings)}.keyboardShortcut(",",modifiers:.command)
                }
                CommandMenu("游戏") {
                    Button(model.actionLabel){model.launch()}.keyboardShortcut(.return,modifiers:.command).disabled(model.busy)
                    Button("导入 Modrinth 整合包…"){model.choosePack()}.disabled(!model.canChange)
                    Button("重新扫描实例"){model.rescan()}.keyboardShortcut("r",modifiers:.command).disabled(!model.canChange)
                    Button("打开游戏目录"){if let entry = model.current {model.openFolder(entry.game)}}.disabled(model.current == nil)
                    Divider()
                    Button("结束游戏…"){model.stop()}.disabled(!model.inGame)
                }
                CommandMenu("导航") {
                    ForEach(Array(Screen.primary.enumerated()),id:\.element.id) { i,screen in
                        Button(screen.rawValue){model.change(screen)}.keyboardShortcut(KeyEquivalent(Character(String(i+1))),modifiers:.command)
                    }
                    Button("账号与皮肤库"){model.change(.account)}.keyboardShortcut("7",modifiers:.command)
                    Divider()
                    Button(model.isLight ? "夜间外观" : "日间外观"){model.prefs.light.toggle()}.keyboardShortcut("d",modifiers:[.command,.shift])
                }
                CommandGroup(replacing:.help){
                    Button("使用说明"){
                        if let manual = Bundle.main.resourceURL?.plus("Guide.txt") {NSWorkspace.shared.open(manual)}
                    }
                    Button("来源与许可"){model.change(.about)}
                }
            }
    }
}
#endif

