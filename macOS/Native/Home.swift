// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct HomePanel:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var hovering = false
    @State private var expanded = false
    private var icon:String {
        switch store.homeAction {
        case .install:return "arrow.down.to.line"
        case .choose:return "square.grid.2x2"
        case .manage,.java:return "gearshape"
        case .scan:return "arrow.triangle.2.circlepath"
        case .progress:return "tray.full"
        case .running:return "terminal"
        case .storage:return "externaldrive.badge.exclamationmark"
        case .account:return "person.crop.circle"
        case .play:return "play.fill"
        }
    }
    private var subtitle:String {
        if store.scanning {return "正在读取游戏目录"}
        if store.rootError != nil {return "无法访问已选的游戏目录"}
        if let item = store.current {return item.subtitle}
        return store.scan.instances.isEmpty ? "先下载一个游戏版本":"选择要启动的实例"
    }
    var body:some View {
        ZStack {
            VStack(spacing:0) {
                HStack(spacing:8) {
                    Button {store.panel = .accounts} label:{
                        HStack(spacing:12) {
                            Head(size:38,square:true)
                            VStack(alignment:.leading,spacing:2) {
                                Text(store.needsAccount ? "选择账号":store.player.name).font(.system(size:18,weight:.semibold)).lineLimit(1)
                                Text(store.needsAccount ? "账号不可用":store.player.isDemo ? "试玩账号":"Microsoft 账号").font(.system(size:12)).opacity(0.75)
                            }
                            Spacer(minLength:0)
                        }
                    }.buttonStyle(Feedback()).help("切换账号")
                    IconAction(symbol:"plus",help:expanded ? "收起启动选项":"启动选项") {
                        withAnimation(style.spring) {expanded.toggle()}
                    }.rotationEffect(.degrees(expanded ? 45:0))
                }.padding(.horizontal,20).padding(.top,17)
                if expanded {
                    VStack(alignment:.leading,spacing:12) {
                        Text("启动前检查").font(.system(size:16,weight:.semibold))
                        Toggle("检查模组依赖",isOn:Binding(get:{store.settings.checkDependencies == true},
                            set:{store.settings.checkDependencies = $0}))
                        Toggle("显示启动日志",isOn:Binding(get:{store.settings.openLog == true},
                            set:{store.settings.openLog = $0}))
                    }.toggleStyle(.checkbox).frame(maxWidth:.infinity,alignment:.leading)
                        .padding(15).background(style.selection,in:RoundedRectangle(cornerRadius:12))
                        .padding(.horizontal,12).padding(.top,16)
                        .transition(style.motion ? .opacity.combined(with:.offset(y:-12)):.identity)
                }
                Spacer(minLength:20)
                HStack {
                    IconAction(symbol:"square.grid.2x2",help:"实例选择",size:40) {store.nav.push(.library)}
                    Spacer()
                    IconAction(symbol:"gearshape",help:"实例设置",size:40) {
                        if let item = store.current {store.nav.push(.instance(item.id,.overview))}
                    }.disabled(store.current == nil)
                }.padding(.horizontal,12).padding(.bottom,7)
            }
            VStack(spacing:0) {
                Button {store.nav.push(.library)} label:{
                    VStack(spacing:0) {
                        BlockIcon(asset:store.current?.icon ?? "Grass",size:64)
                        Text(store.current?.title ?? "Minecraft").font(.system(size:18,weight:.semibold))
                            .lineLimit(1).minimumScaleFactor(0.72).padding(.top,14)
                        Text(subtitle).font(.system(size:13)).opacity(0.86).lineLimit(2).padding(.top,4)
                    }.frame(maxWidth:.infinity).padding(.horizontal,16)
                }.buttonStyle(Feedback()).help("选择实例")
                Button {store.startButton()} label:{
                    HStack(spacing:10) {
                        Image(systemName:icon).font(.system(size:15,weight:.semibold))
                        Text(store.homeAction.title).font(.system(size:17,weight:.semibold))
                            .contentTransition(.opacity)
                    }
                    .frame(width:190,height:48)
                    .foregroundStyle(style.dark ? Color(white:0.09):.white)
                    .background(style.dark ? Color(white:0.93):Color(white:0.14),
                                in:RoundedRectangle(cornerRadius:12,style:.continuous))
                    .opacity(hovering ? 0.86:1)
                }.buttonStyle(Feedback()).onHover{hovering = $0}
                    .animation(style.fade,value:hovering).animation(style.fade,value:store.homeAction.title)
                    .padding(.top,22).disabled(store.homeAction == .scan)
                if let item = store.current,item.ready,!expanded,!store.locked,store.settings.showRecent != false {
                    ContinuePlaying(item:item)
                }
                if let work = store.work {
                    Text(work.title).font(.system(size:11)).lineLimit(1).padding(.top,8)
                    ProgressView(value:work.fraction).progressViewStyle(.linear).frame(width:190).padding(.top,6)
                }
                if let current = store.current,!current.ready,!store.locked,!store.scanning {
                    Text(current.reason).font(.caption).opacity(0.85).lineLimit(3).multilineTextAlignment(.center)
                        .padding(.horizontal,18).padding(.top,12)
                }
            }.padding(.top,expanded ? 142:18)
        }.frame(maxWidth:.infinity,maxHeight:.infinity)
    }
}

struct Sidebar:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let page:Page
    private var title:String {
        switch page {
        case .instance(let id,_):return id
        case .library:return "游戏目录"
        default:return page.section.rawValue
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:22) {
            Text(title).font(.system(size:20,weight:.semibold)).lineLimit(2).padding(.horizontal,9)
            ScrollView {
                VStack(alignment:.leading,spacing:8) {
                    switch page {
                    case .home:EmptyView()
                    case .download(let kind):
                        SideMenu(selected:kind) {store.nav.replace(.download($0))}
                        if let item = store.current {contextTitle("当前实例",item.id)}
                    case .settings(let pane):
                        SideMenu(selected:pane) {store.nav.replace(.settings($0))}
                    case .tools(let tool):
                        SideMenu(selected:tool) {store.nav.replace(.tools($0))}
                    case .instance(let id,let pane):
                        SideMenu(selected:pane) {store.nav.replace(.instance(id,$0))}
                        if let item = store.scan.instances.first(where:{$0.id == id}) {
                            contextTitle("游戏版本",item.subtitle)
                        }
                    case .library:
                        contextTitle("当前目录",store.settings.gameRoot.isEmpty ? "工作台默认目录" : store.root.lastPathComponent)
                            .help(store.root.path)
                        Action(title:"管理目录",symbol:"folder") {store.nav.visit(.settings(.storage))}
                        Action(title:"下载游戏",symbol:"arrow.down.to.line") {store.nav.visit(.download(.game))}
                    case .favorites:
                        contextTitle("实例", "\(store.scan.instances.filter(store.isFavorite).count) 个已收藏")
                        contextTitle("资源","\(store.settings.projects.count) 个已收藏")
                        Action(title:"浏览资源",symbol:"magnifyingglass") {store.nav.visit(.download(.mod))}
                    case .servers:
                        contextTitle("当前玩家",store.player.isDemo ? "试玩账号":store.player.name)
                        contextTitle("当前实例",store.current?.id ?? "尚未选择")
                        Action(title:"选择实例",symbol:"square.grid.2x2") {store.nav.push(.library)}
                    }
                }.frame(maxWidth:.infinity,alignment:.leading)
            }
        }.padding(.horizontal,12).padding(.top,19).padding(.bottom,14)
    }
    private func contextTitle(_ name:String,_ value:String) -> some View {
        VStack(alignment:.leading,spacing:7) {
            Text(name).font(.system(size:12)).opacity(0.68)
            Text(value).font(.system(size:13,weight:.medium)).textSelection(.enabled).lineLimit(5)
        }.padding(.horizontal,9).padding(.vertical,12)
    }
}

private struct SideMenu<Item:SideItem>:View {
    @Environment(\.workbench) private var style
    @Namespace private var space
    @State private var hover:Item?
    let selected:Item
    let select:(Item)->Void
    var body:some View {
        VStack(alignment:.leading,spacing:2) {
            ForEach(Array(Item.allCases.enumerated()),id:\.element.id) {index,item in
                if let group = item.groupTitle {
                    Text(group).font(.system(size:12,weight:.medium)).opacity(0.84)
                        .padding(.top,index == 0 ? 0:10)
                        .padding(.leading,12).padding(.bottom,3)
                }
                Button {select(item)} label:{
                    HStack(spacing:10) {
                        LauncherGlyph(symbol:item.icon,size:18)
                        Text(item.rawValue).font(.system(size:14)).lineLimit(1)
                        Spacer()
                    }.padding(.horizontal,11).frame(height:33)
                    .background {
                        if item == selected {
                            RoundedRectangle(cornerRadius:9).fill(style.selection)
                                .matchedGeometryEffect(id:"context",in:space)
                        } else if item == hover {
                            RoundedRectangle(cornerRadius:9).fill(style.ink.opacity(0.07))
                        }
                    }
                }.buttonStyle(Feedback()).onHover{hover = $0 ? item:nil}
                    .accessibilityAddTraits(item == selected ? .isSelected:[])
            }
        }.animation(style.spring,value:selected).animation(style.fade,value:hover)
    }
}
