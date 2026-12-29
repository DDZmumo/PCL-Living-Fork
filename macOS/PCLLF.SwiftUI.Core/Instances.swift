// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

// The identity includes the game root. Results and confirmations from a previous
// inspection cannot be applied to another folder, even for identical instance IDs.
struct InstanceRevision:Hashable {
    let root:String
    let volume:String
    let id:String
    let revision:Int
    var shared = false

    @MainActor func current(in store:WorkbenchStore) -> Bool {
        root == store.root.path && volume == (store.settings.gameVolume ?? "") &&
        revision == store.revision && shared == store.isShared(id) && store.scan.instances.contains{$0.id == id}
    }
    @MainActor func canWrite(_ store:WorkbenchStore) -> Bool {
        current(in:store) && !store.locked && !store.scanning && !store.preview
    }
    var input:Parameters {["root":root,"gameVolume":volume,"id":id,"shared":shared]}
}

struct InstanceContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    let id:String
    let pane:InstancePane

    var body:some View {
        let scope = InstanceRevision(root:store.root.path,volume:store.settings.gameVolume ?? "",id:id,revision:store.revision,shared:store.isShared(id))
        if pane == .keys,let item = store.scan.instances.first(where:{$0.id == id}) {
            LocalContent(item:item,pane:pane).id(scope)
        } else {
            StackPage {content(scope)}
        }
    }

    @ViewBuilder private func content(_ scope:InstanceRevision) -> some View {
        if let item = store.scan.instances.first(where:{$0.id == id}) {
            if store.running != nil {
                Label("游戏运行中，退出后可修改实例。",systemImage:"lock").padding(12).frosted()
            }
            if pane == .overview {
                InstanceOverview(item:item,scope:scope)
            } else if pane == .setup || pane == .java {
                InstanceLaunchPreferences(item:item,pane:pane,scope:scope).id(store.settingsRevision)
            } else if pane == .login {
                InstanceLoginView(item:item).id(scope)
            } else if pane == .components {
                InstanceComponentsView(item:item,scope:scope).id(scope)
            } else if pane == .packUpdate {
                InstancePackUpdateView(item:item,scope:scope).id(scope)
            } else if pane == .packExport {
                InstancePackExportView(item:item,scope:scope).id(scope)
            } else if pane == .history {
                InstanceHistoryView(scope:scope).id(scope)
            } else if pane == .sync {
                LocalSyncContent(initialSource:item.id)
            } else if pane == .clone {
                CloneContent(item:item).id(scope)
            } else {
                LocalContent(item:item,pane:pane)
            }
        } else {
            EmptyViewHint(symbol:"cube",title:"找不到此实例",note:"请返回实例列表，重新扫描游戏目录。")
            Action(title:"返回实例列表",symbol:"chevron.left") {store.nav.replace(.library)}
        }
    }
}

struct InstanceFileRow<Content:View>:View {
    @Environment(\.workbench) private var style
    @State private var hover = false
    var selected = false
    @ViewBuilder var content:Content
    var body:some View {
        HStack(spacing:12) {content}.padding(.horizontal,8).padding(.vertical,2).frame(minHeight:44)
            .background(style.ink.opacity(selected ? 0.14:hover ? 0.08:0),in:RoundedRectangle(cornerRadius:8))
            .onHover {hover = $0}.animation(style.fade,value:hover)
    }
}
