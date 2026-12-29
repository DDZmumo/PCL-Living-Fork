// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import Metal

enum SurfaceRenderer:String,CaseIterable,Codable {
    case automatic,gpu,cpu
    var title:String {
        switch self {case .automatic:return "自动";case .gpu:return "优先 GPU";case .cpu:return "强制 CPU"}
    }
    var detail:String {
        switch self {
        case .automatic:return "由 Core Image 为静态壁纸磨砂选择渲染设备。"
        case .cpu:return "使用软件渲染生成磨砂采样，适合排查图形兼容问题。"
        case .gpu:
            if let device=MTLCreateSystemDefaultDevice() {return "优先使用 "+device.name+"。不可用时自动回退。"}
            return "此设备不支持 Metal，将由系统选择渲染方式。"
        }
    }
}

struct LaunchClock {
    var label:String
    let began:TimeInterval
    var previous:TimeInterval
    init(_ now:TimeInterval = ProcessInfo.processInfo.systemUptime) {
        began=now;previous=now;label="预启动检查"
    }
    mutating func finish(_ next:String,at now:TimeInterval = ProcessInfo.processInfo.systemUptime)->String? {
        if next==label {return nil}
        let value=Int(max(0,now-previous)*1000)
        let elapsed=Int(max(0,now-began)*1000)
        defer {previous=now;label=next}
        return "[启动性能] \(label) · \(value) ms · 累计 \(elapsed) ms"
    }
}

struct ExperimentalSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var confirm:Experiment?
    private enum Experiment:String,Identifiable {
        case accelerate="启动流程加速",timing="启动性能分析"
        var id:Self {self}
        var note:String {
            switch self {
            case .accelerate:return "并行准备登录和内存分配，保留文件校验和模组检查。"
            case .timing:return "在启动日志中记录各阶段耗时，包括准备进程和等待游戏窗口。"
            }
        }
        var key:WritableKeyPath<Preferences,Bool?> {
            switch self {case .accelerate:return \.fastLaunch;case .timing:return \.launchTiming}
        }
    }
    private func control(_ item:Experiment)->some View {
        SettingsRow(title:item.rawValue,note:item.note) {
            Toggle(item.rawValue,isOn:Binding(get:{store.settings[keyPath:item.key]==true},set:{on in
                if on {confirm=item} else {store.settings[keyPath:item.key]=false}
            })).labelsHidden().toggleStyle(GlassSwitch())
        }
    }
    var body:some View {
        let renderer=Binding(get:{store.settings.surfaceRenderer ?? .automatic},set:{store.settings.surfaceRenderer=$0})
        SettingsGroup(title:"界面渲染") {
            SettingsRow(title:"界面效果渲染",note:renderer.wrappedValue.detail) {
                GlassChoice(title:"界面效果渲染",selection:renderer,values:SurfaceRenderer.allCases,name:{$0.title})
            }.help("此选项不影响 Minecraft 的渲染设备。")
        }
        SettingsGroup(title:"启动性能") {
            control(.accelerate)
            Divider()
            control(.timing)
        }.alert(item:$confirm) {item in
            Alert(title:Text("启用实验性功能？"),
                  message:Text(NativeText.localized(item.note)+NativeText.localized("\n遇到启动异常时，可在此处关闭并重试。")),
                  primaryButton:.default(Text("启用")){store.settings[keyPath:item.key]=true},
                  secondaryButton:.cancel(Text("取消")))
        }
    }
}
