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

    @MainActor func current(in store:WorkbenchStore) -> Bool {
        root == store.root.path && volume == (store.settings.gameVolume ?? "") &&
            revision == store.revision && store.scan.instances.contains{$0.id == id}
    }
    @MainActor func canWrite(_ store:WorkbenchStore) -> Bool {
        current(in:store) && !store.locked && !store.scanning && !store.preview
    }
    var input:Parameters {["root":root,"gameVolume":volume,"id":id]}
}

struct InstanceContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    let id:String
    let pane:InstancePane

    var body:some View {
        let scope = InstanceRevision(root:store.root.path,volume:store.settings.gameVolume ?? "",id:id,revision:store.revision)
        if pane == .keys,let item = store.scan.instances.first(where:{$0.id == id}) {
            LocalContent(item:item,pane:pane)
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
                InstanceLaunchPreferences(item:item,pane:pane,scope:scope)
            } else if pane == .login {
                InstanceLoginView(item:item).id(scope)
            } else if pane == .sync {
                LocalSyncContent(initialSource:item.id)
            } else if pane == .clone {
                CloneContent(item:item)
            } else {
                LocalContent(item:item,pane:pane)
            }
        } else {
            EmptyViewHint(symbol:"cube",title:"找不到此实例",note:"请返回实例列表，重新扫描游戏目录。")
            Action(title:"返回实例列表",symbol:"chevron.left") {store.nav.replace(.library)}
        }
    }
}

private func instanceBytes(_ size:Int64) -> String {
    ByteCountFormatter.string(fromByteCount:size,countStyle:.file)
}

struct WorldBackups:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:LocalScope
    let details:Details
    @State private var restore:Details.Point?

    var body:some View {
        Surface(title:"备份（\(details.backups.count)）") {
            Action(title:"备份所有存档",symbol:"tray.and.arrow.down"){backupAll()}.disabled(!scope.writable(store) || details.worlds.isEmpty)
            if details.backups.isEmpty {Text("备份世界后，可在这里恢复副本。").opacity(0.75)}
            LazyVStack(spacing:4) {
                ForEach(details.backups) { point in
                    InstanceFileRow {
                        Image(systemName:"clock.arrow.circlepath").font(.system(size:21))
                        VStack(alignment:.leading,spacing:5) {
                            Text(point.name).fontWeight(.medium).lineLimit(1).help(point.name)
                            Text("\(point.created) · \(instanceBytes(point.size))").font(.system(size:12)).opacity(0.76)
                        }.frame(maxWidth:.infinity,alignment:.leading)
                        Action(title:"恢复为新世界") {restore = point}.disabled(!scope.writable(store))
                    }
                }
            }
        }
        .alert("恢复为新世界？",isPresented:Binding(get:{restore != nil},set:{if !$0 {restore = nil}}),presenting:restore) { point in
            Button("取消",role:.cancel) {}
            Button("创建新世界") {
                guard scope.writable(store) else {return}
                store.manage(.restore,item:item,extra:["point":point.id])
            }
        } message:{ point in
            Text("将从「\(point.name)」在 \(point.created) 的备份创建一个独立副本。已有世界会保留。")
        }
    }
    private func backupAll() {
        guard scope.writable(store),!details.worlds.isEmpty else {return}
        let worlds = details.worlds
        store.perform("备份存档") { report in
            defer {store.resourcesChanged()}
            for (index,world) in worlds.enumerated() {
                try Task.checkCancellation()
                var input = scope.input
                input["world"] = world.id
                let _:PublishedFile = try await Core.call(.backup,input) { _,fraction in
                    report("备份 \(world.name)",(Double(index)+fraction)/Double(worlds.count))
                }
            }
            return "已备份 \(worlds.count) 个存档"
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
