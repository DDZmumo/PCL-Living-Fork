// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers
import QuickLook

struct ResourceMatches:Decodable {
    struct Match:Decodable {
        let file,stamp,current:String
        let project:Project
        let latest,revision:String?
    }
    let items:[Match]
    let warning:String?
}

struct ManagedEntry:Identifiable {
    let file:LocalInventory.Entry
    let mod:DependencyGraph.Mod?
    let world:Details.World?
    let match:ResourceMatches.Match?
    let key:String
    let locked,favorite:Bool
    var modStyle:Int?
    var id:String {file.id}
    private var modTitle:String {
        match?.project.translatedName ?? mod?.translatedName ?? match?.project.title ?? mod?.name ?? CommunityNames.stem(id)
    }
    var name:String {
        if let modStyle {return modStyle == 1 ? CommunityNames.stem(id):modTitle}
        return mod?.name ?? world?.name ?? match?.project.title ?? file.id
    }
    var version:String {mod?.version ?? world?.version ?? match?.current ?? ""}
    var disabled:Bool {!file.directory && id.lowercased().hasSuffix(".disabled")}
    var updatable:Bool {!locked && match?.revision != nil}
    var selection:Parameters {["file":id,"stamp":file.stamp]}
    var title:String {
        let summary = mod?.summary ?? match?.project.summary ?? ""
        if let world {return world.summary}
        if let modStyle {
            let other = modStyle == 1 ? modTitle:CommunityNames.stem(id)
            let tags = match?.project.tags?.joined(separator:" / ") ?? ""
            return [other == name ? "":other,tags,summary.isEmpty ? file.detail:summary]
                .filter{!$0.isEmpty}.joined(separator:" · ")
        }
        return [id == name ? "":id,summary.isEmpty ? file.detail:summary].filter{!$0.isEmpty}.joined(separator:" · ")
    }
    var info:String {
        var lines = [name + (version.isEmpty ? "":"  "+version),title]
        if let mod,!mod.loaderIDs.isEmpty {lines.append("Mod ID  "+mod.loaderIDs.joined(separator:", "))}
        if let latest = match?.latest {lines.append(NativeText.localized("可用版本  ")+latest)}
        lines.append(file.date + (file.size > 0 ? " · "+ByteCountFormatter.string(fromByteCount:file.size,countStyle:.file):""))
        return lines.joined(separator:"\n")
    }
}

enum ManagedFilter:String,CaseIterable {
    case duplicates = "重复模组"
    case all = "全部", updates = "可更新", on = "已启用", off = "已禁用", locked = "已锁定", files = "文件", folders = "文件夹", saved = "已收藏"
    var symbol:String {
        switch self {
        case .all:return "list.bullet"
        case .updates:return "arrow.up.circle"
        case .on:return "checkmark.circle"
        case .off:return "minus.circle"
        case .locked:return "lock"
        case .files:return "doc"
        case .folders:return "folder"
        case .saved:return "heart"
        case .duplicates:return "square.on.square"
        }
    }
    func accepts(_ entry:ManagedEntry)->Bool {
        switch self {
        case .all:return true
        case .updates:return entry.updatable
        case .on:return !entry.disabled
        case .off:return entry.disabled
        case .locked:return entry.locked
        case .files:return !entry.file.directory
        case .folders:return entry.file.directory
        case .saved:return entry.favorite
        case .duplicates:return entry.mod?.duplicate == true
        }
    }
}
enum ManagedOrder:String,CaseIterable {
    case added = "添加时间",modified = "修改时间",name = "名称",size = "大小"
    func before(_ a:ManagedEntry,_ b:ManagedEntry,descending:Bool)->Bool {
        let left:Int64,right:Int64
        switch self {
        case .added: left = a.file.added ?? 0;right = b.file.added ?? 0
        case .modified:left = a.file.modified ?? 0;right = b.file.modified ?? 0
        case .size:left = a.file.size;right = b.file.size
        case .name:
            let result = a.name.localizedStandardCompare(b.name)
            if result != .orderedSame {return descending ? result == .orderedDescending:result == .orderedAscending}
            left = 0;right = 0
        }
        if left == right {return a.id < b.id}
        return descending ? left > right:left < right
    }
}

struct ManagedResources:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) var style
    let scope:LocalScope
    let item:Instance
    var navigateFolder:(([ResourceFolderLevel])->Void)?
    @State var inventory:LocalInventory?
    @State var worlds:Details?
    @State var mods:[String:DependencyGraph.Mod] = [:]
    @State var graph:DependencyGraph?
    @State var matches:[String:ResourceMatches.Match] = [:]
    @State var query = ""
    @State var filter = ManagedFilter.all
    @State var order = ManagedOrder.added
    @State var descending = true
    @State var page = 0
    @State var selected = Set<String>()
    @State var selectionAnchor:String?
    @State var selectionCursor:String?
    @State var reselect = Set<String>()
    @State var renaming:ManagedEntry?
    @State var renameText = ""
    @State var detail:ManagedEntry?
    @State var worldExplorer:ExplorerInput?
    @State var showingDependencies = false
    @State var showingGraph = false
    @State var networkOrigin:ManagedEntry?
    @State var sorting = false
    @State var compact = false
    @State var indexing = false
    @State var hiddenBanner = false
    @State var checking = false
    @State var problem:String?
    @State var refresh = 0
    @State var drag = false
    @State var previewURL:URL?
    @State var pendingDelete:[ManagedEntry] = []
    @State var pendingUpdates:[ManagedEntry] = []
    @State var pendingImport:[URL] = []
    @State var confirmLookup = false
    @State var confirmFill = false
    @State var lookupTask:Task<Void,Never>?
    @State var generation = UUID()
    var pane:InstancePane {scope.pane}
    var kind:String {scope.input["kind"] as? String ?? ""}
    var source:ContentType? {
        switch pane {case .mods:return .mod;case .packs:return .pack;case .shaders:return .shader;case .worlds:return .map;default:return nil}
    }
    var noun:String {pane == .mods ? "Mod":pane.rawValue}
    var supportsUpdates:Bool {pane == .mods || pane == .packs || pane == .shaders}
    var canWrite:Bool {scope.writable(store) && !checking}
    var pageSize:Int {min(100,max(1,store.settings.resourcePageSize ?? 30))}
    var filters:[ManagedFilter] {
        var values:[ManagedFilter] = [.all]
        if pane == .mods {values += [.on,.off,.updates,.duplicates,.locked]}
        else if supportsUpdates {values += [.updates,.on,.off,.locked]}
        if [.packs,.shaders,.schematics].contains(pane) {values += [.files,.folders]}
        return values + [.saved]
    }
    func storageKey(_ name:String)->String {
        let folder = pane == .worlds ? "saves":kind
        let stem = supportsUpdates && name.lowercased().hasSuffix(".disabled") ? String(name.dropLast(9)):name
        return ([store.resourceScope(item.id),folder]+scope.folders.map(\.name)+[stem]).joined(separator:"/")
    }
    var all:[ManagedEntry] {
        let data = Dictionary(uniqueKeysWithValues:(worlds?.worlds ?? []).map{($0.id,$0)})
        return (inventory?.items ?? []).map {file in
            let matched = matches[file.id].flatMap{$0.stamp == file.stamp ? $0:nil}
            let key = storageKey(file.id)
            return ManagedEntry(file:file,mod:mods[file.id],world:data[file.id],match:matched,key:key,
                locked:file.locked == true,
                favorite:store.settings.favorites.contains(key) || (matched.map {m in store.settings.projects.contains{$0.id == m.project.id}} ?? false),
                modStyle:pane == .mods ? store.settings.modTitleStyle ?? 0:nil)
        }
    }
    private func resources(_ entries:[ManagedEntry],filtered:[ManagedEntry])->some View {
        let visible = Array(filtered.dropFirst(page*pageSize).prefix(pageSize))
        let ids = filtered.map(\.id)
        return VStack(spacing:4) {
            listHeader(entries)
            if inventory == nil && problem == nil {BlockLoader().frame(width:40,height:40).padding()}
            else if filtered.isEmpty {
                Text(inventory?.items.isEmpty == true ? NativeText.format("还没有{0}，可将文件拖到这里。",NativeText.localized(noun)):NativeText.localized("没有符合条件的项目。"))
                    .opacity(0.84).frame(maxWidth:.infinity).padding(24)
            } else {
                if pane == .screenshots {
                    LazyVGrid(columns:[GridItem(.adaptive(minimum:180),spacing:10)],spacing:10) {
                        ForEach(visible) {entry in screenshot(entry,order:ids)}
                    }
                } else {
                    LazyVStack(spacing:1) {ForEach(visible) {entry in row(entry,order:ids)}}
                }
                pageControls(filtered.count)
            }
        }.padding(10).frosted(radius:14)
            .background(ResourceKeyboard {event in handleKey(event,entries:filtered)})
            .alert("重命名资源",isPresented:Binding(get:{renaming != nil},set:{if !$0 {renaming = nil}}),presenting:renaming) {entry in
                TextField("新的名称",text:$renameText)
                Button("取消",role:.cancel){}
                Button("重命名"){rename(entry,to:renameText)}
                    .disabled(renameText.isEmpty || renameText == entry.id)
            } message:{entry in
                Text(pane == .worlds ? "只修改存档文件夹名称，游戏内显示的世界名称将保留。" :
                     entry.file.directory ? "请输入新的文件夹名称。":"请输入完整文件名，保留原有扩展名和禁用状态。")
            }
    }
    var body:some View {
        let entries = all
        let deleting = pendingDelete, upgrading = pendingUpdates, importing = pendingImport
        let search = query.trimmingCharacters(in:.whitespacesAndNewlines)
        let results = entries.filter {search.isEmpty || ($0.id+" "+$0.info).localizedCaseInsensitiveContains(search)}
        let filtered = results.filter(filter.accepts).sorted{order.before($0,$1,descending:descending)}
        let updates = entries.filter(\.updatable)
        let selection = entries.filter{selected.contains($0.id)}
        VStack(alignment:.leading,spacing:14) {
            if pane == .schematics {folderNavigation}
            controls(filtered)
            if !updates.isEmpty && CommunityNames.showBanner(pane,enabled:store.settings.showModBanner,
                reviewing:filter == .updates,hidden:hiddenBanner) {banner(updates)}
            if let problem {
                HStack {
                    Text(problem).font(.callout).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                    Spacer()
                    IconAction(symbol:"xmark",help:"关闭"){self.problem = nil}
                }.padding(10).frosted()
            }
            resources(results,filtered:filtered)
            if let worlds,pane == .worlds {WorldBackups(item:item,scope:scope,details:worlds,selectingFiles:!selection.isEmpty).id(scope)}
            if !selection.isEmpty {
                Color.clear.frame(height:0)
                    .preference(key:ResourceDock.self,value:AnyView(selectionBar(selection)))
            }
        }
        .background(GeometryReader { geometry in
            Color.clear.onAppear {compact = geometry.size.width < 580}
                .onChange(of:geometry.size.width) {compact = $0 < 580}
        })
        .overlay(RoundedRectangle(cornerRadius:14).stroke(drag ? style.ink:Color.clear,lineWidth:2).allowsHitTesting(false))
        .dropDestination(for:URL.self){urls,_ in requestImport(urls)} isTargeted:{drag = $0}
        .quickLookPreview($previewURL)
        .task(id:LoadID(scope:scope,refresh:refresh)){await load()}
        .onDisappear {lookupTask?.cancel();generation = UUID()}
        .onChange(of:query){_ in resetSelection()}
        .onChange(of:filter){_ in resetSelection()}
        .onChange(of:pageSize){_ in page = 0}
        .onChange(of:filtered.count){count in page = min(page,max(0,count-1)/pageSize)}
        .popover(item:$detail) {entry in detailCard(entry)}
        .sheet(item:$worldExplorer) {source in WorldExplorerSheet(source:source)}
        .popover(isPresented:$showingGraph) {graphCard}
        .sheet(item:$networkOrigin) {entry in
            if let graph {
                InstalledStarSheet(network:.installed(graph,origin:entry.id)) {file in
                    guard let match = all.first(where:{$0.id == file}) else {return}
                    reveal([match])
                }
            }
        }
        .alert("将所选 \(pendingDelete.count) 项移到废纸篓？",isPresented:prompt($pendingDelete)) {
            Button("取消",role:.cancel){}
            Button("移到废纸篓",role:.destructive){trash(deleting)}
        } message:{Text(pendingDelete.prefix(4).map(\.id).joined(separator:"\n")+(pane == .worlds ? NativeText.localized("\n包含存档的全部内容，建议先备份。"):""))}
        .alert("安装所选的 \(pendingImport.count) 个文件？",isPresented:prompt($pendingImport)) {
            Button("取消",role:.cancel){}
            Button("安装"){install(importing)}
        } message:{Text(NativeText.localized("模组可能执行第三方代码，仅安装可信文件。\n")+pendingImport.prefix(4).map(\.lastPathComponent).joined(separator:"\n"))}
        .alert(NativeText.format("更新 {0} 个{1}？",pendingUpdates.count,NativeText.localized(noun)),isPresented:prompt($pendingUpdates)) {
            Button("取消",role:.cancel){}
            Button("更新"){applyUpdates(upgrading)}
        } message:{Text(NativeText.localized("将从匹配的项目下载兼容版本，旧文件会备份。请确认来源。\n")+pendingUpdates.prefix(6).map{$0.name+" → "+($0.match?.latest ?? "")}.joined(separator:"\n"))}
        .alert("检查在线更新？",isPresented:$confirmLookup) {
            Button("取消",role:.cancel){}
            Button("允许并检查"){store.settings.matchLocalUpdates = true;findUpdates()}
        } message:{Text("将发送本地资源文件的指纹及版本信息至 Modrinth 和已配置的 CurseForge 以匹配项目。以后进入资源页时自动检查，可在「下载与资源」关闭。")}
        .alert("自动补全模组依赖？",isPresented:$confirmFill) {
            Button("取消",role:.cancel){}
            Button("补全"){completeDependencies()}
        } message:{Text("将向 Modrinth 和已配置的 CurseForge 查询文件指纹，下载并安装必需前置。不会重新启用已禁用的模组。")}
    }
    private struct LoadID:Hashable {let scope:LocalScope;let refresh:Int}
    func resetSelection(){page = 0;clearSelection()}
    private func prompt<T>(_ values:Binding<[T]>)->Binding<Bool> {
        Binding(get:{!values.wrappedValue.isEmpty},set:{if !$0 {values.wrappedValue = []}})
    }
}
