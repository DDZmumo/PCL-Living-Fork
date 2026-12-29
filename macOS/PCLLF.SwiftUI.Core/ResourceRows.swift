// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct ResourceDock:PreferenceKey {
    static var defaultValue:AnyView? {nil}
    static func reduce(value:inout AnyView?,nextValue:()->AnyView?) {value = nextValue() ?? value}
}

enum RowSelection {
    case none,partial,all
    init(visible:[String],selected:Set<String>) {
        let count = visible.filter(selected.contains).count
        self = count == 0 ? .none:count == visible.count ? .all:.partial
    }
    var title:String {self == .all ? "取消全选":"全选"}
    var symbol:String {
        switch self {case .none:return "square";case .partial:return "minus.square.fill";case .all:return "checkmark.square.fill"}
    }
}

extension ManagedResources {
    private func toolbar(_ visible:[ManagedEntry],compact:Bool)->some View {
        let mark = RowSelection(visible:visible.map(\.id),selected:selected)
        let title = pane == .mods ? "下载新 Mod":pane == .worlds ? "下载地图":"下载新资源"
        let local = pane == .screenshots ? "导入图片":pane == .worlds ? "导入地图":"从文件安装"
        return HStack(spacing:7) {
            if compact {IconAction(symbol:"folder",help:"打开文件夹"){reveal()}.disabled(store.preview)}
            else {Action(title:"打开文件夹",symbol:"folder",prominent:true){reveal()}.disabled(store.preview)}
            Action(title:local){chooseFiles()}.disabled(!canWrite)
            if let source {
                Action(title:title){
                    store.nav.push(.download(source))
                }
            }
            Button {
                withAnimation(style.motion ? SelectionDock.spring:nil) {selected = mark == .all ? []:Set(visible.map(\.id))}
            } label:{
                HStack(spacing:6) {
                    Image(systemName:mark.symbol)
                    if !compact {Text(mark.title)}
                }.frame(height:34).padding(.horizontal,compact ? 9:12)
                    .background(style.selection,in:RoundedRectangle(cornerRadius:8))
            }.buttonStyle(Feedback()).disabled(visible.isEmpty).help(mark.title)
                .accessibilityLabel(mark.title).accessibilityValue(mark == .partial ? "部分选中":mark == .all ? "全部选中":"未选中")
            if pane == .mods {
                if compact {
                    IconAction(symbol:"checklist",help:"更新依赖索引"){Task {await readGraph(rebuild:true,show:true)}}.disabled(!canWrite)
                } else {
                    Action(title:"更新依赖索引"){Task {await readGraph(rebuild:true,show:true)}}.disabled(!canWrite)
                }
            }
            if supportsUpdates {
                IconAction(symbol:checking ? "xmark":"arrow.triangle.2.circlepath",help:checking ? "取消检查":"检查更新") {
                    lookup()
                }.disabled((!canWrite && !checking) || inventory?.items.isEmpty != false)
            }
        }.fixedSize()
    }
    func controls(_ visible:[ManagedEntry])->some View {
        VStack(alignment:.leading,spacing:12) {
            LocalSearch(query:$query,prompt:"搜索"+(pane == .mods ? " Mod":noun)) {refresh += 1}
                .frosted(radius:9)
            ViewThatFits(in:.horizontal) {
                toolbar(visible,compact:false)
                toolbar(visible,compact:true)
            }.frame(maxWidth:.infinity,alignment:.leading)
                .padding(.horizontal,12).padding(.vertical,10).frosted(radius:14)
            if pane == .mods,let graph,!graph.mods.isEmpty {
                HStack(spacing:10) {
                    Button {showingGraph = true} label:{
                        Label(graph.errors.isEmpty ? "检查依赖":"\(graph.errors.count) 个依赖问题",systemImage:"checklist")
                            .lineLimit(1)
                    }.buttonStyle(Feedback())
                    Spacer()
                    if !graph.errors.isEmpty {
                        Action(title:"补全依赖"){confirmFill = true}.disabled(!canWrite)
                    }
                    Text("\(graph.count) 个已启用").font(.caption).opacity(0.8)
                }.padding(.horizontal,12).frame(minHeight:32).frosted(radius:10)
            }
            if checking {
                HStack {BlockLoader().frame(width:24,height:24);Text("正在检查更新…");Spacer();Action(title:"取消"){lookup()}}
                    .padding(8).frosted()
            }
        }
    }

    func banner(_ entries:[ManagedEntry])->some View {
        HStack(spacing:9) {
            Image(systemName:"arrow.up.circle.fill").font(.system(size:23)).foregroundStyle(Color(red:1,green:0.56,blue:0.66))
            Text("\(entries.count) 个 \(noun) 有可用更新").font(.system(size:15,weight:.semibold)).lineLimit(1)
            Spacer(minLength:2)
            Action(title:"查看"){filter = .updates;query = "";page = 0}
            Action(title:"全部更新",prominent:true){pendingUpdates = entries}.disabled(!canWrite)
            IconAction(symbol:"xmark",help:"关闭更新提示",size:26){hiddenBanner = true}
        }.padding(.horizontal,12).frame(minHeight:48)
            .background(Color.pink.opacity(0.15),in:RoundedRectangle(cornerRadius:14)).frosted(radius:14)
    }
    func listHeader(_ matches:[ManagedEntry])->some View {
        let counts = Dictionary(uniqueKeysWithValues:filters.map {($0,matches.filter($0.accepts).count)})
        let keys = filters.filter {counts[$0,default:0] > 0 || $0 == .all || $0 == filter}
        let primary = keys.filter { $0 == .all || $0 == .updates }
        func label(_ key:ManagedFilter)->String {key.rawValue+" (\(counts[key,default:0]))"}
        func tabs(_ options:[ManagedFilter])->some View {
            HStack(spacing:4) {
                ForEach(options,id:\.self) {candidate in
                    ResourceFilter(title:label(candidate),symbol:candidate.symbol,selected:candidate == filter) {
                        withAnimation(style.spring){filter = candidate}
                    }
                }
            }
        }
        return HStack(spacing:4) {
            ViewThatFits(in:.horizontal) {
                tabs(keys).fixedSize()
                HStack(spacing:4) {
                    tabs(primary)
                    Menu {
                        ForEach(keys,id:\.self) {key in
                            Button {filter = key} label:{Label(label(key),systemImage:key == filter ? "checkmark":key.symbol)}
                        }
                    } label:{
                        Text(primary.contains(filter) ? "更多":label(filter))
                    }.menuStyle(.borderlessButton).fixedSize()
                }.fixedSize()
                Picker("筛选",selection:$filter) {
                    ForEach(keys,id:\.self) {key in Text(label(key)).tag(key)}
                }.labelsHidden().frame(width:134)
            }.frame(maxWidth:.infinity,alignment:.leading).frame(height:32)
            Button {sorting.toggle()} label:{
                HStack(spacing:6) {
                    Image(systemName:descending ? "text.line.last.and.arrowtriangle.forward":"arrow.up.arrow.down")
                    Text(order.rawValue+" · "+(descending ? "倒序":"正序")).font(.system(size:13))
                }.padding(.horizontal,10).frame(height:30)
                    .background(style.selection,in:RoundedRectangle(cornerRadius:8))
            }.buttonStyle(Feedback()).fixedSize().help("排序")
                .popover(isPresented:$sorting) {
                    VStack(alignment:.leading,spacing:5) {
                        ForEach(ManagedOrder.allCases,id:\.self) {key in
                            ResourceFilter(title:key.rawValue,symbol:order == key ? "checkmark":"arrow.up.arrow.down",selected:order == key) {
                                if order == key {descending.toggle()} else {order = key;descending = key != .name}
                                sorting = false;page = 0
                            }
                        }
                        Divider()
                        ResourceFilter(title:descending ? "切换为正序":"切换为倒序",symbol:"arrow.up.arrow.down",selected:false) {
                            descending.toggle();sorting = false;page = 0
                        }
                    }.padding(9)
                }
        }
    }
    func pageControls(_ count:Int)->some View {
        let last = max(0,count-1)/pageSize
        return HStack(spacing:6) {
            DownloadChoice(label:"每页数量",value:Binding(get:{String(pageSize)},set:{store.settings.resourcePageSize = Int($0)}),
                           options:["15","30","40","60","80","100"],title:{$0+" 条/页"}).frame(width:128)
            if last>0 {
                IconAction(symbol:"backward.end",help:"第一页"){page=0}.disabled(page==0)
                IconAction(symbol:"chevron.left",help:"上一页"){page=max(0,page-1)}.disabled(page==0)
                Text("\(page+1) / \(last+1)").monospacedDigit()
                IconAction(symbol:"chevron.right",help:"下一页"){page=min(last,page+1)}.disabled(page==last)
            }
            Spacer()
        }.padding(.top,8)
    }
    func selectionBar(_ files:[ManagedEntry])->some View {
        let batch = SelectionBatch(files:files,kind:pane,writable:store.preview || canWrite)
        let actions = batch.items.map { command in
            DockAction(command.title,command.symbol,enabled:command.enabled,danger:command.kind == .delete) {
                guard !store.preview else {return}
                switch command.kind {
                case .update:pendingUpdates = files.filter(\.updatable)
                case .lock:change(files,lock:true)
                case .unlock:change(files,lock:false)
                case .enable:change(files,enabled:true)
                case .disable:change(files,enabled:false)
                case .export:exportSelection(files)
                case .delete:pendingDelete = files
                }
            }
        }
        return SelectionDock(status:batch.status,count:files.count,actions:actions) {
            withAnimation(style.motion ? SelectionDock.spring:nil){selected.removeAll()}
        }
        .contextMenu {
            if supportsUpdates && pane != .mods {
                Button("启用"){change(files,enabled:true)}.disabled(!canWrite || !files.contains(where:\.disabled))
                Button("禁用"){change(files,enabled:false)}.disabled(!canWrite || !files.contains{!$0.disabled && !$0.file.directory})
            }
            if pane == .worlds {Button("备份存档"){backup(files)}.disabled(!canWrite)}
            Button("在访达中显示"){reveal(files)}
            Button(files.allSatisfy(\.favorite) ? "取消收藏":"收藏") {
                let desired = !files.allSatisfy(\.favorite)
                for entry in files where entry.favorite != desired {favorite(entry)}
            }
        }
        .allowsHitTesting(!store.preview)
    }
    func toggleSelection(_ entry:ManagedEntry) {
        withAnimation(style.motion ? SelectionDock.spring:nil) {
            if !selected.insert(entry.id).inserted {selected.remove(entry.id)}
        }
    }
    func row(_ entry:ManagedEntry)->some View {
        ResourceLine(entry:entry,manager:self)
    }
    func screenshot(_ entry:ManagedEntry)->some View {
        VStack(spacing:3) {
            Button {reveal([entry],quickLook:true)} label:{
                ScreenshotThumbnail(path:(inventory?.folder ?? "")+"/"+entry.id)
                    .aspectRatio(16/9,contentMode:.fit).clipShape(RoundedRectangle(cornerRadius:8))
            }.buttonStyle(Feedback())
            HStack(spacing:2) {
                Button {toggleSelection(entry)} label:{Image(systemName:selected.contains(entry.id) ? "checkmark.square.fill":"square")}.buttonStyle(Feedback())
                Text(entry.id).lineLimit(1).truncationMode(.middle).font(.caption).help(entry.id)
                Spacer()
                IconAction(symbol:entry.favorite ? "heart.fill":"heart",help:"收藏",size:23){favorite(entry)}
                IconAction(symbol:"ellipsis",help:"文件信息与操作",size:24){detail = entry}
            }
        }.padding(7).frosted(radius:10)
    }
    func backup(_ files:[ManagedEntry]) {
        guard canWrite else {return}
        store.perform("备份存档"){report in
            defer {store.resourcesChanged()}
            for (index,world) in files.enumerated() {
                try Task.checkCancellation()
                var input = scope.input
                input["world"] = world.id
                let _:PublishedFile = try await Core.call(.backup,input){_,progress in
                    report("备份 "+world.name,(Double(index)+progress)/Double(files.count))
                }
            }
            return "已备份 \(files.count) 个世界"
        }
    }
    func showDetail(_ entry:ManagedEntry,dependencies:Bool = false) {
        showingDependencies = dependencies && entry.mod != nil
        detail = entry
    }
    @ViewBuilder func detailCard(_ entry:ManagedEntry)->some View {
        VStack(alignment:.leading,spacing:12) {
            Text(entry.name).font(.system(size:17,weight:.semibold)).lineLimit(2)
            if entry.mod != nil {
                WorkbenchSegments(title:"详情",selection:$showingDependencies,entries:[
                    (false,"详细信息"),(true,"依赖关系")])
            }
            ScrollView {
                VStack(alignment:.leading,spacing:9) {
                    if let world = entry.world {
                        WorldDetailContent(world:world)
                    } else if pane == .schematics && !entry.file.directory {
                        SchematicPreview(scope:scope,entry:entry)
                    } else if !showingDependencies {
                        Text(entry.info).textSelection(.enabled).font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
                    } else if let mod = entry.mod {
                        infoSection("必需前置",mod.requires)
                        infoSection("依赖此 Mod",mod.dependents)
                        if !mod.issues.isEmpty {infoSection("发现问题",mod.issues)}
                    }
                    if let project = entry.match?.project {
                        if let revision = entry.match?.revision {
                            ResourceNotesButton(project:project,revision:revision)
                        }
                        Action(title:"查看 "+project.platformTitle+" 项目",symbol:"arrow.up.right"){
                            detail = nil;store.nav.push(.project(project))
                        }
                    }
                }.frame(maxWidth:.infinity,alignment:.leading)
            }.frame(maxHeight:pane == .schematics ? 410:320)
            HStack {
                Action(title:"在访达显示",symbol:"folder"){reveal([entry])}
                Action(title:"移到废纸篓",symbol:"trash",tone:.danger){detail = nil;pendingDelete = [entry]}.disabled(!canWrite)
                Spacer()
                Action(title:"关闭"){detail = nil}
            }
        }.padding(16).frame(width:pane == .schematics ? 490:400)
    }
    func infoSection(_ name:String,_ lines:[String])->some View {
        VStack(alignment:.leading,spacing:4) {
            Text(name+" (\(lines.count))").fontWeight(.semibold)
            ForEach(Array(lines.enumerated()),id:\.offset){_,line in
                Text(line).font(.callout).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
            }
        }
    }
    var graphCard:some View {
        VStack(alignment:.leading,spacing:14) {
            Text("模组依赖").font(.title2)
            if let graph {
                Text("已启用 \(graph.count) 个 Mod，本次读取 \(graph.archivesRead) 个文件。")
                ScrollView {
                    VStack(alignment:.leading,spacing:8) {
                        if graph.errors.isEmpty && graph.warnings.isEmpty {Label("未发现依赖问题",systemImage:"checkmark.circle")}
                        if !graph.errors.isEmpty {infoSection("错误",graph.errors)}
                        if !graph.warnings.isEmpty {infoSection("警告",graph.warnings)}
                    }.frame(maxWidth:.infinity,alignment:.leading)
                }.frame(maxHeight:260)
                HStack {
                    Action(title:"自动补全依赖",symbol:"arrow.down.to.line"){showingGraph = false;confirmFill = true}
                        .disabled(!canWrite || graph.errors.isEmpty)
                    Spacer()
                    Action(title:"关闭"){showingGraph = false}
                }
            }
        }.padding(16).frame(width:400)
    }
}

private struct ResourceLine:View {
    @Environment(\.workbench) var style
    let entry:ManagedEntry
    let manager:ManagedResources
    @State private var hover = false
    private var toolsVisible:Bool {hover || (manager.store.preview && manager.all.first?.id == entry.id)}
    private var active:Bool {manager.selected.contains(entry.id)}
    private var toggle:Bool {manager.supportsUpdates && !entry.file.directory}
    var body:some View {
        HStack(spacing:9) {
            Button {manager.toggleSelection(entry)} label:{
                Image(systemName:active ? "checkmark.square.fill":"square").font(.system(size:16)).opacity(active ? 1:0.65)
            }.buttonStyle(Feedback()).accessibilityLabel((active ? "取消选择":"选择")+entry.name)
            Button {manager.showDetail(entry)} label:{
                HStack(spacing:10) {
                    if let data = entry.mod?.icon ?? entry.file.icon,let picture = NSImage(data:data) {
                        Image(nsImage:picture).resizable().scaledToFit().frame(width:32,height:32).clipShape(RoundedRectangle(cornerRadius:5))
                    } else if let project = entry.match?.project {ProjectMark(project:project)}
                    else {SidebarGlyph(label:manager.noun,symbol:manager.pane.icon).frame(width:32,height:32).scaleEffect(1.4)}
                    VStack(alignment:.leading,spacing:4) {
                        HStack(spacing:6) {
                            Text(entry.name).font(.system(size:14,weight:.medium)).lineLimit(1).truncationMode(.middle)
                            if entry.updatable {Image(systemName:"arrow.up").foregroundStyle(.pink)}
                            if !entry.version.isEmpty {chip(entry.version)}
                            if entry.updatable && !manager.compact {chip("可更新")}
                            if entry.disabled {chip("已禁用")}
                        }
                        Text(entry.title).font(.system(size:12)).opacity(0.78).lineLimit(1)
                    }.frame(maxWidth:.infinity,alignment:.leading)
                }.padding(.vertical,6).contentShape(Rectangle())
            }.buttonStyle(Feedback()).help(entry.info)
            HStack(spacing:0) {
                if manager.compact {
                    if entry.locked { Image(systemName:"lock").frame(width:22).help("已锁定更新") }
                    Menu {actions} label:{
                        Image(systemName:"ellipsis.circle").font(.system(size:16)).frame(width:27,height:27)
                    }.menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize().help("更多操作").accessibilityLabel("更多操作")
                } else if toolsVisible || entry.locked {
                    if toggle {
                        IconAction(symbol:entry.locked ? "lock":"lock.open",help:entry.locked ? "解锁更新":"锁定更新",size:26){
                            manager.change([entry],lock:!entry.locked)
                        }.disabled(!manager.canWrite)
                    }
                }
                if toolsVisible && !manager.compact {
                    IconAction(symbol:"info.circle",help:"详细信息",size:26){manager.showDetail(entry)}
                    if manager.pane == .mods {
                        IconAction(symbol:"list.bullet",help:"前置与被依赖关系",size:26){manager.showDetail(entry,dependencies:true)}
                    }
                    IconAction(symbol:"folder",help:"在访达显示",size:26){manager.reveal([entry])}
                    if toggle {
                        IconAction(symbol:entry.disabled ? "checkmark.circle":"minus.circle",help:entry.disabled ? "启用":"禁用",size:26){
                            manager.change([entry],enabled:entry.disabled)
                        }.disabled(!manager.canWrite)
                    }
                    if entry.updatable {IconAction(symbol:"arrow.up.circle",help:"更新",size:26){
                        manager.pendingUpdates = [entry]
                    }.disabled(!manager.canWrite)}
                    IconAction(symbol:"trash",help:"移到废纸篓",size:26){manager.pendingDelete = [entry]}.disabled(!manager.canWrite)
                }
                if manager.pane == .worlds {
                    if manager.store.current?.id == manager.item.id && manager.item.ready {
                        IconAction(symbol:"play",help:"继续游玩",size:26){manager.store.launch(world:entry.id)}.disabled(!manager.canWrite)
                    }
                    IconAction(symbol:"externaldrive",help:"备份世界",size:26){manager.backup([entry])}.disabled(!manager.canWrite)
                }
                IconAction(symbol:entry.favorite ? "heart.fill":"heart",help:entry.favorite ? "取消收藏":"收藏",size:26){manager.favorite(entry)}
            }.fixedSize()
        }.frame(minHeight:50).padding(.horizontal,8)
            .background(style.ink.opacity(active ? 0.14:hover ? 0.09:0),in:RoundedRectangle(cornerRadius:8))
            .overlay(alignment:.bottom){style.border.frame(height:0.6).padding(.leading,73).padding(.trailing,12)}
            .contentShape(Rectangle()).onHover{hover = $0}.animation(style.fade,value:hover)
            .contextMenu {actions}
    }
    @ViewBuilder private var actions:some View {
        Button("详细信息"){manager.showDetail(entry)}
        if manager.pane == .mods {
            Button("前置与被依赖关系"){manager.showDetail(entry,dependencies:true)}.disabled(entry.mod == nil)
        }
        Button("在访达中显示"){manager.reveal([entry])}
        if toggle {
            Button(entry.disabled ? "启用":"禁用"){manager.change([entry],enabled:entry.disabled)}.disabled(!manager.canWrite)
            Button(entry.locked ? "解锁":"锁定"){manager.change([entry],lock:!entry.locked)}.disabled(!manager.canWrite)
        }
        if entry.updatable {Button("更新"){manager.pendingUpdates = [entry]}.disabled(!manager.canWrite)}
        Button("移到废纸篓",role:.destructive){manager.pendingDelete = [entry]}.disabled(!manager.canWrite)
    }
    private func chip(_ title:String)->some View {
        Text(title).font(.system(size:10.5)).lineLimit(1).padding(.horizontal,6).padding(.vertical,2)
            .background(style.selection,in:Capsule()).fixedSize(horizontal:false,vertical:true)
    }
}
