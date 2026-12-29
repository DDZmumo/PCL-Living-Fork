// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct MapContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    var favorites = false
    @State private var file:URL?
    @State private var name = ""
    @State private var query = ""
    @State private var worlds:[Details.World] = []
    @State private var error:String?
    @State private var loaded:String?

    private func choose() {
        let picker = NSOpenPanel()
        picker.allowedContentTypes = [.zip]
        picker.title = NativeText.localized("导入 Java 版地图")
        guard picker.runModal() == .OK,let url = picker.url?.resolvingSymlinksInPath() else {return}
        file = url
        name = url.deletingPathExtension().lastPathComponent
    }

    var body:some View {
        StackPage {
            if let item = store.current {
                let key = store.resourceScope(item.id)
                let stamp = key + "#\(store.revision)"
                if !favorites {
                    Surface(title:"地图") {
                        Setting(title:item.title,note:"导入包含 level.dat 的 Java 版地图 ZIP，原有存档会保留。",verbatimTitle:true) {
                            Action(title:"选择地图",symbol:"folder",run:choose).disabled(store.preview || store.locked)
                        }
                        Link("在 CurseForge 浏览地图",destination:URL(string:"https://www.curseforge.com/minecraft/worlds")!)
                        if let file {
                            Divider()
                            Text(file.lastPathComponent).lineLimit(1).truncationMode(.middle)
                            TextField("新存档名称",text:$name).glassInput()
                            ConfirmMapImport(file:file,item:item,name:name) {self.file = nil}
                        }
                    }
                }
                DownloadSearch(text:$query,placeholder:"搜索当前实例的地图",live:true,search:{})
                let matches = worlds.filter{world in
                    (!favorites || store.settings.favorites.contains(key+"/saves/"+world.id)) &&
                    (query.isEmpty || world.name.localizedCaseInsensitiveContains(query))
                }
                VStack(spacing:0) {
                    if let error {Text(error).padding()}
                    else if loaded != stamp {ProgressView().padding()}
                    else if matches.isEmpty {Text("当前实例中没有符合条件的地图。").padding()}
                    ForEach(matches) {world in
                        let id = key+"/saves/"+world.id
                        let saved = store.settings.favorites.contains(id)
                        HStack {
                            DownloadBand(select:{store.nav.push(.instance(item.id,.worlds))}) {
                                BlockIcon(asset:"Grass",size:32)
                                DownloadCaption(title:world.name,info:[world.version,world.played].filter{!$0.isEmpty}.joined(separator:" · "))
                            }
                            IconAction(symbol:saved ? "heart.fill":"heart",help:saved ? "取消收藏":"收藏地图"){
                                if saved {store.settings.favorites.remove(id)}
                                else {store.settings.favorites.insert(id)}
                            }
                        }
                    }
                }.padding(8).frame(maxWidth:.infinity).frosted()
                .task(id:stamp) {
                    worlds = []
                    error = nil
                    if store.preview {loaded = stamp;return}
                    do {
                        let result:Details = try await Core.call(.inspect,[
                            "root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id,
                            "shared":store.isShared(item.id)])
                        guard !Task.isCancelled else {return}
                        worlds = result.worlds
                        loaded = stamp
                    } catch {if !Task.isCancelled {self.error = error.localizedDescription}}
                }
            } else {
                EmptyViewHint(symbol:"globe",title:"请选择实例",note:"导入地图前需要先选择存档所在的游戏实例。")
                Action(title:"选择实例"){store.nav.push(.library)}
            }
        }
    }
}

private struct ConfirmMapImport:View {
    @EnvironmentObject private var store:WorkbenchStore
    let file:URL
    let item:Instance
    let name:String
    let clear:()->Void
    @State private var trusted = false

    var body:some View {
        HStack {
            Toggle("我信任地图中的数据包和命令",isOn:$trusted).toggleStyle(WorkbenchCheckBox())
            Spacer()
            Action(title:"取消",run:clear)
            Action(title:"导入",prominent:true) {
                let params:Parameters = ["id":item.id,"root":store.root.path,"gameVolume":store.settings.gameVolume ?? "",
                                         "shared":store.isShared(item.id),"archive":file.path,"name":name.trimmingCharacters(in:.whitespacesAndNewlines)]
                store.perform("导入地图"){report in
                    let result:PublishedFile = try await Core.call(.worldResource,params,report:report)
                    store.resourcesChanged()
                    return "已导入地图 "+result.id
                }
                clear()
            }.disabled(!trusted || store.locked || store.scanning || store.preview || name.isEmpty)
        }.onChange(of:file){_ in trusted = false}
    }
}
