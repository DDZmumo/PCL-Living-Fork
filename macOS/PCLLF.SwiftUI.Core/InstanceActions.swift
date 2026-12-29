// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct CloneContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Instance
    @State private var name = ""
    @State private var saves = false
    @State private var screenshots = false
    @State private var servers = false
    @State private var preferences = true
    private func step<Content:View>(_ number:Int,_ title:String,_ caption:String,@ViewBuilder content:()->Content) -> some View {
        HStack(alignment:.top,spacing:0) {
            Text(String(number)).font(.system(size:14,weight:.semibold)).frame(width:32,height:32)
                .foregroundStyle(number == 1 ? style.paper:style.ink)
                .background(number == 1 ? style.ink:style.paper,in:Circle())
                .overlay(Circle().strokeBorder(style.border)).frame(width:48).padding(.top,2)
            VStack(alignment:.leading,spacing:4) {
                Text(NativeText.localized(title)).font(.system(size:16,weight:.semibold))
                Text(NativeText.localized(caption)).font(.system(size:12.5)).opacity(0.82).fixedSize(horizontal:false,vertical:true)
                content()
            }.frame(maxWidth:.infinity,alignment:.leading).padding(.horizontal,20)
                .padding(.top,16).padding(.bottom,18).frosted(radius:14).padding(.bottom,18)
        }.background(alignment:.leading) {
            if number == 1 {Rectangle().fill(style.ink.opacity(0.35)).frame(width:2).padding(.top,34).padding(.leading,23)}
        }
    }
    var body:some View {
        let id = name.trimmingCharacters(in:.whitespacesAndNewlines)
        let invalid = id.isEmpty || id == item.id || id.count > 100
        VStack(alignment:.leading,spacing:0) {
            step(1,"创建测试副本","游戏本体、加载器、Mod、配置、按键、资源包和光影包会复制到独立目录。") {
                Text(NativeText.localized("原版本 · ")+item.id).font(.system(size:12.5)).opacity(0.78).padding(.top,10)
                SettingsRow(title:"副本名称",note:"副本会作为一个新版本出现在版本列表中。") {
                    TextField("副本名称",text:$name).textFieldStyle(.plain).padding(.horizontal,12)
                        .frame(maxWidth:225,minHeight:34).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                        .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
                }
                Divider()
                SettingsRow(title:"复制存档",note:"用副本测试当前世界。副本中的世界进度不会自动迁移回原版本。") {
                    Toggle("复制存档",isOn:$saves).labelsHidden()
                }
                Divider()
                SettingsRow(title:"复制截图") {Toggle("复制截图",isOn:$screenshots).labelsHidden()}
                Divider()
                SettingsRow(title:"复制服务器列表",note:"只复制 servers.dat 和 servers.dat_old，不复制账号登录资料。") {
                    Toggle("复制服务器列表",isOn:$servers).labelsHidden()
                }
                Divider()
                SettingsRow(title:"复制实例启动设置",note:"包括 Java 和内存分配。") {
                    Toggle("复制实例启动设置",isOn:$preferences).labelsHidden()
                }
                if invalid {Text("请填写与原实例不同且不超过 100 个字符的副本名称。").foregroundStyle(.orange)}
                Action(title:"创建测试副本",prominent:true) {
                    let input:Parameters = ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "",
                        "id":item.id,"shared":store.isShared(item.id),"name":id,"saves":saves,"screenshots":screenshots,"servers":servers]
                    let source = store.settings.overrides[store.key(item.id)]
                    let options = preferences ? source.map {InstanceSettings(java:$0.java,memory:$0.memory)} : nil
                    store.perform("克隆 "+item.id) { update in
                        let copy:PublishedFile = try await Core.call(.clone,input,report:update)
                        store.settings.overrides[store.key(copy.id)] = options
                        store.refresh()
                        return "已创建实例 "+copy.id
                    }
                }.disabled(store.locked || store.scanning || store.preview || invalid)
            }
            step(2,"在副本中测试","在版本列表中选择副本并启动。可以在独立目录中调整配置或更换模组。") {
                Action(title:"选择实例",symbol:"square.grid.2x2"){store.nav.push(.library)}.padding(.top,10)
            }
        }.toggleStyle(GlassSwitch())
        .onAppear {if name.isEmpty {name = item.id + " - 测试"}}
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
                    if store.player.isDemo || store.needsAccount {store.openAccounts(.microsoft)}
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
                    .help(store.player.isDemo ? NativeText.localized("登录正式账号后可继续上次游玩的世界") : NativeText.localized("继续游玩 ")+last.name)
            } else {Color.clear.frame(height:0)}
        }.task(id:key) {
            guard !store.preview else {return}
            let input:Parameters = ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id,
                                    "shared":store.isShared(item.id)]
            let recent:RecentSave? = try? await Core.call(.recentWorld,input)
            guard !Task.isCancelled else {return}
            source = key
            last = recent?.world
            thumbnail = last?.image.flatMap {NSImage(data:$0)}
        }
    }
}
