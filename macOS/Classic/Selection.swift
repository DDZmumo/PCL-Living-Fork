// SPDX-License-Identifier: MPL-2.0
// PageSelectLeft / PageSelectRight
import SwiftUI
import AppKit
extension Instance {
    var logoPath:String {
        switch loader {
        case .fabric,.quilt:return "Blocks/Fabric.png"
        case .neo:return "Blocks/NeoForge.png"
        case .forge:return "Blocks/Anvil.png"
        default: return kind == "snapshot" ? "Blocks/CommandBlock.png":kind == "fool" ? "Blocks/GoldBlock.png":"Blocks/Grass.png"
        }
    }
    var category:String {
        if !usable {return "错误的版本"}
        if loader != .vanilla {return "可安装 Mod 的版本"}
        if kind == "fool" {return "愚人节版本"}
        if kind != "release" {return "不常用版本"}
        return "常规版本"
    }
}
@MainActor extension Desk {
    var installLayout:Layout {
        let selected = roots.first{$0.path == prefs.selectedRoot && $0.plus("versions").folder && !$0.isLink && $0.path != Product.prism.plus("instances").path}
        return Layout(layout.home,game:selected)
    }
    var roots:[URL] {
        var paths = [layout.game]
        if !preview,prefs.showInstalled,Product.standardGame.plus("versions").folder {paths.append(Product.standardGame)}
        paths += prefs.otherRoots.map{URL(fileURLWithPath:$0)}
        paths += library.map(\.root)
        var seen = Set<String>()
        return paths.filter{seen.insert($0.standardizedFileURL.path).inserted}
    }
    var browsingRoot:URL {
        let selected = activeFolder.word ?? current?.root.path ?? prefs.selectedRoot
        return roots.first{$0.path == selected} ?? layout.game
    }
    func titleForRoot(_ url:URL)->String {
        prefs.folderNames[url.path]?.word ?? (url.path == layout.game.path ? "当前文件夹":url.path == Product.standardGame.path ? "默认文件夹":url.leaf)
    }
    func favorite(_ item:Instance) {
        if prefs.favorites.contains(item.id){prefs.favorites.remove(item.id)}
        else {prefs.favorites.insert(item.id)}
    }
    func input(_ title:String,_ value:String,placeholder:String = "")->String? {
        let panel = NSAlert()
        panel.messageText = title
        let field = NSTextField(string:value)
        field.placeholderString = placeholder
        field.frame = NSRect(x:0,y:0,width:318,height:25)
        panel.accessoryView = field
        panel.addButton(withTitle:"确定")
        panel.addButton(withTitle:"取消")
        panel.window.initialFirstResponder = field
        return panel.runModal() == .alertFirstButtonReturn ? field.stringValue.trimmed:nil
    }
    func performFolderAction(_ key:String) {
        switch key {
        case "Add":addRoot()
        case "Pack":choosePack()
        default:
            guard let folder = chooseFolder("新建 .minecraft 文件夹") else {return}
            orReport {
                let root = try folder.confined(".minecraft")
                guard !root.exists else {throw Issue("这个文件夹中已有 .minecraft，请选择“添加已有文件夹”。")}
                try root.plus("versions").makeDir()
                prefs.otherRoots.append(root.path)
                prefs.folderNames[root.path] = folder.leaf
                activeFolder = root.path
                prefs.selectedRoot = root.path
                rescan()
            }
        }
    }
    func chooseFolderRow(_ url:URL) {
        activeFolder = url.path
        prefs.selectedRoot = url.path
    }
    func removeFolder(_ url:URL) {
        guard confirm("移除文件夹？","仅从列表移除，保留原文件夹中的游戏。",ok:"移除") else {return}
        if url.path == Product.standardGame.path {prefs.showInstalled = false}
        prefs.otherRoots.removeAll{$0 == url.path}
        prefs.folderNames.removeValue(forKey:url.path)
        if url.path == activeFolder {activeFolder = ""}
        if url.path == prefs.selectedRoot {prefs.selectedRoot = ""}
        rescan()
    }
}
struct FolderList:View {
    @EnvironmentObject var model:Desk
    var body:some View {
        ScrollView {
            VStack(spacing:0) {
                Text("文件夹列表").font(.system(size:12)).opacity(0.6).padding(.leading,13).padding(.bottom,6).frame(maxWidth:.infinity,alignment:.leading)
                ForEach(model.roots,id:\.path){ url in
                    LFListRow(label:model.titleForRoot(url),icon:"IconButtonOpen",detail:model.preview ? ".minecraft":url.shortPath,
                              selected:url.path == model.browsingRoot.path,height:54) {model.chooseFolderRow(url)}
                    .contextMenu {
                        Button("打开文件夹"){model.openFolder(url)}
                        Button("刷新"){model.rescan()}
                        Button("重命名"){if let name = model.input("重命名文件夹",model.titleForRoot(url)),!name.isEmpty {model.prefs.folderNames[url.path] = name}}
                        if url.path != model.layout.game.path {Button("移除文件夹"){model.removeFolder(url)}}
                    }
                }
                Text("添加或导入").font(.system(size:12)).opacity(0.6).padding(.leading,13).padding(.top,18).padding(.bottom,6).frame(maxWidth:.infinity,alignment:.leading)
                ForEach((classic.pages["FolderActions"] ?? []).filter{$0.controlName != "Create" || !model.layout.game.folder},id:\.controlName) { el in
                    LFListRow(label:el.caption,icon:el.logo,height:el.units("Height",34)){model.performFolderAction(el.controlName)}
                }
            }.padding(.vertical,10).disabled(!model.canChange)
        }
    }
}
struct InstanceRow:View {
    @EnvironmentObject var desk:Desk
    let item:Instance
    @State private var hover = false
    var p:Palette {Palette(light:desk.isLight)}
    var sub:String {
        if !item.problem.isEmpty {return item.problem}
        if let custom = desk.prefs.descriptions[item.id]?.word {return custom}
        return (item.loader == .vanilla ? "原版 ":"") + item.base + (item.loader == .vanilla ? "":"，"+item.formattedLoader)
    }
    var body:some View {
        let selected = desk.current?.id == item.id
        HStack(spacing:8){
            Button { desk.select(item) } label:{
                HStack(spacing:12) {
                    ClassicItemImage(key:desk.prefs.instanceLogos[item.id] ?? item.logoPath)
                    VStack(alignment:.leading,spacing:4) {
                        Text(item.name).font(.system(size:14)).foregroundStyle(selected || hover ? p.tint:p.title).lineLimit(1)
                        Text(sub).font(.system(size:12)).foregroundStyle(item.usable ? p.muted:p.warning).lineLimit(1)
                    }
                    Spacer(minLength:0)
                }.frame(height:55).contentShape(Rectangle())
            }.buttonStyle(PressStyle())
            if hover {
                GlyphButton("folder","打开文件夹"){desk.openFolder(item.game)}
                GlyphButton("gearshape","实例设置"){desk.select(item,go:.instance)}
            }
            if hover || desk.prefs.favorites.contains(item.id) {
                GlyphButton(desk.prefs.favorites.contains(item.id) ? "heart.fill":"heart","收藏"){desk.favorite(item)}
            }
        }.padding(.horizontal,12).background(hover ? p.selected:Color.clear,in:RoundedRectangle(cornerRadius:6))
        .contentShape(Rectangle()).onHover{hover = $0}
        .contextMenu {
            Button("选择实例"){desk.select(item)}
            Button("实例设置"){desk.select(item,go:.instance)}
            Button("打开版本文件夹"){desk.openFolder(item.versionFolder)}
            Button(desk.prefs.favorites.contains(item.id) ? "移出收藏夹":"加入收藏夹"){desk.favorite(item)}
        }
    }
}
struct InstanceList:View {
    @EnvironmentObject var model:Desk
    private let main = "PageSelectRight"
    private let names = ["收藏夹","可安装 Mod 的版本","常规版本","不常用版本","愚人节版本","错误的版本","已隐藏的版本"]
    private var grouped:[String:[Instance]] {
        let root = model.browsingRoot.path
        let items = model.library.filter{$0.root.path == root}
        return Dictionary(grouping:items) {entry in
            if model.prefs.favorites.contains(entry.id) {return "收藏夹"}
            return model.prefs.instanceCategories[entry.id] ?? entry.category
        }
    }
    var body:some View {
        let groups = grouped
        if model.scanning {ProgressView(classic.title(main,"Load","正在获取版本列表"))}
        else if groups.isEmpty {
            VStack(spacing:15){
                Text(classic.title(main,"LabEmptyTitle")).font(.system(size:19))
                Text(classic.title(main,"LabEmptyContent")).multilineTextAlignment(.center).lineSpacing(5)
                LFButton(emphasize:true,action:{model.downloads()}){Text(classic.title(main,"BtnEmptyDownload"))}.frame(width:140)
            }.padding(25).tile(Palette(light:model.isLight)).padding(25)
        } else {
            LFScroll {
                ForEach(names,id:\.self){key in
                    if let entries = groups[key],!entries.isEmpty {
                        ClassicGroup(key+" (\(entries.count))",expanded:!["不常用版本","已隐藏的版本","错误的版本"].contains(key)){
                            LazyVStack(spacing:0){
                                ForEach(entries){ entry in InstanceRow(item:entry) }
                            }.padding(.horizontal,8).disabled(!model.canChange)
                        }
                    }
                }
            }.id(model.browsingRoot.path)
        }
    }
}
