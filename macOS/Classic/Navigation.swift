// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct PageSide:View {
    @EnvironmentObject var model:Desk
    var body:some View {
        switch model.screen {
        case .library: FolderList()
        case .favorites:LFSide(markup:"ClassicFavorites",selected:$model.areaFavorites)
        case .download: LFSide(markup:"PageDownloadLeft",selected:$model.areaDownload) { name in
            model.downloads(name)
        }
        case .settings:LFSide(markup:"PageSetupLeft",selected:$model.areaSettings)
        case .more:LFSide(markup:"ClassicOther",selected:$model.areaOther){name in
            if name == "ItemAccounts" {model.areaOther = "ItemHelp";model.goToAccount()}
            if name == "ItemSchematic" {model.areaOther = "ItemHelp";model.openInstance("ItemSchematics")}
        }
        case .account:LFSide(markup:"ClassicAccounts",selected:$model.areaAccount)
        case .instance,.content,.worlds:
            LFSide(markup:"PageInstanceLeft",selected:$model.areaInstance,hidden:inactive){ model.switchInstance($0) }
        default:EmptyView()
        }
    }
    var inactive:Set<String> {
        var keys:Set<String> = [model.current?.loader == .vanilla ? "ItemMod":"ItemModDisabled"]
        // Keep 1.8.3 navigation until per-instance login has a native page.
        keys.insert("ItemLogin")
        if let item = model.current,!item.game.plus("PCL/ModpackOrigin.json").exists {keys.insert("ItemPackUpdate")}
        return keys
    }
}

struct PageContent:View {
    @EnvironmentObject var model:Desk
    var body:some View {
        Group {
            switch model.screen {
            case .home:
                if model.showLog || (model.prefs.forInstance(model.current?.id).launchShowLog && model.loadingGame) {GameLog()}
                else {Color.clear}
            case .library: InstanceList()
            case .download: DownloadPage()
            case .favorites: CommunityPage(favorites:true).id(model.areaFavorites)
            case .link: LinkPage()
            case .settings: SetupPage()
            case .more: MorePage()
            case .account: AccountsPage()
            case .instance: InstancePage()
            case .content: ResourcePage().id(model.areaInstance)
            case .worlds: SavesPage()
            case .console: GameLog()
            case .about: AboutPage()
            }
        }.frame(maxWidth:.infinity,maxHeight:.infinity)
    }
}

struct GameLog:View {
    @EnvironmentObject var model:Desk
    var body:some View {
        LFScroll {
            LFCard(classic.title("PageLaunchRight","PanLog","启动日志")) {
                HStack(spacing:10){
                    if model.inGame { Text(model.playing ?? "").lineLimit(1) }
                    Spacer()
                    if let url = model.consoleURL {ActionButton("打开日志"){model.reveal(url)}}
                    if model.inGame {ActionButton("结束游戏"){model.stop()}}
                    if model.screen == .home {GlyphButton("xmark","关闭"){model.showLog = false}}
                }.padding(.bottom,8)
                Text(model.logs.isEmpty ? "暂无日志":model.logs.suffix(500).joined(separator:"\n"))
                    .font(.system(size:12,design:.monospaced)).lineSpacing(3).textSelection(.enabled)
                    .frame(maxWidth:.infinity,alignment:.leading).fixedSize(horizontal:false,vertical:true)
            }
        }
    }
}
struct LFTextPanel:View {
    @Environment(\.dismiss) private var dismiss
    let title:String
    let text:String
    var body:some View {
        VStack(alignment:.leading,spacing:15) {
            Text(title).font(.system(size:17,weight:.semibold))
            Divider()
            ScrollView {Text(text).lineSpacing(4).textSelection(.enabled).frame(maxWidth:.infinity,alignment:.leading)}
                .frame(maxHeight:335)
            HStack {Spacer();ActionButton("确定",primary:true){dismiss()}.keyboardShortcut(.defaultAction)}
        }.padding(24).frame(width:545)
    }
}
struct ClassicDialogs:ViewModifier {
    @EnvironmentObject var model:Desk
    func body(content:Content) -> some View {
        content.sheet(item:$model.dialog){ dialog in
            Group {
                switch dialog {
                case .changes(let plan):InstallSheet(plan:plan)
                case .rename(let item):RenameSheet(item:item)
                case .pack(let pack):PackSheet(pack:pack)
                }
            }.environmentObject(model)
        }
        .sheet(item:$model.dependencyReport) { info in LFTextPanel(title:"检查模组依赖",text:info.summary) }
        .sheet(isPresented:Binding(get:{!model.worldDetails.isEmpty},set:{if !$0 {model.worldDetails = ""}})){
            LFTextPanel(title:"存档详情",text:model.worldDetails)
        }
        .sheet(isPresented:Binding(get:{model.ticket != nil},set:{if !$0 && model.ticket != nil {model.cancel()}})) {
            if let ticket = model.ticket {
                VStack(alignment:.leading,spacing:14){
                    Text("登录正版账号").font(.system(size:17,weight:.semibold))
                    Text("在 Microsoft 网页中输入以下代码完成登录。请勿将代码分享给其他人。")
                    Text(ticket.code).font(.system(size:25,weight:.semibold,design:.monospaced)).textSelection(.enabled)
                    Text(ticket.link.absoluteString).textSelection(.enabled)
                    HStack {
                        ActionButton("打开登录页面",primary:true){model.openLink(ticket.link.absoluteString)}
                        Spacer()
                        ActionButton("取消"){model.cancel()}.keyboardShortcut(.cancelAction)
                    }
                }.padding(24).frame(width:475)
            }
        }
        .sheet(isPresented:$model.javaPicker){JavaInstallerPage().environmentObject(model)}
        .sheet(item:$model.projectDetail){project in ProjectDetail(project:project).environmentObject(model)}
    }
}
struct LFTaskHint:View {
    @EnvironmentObject var model:Desk
    var body:some View {
        if let activity = model.activity,!model.loadingGame && model.ticket == nil {
            HStack(spacing:10){
                VStack(alignment:.leading,spacing:5){
                    Text(activity.title).lineLimit(1).font(.system(size:12))
                    ProgressView(value:activity.progress).progressViewStyle(.linear)
                }
                GlyphButton("xmark","取消操作"){model.cancel()}
            }.padding(12).frame(width:364).tile(Palette(light:model.isLight)).padding(14)
        }
    }
}
struct ClassicItemImage:View {
    let key:String
    var size:CGFloat = 32
    var body:some View {
        if key.hasPrefix("/"),let picture = LFFrame.photo(URL(fileURLWithPath:key),maxSize:184) {
            Image(decorative:picture,scale:1).resizable().scaledToFit().frame(width:size,height:size)
        } else if let ns = classic.image(key) {
            Image(nsImage:ns).resizable().interpolation(.none).scaledToFit().frame(width:size,height:size)
        } else {LFIcon("IconButtonCard",size)}
    }
}
struct ClassicGroup<Content:View>:View {
    @Environment(\.colorScheme) var scheme
    let title:String
    @State private var open:Bool
    let items:()->Content
    init(_ title:String,expanded:Bool = false,@ViewBuilder items:@escaping ()->Content){
        self.title = title; self._open = State(initialValue:expanded); self.items = items
    }
    var body:some View {
        let p = Palette(light:scheme == .light)
        VStack(alignment:.leading,spacing:0) {
            Button {open.toggle()} label:{
                HStack {
                    Text(title).font(.system(size:13,weight:.semibold)).foregroundStyle(p.title)
                    Spacer()
                    LFIcon(open ? "IconButtonArrowUp":"IconButtonArrowDown",12)
                }.frame(height:40).padding(.horizontal,15).contentShape(Rectangle())
            }.buttonStyle(PressStyle())
            if open {items().padding(.bottom,10)}
        }.tile(p)
    }
}
struct FieldLine<Content:View>:View {
    let name:String
    var width:CGFloat = 115
    @ViewBuilder let content:()->Content
    var body:some View {
        HStack(alignment:.center,spacing:10){
            Text(name).frame(width:width,alignment:.leading).lineLimit(2)
            content()
            Spacer(minLength:0)
        }.frame(minHeight:32)
    }
}
