// SPDX-License-Identifier: MPL-2.0
// ClassicAccountsPage.cs and ClassicSkinLibraryView.cs.
import SwiftUI
import AppKit
import SceneKit

struct AccountsPage:View {
    @Environment(\.workbench) private var workbench
    @EnvironmentObject private var desk:Desk
    @State private var name = ""
    var p:Palette {Palette(light:desk.isLight)}
    var body:some View {
        Group {
            switch desk.areaAccount {
            case "Skins":SkinLibrary(cape:false).id("skin")
            case "Capes":SkinLibrary(cape:true).id("cape")
            case _ where workbench:WorkbenchProfiles()
            case "Offline":offline
            case "External":external
            default:microsoft
            }
        }.onDisappear{desk.offlineError = ""}
    }
    var microsoft:some View {
        LFScroll {
            LFCard("当前正版账号"){
                HStack(spacing:16){
                    if desk.account != nil {AccountPortrait(size:42)}
                    else {LFIcon("PersonLogo",40).foregroundColor(p.muted)}
                    VStack(alignment:.leading,spacing:12){
                        Text(desk.account?.name ?? (desk.prefs.loginType == 5 ? "未登录":"当前使用的不是正版账号"))
                            .font(.system(size:17,weight:.medium))
                        HStack {
                            if desk.account != nil {
                                ActionButton("皮肤与披风"){desk.openLink("https://www.minecraft.net/zh-hans/msaprofile/mygames/editskin")}
                                ActionButton("刷新皮肤"){desk.syncPortrait(force:true,manual:true)}
                                ActionButton("修改信息"){desk.openLink("https://www.minecraft.net/zh-hans/msaprofile")}
                                ActionButton("退出登录"){desk.prefs.profile = ""}
                            } else {
                                ActionButton("登录正版账号",primary:true){desk.addAccount()}.disabled(!desk.canChange)
                            }
                        }
                    }
                }
            }
            LFCard("已保存的正版账号"+count(desk.prefs.accounts.count),padding:8){
                ForEach(desk.prefs.accounts){user in
                    HStack {
                        LFListRow(label:user.name,icon:"PersonLogo",detail:user == desk.account ? "正在使用":"点击切换到此账号",selected:user == desk.account,height:50){
                            desk.prefs.profile = user.id;desk.chooseMethod(5)
                        }
                        GlyphButton("trash","删除账号"){desk.forget(user)}
                    }
                }
                LFListRow(label:"添加正版账号",icon:"PlusLogo",detail:"使用 Microsoft 账号登录，登录完成后会出现在这里",height:54){desk.addAccount()}
            }.disabled(!desk.canChange)
            HStack(spacing:20) {
                Button("»  购买正版"){desk.openLink(Product.website)}
                Button("»  前往官网"){desk.openLink("https://www.minecraft.net/zh-hans")}
            }.buttonStyle(.plain).foregroundStyle(p.tint)
            if !Product.hasClient {
                Text("此构建尚未配置 Microsoft 应用 ID，暂时无法登录正版账号。").font(.system(size:12)).foregroundStyle(p.warning)
            }
        }
    }
    var offline:some View {
        LFScroll {
            LFCard("离线账号"+count(desk.prefs.loginLegacyName.count),padding:8){
                if desk.prefs.loginLegacyName.isEmpty {
                    Text("还没有离线账号，在下方输入游戏用户名即可添加。").foregroundStyle(p.muted).padding(9)
                }
                ForEach(desk.prefs.loginLegacyName,id:\.self){user in
                    HStack{
                        LFListRow(label:user,icon:"PersonLogo",detail:desk.accountLabel == user ? "正在使用":"点击切换到此账号",
                                  selected:desk.accountLabel == user,height:52){desk.useOffline(user)}
                        GlyphButton("trash","删除账号"){
                            if desk.confirm("删除账号","要从启动器中删除离线账号 \(user) 吗？",ok:"删除"){
                                desk.prefs.loginLegacyName.removeAll{$0 == user}
                                desk.refreshFace()
                            }
                        }
                    }
                }
            }
            LFCard("添加离线账号"){
                VStack(alignment:.leading,spacing:12) {
                    HStack(spacing:12) {
                        SearchBox(prompt:"游戏用户名",text:$name,onSearch:add)
                            .onChange(of:name){text in if text.count>16 {name = String(text.prefix(16))};desk.offlineError = ""}
                        ActionButton("添加并使用",primary:true){add()}.disabled(desk.loadingUser)
                    }
                    if !desk.offlineError.isEmpty {Text(desk.offlineError).foregroundStyle(p.warning)}
                    Button("点击这里打开皮肤库。"){desk.goToAccount("Skins")}.buttonStyle(.plain).foregroundStyle(p.tint)
                }
            }
        }.disabled(!desk.canChange).onChange(of:desk.prefs.loginLegacyName){_ in name = ""}
    }
    func add(){if desk.canChange {desk.validateAndAdd(name)}}
    func count(_ number:Int)->String {number == 0 ? "":" (\(number))"}
    var external:some View {
        LFScroll {
            LFCard("验证服务器"){Text("尚未添加验证服务器。").foregroundStyle(p.muted)}
            LFCard("选择角色"){Text("请先选择验证服务器。").foregroundStyle(p.muted)}
            LFCard("添加验证服务器"){
                Text("外置登录使用 Yggdrasil 协议。此 macOS 构建尚未接入，暂不接收账号和密码。").foregroundStyle(p.muted)
            }
        }
    }
}

struct SkinLibrary:View {
    @Environment(\.workbench) private var workbench
    @EnvironmentObject var desk:Desk
    let cape:Bool
    @State var selected = ""
    @State private var waitingForLibrary = false
    var entries:[LFSkin] {desk.skinKind == cape ? desk.skinBank?.entries ?? []:[]}
    var wearing:String? {cape ? desk.skinBank?.appearance?.capeId:desk.skinBank?.appearance?.skinId}
    var item:LFSkin? {entries.first{$0.id == selected} ?? entries.first{$0.id == wearing} ?? entries.first}
    var dir:URL {desk.layout.home.plus(cape ? "PCL/Skins/Capes":"PCL/Skins")}
    var previewSkin:URL? {
        let name = cape ? desk.prefs.offlineHeadFile:item?.id ?? ""
        guard safeName(name) else {return nil}
        return try? desk.layout.home.confined("PCL/Skins/"+name)
    }
    var previewCape:URL? {guard cape,let item else {return nil};return try? dir.confined(item.id)}
    var body:some View {
        Group {
            if workbench {workbenchLibrary}
            else {classicLibrary}
        }.onAppear {
            // A fast tab change can arrive before the last bank has finished.
            // Defer once. A failing request must never start its own retry loop.
            waitingForLibrary = desk.skinBusy
            if !waitingForLibrary {desk.skinAction(cape:cape)}
        }.onChange(of:desk.skinBusy) {busy in
            guard !busy,waitingForLibrary else {return}
            waitingForLibrary = false
            if desk.areaAccount == (cape ? "Capes":"Skins") {desk.skinAction(cape:cape)}
        }
    }
    var classicLibrary:some View {
        LFScroll {
            LFCard(cape ? "披风预览":"皮肤预览"){
                HStack(spacing:22) {
                    ZStack(alignment:.bottom){
                        Ellipse().fill(RadialGradient(colors:[Color.black.opacity(0.2),.clear],center:.center,startRadius:1,endRadius:72))
                            .frame(width:140,height:22)
                        LFTextureViewer(skin:previewSkin,cape:previewCape,slim:!cape && item?.model == 1,back:cape)
                            .frame(width:162,height:206).help("拖动可以旋转模型")
                    }
                    details
                }
            }
            LFCard((cape ? "披风":"皮肤库") + " (\(entries.count))",padding:10){
                HStack {
                    ActionButton(cape ? "导入披风":"导入皮肤",primary:true){desk.importTexture(cape:cape)}
                    ActionButton("打开文件夹"){desk.openFolder(dir)}
                    ActionButton("刷新"){desk.skinAction(cape:cape)}
                    if desk.skinBusy {ProgressView().controlSize(.small)}
                }.padding(.horizontal,5).padding(.bottom,10)
                if entries.isEmpty {
                    Text(cape ? "还没有披风。导入 PNG 披风后会显示在这里。":"皮肤库是空的。导入 PNG 皮肤后会显示在这里。")
                        .padding(8).foregroundStyle(.secondary)
                }
                ForEach(entries) {entry in
                    HStack{
                        LFListRow(label:entry.name,icon:cape ? "CapeLogo":"WardrobeLogo",detail:detail(entry),selected:item == entry,height:50){selected = entry.id}
                        GlyphButton("pencil","重命名"){renameTexture(entry)}
                        GlyphButton("trash","删除"){deleteTexture(entry)}
                    }
                }
            }
        }
    }
    func renameTexture(_ entry:LFSkin) {
        if let text=desk.input("重命名",entry.name),!text.isEmpty {
            desk.skinAction(cape:cape,operation:"rename",extra:["id":entry.id,"name":text])
        }
    }
    func deleteTexture(_ entry:LFSkin) {
        if desk.confirm("删除","确定从库中删除 \(entry.name) 吗？",ok:"删除"){
            desk.skinAction(cape:cape,operation:"remove",extra:["id":entry.id])
        }
    }
    var details:some View {
        VStack(alignment:.leading,spacing:8) {
            Text(item?.name ?? (cape ? "未选择披风":"默认皮肤")).font(.system(size:18)).lineLimit(1)
            if let item {
                Text(detail(item)).font(.system(size:12)).foregroundStyle(.secondary)
                if !cape {
                    FieldLine(name:"模型",width:71){
                        Picker("模型",selection:Binding(get:{item.model},set:{slim in
                            desk.skinAction(cape:false,operation:"model",extra:["id":item.id,"slim":slim == 1])
                        })) {
                            Text("经典（Steve）").tag(0);Text("纤细（Alex）").tag(1)
                        }.labelsHidden().pickerStyle(.radioGroup).horizontalRadioGroupLayout()
                    }
                }
            }
            FieldLine(name:"应用到",width:71){Text("离线账号")}
            if !desk.prefs.loginLegacyName.isEmpty {
                FieldLine(name:"离线角色",width:71){
                    Picker("离线角色",selection:Binding(get:{desk.prefs.loginLegacyName.first ?? ""},set:{name in desk.useOffline(name);desk.skinAction(cape:cape)})){
                        ForEach(desk.prefs.loginLegacyName,id:\.self){Text($0).tag($0)}
                    }.labelsHidden()
                }
            }
            HStack {
                ActionButton("应用到账号",primary:true){desk.assignTexture(item,cape:cape)}.disabled(item == nil)
                ActionButton(cape ? "取消披风":"恢复默认皮肤"){desk.assignTexture(nil,cape:cape)}.disabled(wearing == nil)
            }
            Text("当前构建保存离线角色外观，仅供启动器预览。").font(.system(size:12)).foregroundStyle(.secondary)
        }.disabled(desk.skinBusy || !desk.canChange)
    }
    func detail(_ entry:LFSkin)->String {
        (entry.id == wearing ? "正在使用 · ":"") + (cape ? "":(entry.model == 1 ? "纤细 · ":"经典 · ")) + "\(entry.width)×\(entry.height)"
    }
}
