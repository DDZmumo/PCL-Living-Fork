// SPDX-License-Identifier: MPL-2.0
// PageInstanceMod and PageInstanceResources, using the same lock format as LF 1.8.3.
import AppKit
import SwiftUI

struct ResourcePage:View {
    @EnvironmentObject var desk:Desk
    @State private var search = ""
    @State private var filter = "全部"
    @State private var selected:Set<String> = []
    private var kind:ResourceKind {desk.contentKind}
    private var mods:Bool {kind == .mod}
    private var page:String {mods ? "PageInstanceMod":"PageInstanceResources"}
    private var p:Palette {Palette(light:desk.isLight)}
    private var tab:String {mods ? "ItemMod":kind == .pack ? "ItemResourcePack":"ItemShader"}
    private var filtered:[Resource] {
        desk.resources.filter {item in
            guard item.searchable.has(search) else {return false}
            switch filter {
            case "已锁定":return item.locked
            case "已启用":return !item.disabled
            case "已禁用":return item.disabled
            case "可更新":return !item.locked && !item.disabled && desk.updates[item.id] != nil
            case "重复":return item.notes.contains{$0.contains("重复")}
            case "文件夹":return item.isDirectory
            case "文件":return !item.isDirectory
            default:return true
            }
        }
    }
    var picked:[Resource] {desk.resources.filter{selected.contains($0.id)}}
    private func caption(_ a:String,_ b:String)->String {classic.title(page,mods ? a:b)}
    var body:some View {
        let rows = filtered
        ZStack(alignment:.bottom){
            LFScroll {
                LFCard {
                    VStack(spacing:10) {
                        HStack(spacing:9){
                            SearchBox(prompt:classic.node(page,"SearchBox")["HintText"] ?? (mods ? "搜索 Mod 名称 / 描述 / 标签":"搜索资源名称或说明"),text:$search)
                            GlyphButton("arrow.clockwise","刷新"){desk.refreshContent()}
                        }
                        HStack(spacing:8) {
                            ActionButton(caption("BtnManageOpen","BtnOpenFolder")){open()}
                            ActionButton(caption("BtnManageInstall","BtnImportFile")){desk.importFiles()}
                            ActionButton(caption("BtnManageDownload","BtnDownload"),primary:true){desk.downloads(tab)}
                            ActionButton(caption("BtnManageSelectAll","BtnSelectAll")){selected.formUnion(rows.map(\.id))}
                            if mods {ActionButton(classic.title(page,"BtnManageIndex")){desk.showDependencies()}}
                            Spacer(minLength:0)
                        }.disabled(!desk.canChange)
                    }
                }
                if desk.isLoadingResources {
                    LFCard{ProgressView(classic.title(page,"Load"))}
                } else if !desk.resourceProblem.isEmpty {
                    LFCard{Text(desk.resourceProblem).foregroundStyle(p.warning)}
                } else if desk.resources.isEmpty {empty}
                else {
                    LFCard(kind.rawValue+" (\(rows.count))",padding:9){
                        HStack(spacing:2) {
                            let filters = mods ? ["全部","已启用","已禁用","可更新","重复","已锁定"]:["全部","可更新","文件","文件夹","已锁定"]
                            ForEach(filters,id:\.self){title in
                                LFTab(element:["Text":title],selected:filter==title,login:true){filter=title}
                            }
                            Spacer()
                            ActionButton("检查更新"){desk.checkUpdates()}.disabled(!desk.canChange)
                        }.padding(.bottom,6)
                        if rows.isEmpty {Text("没有符合条件的资源。").foregroundStyle(p.muted).padding(13)}
                        else {
                            LazyVStack(spacing:1) {
                                ForEach(rows) {item in
                                    LocalResourceRow(item:item,checked:selected.contains(item.id)){
                                        if !selected.insert(item.id).inserted {selected.remove(item.id)}
                                    }
                                }
                            }
                        }
                    }
                }
                if !picked.isEmpty {Color.clear.frame(height:46)}
            }
            if !picked.isEmpty {selectionBar.padding(.horizontal,22).padding(.bottom,12)}
        }.onChange(of:desk.current?.id){ _ in selected=[] }
        .onChange(of:desk.resources.map(\.id)){ ids in selected.formIntersection(ids) }
    }
    var selectionBar:some View {
        let list = picked
        return HStack(spacing:8) {
            Text("已选择 \(list.count) 个文件").padding(.leading,5)
            Spacer(minLength:0)
            if list.contains(where:{!$0.locked && !$0.disabled && desk.updates[$0.id] != nil}) {
                ActionButton("更新",primary:true){desk.updatePlan(list);selected=[]}
            }
            if list.contains(where:{!$0.locked}) {ActionButton("锁定"){desk.lock(list,enabled:true);selected=[]}}
            if list.contains(where:{$0.locked}) {ActionButton("解锁"){desk.lock(list,enabled:false);selected=[]}}
            if mods {
                if list.contains(where:{$0.disabled}) {ActionButton("启用"){desk.toggleBatch(list,enable:true);selected=[]}}
                if list.contains(where:{!$0.disabled}) {ActionButton("禁用"){desk.toggleBatch(list,enable:false);selected=[]}}
            }
            ActionButton("取消选择"){selected=[]}
        }.padding(10).background(p.fill,in:RoundedRectangle(cornerRadius:8)).shadow(color:.black.opacity(0.16),radius:6).disabled(!desk.canChange)
    }
    var empty:some View {
        LFCard {
            VStack(spacing:15) {
                Text(classic.title(page,mods ? "LabEmptyTitle":"LabEmpty")).font(.system(size:17))
                HStack(spacing:10){
                    ActionButton(classic.title(page,"BtnHintDownload"),primary:true){desk.downloads(tab)}
                    ActionButton(classic.title(page,"BtnHintInstall")){desk.importFiles()}
                    ActionButton(classic.title(page,"BtnHintOpen")){open()}
                }.disabled(!desk.canChange)
            }.frame(maxWidth:.infinity).padding(.vertical,14)
        }
    }
    func open(){
        guard let target = desk.current else {return}
        desk.orReport {desk.openFolder(try target.game.confined(kind.directory))}
    }
}
struct LocalResourceRow:View {
    @EnvironmentObject var desk:Desk
    let item:Resource
    let checked:Bool
    let toggle:()->Void
    @State var hover = false
    var p:Palette {Palette(light:desk.isLight)}
    var available:Bool {!item.disabled && !item.locked && desk.updates[item.id] != nil}
    var detail:String {[item.metadata.version,item.title == item.original ? "":item.original,formatBytes(item.size)].filter{!$0.isEmpty}.joined(separator:"  ·  ")}
    var body:some View {
        HStack(spacing:8){
            Button(action:toggle){
                HStack(spacing:11){
                    if checked {LFIcon("IconButtonCheck",15).foregroundStyle(p.tint)}
                    SmallArtwork(data:item.metadata.icon,symbol:item.kind.icon,size:32).saturation(item.locked || item.disabled ? 0:1)
                    VStack(alignment:.leading,spacing:4) {
                        HStack(spacing:7){
                            Text(item.title).font(.system(size:14)).lineLimit(1)
                            if item.disabled {Text("已禁用").font(.system(size:11)).foregroundStyle(p.muted)}
                            if item.locked {Text("已锁定").font(.system(size:11)).foregroundStyle(p.muted)}
                            if available {Text("可更新").font(.system(size:11)).foregroundStyle(p.success)}
                        }
                        Text(detail).font(.system(size:12)).foregroundStyle(p.muted).lineLimit(1).truncationMode(.middle)
                        if let note = item.notes.first {Text(note).font(.system(size:11)).foregroundStyle(p.warning).lineLimit(1)}
                    }.opacity(item.disabled ? 0.65:1)
                    Spacer(minLength:0)
                }.frame(minHeight:54).contentShape(Rectangle())
            }.buttonStyle(PressStyle())
            if hover {
                HStack(spacing:2){
                    if available {GlyphButton("arrow.down","更新"){desk.updatePlan([item])}}
                    if item.kind == .mod {GlyphButton(item.disabled ? "checkmark":"minus.circle",item.disabled ? "启用":"禁用"){desk.toggle(item)}}
                    else {GlyphButton("pencil","重命名"){desk.dialog = .rename(item)}}
                    GlyphButton(item.locked ? "lock.open":"lock",item.locked ? "解除锁定":"锁定更新"){desk.lock([item],enabled:!item.locked)}
                    GlyphButton("folder","打开文件夹"){desk.reveal(item.file)}
                    GlyphButton("trash","删除"){desk.trashResource(item)}
                }.disabled(!desk.canChange)
            }
        }.padding(.horizontal,11).padding(.vertical,3)
        .background(hover || checked ? p.selected:Color.clear,in:RoundedRectangle(cornerRadius:6))
        .onHover{hover = $0}
        .contextMenu {
            Button("打开文件夹"){desk.reveal(item.file)}
            Button(item.locked ? "解除锁定":"锁定更新"){desk.lock([item],enabled:!item.locked)}
            if item.kind == .mod {
                Button(item.disabled ? "启用":"禁用"){desk.toggle(item)}
                Button("检查模组依赖"){desk.showDependencies()}
            } else {Button("重命名"){desk.dialog = .rename(item)}}
            if available {Button("更新"){desk.updatePlan([item])}}
            Button("删除",role:.destructive){desk.trashResource(item)}
        }
    }
}
extension Desk {
    func toggleBatch(_ selection:[Resource],enable:Bool){
        guard let entry = current,canChange else {return}
        let list = selection.filter{$0.disabled == enable && $0.kind == .mod}
        orReport {
            for file in list {try file.validate(entry.game)}
            var moved = [(URL,URL)]()
            do {
                for item in list {
                    let dest = item.disabled ? item.file.deletingPathExtension():item.file.appendingPathExtension("disabled")
                    try Resources.toggle(item,game:entry.game)
                    moved.append((item.file,dest))
                }
            } catch {
                for (source,dest) in moved.reversed() where !source.exists && !source.isLink {try? fs.moveItem(at:dest,to:source)}
                throw error
            }
        }
        refreshContent()
    }
}
