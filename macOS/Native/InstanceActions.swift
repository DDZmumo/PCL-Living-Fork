// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct CloneContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    @State private var name = ""
    @State private var saves = false
    @State private var screenshots = false
    @State private var servers = false
    @State private var preferences = true
    var body:some View {
        Surface(title:"创建实例副本") {
            Setting(title:"原实例",note:item.subtitle) {Text(item.id).lineLimit(1)}
            Divider()
            Setting(title:"副本名称",note:"复制版本文件、模组、资源包和游戏配置。") {
                TextField("实例名",text:$name).textFieldStyle(.roundedBorder).frame(maxWidth:200)
            }
        }
        Surface(title:"附加内容") {
            Setting(title:"实例启动设置",note:"包括 Java 和内存分配。") {Toggle("实例启动设置",isOn:$preferences)}
            Divider()
            Setting(title:"存档") {Toggle("存档",isOn:$saves)}
            Divider()
            Setting(title:"截图") {Toggle("截图",isOn:$screenshots)}
            Divider()
            Setting(title:"服务器列表") {Toggle("服务器列表",isOn:$servers)}
        }.toggleStyle(.switch).labelsHidden()
        let id = name.trimmingCharacters(in:.whitespacesAndNewlines)
        HStack {
            Text("保留原实例，完成后可在实例列表中选用副本。").font(.callout)
            Spacer()
            Action(title:"开始克隆",symbol:"doc.on.doc",prominent:true) {
                let input:Parameters = ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "",
                    "id":item.id,"name":id,"saves":saves,"screenshots":screenshots,"servers":servers]
                let options = preferences ? store.settings.overrides[store.key(item.id)] : nil
                store.perform("克隆 "+item.id) { update in
                    let copy:PublishedFile = try await Core.call(.clone,input,report:update)
                    store.settings.overrides[store.key(copy.id)] = options
                    store.refresh()
                    return "已创建实例 "+copy.id
                }
            }.disabled(store.locked || store.scanning || store.preview || id.isEmpty || id == item.id)
        }.padding(.horizontal,6)
        .onAppear {if name.isEmpty {name = item.id + " 副本"}}
    }
}

private struct RecentSave:Decodable {
    struct World:Decodable {let id,name,played:String; let image:Data?}
    let world:World?
}

struct ContinuePlaying:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var last:RecentSave.World?
    @State private var source:String?
    @State private var thumbnail:NSImage?
    let item:Instance
    var body:some View {
        let key = store.key(item.id) + "#" + String(store.revision)
        Group {
            if let last,source == key {
                Button {
                    guard store.current?.id == item.id else {return}
                    if store.player.isDemo || store.needsAccount {store.panel = .accounts}
                    else {store.launch(world:last.id)}
                } label:{
                    HStack(spacing:10) {
                        if let thumbnail {
                            Image(nsImage:thumbnail).resizable().scaledToFill().frame(width:40,height:40).clipped()
                                .clipShape(RoundedRectangle(cornerRadius:6))
                        } else {BlockIcon(asset:"Grass",size:36)}
                        VStack(alignment:.leading,spacing:4) {
                            Text(last.name).font(.system(size:14,weight:.semibold)).lineLimit(1)
                            Text(last.played).font(.system(size:11)).opacity(0.84)
                        }
                        Spacer(minLength:1)
                        Image(systemName:"play.circle.fill").font(.system(size:24))
                    }.padding(10).frame(maxWidth:244).background(.thinMaterial,in:RoundedRectangle(cornerRadius:10))
                }.buttonStyle(Feedback()).padding(.top,16).disabled(store.locked || store.scanning)
                    .help(store.player.isDemo ? "登录正式账号后可继续上次游玩的世界" : "继续游玩 "+last.name)
            } else {Color.clear.frame(height:0)}
        }.task(id:key) {
            guard !store.preview else {return}
            let input:Parameters = ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id]
            let recent:RecentSave? = try? await Core.call(.recentWorld,input)
            guard !Task.isCancelled else {return}
            source = key
            last = recent?.world
            thumbnail = last?.image.flatMap {NSImage(data:$0)}
        }
    }
}
