// SPDX-License-Identifier: MPL-2.0
import AppKit
import Darwin
import SwiftUI

struct GameRunRecord:Codable {
    let id:String
    let folder:URL
    let version:String
    var started = Date()
    var ended:Date?
    var code:Int32?
    var manuallyStopped = false
    var crashed = false
    var reachedWindow = false
    var interrupted = false
    var volume:String?
    var shared:Bool?
    mutating func finish(_ code:Int32) {
        ended = Date()
        self.code = code
    }
}

enum WindowSize:String,CaseIterable {
    case fullscreen, standard, launcher, custom, maximized, screen
    var title:String {
        switch self {
        case .fullscreen:return "全屏"
        case .standard:return "默认"
        case .launcher:return "与启动器尺寸一致"
        case .custom:return "自定义尺寸"
        case .maximized:return "最大化"
        case .screen:return "适配屏幕"
        }
    }
}

enum LauncherVisibility:String,CaseIterable {
    case close, hideAndQuit, hide, minimize, keep
    var title:String {
        switch self {
        case .close:return "游戏启动后立即关闭主窗口"
        case .hideAndQuit:return "游戏启动后隐藏，游戏退出后自动关闭"
        case .hide:return "游戏启动后隐藏，游戏退出后重新打开"
        case .minimize:return "游戏启动后最小化"
        case .keep:return "游戏启动后仍保持不变"
        }
    }
}

extension Preferences {
    var launchSize:WindowSize {
        WindowSize(rawValue:gameWindowSize ?? "") ?? (width == 1280 && height == 720 ? .standard:.custom)
    }
    var visibility:LauncherVisibility {LauncherVisibility(rawValue:launcherVisibility ?? "") ?? .keep}

    @MainActor func launchSize(for launcher:NSWindow?)->CGSize {
        let fallback = CGSize(width:1280,height:720)
        switch launchSize {
        case .standard,.fullscreen,.maximized:return fallback
        case .custom:return CGSize(width:width,height:height)
        case .launcher:return launcher?.contentView?.bounds.size ?? fallback
        case .screen:
            guard let screen = launcher?.screen ?? NSScreen.main else {return fallback}
            return CGSize(width:screen.visibleFrame.width,height:max(240,screen.visibleFrame.height-32))
        }
    }

    @MainActor private static weak var hiddenLauncher:NSWindow?
    @MainActor func gameWindowChanged(running:Bool,launcher:NSWindow? = nil,store:WorkbenchStore? = nil) {
        if !running {
            guard let window = Self.hiddenLauncher else {return}
            Self.hiddenLauncher = nil
            guard !window.isVisible else {return}
            guard visibility == .close || visibility == .hideAndQuit,let store else {
                window.makeKeyAndOrderFront(nil)
                return
            }
            // The Java output pipe, authentication helpers, backups and settings
            // writeback still need a reader until the game and its exit jobs end.
            Task { @MainActor [weak store,weak window] in
                await Task.yield()
                guard let store,let window else {return}
                while store.locked || store.exportingLog {
                    if window.isVisible || store.running != nil || store.launching {return}
                    try? await Task.sleep(for:.milliseconds(180))
                }
                guard !window.isVisible else {return}
                if store.lastRun?.crashed == true || store.lastRun?.code != 0 ||
                    store.failure != nil || !store.failedTasks.isEmpty {
                    store.showLauncher()
                    return
                }
                #if !WORKBENCH_CHECKS
                NSApp.terminate(nil)
                #endif
            }
            return
        }
        guard let window = launcher ?? NSApp?.windows.first(where:{$0 is WorkbenchWindow}), window.isVisible, window.attachedSheet == nil else {return}
        switch visibility {
        case .keep:break
        case .minimize:
            if let main = window as? WorkbenchWindow {main.minimizeFromChrome()}
            else {window.miniaturize(nil)}
        case .close,.hideAndQuit,.hide:
            Self.hiddenLauncher = window
            if visibility == .close {window.close()} else {window.orderOut(nil)}
        }
    }

    // Launch and the preview share this machine measurement. The allocation rule stays in PCLCS.
    static var availableGiB:Double {
        let port = mach_host_self()
        defer {mach_port_deallocate(mach_task_self_,port)}
        var stats = vm_statistics64()
        var words = mach_msg_type_number_t(MemoryLayout.size(ofValue:stats)/MemoryLayout<integer_t>.stride)
        let status = withUnsafeMutablePointer(to:&stats) {pointer in
            pointer.withMemoryRebound(to:integer_t.self,capacity:Int(words)) {
                host_statistics64(port,HOST_VM_INFO64,$0,&words)
            }
        }
        let total = Double(ProcessInfo.processInfo.physicalMemory)
        let bytes = status == KERN_SUCCESS
            ? (Double(stats.free_count)+Double(stats.inactive_count))*Double(vm_kernel_page_size)
            : total/2
        return min(total,bytes)/1073741824
    }
}

struct SettingsLaunch:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var confirmClose = false

    private var size:Binding<WindowSize> {
        Binding(get:{store.settings.launchSize},set:{store.settings.gameWindowSize = $0.rawValue})
    }
    private var visibility:Binding<LauncherVisibility> {
        Binding(get:{store.settings.visibility},set:{next in
            if next == .close {confirmClose = true}
            else {store.settings.launcherVisibility = next.rawValue}
        })
    }
    private func field(_ prompt:String,_ value:Binding<Int>)->some View {
        let bounded = Binding<Int>(get:{value.wrappedValue},set:{value.wrappedValue = min(16384,max(240,$0))})
        return TextField(NativeText.localized(prompt),value:bounded,format:.number.grouping(.never)).textFieldStyle(.plain)
            .multilineTextAlignment(.center).frame(width:70,height:34)
            .background(style.paper.opacity(0.45),in:RoundedRectangle(cornerRadius:9))
            .overlay(RoundedRectangle(cornerRadius:9).strokeBorder(style.border))
            .accessibilityLabel(NativeText.localized(prompt))
    }
    private var sizeEditor:some View {
        VStack(alignment:.trailing,spacing:10) {
            GlassChoice(title:"窗口大小",selection:size,values:WindowSize.allCases,name:{$0.title})
            if size.wrappedValue == .custom {
                HStack(spacing:8) {
                    field("宽度",$store.settings.width)
                    Text("×")
                    field("高度",$store.settings.height)
                }.transition(style.motion ? .opacity.combined(with:.offset(y:-5)):.identity)
            }
        }.animation(style.spring,value:size.wrappedValue)
    }
    var body:some View {
        SettingsGroup(title:"启动选项") {
            SettingsRow(title:"默认版本隔离",note:"只影响之后安装的版本。整合包与预装 Mod 的版本始终先用独立目录。") {
                GlassChoice(title:"默认版本隔离",selection:Binding(get:{store.settings.defaultIsolation ?? .all},set:{
                    store.settings.defaultIsolation = $0
                    store.show("默认隔离方式已更新。已有版本可在版本独立设置中调整。")
                }),values:DefaultIsolation.allCases,name:{$0.title})
                    .disabled(store.locked || store.scanning)
            }
            Divider()
            SettingsRow(title:"启动器可见性",note:store.settings.visibility == .close ?
                        "关闭主窗口，保留游戏监控。完成退出备份后自动退出启动器。":"游戏运行期间启动器窗口如何处理。") {
                GlassChoice(title:"启动器可见性",selection:visibility,values:LauncherVisibility.allCases,name:{$0.title})
                    .help(NativeText.localized(visibility.wrappedValue.title))
            }.alert("游戏启动后关闭主窗口？",isPresented:$confirmClose) {
                Button("取消",role:.cancel){}
                Button("继续"){store.settings.launcherVisibility = LauncherVisibility.close.rawValue}
            } message:{
                Text("启动器会在后台接收日志并处理退出备份，完成后自动退出。可在程序坞重新打开主窗口。")
            }
            Divider()
            SettingsRow(title:"显示启动日志",note:"启动游戏时，查看启动过程和 Minecraft 的实时输出。") {
                Toggle("显示启动日志",isOn:Binding(get:{store.settings.openLog == true},set:{store.settings.openLog = $0}))
                    .labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            SettingsRow(title:"窗口大小",note:"游戏窗口打开时的尺寸。") {sizeEditor}
        }
        SettingsMemory(configured:Binding(get:{store.settings.memory},set:{store.settings.memory = $0 ?? 0}))
        LaunchEditor()
        if let item = store.current {
            HStack {
                Spacer()
                Action(title:"版本独立设置",symbol:"arrow.right") {store.nav.push(.instance(item.id,.setup))}
                Spacer()
            }
        }
    }
}

struct SettingsMemory:View {
    @Environment(\.workbench) private var style
    @Binding var configured:Int?
    var inherited:Int? = nil
    @State private var custom = 4096
    private var mode:Int {configured == nil && inherited != nil ? 2:configured == 0 ? 0:1}
    private var amount:Int {mode == 1 ? (configured ?? 0) : min(custom,Preferences.memoryLimit)}
    private static let steps = (7...49).map {tick -> Int in
        let gb:Double
        switch tick {
        case ...12:gb = Double(tick)*0.1+0.3
        case ...25:gb = Double(tick-12)*0.5+1.5
        case ...33:gb = Double(tick-25)+8
        default:gb = Double(tick-33)*2+16
        }
        return Int((gb*1024).rounded())
    }.filter {$0 <= Preferences.memoryLimit}
    private var slider:Binding<Double> {
        Binding(get:{
            let closest = Self.steps.indices.min {abs(Self.steps[$0]-amount) < abs(Self.steps[$1]-amount)}
            return Double(closest ?? 0)
        },set:{
            let tick = Int($0)
            guard mode == 1, Self.steps.indices.contains(tick) else {return}
            custom = Self.steps[tick]
            configured = custom
        })
    }

    private var modes:some View {
        HStack(spacing:4) {
            ForEach(inherited == nil ? [0,1]:[2,0,1],id:\.self) {index in
                Button {
                    guard index != mode else {return}
                    if mode == 1 {custom = amount}
                    switch index {
                    case 2:configured = nil
                    case 1:configured = min(custom,Preferences.memoryLimit)
                    default:configured = 0
                    }
                } label:{
                    Text(NativeText.localized(["自动","自定义","跟随全局"][index])).font(.system(size:14))
                        .padding(.horizontal,13).frame(height:34)
                        .background(index == mode ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:10))
                }.buttonStyle(Feedback()).accessibilityAddTraits(index == mode ? .isSelected:[])
            }
        }
    }

    private var amountLabel:String {
        (Double(amount)/1024).formatted(.number.precision(.fractionLength(0...2)))+" GB"
    }
    var body:some View {
        SettingsGroup(title:"内存分配") {
            SettingsRow(title:"分配方式",note:"自动配置会根据系统剩余内存和游戏需要分配。") {modes}
            Divider()
            SettingsRow(title:"自定义内存",note:"仅在分配方式为“自定义”时生效。") {
                SettingsSlider(title:"游戏分配内存",value:slider,range:0...Double(Self.steps.count-1),step:1,
                               display:amountLabel,labelWidth:64)
                    .frame(minWidth:180,idealWidth:260,maxWidth:300).disabled(mode != 1)
            }
            Divider()
            VStack(alignment:.leading,spacing:10) {
                Text("内存使用").font(.system(size:14))
                MemoryMeter(configured:configured ?? inherited ?? 0)
            }.padding(.vertical,14)
        }
    }
}

private struct MemoryMeter:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.controlActiveState) private var active
    @State private var available = Preferences.availableGiB
    @State private var suggested:Int?
    let configured:Int

    private var total:Double {Double(ProcessInfo.processInfo.physicalMemory)/1073741824}
    private var assigned:Double? {configured > 0 ? Double(configured)/1024 : suggested.map {Double($0)/1024}}
    private var over:Bool {(assigned ?? 0) > available+0.05}
    private var tone:Color {over ? .red:style.ink}
    private func label(_ gib:Double)->String {gib.formatted(.number.precision(.fractionLength(1)))+" GB"}
    private func legend(_ title:String,_ value:Double?,_ color:Color)->some View {
        HStack(spacing:6) {
            Circle().fill(color).frame(width:8,height:8)
            Text(NativeText.localized(title)).font(.system(size:12)).opacity(0.85)
            Text(value.map(label) ?? "—").font(.system(size:13,weight:.semibold)).monospacedDigit()
        }.fixedSize()
    }
    @ViewBuilder private var entries:some View {
        legend("已使用",total-available,style.ink.opacity(0.32))
        legend("游戏分配",assigned,tone)
        legend("剩余可用",assigned.map{max(0,available-$0)},style.border)
    }

    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            GeometryReader {proxy in
                let used = proxy.size.width*(total-available)/total
                let game = proxy.size.width*min(available,assigned ?? 0)/total
                ZStack(alignment:.leading) {
                    style.border
                    Rectangle().fill(style.ink.opacity(0.32)).frame(width:max(0,used-2))
                    Rectangle().fill(tone).frame(width:max(0,game-2)).offset(x:used)
                }.clipShape(Capsule())
            }.frame(height:8)
            ViewThatFits(in:.horizontal) {
                HStack(spacing:18) {
                    entries
                    Spacer(minLength:0)
                    Text(NativeText.localized("共 ")+label(total)).font(.system(size:12)).fixedSize()
                }
                VStack(alignment:.leading,spacing:8) {
                    HStack(spacing:9) {entries}
                    Text(NativeText.localized("共 ")+label(total)).font(.system(size:12))
                }
            }
            if over {Text("游戏分配超过了当前剩余可用内存，启动时可能需要使用虚拟内存。").foregroundStyle(.red).font(.system(size:12))}
        }.task(id:active != .inactive && !store.preview) {
            guard active != .inactive,!store.preview else {return}
            while !Task.isCancelled {
                available = Preferences.availableGiB
                do {try await Task.sleep(for:.seconds(1))} catch {return}
            }
        }.task(id:configured == 0 && active != .inactive ? Int(available*4):-1) {
            guard configured == 0,active != .inactive,!store.preview else {return}
            let estimate:MemoryBudget? = try? await Core.call(.memory,["available":available,"max":Preferences.memoryLimit])
            if !Task.isCancelled {suggested = estimate?.memory}
        }
    }
}
