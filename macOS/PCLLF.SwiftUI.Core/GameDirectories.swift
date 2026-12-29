// SPDX-License-Identifier: MPL-2.0
import SwiftUI

// Like LaunchArgumentIndieV2, this is a default for future installations.
// Existing and imported profiles are isolated unless explicitly switched.
enum DefaultIsolation:String,Codable,CaseIterable {
    case none, modded, snapshots, moddedOrSnapshots, all
    var title:String {
        switch self {
        case .none:return "不启用"
        case .modded:return "隔离可安装 Mod 的版本"
        case .snapshots:return "隔离非正式版"
        case .moddedOrSnapshots:return "隔离可安装 Mod 的版本与非正式版"
        case .all:return "隔离所有版本"
        }
    }
    func isolate(modded:Bool,snapshot:Bool)->Bool {
        switch self {
        case .none:return false
        case .modded:return modded
        case .snapshots:return snapshot
        case .moddedOrSnapshots:return modded || snapshot
        case .all:return true
        }
    }
}

extension Preferences {
    func initialOptions(loader:Loader,snapshot:Bool,installsMods:Bool = false)->InstanceSettings? {
        // Bundled files stay with their version. Never install them into the
        // game root, where another version could load them without consent.
        if installsMods || (defaultIsolation ?? .all).isolate(modded:loader != .vanilla,snapshot:snapshot) {return nil}
        return InstanceSettings(shared:true)
    }
}

extension WorkbenchStore {
    func isShared(_ id:String)->Bool {settings.overrides[key(id)]?.shared == true}
    func gameFolder(_ id:String)->URL {isShared(id) ? root:folder(id)}
    func resourceScope(_ id:String)->String {key(isShared(id) ? ".shared":id)}
}

struct InstanceIsolationRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    let scope:InstanceRevision
    @State private var confirming = false
    private var policy:Binding<Bool> {
        Binding(get:{scope.shared},set:{next in
            if scope.canWrite(store),next != scope.shared {confirming = true}
        })
    }
    private func change() {
        guard scope.canWrite(store) else {return}
        let key = store.key(scope.id)
        var value = store.settings.overrides[key] ?? InstanceSettings()
        value.shared = scope.shared ? nil:true
        store.settings.overrides[key] = value == InstanceSettings() ? nil:value
        store.resourcesChanged()
        store.show(scope.shared ? "已改用独立游戏目录":"已切换到共享游戏目录")
    }
    var body:some View {
        let active = store.gameFolder(scope.id)
        let next = scope.shared ? store.folder(scope.id):store.root
        SettingsRow(title:"版本隔离",note:scope.shared ? "共用存档、Mod、截图和游戏设置。":"仅在这个版本的文件夹中读写游戏数据。") {
            GlassChoice(title:"版本隔离",selection:policy,values:[false,true]) {$0 ? "不启用（共享）":"启用（独立）"}
        }.disabled(!scope.canWrite(store))
        Text((active.path as NSString).abbreviatingWithTildeInPath)
            .font(.system(size:12)).textSelection(.enabled).opacity(0.78)
            .fixedSize(horizontal:false,vertical:true).padding(.bottom,12)
            .alert("调整版本隔离？",isPresented:$confirming) {
                Button("取消",role:.cancel){}
                Button("切换目录",action:change)
            } message:{
                Text(NativeText.format("「{0}」将使用\n{1}\n\n",scope.id,next.path) +
                     NativeText.localized(scope.shared ? "原有共享文件会保留。":"共用此目录的版本会读取同一份存档、Mod 和配置。请先确认兼容性。") +
                     NativeText.localized("文件不会自动迁移，切回原设置即可继续使用原目录。"))
            }
    }
}
