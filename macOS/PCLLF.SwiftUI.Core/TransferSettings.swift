// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct TransferPreferences:Codable,Equatable,Sendable {
    enum Source:String,Codable,CaseIterable,Sendable {
        case mirror,adaptive,official
        var title:String {
            switch self {
            case .mirror:return "优先使用镜像"
            case .adaptive:return "官方源慢时切换"
            case .official:return "仅使用官方源"
            }
        }
    }
    var files = Source.adaptive
    var catalog = Source.adaptive
    var threads = 0
    var speed = 42

    // Keep the 43 positions of LF's ToolDownloadSpeed setting, including
    // half-MiB increments and the final unlimited position.
    var limitKiB:Int {
        switch speed {
        case 0...14:return Int((Double(speed+1)*102.4).rounded())
        case 15...31:return (speed-11)*512
        case 32...41:return (speed-21)*1024
        default:return 0
        }
    }
    var label:String {limitKiB == 0 ? "不限速":String(format:"%.1f MiB/s",Double(limitKiB)/1024)}
    var request:Parameters {["threads":min(16,max(0,threads)),"limitKiB":limitKiB,
                             "files":files.rawValue,"catalog":catalog.rawValue]}

    static func attach(_ policy:Self?,to input:Parameters,for command:Operation)->Parameters {
        guard let policy else {return input}
        var result = input
        switch command.rawValue {
        case "install","repair","runtime","components","packUpdate","modpack","cursePack","packFile","catalog",
             "saveVersion","saveComponent","saveResource","updateLocal","resource","completeDependencies",
             "terracotta","launcherUpdate","fileDownload":
            if result["transfers"] == nil {result["transfers"] = policy.request}
        default:break
        }
        return result
    }
}

extension WorkbenchStore {
    var catalogParameters:Parameters {
        TransferPreferences.attach(settings.transfers ?? TransferPreferences(),to:[:],for:.catalog)
    }
}

struct TransferSettingsView:View {
    @EnvironmentObject private var store:WorkbenchStore
    private var settings:TransferPreferences {store.settings.transfers ?? TransferPreferences()}
    private func binding<T>(_ path:WritableKeyPath<TransferPreferences,T>)->Binding<T> {
        Binding(get:{settings[keyPath:path]},set:{value in
            var updated = settings
            updated[keyPath:path] = value
            if updated.catalog != settings.catalog {store.downloadHistory.catalog = []}
            store.settings.transfers = updated
        })
    }
    private func slider(_ path:WritableKeyPath<TransferPreferences,Int>)->Binding<Double> {
        let native = binding(path)
        return Binding(get:{Double(native.wrappedValue)},set:{native.wrappedValue = Int($0.rounded())})
    }
    var body:some View {
        SettingsGroup(title:"下载源与速度") {
            SettingsRow(title:"文件下载源",note:"可从 BMCLAPI 获取游戏文件，校验值仍取自官方清单。") {
                GlassChoice(title:"文件下载源",selection:binding(\.files),values:TransferPreferences.Source.allCases){$0.title}
            }
            Divider()
            SettingsRow(title:"版本列表源",note:"镜像可能尚未同步最新版本。安装时会再次核对官方版本。") {
                GlassChoice(title:"版本列表源",selection:binding(\.catalog),values:TransferPreferences.Source.allCases){$0.title}
            }
            Divider()
            SettingsRow(title:"每个任务的最大线程数",note:"自动时按文件类型选择并行下载数。") {
                SettingsSlider(title:"最大线程数",value:slider(\.threads),range:0...16,step:1,
                               display:settings.threads == 0 ? "自动":"\(settings.threads) 个").frame(maxWidth:245)
            }
            Divider()
            SettingsRow(title:"速度限制",note:"同一任务的多个文件共用限速。新任务开始时生效。") {
                SettingsSlider(title:"速度限制",value:slider(\.speed),range:0...42,step:1,
                               display:settings.label,labelWidth:88).frame(maxWidth:255)
            }
            Divider()
            SettingsRow(title:"重置下载源与速度",note:"账号登录与启动器外部安装器不使用这些镜像设置。") {
                Action(title:"恢复默认"){store.settings.transfers = nil;store.downloadHistory.catalog = []}
                    .disabled(store.settings.transfers == nil)
            }
        }
    }
}
