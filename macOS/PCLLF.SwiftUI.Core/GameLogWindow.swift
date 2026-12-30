// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import Combine

@MainActor final class GameLogWindow:NSObject,NSWindowDelegate {
    private(set) var window:WorkbenchWindow?
    func show(store:WorkbenchStore) {
        if let window {
            if window.isMiniaturized {window.deminiaturize(nil)}
            window.makeKeyAndOrderFront(nil)
            return
        }
        let w = WorkbenchWindow(frame:NSRect(x:0,y:0,width:980,height:620))
        w.title = NativeText.localized("游戏日志 · ") + (store.running ?? store.lastRun?.id ?? store.current?.id ?? "")
        w.contentMinSize = .init(width:720,height:400)
        w.contentView = NSHostingView(rootView:GameLogView().environmentObject(store))
        w.setContentSize(.init(width:980,height:620))
        w.center()
        w.setFrameAutosaveName("PCLLF.GameLogWindow")
        w.delegate = self
        window = w
        if store.launching {w.orderFront(nil)}
        else {w.makeKeyAndOrderFront(nil)}
    }
    func close() {window?.performClose(nil)}
    func windowDidExitFullScreen(_ notification:Notification) {window?.finishedFullScreenExit(true)}
    func windowDidFailToExitFullScreen(_ sender:NSWindow) {window?.finishedFullScreenExit(false)}
    func windowWillClose(_ notification:Notification) {
        window?.contentView = nil
        window = nil
    }
}

private struct LogControls:NSViewRepresentable {
    let style:WorkbenchStyle
    let attach:(NSWindow?)->Void
    final class Group:NSView {
        let buttons = [WindowControls.Control(.minimize),WindowControls.Control(.close)]
        var register:((NSWindow?)->Void)?
        override func viewDidMoveToWindow() {register?(window)}
        override var mouseDownCanMoveWindow:Bool {true}
    }
    func makeNSView(context:Context)->Group {
        let group = Group(frame:.init(x:0,y:0,width:76,height:36))
        group.register = attach
        for (i,button) in group.buttons.enumerated() {
            button.setFrameOrigin(.init(x:40*i,y:0))
            group.addSubview(button)
        }
        return group
    }
    func updateNSView(_ group:Group,context:Context) {
        for button in group.buttons {button.update(dark:style.dark,motion:style.motion)}
    }
}

extension View {
    func logField(_ style:WorkbenchStyle,radius:CGFloat = 8)->some View {
        let shape = RoundedRectangle(cornerRadius:radius)
        return background(style.ink.opacity(0.07),in:shape)
            .overlay(shape.strokeBorder(style.border).allowsHitTesting(false))
    }
}

@MainActor private final class LogPresentation:ObservableObject {
    weak var window:NSWindow?
    @Published var rows:[GameLogLine] = []
    private(set) var counts:[GameLogKind:Int] = [:]
    private var parser = GameLogParser()
    private var subscription:AnyCancellable?
    private var armTask:Task<Void,Never>?
    private var copyTask:Task<Void,Never>?
    @Published private(set) var armed:Int32?
    @Published private(set) var copied = false

    func connect(_ store:WorkbenchStore) {
        guard subscription == nil else {return}
        subscription = store.$output.throttle(for:.milliseconds(160),scheduler:RunLoop.main,latest:true)
            .sink { [weak self] lines in
                guard let self else {return}
                parser.read(lines)
                counts = parser.lines.reduce(into:[:]) {$0[$1.kind,default:0] += 1}
                rows = parser.lines
            }
    }
    func disarm() {armTask?.cancel();armed = nil}
    func stop(_ store:WorkbenchStore) {
        guard let pid = store.gamePID,!store.stopRequested else {return}
        if pid == armed {
            disarm()
            store.stopGame()
            return
        }
        disarm()
        armed = pid
        armTask = Task { [weak self] in
            try? await Task.sleep(for:.seconds(3))
            if !Task.isCancelled {self?.armed = nil}
        }
    }
    func copy(_ lines:[String]) {
        guard !lines.isEmpty else {return}
        copyText(lines.joined(separator:"\n"))
        copied = true
        copyTask?.cancel()
        copyTask = Task { [weak self] in
            try? await Task.sleep(for:.milliseconds(1600))
            if !Task.isCancelled {self?.copied = false}
        }
    }
}

// Header, separate wallpaper surface and log card use the same measurements
// and palette as MinecraftLaunchLogWindow.Modern.cs.
struct GameLogView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.colorScheme) private var system
    @Environment(\.accessibilityReduceMotion) private var reduced
    @Environment(\.accessibilityReduceTransparency) private var solid
    @Environment(\.colorSchemeContrast) private var contrast
    @StateObject private var model = LogPresentation()
    @State private var meters = GameLogMeters()
    @State private var selected = Set<GameLogKind>()
    @State private var picture:NSImage?
    @State private var still:VideoWallpaper?
    @State private var appeared = false
    @AppStorage("PCLLF.GameLog.Wrap") private var wrap = false
    @AppStorage("PCLLF.GameLog.Follow") private var follow = true

    private var dark:Bool {store.settings.theme == .system ? system == .dark : store.settings.theme == .dark}
    private var style:WorkbenchStyle {
        let effects = store.settings.visualPreset != .performance && contrast != .increased
        return WorkbenchStyle(dark:dark,glass:effects && store.settings.material && !solid,
                              motion:effects && !reduced && store.settings.effects,strength:store.settings.transparency,
                              wantsLiquidGlass:store.settings.liquidGlass != false)
    }
    private var title:String {store.running ?? store.lastRun?.id ?? store.current?.id ?? ""}
    private var live:Bool {store.gamePID != nil && store.running != nil}
    var body:some View {
        let palette = style
        // The modern log surface has its own minimum tint. At low panel
        // opacity keep fine, colored monospace spans readable over images.
        let density = palette.glass ? 0.88-0.14*min(1,max(0,palette.strength)):1
        VStack(spacing:12) {
            header.frame(height:108).frosted(rail:true)
            GeometryReader {proxy in
                let scene=WallpaperScene.selected(store.settings,image:picture,video:still,size:proxy.size,style:palette)
                ZStack {
                    WorkbenchBackdrop(style:palette,scene:scene)
                    logCard.background(palette.paper.opacity(density))
                        .frosted().padding(12)
                }.frame(width:proxy.size.width,height:proxy.size.height)
                    .environment(\.wallpaperScene,scene).coordinateSpace(name:"WallpaperViewport")
                    .clipShape(RoundedRectangle(cornerRadius:12))
                    .overlay(RoundedRectangle(cornerRadius:12).strokeBorder(palette.border).allowsHitTesting(false))
            }
        }.frame(minWidth:720,minHeight:400)
            .foregroundStyle(palette.ink)
            .environment(\.workbench,palette)
            .environment(\.locale,NativeText.locale(store.settings.language))
            .environment(\.colorScheme,dark ? .dark:.light)
            .ignoresSafeArea()
            .onAppear {
                model.connect(store)
                withAnimation(palette.motion && store.settings.skipWindowMotion != true ? WorkbenchMotion.page:nil) {appeared = true}
            }
            .onChange(of:title) {model.window?.title = NativeText.localized("游戏日志 · ")+$0}
            .onChange(of:store.settings.language){_ in model.window?.title = NativeText.localized("游戏日志 · ")+title}
            .onChange(of:store.gamePID) {_ in model.disarm()}
            .task(id:store.settings.wallpaper) {
                let path = store.settings.wallpaper
                picture = nil
                guard path.hasPrefix("/") else {return}
                let data = await Task.detached(priority:.utility) {try? Data(contentsOf:URL(fileURLWithPath:path),options:.mappedIfSafe)}.value
                if !Task.isCancelled {picture = data.flatMap(NSImage.init(data:))}
            }
            .task(id:store.settings.videoWallpaper) {
                // Only the main window plays video. The log uses the first
                // frame and falls back to the still picture or system material.
                still = nil
                guard let path = store.settings.videoWallpaper,path.hasPrefix("/"),
                      let cover = try? await VideoWallpaper(url:URL(fileURLWithPath:path),motion:false),
                      !Task.isCancelled else {return}
                still = cover
                while cover.usable {
                    do {try await Task.sleep(for:.seconds(2))} catch {return}
                }
                if !Task.isCancelled {still = nil}
            }
            .task(id:store.gamePID) {
                meters = GameLogMeters()
                guard let pid = store.gamePID,!store.preview else {return}
                var readings = GameLogMeters()
                while !Task.isCancelled && store.gamePID == pid {
                    if model.window?.isMiniaturized != true {
                        let prior = readings
                        readings = await Task.detached(priority:.utility) {
                            var next = prior
                            next.sample(pid)
                            return next
                        }.value
                        guard !Task.isCancelled,store.gamePID == pid else {return}
                        meters = readings
                    }
                    try? await Task.sleep(for:.seconds(1))
                }
            }
    }

    private var header:some View {
        VStack(spacing:0) {
            HStack(spacing:0) {
                Image(systemName:"terminal").font(.system(size:14,weight:.medium))
                    .frame(width:30,height:30).logField(style,radius:9)
                Text("游戏日志").font(.system(size:15,weight:.semibold)).padding(.leading,10)
                Text(title).font(.system(size:13)).opacity(0.83).lineLimit(1).truncationMode(.middle).padding(.leading,10)
                statePill.padding(.leading,14)
                Spacer(minLength:12)
                LogControls(style:style) { [weak model] window in
                    model?.window = window
                    window?.title = NativeText.localized("游戏日志 · ")+title
                }.frame(width:76,height:36)
            }.frame(height:40)
            GeometryReader {box in
              let width:CGFloat = NativeText.active == "en" ? 824:736
              HStack(spacing:8) {
                GameLogMeter(name:"CPU",data:meters.cpu,tint:Color(nsColor:.logColor(dark ? 0x8ab4f8:0x1f7ae0)))
                    .help("游戏进程占所有逻辑处理器的比例")
                GameLogMeter(name:"GPU · 系统",data:meters.gpu,tint:Color(nsColor:.logColor(dark ? 0xb3a4fa:0x5c4cc9)))
                    .help("整机图形处理器利用率。无法读取时显示横线。")
                GameLogMeter(name:"内存",data:meters.memory,tint:Color(nsColor:.logColor(dark ? 0x4ccb94:0x149c6a)))
                    .help("游戏进程的常驻内存")
                actions(compact:box.size.width < width + (model.armed == nil ? 0:56)).fixedSize()
              }.frame(height:50)
            }.frame(height:50)
        }.padding(.leading,14).padding(.trailing,10).padding(.top,8).padding(.bottom,10)
            .offset(y:appeared ? 0:14).opacity(appeared ? 1:0)
    }
    private var statePill:some View {
        TimelineView(.periodic(from:.now,by:1)) {context in
            let state = status(at:context.date)
            HStack(spacing:7) {
                Circle().fill(state.1).frame(width:8,height:8)
                Text(state.0).font(.system(size:12)).monospacedDigit()
            }.padding(.horizontal,10).padding(.vertical,4).logField(style,radius:11).fixedSize()
        }
    }
    private func status(at now:Date)->(String,Color) {
        if store.stopRequested && live {return (NativeText.localized("正在结束"),.orange)}
        if store.launchFailed {return (NativeText.localized("启动失败"),.red)}
        if store.launching && !store.gameReady {return (NativeText.localized("正在启动"),.orange)}
        if live {
            let duration = max(0,Int(now.timeIntervalSince(store.lastRun?.started ?? now)))
            let clock = String(format:"%02d:%02d",duration/60%60,duration%60)
            return (NativeText.localized("运行中 · ") + (duration < 3600 ? clock:"\(duration/3600):"+clock),Color(nsColor:.logColor(0x3fc26b)))
        }
        return (NativeText.localized(store.lastRun?.ended == nil ? "未启动":"游戏已退出"),.gray)
    }

    private func actions(compact:Bool)->some View {
        HStack(spacing:8) {
            command(store.exportingLog ? "正在导出…":"导出运行栈","arrow.down.to.line",compact) {
                store.exportLogArchive(game:true,window:model.window)
            }.disabled(store.exportingLog || store.lastRun == nil || store.output.isEmpty)
            command(model.copied ? "已复制":"复制","doc.on.doc",compact) {model.copy(store.output)}
                .disabled(store.output.isEmpty).help("复制全部保留的日志，包括筛掉的内容。按 ⌘C 复制选中文字。")
            command("显示启动器","macwindow",compact) {store.showLauncher()}
            if store.launching && !live {
                command("取消启动","stop",compact,danger:true) {store.cancel()}
                    .disabled(store.stopRequested).help("取消启动")
            } else if !live && store.lastRun?.needsDiagnostics == true {
                command("崩溃分析","stethoscope",compact) {store.openRunDiagnostics()}
            } else {
                command(model.armed == nil ? "结束游戏":"再按一次结束","stop",compact && model.armed == nil,danger:true) {
                    model.stop(store)
                }.disabled(!live || store.stopRequested).help("强制结束游戏，未保存的进度会丢失")
            }
        }
    }
    private func command(_ text:String,_ icon:String,_ compact:Bool,danger:Bool = false,
                         perform:@escaping ()->Void)->some View {
        let armed = danger && model.armed != nil
        let red = Color(nsColor:.logColor(dark ? 0xff837e:0xbe2830))
        return Button(action:perform) {
            HStack(spacing:7) {
                LauncherGlyph(symbol:icon,size:15)
                if !compact {Text(NativeText.localized(text)).font(.system(size:13)).lineLimit(1)}
            }.padding(.horizontal,compact ? 10:13).frame(height:36)
                .foregroundStyle(armed ? style.paper:danger ? red:style.ink)
                .background(armed ? red:Color.clear,in:RoundedRectangle(cornerRadius:8))
                .logField(style)
        }.buttonStyle(Feedback()).help(NativeText.localized(text)).accessibilityLabel(NativeText.localized(text))
    }

    private var logCard:some View {
        VStack(spacing:0) {
            ViewThatFits(in:.horizontal) {
                toolbar(compact:false).fixedSize(horizontal:false,vertical:true)
                toolbar(compact:true)
                toolbar(compact:true,icons:true)
            }
            Divider().padding(.horizontal,12)
            GameLogText(lines:selected.isEmpty ? model.rows:model.rows.filter{selected.contains($0.kind)},
                        dark:dark,wrap:wrap,follow:follow)
                .padding(2)
        }.offset(y:appeared ? 0:22).opacity(appeared ? 1:0)
    }
    private func toolbar(compact:Bool,icons:Bool = false)->some View {
        HStack(spacing:0) {
            chip("全部",nil,compact)
            ForEach(GameLogKind.allCases,id:\.self) {kind in chip(kind.rawValue,kind,compact)}
            Spacer(minLength:4)
            logToggle("自动换行",enabled:$wrap,compact:compact,icon:icons ? "arrow.turn.down.left":nil)
            logToggle("自动滚动",enabled:$follow,compact:compact,icon:icons ? "arrow.down.to.line":nil)
        }.padding(.horizontal,12).frame(height:48)
    }
    private func chip(_ label:String,_ kind:GameLogKind?,_ compact:Bool)->some View {
        let chosen = kind.map {selected.contains($0)} ?? selected.isEmpty
        return Button {
            selected = kind.map {GameLogKind.toggling($0,in:selected)} ?? []
        } label:{
            HStack(spacing:compact ? 4:6) {
                if let kind {
                    Circle().fill(Color(nsColor:kind.color(dark))).frame(width:7,height:7)
                }
                Text(NativeText.localized(label)).font(.system(size:12.5))
                if let kind {Text(String(model.counts[kind,default:0])).font(.system(size:12)).opacity(0.8)}
            }.padding(.horizontal,compact ? 5:10).frame(height:28).fixedSize()
                .background(chosen ? style.selection:.clear,in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(chosen ? style.border:.clear))
        }.buttonStyle(Feedback()).padding(.trailing,compact ? 2:6)
            .accessibilityAddTraits(chosen ? .isSelected:[])
    }
    private func logToggle(_ label:String,enabled:Binding<Bool>,compact:Bool,icon:String?)->some View {
        let title = NativeText.localized(label)
        return HStack(spacing:compact ? 4:10) {
            Group {
                if let icon {Image(systemName:icon)}
                else {Text(title)}
            }.font(.system(size:13)).onTapGesture {enabled.wrappedValue.toggle()}.accessibilityHidden(true)
            Toggle(title,isOn:enabled).labelsHidden().toggleStyle(GlassSwitch())
        }.padding(.horizontal,compact ? 4:10).frame(height:36).fixedSize().logField(style).padding(.leading,compact ? 4:8)
            .help(title)
    }
}
