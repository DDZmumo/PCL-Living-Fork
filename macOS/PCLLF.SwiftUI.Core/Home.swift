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
        case .launching:return "stop.fill"
        case .running:return "terminal"
        case .storage:return "externaldrive.badge.exclamationmark"
        case .account:return "person.crop.circle"
        case .play:return "play.fill"
        }
    }
    private var subtitle:String {
        if store.scanning {return "正在读取游戏目录"}
        if store.rootError != nil {return "无法访问已选的游戏目录"}
        if let item = store.current {return item.localizedSubtitle}
        return store.scan.instances.isEmpty ? "先下载一个游戏版本":"选择要启动的实例"
    }
    var body:some View {
        ZStack {
            VStack(spacing:0) {
                Color.clear.frame(height:55).allowsHitTesting(false)
                if expanded && !store.launching && store.running == nil {
                    VStack(alignment:.leading,spacing:12) {
                        Text("启动前检查").font(.system(size:16,weight:.semibold))
                        Toggle("检查模组依赖",isOn:Binding(get:{store.settings.checkDependencies == true},
                            set:{store.settings.checkDependencies = $0}))
                        if store.settings.checkDependencies == true {DependencyAutoFill()}
                        Toggle("显示启动日志",isOn:Binding(get:{store.settings.openLog == true},
                            set:{store.settings.openLog = $0}))
                    }.toggleStyle(WorkbenchCheckBox()).frame(maxWidth:.infinity,alignment:.leading)
                        .padding(15).background(style.selection,in:RoundedRectangle(cornerRadius:12))
                        .padding(.horizontal,12).padding(.top,16)
                        .transition(style.motion ? .opacity.combined(with:.offset(y:-12)):.identity)
                }
                Spacer(minLength:20)
                HStack {
                    IconAction(symbol:"square.grid.2x2",help:"实例选择",size:40) {store.nav.push(.library)}
                        .guideAnchor(.instances)
                    Spacer()
                    IconAction(symbol:"gearshape",help:"实例设置",size:40) {
                        if let item = store.current {store.nav.push(.instance(item.id,.overview))}
                    }.disabled(store.current == nil)
                }.padding(.horizontal,12).padding(.bottom,7)
            }
            .disabled(store.launching)
            VStack(spacing:0) {
                Button {store.nav.push(.library)} label:{
                    VStack(spacing:0) {
                        InstanceIcon(item:store.current,size:64)
                        Text(store.current?.title ?? "Minecraft").font(.system(size:18,weight:.semibold))
                            .lineLimit(1).minimumScaleFactor(0.72).padding(.top,14)
                        Text(NativeText.localized(subtitle)).font(.system(size:13)).opacity(0.86).lineLimit(2).padding(.top,4)
                    }.frame(maxWidth:.infinity).padding(.horizontal,16)
                }.buttonStyle(Feedback()).help("选择实例")
                Button {store.startButton()} label:{
                    HStack(spacing:10) {
                        Image(systemName:icon).font(.system(size:15,weight:.semibold))
                        Text(NativeText.localized(store.homeAction.title)).font(.system(size:17,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.8)
                            .contentTransition(.opacity)
                    }
                    .frame(width:190,height:48)
                    .foregroundStyle(style.dark && !style.liquidGlass ? Color(white:0.09):.white)
                    .background {
                        if style.liquidGlass {
                            let blue = Color(red:0.02,green:0.335,blue:0.73)
                            WorkbenchGlass(radius:24,tint:blue.opacity(style.dark ? 0.78:0.89),
                                           interactive:style.motion && store.homeAction != .scan)
                        } else {
                            RoundedRectangle(cornerRadius:12,style:.continuous)
                                .fill(style.dark ? Color(white:0.93):Color(white:0.14))
                        }
                    }
                    .opacity(hovering ? 0.86:1)
                }.buttonStyle(Feedback()).onHover{hovering = $0}
                    .guideAnchor(.launch)
                    .animation(style.fade,value:hovering).animation(style.fade,value:store.homeAction.title)
                    .padding(.top,22).disabled(store.homeAction == .scan)
                if let item = store.current,item.ready,!expanded,!store.locked,store.settings.showRecent != false {
                    ContinuePlaying(item:item)
                }
                if let current = store.current,!current.ready,!store.locked,!store.scanning {
                    Text(NativeText.message(current.reason)).font(.caption).opacity(0.85).lineLimit(3).multilineTextAlignment(.center)
                        .padding(.horizontal,18).padding(.top,12)
                }
            }.padding(.top,expanded ? 142:18)
                .opacity(store.launching ? 0:1).allowsHitTesting(!store.launching).accessibilityHidden(store.launching)
            if let task = store.work,task.kind == .launch {
                LaunchTide(task:task).transition(.opacity)
            }
            VStack(spacing:0) {
                LaunchIdentity(expanded:$expanded)
                Spacer(minLength:0)
            }
        }.frame(maxWidth:.infinity,maxHeight:.infinity)
            .animation(style.motion ? .spring(response:0.35,dampingFraction:1):nil,value:store.launching)
            .onChange(of:store.launching) {if $0 {expanded = false}}
    }
}

struct Sidebar:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let page:Page
    private var title:String {
        switch page {
        case .instance:return "实例管理"
        case .library:return "选择实例"
        case .download,.install:return "资源中心"
        case .project:return store.nav.source == .favorites ? "收藏":"资源中心"
        default:return page.section.rawValue
        }
    }
    private var selectedKey:String? {
        switch page {
        case .settings(let item):return Preferences.navigationKey(item)
        case .instance(_,let item):return Preferences.navigationKey(item)
        case .tools(let item):return Preferences.navigationKey(item)
        case .download(let item):return Preferences.navigationKey(item)
        default:return nil
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:22) {
            Text(NativeText.localized(title)).font(.system(size:20,weight:.semibold)).lineLimit(2).padding(.horizontal,9)
            ScrollViewReader {reader in
                ScrollView {
                    VStack(alignment:.leading,spacing:8) {
                        switch page {
                        case .home:EmptyView()
                        case .download(let kind):
                            SideMenu(selected:kind) {store.nav.replace(.download($0))}
                        case .install:
                            SideMenu(selected:ContentType.game) {type in store.nav.back();store.nav.replace(.download(type))}
                        case .project(let project,_):
                            if store.nav.source == .favorites {
                                FavoriteSidebar()
                            } else {
                                SideMenu(selected:ContentType.allCases.first(where:{$0.key == project.kind}) ?? .mod) {type in
                                    store.nav.back()
                                    store.nav.replace(.download(type))
                                }
                            }
                        case .settings(let pane):
                            SideMenu(selected:pane) {store.nav.replace(.settings($0))}
                        case .tools(let tool):
                            SideMenu(selected:tool) {next in
                                if next == .tasks {store.openTaskManager()}
                                else {store.nav.replace(.tools(next))}
                            }
                        case .instance(let id,let pane):
                            SideMenu(selected:pane) {store.nav.replace(.instance(id,$0))}
                        case .library:LibrarySidebarContent()
                        case .favorites:FavoriteSidebar()
                        case .servers:LobbySidebar()
                        }
                    }.frame(maxWidth:.infinity,alignment:.leading)
                }
                .task(id:selectedKey) {
                    // Lay out the new sidebar first. A nil anchor keeps the
                    // scroll position unchanged if the row is already visible.
                    await Task.yield()
                    if let key=selectedKey,!Task.isCancelled {reader.scrollTo(key)}
                }
            }
        }.padding(.horizontal,12).padding(.top,19).padding(.bottom,14)
    }

}

private struct SideMenu<Item:SideItem>:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Namespace private var space
    @State private var hover:Item?
    @State private var reset:SettingsPane?
    @State private var instanceReset:InstanceSettingsReset?
    let selected:Item
    let select:(Item)->Void
    var body:some View {
        VStack(alignment:.leading,spacing:2) {
            let visible = store.settings.sidebar(Item.self,showAll:store.showHiddenNavigation)
            ForEach(visible.indices,id:\.self) {index in
                let item = visible[index].item
                if let group = visible[index].heading {
                    Text(NativeText.localized(group)).font(.system(size:12,weight:.medium)).opacity(0.84)
                        .padding(.top,index == 0 ? 0:10)
                        .padding(.leading,12).padding(.bottom,3)
                }
                HStack(spacing:0) {
                    Button {select(item)} label:{
                        HStack(spacing:10) {
                            SidebarGlyph(label:item.rawValue,symbol:item.icon)
                            Text(NativeText.sidebar(item)).font(.system(size:14)).lineLimit(1).minimumScaleFactor(0.8)
                                .help(NativeText.localized(item.rawValue))
                            Spacer(minLength:0)
                        }.padding(.leading,11).padding(.trailing,5).frame(height:33).contentShape(Rectangle())
                    }.buttonStyle(Feedback()).accessibilityAddTraits(item == selected ? .isSelected:[])
                    if let page=item as? SettingsPane,page.resetNote != nil {
                        IconAction(symbol:"arrow.counterclockwise",help:"初始化本页设置",size:28) {reset=page}
                            .disabled(store.locked || store.scanning || !store.writable || store.preview)
                            .opacity(hover == item ? 1:0)
                            .allowsHitTesting(hover == item)
                            .padding(.trailing,3)
                    } else if let pane=item as? InstancePane,pane.offersRefresh || pane == .setup,
                              case .instance(let id,_) = store.nav.page {
                        IconAction(symbol:pane == .setup ? "arrow.counterclockwise":"arrow.clockwise",
                                   help:pane == .setup ? "初始化本页设置":"刷新",size:28) {
                            if pane == .setup {
                                do {instanceReset=try InstanceSettingsReset(id:id,store:store)}
                                catch {store.failure=Message(text:error.localizedDescription)}
                            } else {
                                select(item)
                                store.resourcesChanged()
                            }
                        }
                        .disabled(store.locked || store.scanning || (pane == .setup && (!store.writable || store.preview)))
                        .opacity(hover == item ? 1:0)
                        .allowsHitTesting(hover == item)
                        .padding(.trailing,3)
                    }
                }.background {
                    if item == selected {
                        RoundedRectangle(cornerRadius:9).fill(style.selection)
                            .matchedGeometryEffect(id:"context",in:space)
                    } else if item == hover {
                        RoundedRectangle(cornerRadius:9).fill(style.ink.opacity(0.07))
                    }
                }.contentShape(Rectangle()).onHover{inside in
                    if inside {hover=item} else if hover==item {hover=nil}
                }.id(Preferences.navigationKey(item))
            }
        }.animation(style.motion ? WorkbenchMotion.selection:nil,value:selected).animation(style.fade,value:hover)
        .alert(item:$reset) {page in
            Alert(title:Text("初始化「\(NativeText.localized(page.rawValue))」中的设置？"),
                  message:Text(NativeText.localized(page.resetNote ?? "")),
                  primaryButton:.destructive(Text("初始化")){
                    do {try store.resetPage(page)}
                    catch {store.failure=Message(text:error.localizedDescription)}
                  },secondaryButton:.cancel(Text("取消")))
        }
        .alert(item:$instanceReset) {reset in
            Alert(title:Text("初始化该版本的启动设置？"),
                  message:Text("清除这个实例的内存、Java、启动参数和启动前命令。保留账号、目录隔离与备份设置。"),
                  primaryButton:.destructive(Text("初始化")){
                    do {try reset.commit(store)}
                    catch {store.failure=Message(text:error.localizedDescription)}
                  },secondaryButton:.cancel(Text("取消")))
        }
    }
}
