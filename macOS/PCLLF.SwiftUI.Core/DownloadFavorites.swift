// SPDX-License-Identifier: MPL-2.0
import SwiftUI

private enum FolderEditor {case create,rename,remove}

struct FavoriteSidebar:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var editor:FolderEditor?
    @State private var draft = ""
    @State private var menu = false
    @State private var importing = false
    @Namespace private var highlight
    private var names:[String] {Array((store.settings.resourceFolders ?? [:]).keys).sorted()}
    private var name:String {draft.trimmingCharacters(in:.whitespacesAndNewlines)}

    var body:some View {
        VStack(alignment:.leading,spacing:4) {
            HStack(spacing:2) {
                Text("收藏夹").font(.system(size:12)).opacity(0.8)
                Spacer()
                IconAction(symbol:"plus",help:"新建收藏夹",size:28) {draft = "";editor = .create}
                IconAction(symbol:"ellipsis",help:"管理收藏夹",size:28) {menu = true}
                    .popover(isPresented:$menu) {
                        VStack(spacing:10) {
                            Action(title:"新建收藏夹"){draft = "";editor = .create;menu = false}
                            Action(title:"导入分享码"){menu = false;importing = true}.disabled(store.preview)
                            Action(title:"导出分享码"){menu = false;exportGroup()}
                                .disabled(store.preview || FavoriteShareCode.keys(in:store.favoriteFolder,settings:store.settings).isEmpty)
                            if !store.favoriteFolder.isEmpty {
                                Action(title:"重命名"){draft = store.favoriteFolder;editor = .rename;menu = false}
                                Action(title:"删除收藏夹",tone:.danger){editor = .remove;menu = false}
                            }
                        }.padding(10)
                    }
            }.padding(.leading,12)
            DownloadChoice(label:"收藏夹",value:$store.favoriteFolder,options:[""]+names,
                           title:{$0.isEmpty ? "全部收藏":$0},icon:"folder")
                .padding(.horizontal,6)
            if let editor {
                VStack(alignment:.leading,spacing:8) {
                    if editor == .remove {
                        Text("删除收藏夹「\(store.favoriteFolder)」？已收藏的项目会保留。")
                            .fixedSize(horizontal:false,vertical:true)
                    } else {
                        TextField("收藏夹名称",text:$draft).textFieldStyle(.plain)
                            .padding(8).background(style.selection,in:RoundedRectangle(cornerRadius:7))
                    }
                    HStack {
                        Action(title:"取消"){self.editor = nil}
                        Action(title:editor == .remove ? "删除":"保存",prominent:true){save(editor)}
                            .disabled(editor != .remove && (name.isEmpty || names.contains(name) || name.count > 40))
                    }
                }.padding(8)
            }
            Text("收藏资源").font(.system(size:12)).opacity(0.8).padding(.leading,12).padding(.top,12)
            ForEach([ContentType.mod,.modpack,.map,.datapack,.pack,.shader,.game]) {kind in
                let active = store.favoriteCategory == kind
                Button {if case .project = store.nav.page {store.nav.back()};store.favoriteCategory = kind} label:{
                    HStack(spacing:10) {
                        SidebarGlyph(label:kind == .game ? "实例":kind.rawValue,symbol:kind == .game ? "square.grid.2x2":kind.icon)
                        Text(NativeText.localized(kind == .game ? "实例":kind.rawValue)).font(.system(size:14))
                        Spacer()
                    }.padding(.horizontal,11).frame(height:33)
                    .background {
                        if active {RoundedRectangle(cornerRadius:8).fill(style.selection)
                            .matchedGeometryEffect(id:"category",in:highlight)}
                    }.contentShape(Rectangle())
                }.buttonStyle(Feedback()).accessibilityAddTraits(active ? .isSelected:[])
            }
        }.onChange(of:store.favoriteFolder){_ in editor = nil}
            .sheet(isPresented:$importing){FavoriteImportSheet()}
            .animation(style.spring,value:store.favoriteCategory)
    }

    private func exportGroup() {
        do {
            let keys = FavoriteShareCode.keys(in:store.favoriteFolder,settings:store.settings)
            copyText(try FavoriteShareCode.encode(keys))
            store.show("已复制整个收藏夹的分享码 · \(keys.count) 个项目")
        } catch {store.failure = Message(text:error.localizedDescription)}
    }

    private func save(_ mode:FolderEditor) {
        var folders = store.settings.resourceFolders ?? [:]
        let old = store.favoriteFolder
        if mode == .create {folders[name] = []}
        if mode == .rename {folders[name] = folders.removeValue(forKey:old)}
        if mode == .remove {folders[old] = nil}
        store.settings.resourceFolders = folders
        store.favoriteFolder = mode == .remove ? "":name
        editor = nil
    }
}

struct ProjectHeart:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var editing = false
    let project:Project
    private var saved:Bool {store.settings.projects.contains{$0.id == project.id}}
    private var folders:[String:Set<String>] {store.settings.resourceFolders ?? [:]}

    private func remove() {
        var settings = store.settings
        settings.projects.removeAll{$0.id == project.id}
        settings.resourceFolders = folders.mapValues{$0.subtracting([project.id])}
        store.settings = settings
        editing = false
    }
    private func set(_ value:Bool,folder:String) {
        var settings = store.settings
        if !saved {settings.projects.append(project)}
        var updated = folders
        if value {updated[folder,default:[]].insert(project.id)}
        else {updated[folder]?.remove(project.id)}
        settings.resourceFolders = updated
        store.settings = settings
    }

    var body:some View {
        IconAction(symbol:saved ? "heart.fill":"heart",
                   help:folders.isEmpty ? (saved ? "取消收藏":"收藏"):"管理收藏夹",size:36) {
            if !folders.isEmpty {editing = true}
            else if saved {remove()}
            else {store.toggleProject(project)}
        }.frame(width:42)
        .popover(isPresented:$editing) {
            VStack(alignment:.leading,spacing:12) {
                Text("管理收藏夹").font(.headline)
                ScrollView {
                    VStack(alignment:.leading,spacing:10) {
                        ForEach(folders.keys.sorted(),id:\.self) {key in
                            Toggle(key,isOn:Binding(get:{folders[key]?.contains(project.id) == true},
                                                   set:{set($0,folder:key)})).toggleStyle(WorkbenchCheckBox())
                        }
                    }.frame(maxWidth:.infinity,alignment:.leading)
                }.frame(height:CGFloat(min(7,folders.count)*30))
                if saved {Action(title:"取消收藏"){remove()}}
                else {Action(title:"加入全部收藏"){store.toggleProject(project);editing = false}}
            }.padding(14).frame(width:215)
        }
    }
}

struct FavoritesContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var query = ""
    var body:some View {
        if store.favoriteCategory == .map {CurseMaps(favorites:true)}
        else if store.favoriteCategory == .game {
            let instances = store.scan.instances.filter {item in
                store.isFavorite(item) && (query.isEmpty || item.title.localizedCaseInsensitiveContains(query))
            }
            VStack(spacing:18) {
                DownloadSearch(text:$query,placeholder:"搜索实例",live:true,search:{})
                ScrollView {
                    LazyVStack(spacing:0) {
                        if instances.isEmpty {
                            EmptyViewHint(symbol:"heart",title:"还没有匹配的实例",note:"在实例列表点击心形按钮，即可收藏到这里。")
                            Action(title:"查看实例",symbol:"cube"){store.nav.push(.library)}
                        }
                        ForEach(instances) {item in
                            HStack(spacing:8) {
                                DownloadBand(select:{store.nav.push(.instance(item.id,.overview))}) {
                                    BlockIcon(asset:item.icon,size:32)
                                    DownloadCaption(title:item.title,info:item.subtitle)
                                }
                                if store.current?.id == item.id {
                                    Label("当前",systemImage:"checkmark.circle").font(.system(size:12))
                                } else {
                                    Action(title:"选用"){store.choose(item)}.disabled(store.locked || store.scanning)
                                }
                                IconAction(symbol:"gearshape",help:"管理实例"){store.nav.push(.instance(item.id,.overview))}
                                IconAction(symbol:"heart.fill",help:"取消收藏"){store.toggleFavorite(item)}
                            }
                        }
                    }.padding(8)
                }.frosted(radius:18)
            }.padding(.horizontal,24).padding(.bottom,24)
        } else {
            ProjectBrowser(kind:store.favoriteCategory,favorites:true).id(store.favoriteCategory)
        }
    }
}
