// SPDX-License-Identifier: MPL-2.0
import Foundation
import SwiftUI

enum CommunitySource:String,Codable,CaseIterable,Sendable {
    case mirror,adaptive,preferred,direct
    var title:String {
        switch self {
        case .mirror:return "尽量使用镜像源"
        case .adaptive:return "官方源慢时切换"
        case .preferred:return "尽量使用官方源"
        case .direct:return "仅使用官方源"
        }
    }
    var note:String {
        switch self {
        case .direct:return "只连接官方服务。使用 CurseForge 需要本机 API Key。"
        case .mirror:return "优先使用 MCIM 公共镜像，可能缺少刚更新的版本。密钥仅发送到官方接口。"
        default:return "官方源不可用或未设置 CurseForge API Key 时使用 MCIM 公共镜像。密钥仅发送到官方接口。"
        }
    }
    private final class Selection:@unchecked Sendable {
        let lock=NSLock()
        var choice=CommunitySource.preferred
    }
    private static let selection=Selection()
    static func use(_ value:Self?) {selection.lock.withLock{selection.choice=value ?? .preferred}}
    static func attach(_ command:Operation,to request:inout Parameters) {
        switch command {
        case .search,.projectVersions,.resourceIndex,.resource,.saveResource,.completeDependencies,
             .updates,.updateLocal,.modpack,.cursePack,.packUpdate,.packSearch,.packFile,.components,.install,.repair:
            request["communitySource"]=selection.lock.withLock{selection.choice.rawValue}
        default: break
        }
    }
    static func canUseMirror(_ request:Parameters)->Bool {
        guard let name=request["communitySource"] as? String,let mode=Self(rawValue:name) else {return false}
        return mode != .direct
    }
}

struct CommunityDownloadSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var confirm=false
    private func flag(_ key:WritableKeyPath<Preferences,Bool?>,_ fallback:Bool=true)->Binding<Bool> {
        Binding(get:{store.settings[keyPath:key] ?? fallback},set:{store.settings[keyPath:key]=$0})
    }
    var body:some View {
        let sources=Binding(get:{store.settings.communitySource ?? .preferred},set:{store.settings.communitySource=$0})
        let dependencies=flag(\.downloadModDependencies)
        let compatibility=flag(\.downloadModCompatibility)
        let auto=Binding(get:{store.settings.installVerifiedDependencies==true},set:{value in
            if value {confirm=true} else {store.settings.installVerifiedDependencies=false}
        })
        SettingsRow(title:"下载前检查 Mod 兼容性",note:"和目标实例中启用的 Mod 一起核对。关闭后仍核对游戏版本和加载器。") {
            Toggle("下载前检查 Mod 兼容性",isOn:compatibility).labelsHidden().toggleStyle(GlassSwitch())
        }
        Divider()
        SettingsRow(title:"下载 Mod 时检查前置",note:"查找必需前置和兼容版本。启动检查使用独立设置。") {
            Toggle("下载 Mod 时检查前置",isOn:dependencies).labelsHidden().toggleStyle(GlassSwitch())
        }
        Divider()
        SettingsRow(title:"自动下载必需前置",note:"单个 Mod 的前置全部核实后直接安装。批量安装、缺失、冲突或兼容性未知时仍需审阅。") {
            Toggle("自动下载必需前置",isOn:auto).labelsHidden().toggleStyle(GlassSwitch())
                .disabled(!dependencies.wrappedValue || !compatibility.wrappedValue)
        }.alert("自动安装已核对的必需前置？",isPresented:$confirm) {
            Button("取消",role:.cancel){}
            Button("启用"){store.settings.installVerifiedDependencies=true}
        } message:{
            Text("点击「检查并安装 Mod」会把所选版本和已核对的必需前置一起写入实例。模组能运行代码，请只选择可信作者。")
        }
        Divider()
        SettingsRow(title:"资源来源",note:sources.wrappedValue.note) {
            GlassChoice(title:"资源来源",selection:sources,values:CommunitySource.allCases,name:{$0.title})
        }
        Divider()
    }
}
