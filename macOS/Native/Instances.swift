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
            } else if [.packs,.shaders,.screenshots,.schematics].contains(pane) {
                LocalContent(item:item,pane:pane)
            } else {
                InstanceFiles(item:item,scope:scope,pane:pane).id(scope)
            }
        } else {
            EmptyViewHint(symbol:"cube",title:"找不到此实例",note:"请返回实例列表，重新扫描游戏目录。")
            Action(title:"返回实例列表",symbol:"chevron.left") {store.nav.replace(.library)}
        }
    }
}

private struct InstanceFiles:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    let pane:InstancePane
    @State private var details:Details?
    @State private var failure:String?
    @State private var attempt = 0

    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            if let details {
                if pane == .mods {
                    InstanceMods(item:item,scope:scope,mods:details.mods)
                } else {
                    InstanceWorlds(item:item,scope:scope,details:details)
                }
            } else if let failure {
                EmptyViewHint(symbol:"exclamationmark.triangle",title:"无法读取实例文件",note:failure)
                Action(title:"重试",symbol:"arrow.clockwise") {attempt += 1}
            } else {
                ProgressView("正在读取实例文件").controlSize(.small).frame(maxWidth:.infinity).padding(30)
            }
        }.task(id:attempt) {
            failure = nil
            if store.preview {details = Details(worlds:[],backups:[],mods:[]);return}
            do {
                let result:Details = try await Core.call(.inspect,scope.input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                details = result
            } catch {
                guard !Task.isCancelled,scope.current(in:store) else {return}
                failure = error.localizedDescription
            }
        }
    }
}

private func instanceBytes(_ size:Int64) -> String {
    ByteCountFormatter.string(fromByteCount:size,countStyle:.file)
}

private struct InstanceMods:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    let mods:[Details.Mod]
    @State private var filter = 0
    @State private var query = ""
    @State private var descending = false
    @State private var check = 0
    @State private var checking = false
    @State private var result:Dependents?
    @State private var failure:String?

    var body:some View {
        let active = store.current?.id == item.id
        let moddable = item.loader.hasPrefix("Fabric") || item.installerRequired
        let unlocked = scope.canWrite(store) && !checking
        let visible = mods.filter {
            (filter == 0 || $0.enabled == (filter == 1)) &&
            (query.isEmpty || $0.id.localizedCaseInsensitiveContains(query))
        }.sorted {left,right in
            if let a = Int64(left.stamp),let b = Int64(right.stamp),a != b {
                return descending ? a < b:a > b
            }
            return left.id.localizedStandardCompare(right.id) == .orderedAscending
        }
        LocalSearch(query:$query,prompt:"搜索 Mod") {if !store.locked {store.resourcesChanged()}}.frosted(radius:8)
        VStack(alignment:.leading,spacing:10) {
            HStack(spacing:8) {
                Action(title:"打开文件夹",symbol:"folder",prominent:true) {
                    InstanceLocation.open(item,in:store,child:"mods")
                }.disabled(!unlocked)
                Action(title:"下载新 Mod",symbol:"arrow.down.to.line") {
                    guard store.current?.id == item.id,scope.canWrite(store),moddable else {return}
                    store.nav.push(.download(.mod))
                }.disabled(!unlocked || !active || !moddable)
                Action(title:"检查依赖",symbol:"checklist") {check += 1}.disabled(!unlocked || mods.isEmpty)
                Spacer(minLength:0)
                if checking {ProgressView().controlSize(.small)}
            }
            if !moddable || !active {
                Text(!moddable ? "请先安装 Fabric、Forge 或 NeoForge。":"请先将此实例设为当前实例，再下载模组。")
                    .font(.system(size:12)).opacity(0.75)
            }
            if let failure {Label(failure,systemImage:"exclamationmark.triangle")}
            if let result {
                Divider()
                Text("已检查 \(result.count) 个启用的模组").fontWeight(.medium)
                if result.errors.isEmpty && result.warnings.isEmpty {
                    Label("未发现依赖问题",systemImage:"checkmark.circle")
                }
                ForEach(result.errors,id:\.self) {message in
                    Label(message,systemImage:"xmark.octagon.fill").textSelection(.enabled)
                }
                ForEach(result.warnings,id:\.self) {message in
                    Label(message,systemImage:"exclamationmark.triangle").textSelection(.enabled)
                }
            }
        }.padding(.horizontal,12).padding(.vertical,10).frosted(radius:14).task(id:check) {
            guard check > 0,scope.canWrite(store) else {return}
            checking = true
            result = nil
            failure = nil
            defer {checking = false}
            do {
                let report:Dependents = try await Core.call(.dependencies,scope.input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                result = report
            } catch {
                guard !Task.isCancelled,scope.current(in:store) else {return}
                failure = error.localizedDescription
            }
        }
        if mods.isEmpty {
            EmptyViewHint(symbol:"puzzlepiece.extension",title:"尚未安装 Mod",note:"可从资源中心下载，或将模组放入此实例的 mods 文件夹。")
        } else {
            LazyVStack(alignment:.leading,spacing:3) {
                HStack(spacing:4) {
                    ResourceFilter(title:"全部",symbol:"list.bullet",selected:filter == 0){filter = 0}
                    ResourceFilter(title:"已启用",symbol:"checkmark.circle",selected:filter == 1){filter = 1}
                    ResourceFilter(title:"已禁用",symbol:"minus.circle",selected:filter == 2){filter = 2}
                    Spacer(minLength:0)
                    Text("\(visible.count) 项").font(.system(size:12)).monospacedDigit()
                    IconAction(symbol:descending ? "arrow.up":"arrow.down",help:"按修改时间排序",size:28) {descending.toggle()}
                }.padding(.horizontal,4)
                if visible.isEmpty {Text("没有匹配的 Mod").opacity(0.75).padding(10)}
                ForEach(visible) { mod in
                    InstanceFileRow {
                        Image(systemName:mod.enabled ? "puzzlepiece.extension.fill":"puzzlepiece.extension")
                            .font(.system(size:19)).frame(width:26).opacity(mod.enabled ? 1:0.55)
                        VStack(alignment:.leading,spacing:4) {
                            Text(mod.id).lineLimit(1).truncationMode(.middle).help(mod.id)
                            Text((mod.enabled ? "已启用":"已停用")+" · "+instanceBytes(mod.size))
                                .font(.system(size:12)).opacity(0.74)
                        }.frame(maxWidth:.infinity,alignment:.leading)
                        Action(title:mod.enabled ? "停用":"启用") {
                            guard scope.canWrite(store) else {return}
                            store.manage(.toggle,item:item,extra:["file":mod.id,"size":mod.size,"stamp":mod.stamp])
                        }.disabled(!unlocked).accessibilityHint(mod.id)
                    }
                }
            }.padding(.horizontal,10).padding(.vertical,6).frosted(radius:10)
        }
    }
}

private struct InstanceWorlds:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    let details:Details
    @State private var restore:Details.Point?
    @State private var query = ""

    var body:some View {
        let visible = details.worlds.filter {world in
            query.isEmpty || [world.id,world.name,world.version,world.seed].contains {$0.localizedCaseInsensitiveContains(query)}
        }
        VStack(alignment:.leading,spacing:10) {
            LocalSearch(query:$query,prompt:"搜索存档") {if !store.locked {store.resourcesChanged()}}
            HStack(spacing:8) {
                Action(title:"打开文件夹",symbol:"folder",prominent:true) {InstanceLocation.open(item,in:store,child:"saves")}
                    .disabled(!scope.canWrite(store))
                Action(title:"立即备份",symbol:"tray.and.arrow.down") {backupAll()}.disabled(!scope.canWrite(store) || details.worlds.isEmpty)
            }
        }.padding(.horizontal,12).padding(.vertical,10).frosted()
        Surface(title:"存档（\(visible.count)）") {
            if visible.isEmpty {Text(details.worlds.isEmpty ? "此实例中还没有单人世界。":"没有匹配的存档。").opacity(0.75)}
            LazyVStack(spacing:4) {
                ForEach(visible) { world in
                    InstanceFileRow {
                        Image(systemName:"globe.asia.australia").font(.system(size:22))
                        VStack(alignment:.leading,spacing:5) {
                            Text(world.name).font(.system(size:15,weight:.medium)).lineLimit(1).help(world.id)
                            let summary = [world.version,world.played].filter{!$0.isEmpty}.joined(separator:" · ")
                            if !summary.isEmpty {Text(summary).font(.system(size:12)).opacity(0.78)}
                            if !world.seed.isEmpty {
                                Text("种子  "+world.seed).monospacedDigit().font(.system(size:12))
                                    .textSelection(.enabled).opacity(0.78)
                            }
                        }.padding(.vertical,8).frame(maxWidth:.infinity,alignment:.leading)
                        if store.current?.id == item.id && item.ready {
                            IconAction(symbol:"play",help:"继续游玩 "+world.name) {store.launch(world:world.id)}
                                .disabled(!scope.canWrite(store))
                        }
                        Action(title:"备份",symbol:"tray.and.arrow.down") {
                            guard scope.canWrite(store) else {return}
                            store.manage(.backup,item:item,extra:["world":world.id])
                        }.disabled(!scope.canWrite(store)).accessibilityHint(world.name)
                    }
                }
            }
        }
        Surface(title:"备份（\(details.backups.count)）") {
            if details.backups.isEmpty {Text("备份世界后，可在这里恢复副本。").opacity(0.75)}
            LazyVStack(spacing:4) {
                ForEach(details.backups) { point in
                    InstanceFileRow {
                        Image(systemName:"clock.arrow.circlepath").font(.system(size:21))
                        VStack(alignment:.leading,spacing:5) {
                            Text(point.name).fontWeight(.medium).lineLimit(1).help(point.name)
                            Text("\(point.created) · \(instanceBytes(point.size))").font(.system(size:12)).opacity(0.76)
                        }.frame(maxWidth:.infinity,alignment:.leading)
                        Action(title:"恢复为新世界") {restore = point}.disabled(!scope.canWrite(store))
                    }
                }
            }
        }
        .alert("恢复为新世界？",isPresented:Binding(get:{restore != nil},set:{if !$0 {restore = nil}}),presenting:restore) { point in
            Button("取消",role:.cancel) {}
            Button("创建新世界") {
                guard scope.canWrite(store) else {return}
                store.manage(.restore,item:item,extra:["point":point.id])
            }
        } message:{ point in
            Text("将从「\(point.name)」在 \(point.created) 的备份创建一个独立副本。已有世界会保留。")
        }
    }
    private func backupAll() {
        guard scope.canWrite(store),!details.worlds.isEmpty else {return}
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
