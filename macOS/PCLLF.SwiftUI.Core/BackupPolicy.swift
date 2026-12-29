// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct PointPolicy:Codable,Equatable {
    var automatic = true
    var limit = 10
    var keepAll = true
    static var worlds:Self {Self(automatic:true,limit:5,keepAll:false)}
    func count(_ maxCount:Int)->Int {keepAll ? 0:min(maxCount,max(1,limit))}
}

extension WorkbenchStore {
    func withProtection(_ input:Parameters,for id:String)->Parameters {
        var result = input
        let options = settings.overrides[key(id)]
        let history = options?.historyPolicy ?? settings.historyPolicy ?? PointPolicy()
        let worlds = options?.worldPolicy ?? settings.worldPolicy ?? .worlds
        result["shared"] = isShared(id)
        result["protection"] = ["autoHistory":history.automatic,"historyLimit":history.count(100),
                                "autoWorld":worlds.automatic,"worldLimit":worlds.count(50)] as Parameters
        return result
    }

    func openBackupLocation(_ input:Parameters,history:Bool,point:String? = nil) {
        guard !preview else {return}
        var request = input
        request["action"] = point == nil ? "folder":"details"
        request["point"] = point
        Task {
            do {
                let file:LocalPath = try await Core.call(history ? .history:.worldBackup,request)
                let url = URL(fileURLWithPath:file.path)
                if point == nil {NSWorkspace.shared.open(url)}
                else {NSWorkspace.shared.activateFileViewerSelecting([url])}
            } catch {failure = Message(text:error.localizedDescription)}
        }
    }
}

struct BackupPolicyControls:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let id:String?
    let worlds:Bool
    private var global:PointPolicy {
        worlds ? store.settings.worldPolicy ?? .worlds:store.settings.historyPolicy ?? PointPolicy()
    }
    private var custom:PointPolicy? {
        guard let id,let options = store.settings.overrides[store.key(id)] else {return nil}
        return worlds ? options.worldPolicy:options.historyPolicy
    }
    private func write(_ policy:PointPolicy?) {
        if let id {
            let key = store.key(id)
            var options = store.settings.overrides[key] ?? InstanceSettings()
            if worlds {options.worldPolicy = policy} else {options.historyPolicy = policy}
            store.settings.overrides[key] = options == InstanceSettings() ? nil:options
        } else if worlds {store.settings.worldPolicy = policy}
        else {store.settings.historyPolicy = policy}
    }
    private var value:Binding<PointPolicy> {Binding(get:{custom ?? global},set:{write($0)})}
    var body:some View {
        let policy = value
        let show = id == nil || custom != nil
        SettingsGroup(title:worlds ? "存档自动备份":"还原点设置") {
            if id != nil {
                let follow = Binding(get:{custom == nil},set:{write($0 ? nil:global)})
                SettingsRow(title:"配置来源",note:"跟随全局默认，或为这个实例单独设置。") {
                    GlassChoice(title:"配置来源",selection:follow,values:[true,false]) {$0 ? "跟随全局设置":"实例独立配置"}
                }
                if show {Divider()}
            }
            if show {
                SettingsRow(title:worlds ? "自动备份":"自动创建",note:worlds ?
                    "正常退出游戏或更新 Minecraft 前自动备份世界。" :
                    "启动游戏或更新模组前记录环境。修改组件、整包升级和还原前始终保留安全副本。") {
                    Toggle("自动创建",isOn:policy.automatic).labelsHidden().toggleStyle(GlassSwitch())
                }
                Divider()
                SettingsRow(title:"保留策略",note:worlds ? "手动备份不计入每个世界的保留份数。":"只限制自动还原点，手动还原点不计入。") {
                    GlassChoice(title:"保留策略",selection:policy.keepAll,values:[true,false]) {$0 ? "全部保留":"保留最近若干份"}
                }
                if !policy.wrappedValue.keepAll {
                    Divider()
                    let limit = worlds ? 50:100
                    SettingsRow(title:"保留份数",note:"范围 1 到 \(limit)，下次创建自动备份时生效。") {
                        Stepper("\(policy.wrappedValue.count(limit)) 份",value:policy.limit,in:1...limit)
                    }
                }
            } else {
                Text(NativeText.localized("全局设置 · ")+NativeText.localized(global.automatic ? "自动创建":"手动创建")+" · "+(global.keepAll ? NativeText.localized("全部保留"):NativeText.format("保留 {0} 份",global.limit)))
                    .font(.callout).opacity(0.8).padding(.bottom,10)
            }
            if id == nil && !worlds {
                Divider()
                BackupLocationRow()
            }
        }.animation(style.spring,value:show).animation(style.fade,value:policy.wrappedValue.keepAll)
            .disabled(store.locked)
    }
}

struct PreparedPoint:Decodable {let point:String?}
struct ProtectedGame {
    var input:Parameters
    let point:String?
    var session:String?
    var personal:PersonalSyncRun?

    static func prepare(_ request:Parameters) async throws -> Self {
        var input = request
        input["action"] = "prepare"
        let result:PreparedPoint = try await Core.call(.history,input)
        return ProtectedGame(input:input,point:result.point)
    }

    func track(_ pid:Int32) async throws -> String {
        struct Tracking:Decodable {let session:String}
        var args = input
        args["action"] = "track"
        args["pid"] = pid
        let result:Tracking = try await Core.call(.history,args)
        return result.session
    }

    func finish(normal:Bool,report:@escaping ProgressUpdate) async throws -> String {
        var args = input
        args["action"] = "complete"
        args["normal"] = normal
        args["point"] = point
        args["session"] = session
        let result:PublishedFile
        do {result = try await Core.call(.history,args,report:report)}
        catch {
            // A backup failure must not silently discard a separate settings change.
            if normal,let personal {_ = try? await personal.capture()}
            throw error
        }
        guard normal,let personal else {return result.id}
        return result.id+"\n"+(try await personal.capture())
    }
}
