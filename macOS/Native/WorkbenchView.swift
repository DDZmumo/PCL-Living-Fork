// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct WorkbenchView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.colorScheme) private var system
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @Environment(\.colorSchemeContrast) private var contrast
    @State private var customPicture:NSImage?

    private var dark:Bool {store.settings.theme == .system ? system == .dark : store.settings.theme == .dark}
    private var style:WorkbenchStyle {
        WorkbenchStyle(dark:dark, glass:store.settings.material && !reduceTransparency && contrast != .increased,
                       motion:store.settings.effects && !reduceMotion && contrast != .increased,
                       strength:store.settings.transparency)
    }
    var body:some View {
        let palette = style
        HStack(spacing:12) {
            NavigationRail()
                .frame(width:store.settings.expanded ? 166:80)
            ZStack {
                wallpaper
                Workspace()
                VStack {
                    HStack(spacing:6) {
                        Spacer()
                        if let work = store.work {
                            Button {store.nav.visit(.tools(.tasks))} label:{
                                HStack(spacing:8) {
                                    ProgressView(value:work.fraction).progressViewStyle(.circular).controlSize(.small)
                                    Text(work.title).lineLimit(1).font(.system(size:12))
                                }.padding(.horizontal,12).frame(maxWidth:184,minHeight:34)
                            }.buttonStyle(Feedback()).frosted(radius:10)
                                .transition(palette.motion ? .opacity.combined(with:.move(edge:.trailing)):.identity)
                        }
                        IconAction(symbol:dark ? "sun.max" : "moon",help:dark ? "切换到浅色":"切换到深色") {
                            store.settings.theme = dark ? .light:.dark
                        }.frosted(radius:10)
                    }.padding(.trailing,18).padding(.top,14)
                    Spacer()
                }.animation(palette.fade,value:store.work?.id)
            }
            .clipShape(RoundedRectangle(cornerRadius:16,style:.continuous))
            .overlay(RoundedRectangle(cornerRadius:16,style:.continuous).strokeBorder(palette.border).allowsHitTesting(false))
        }
        .padding(.vertical,10).padding(.trailing,10)
        .frame(minWidth:950,minHeight:560)
        .background(Color.clear)
        .overlay(alignment:.bottom) {
            if let note = store.notification {
                Button {store.dismissNotice()} label:{
                    Text(note.text).font(.system(size:13,weight:.medium)).lineLimit(4)
                        .padding(.horizontal,16).padding(.vertical,12).frame(maxWidth:490)
                }.buttonStyle(Feedback()).frosted(radius:12).padding(.bottom,32)
                    .id(note.id).transition(palette.motion ? .opacity.combined(with:.offset(y:10)):.identity)
            }
        }
        .animation(palette.fade,value:store.notification?.id)
        .animation(palette.motion ? .spring(response:0.4,dampingFraction:0.86):nil,value:store.settings.expanded)
        .animation(palette.fade,value:dark)
        .foregroundStyle(palette.ink)
        .sheet(item:$store.panel) {panel in
            WorkbenchPanel(panel:panel).environmentObject(store)
                .environment(\.workbench,palette).environment(\.colorScheme,dark ? .dark:.light)
        }
        .alert(item:Binding(get:{store.panel == nil ? store.failure:nil},set:{store.failure = $0})) {
            Alert(title:Text("无法完成操作"),message:Text($0.text),dismissButton:.default(Text("知道了")))
        }
        .environment(\.workbench,palette)
        .environment(\.colorScheme,dark ? .dark:.light)
        .ignoresSafeArea()
        .onAppear {store.start()}
        .task(id:store.settings.wallpaper) {
            let path = store.settings.wallpaper
            guard !path.isEmpty else {customPicture = nil;return}
            let bytes = await Task.detached(priority:.utility) {try? Data(contentsOf:URL(fileURLWithPath:path),options:.mappedIfSafe)}.value
            if !Task.isCancelled {customPicture = bytes.flatMap(NSImage.init(data:))}
        }
    }
    private var wallpaper:some View {
        GeometryReader { proxy in
            let name = dark ? "DefaultBackgroundNight":"DefaultBackground"
            ZStack {
                if style.glass {Vibrancy(material:.underWindowBackground,dark:dark)}
                else {style.paper}
                Image(nsImage:customPicture ?? Artwork.image(name)).resizable().scaledToFill()
                    .frame(width:proxy.size.width,height:proxy.size.height,alignment:.trailing)
                    .clipped().id(customPicture != nil ? store.settings.wallpaper:name)
                    .transition(.opacity)
                    .opacity(store.nav.page == .home ? 1:0.70)
                if store.nav.page != .home {
                    LinearGradient(colors:[style.paper.opacity(0.90),style.paper.opacity(0.42)],startPoint:.leading,endPoint:.trailing)
                        .transition(.opacity)
                }
            }
            .frame(width:proxy.size.width,height:proxy.size.height)
            .animation(style.fade,value:store.nav.page == .home)
        }.allowsHitTesting(false)
    }
}

private struct NavigationRail:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) var style
    @Namespace private var selection
    private var wide:Bool {store.settings.expanded}
    var body:some View {
        VStack(spacing:12) {
            VStack(spacing:0) {
                HStack(spacing:10) {
                    Image(nsImage:Artwork.logo).resizable().renderingMode(.template).scaledToFit().frame(width:31,height:31)
                    if wide {Text("PCL Living Fork").font(.system(size:13,weight:.semibold)).lineLimit(1)}
                }.frame(height:62).padding(.top,22)
                VStack(spacing:9) {
                    ForEach(SectionID.allCases) { tab in
                        RailButton(symbol:tab.symbol,title:tab.rawValue,wide:wide,
                                   active:store.nav.active == tab,selection:selection) {
                            store.nav.visit(tab.landing)
                        }
                    }
                }.animation(style.spring,value:store.nav.active)
                Spacer(minLength:8)
                RailButton(symbol:"chevron.right",title:wide ? "收起侧栏":"展开侧栏",wide:wide,
                           active:false,selection:selection,rotate:wide) {store.settings.expanded.toggle()}
                    .padding(.bottom,8)
            }.padding(.horizontal,10).frosted(rail:true)
            Button {store.panel = .accounts} label:{
                HStack(spacing:10) {
                    Head(size:32)
                    if wide {
                        VStack(alignment:.leading,spacing:3) {
                            Text(store.player.name).fontWeight(.medium).lineLimit(1)
                            Text(store.player.isDemo ? "试玩账号":"Microsoft").font(.caption).opacity(0.7)
                        }
                        Spacer(minLength:0)
                    }
                }.padding(.horizontal,12).frame(maxWidth:.infinity).frame(height:64).frosted(rail:true)
            }.buttonStyle(Feedback()).help("账号管理").accessibilityLabel("账号管理")
        }
    }
}
private struct RailButton:View {
    @Environment(\.workbench) var style
    @State private var hovered = false
    let symbol:String
    let title:String
    let wide:Bool
    let active:Bool
    let selection:Namespace.ID
    var rotate = false
    let action:()->Void
    var body:some View {
        Button(action:action) {
            HStack(spacing:0) {
                Image(systemName:symbol).font(.system(size:18,weight:.medium)).frame(width:60)
                    .rotationEffect(.degrees(rotate ? 180:0))
                if wide { Text(title).font(.system(size:14,weight:.medium)).lineLimit(1);Spacer(minLength:0) }
            }.frame(maxWidth:.infinity,minHeight:42)
            .background {
                if active {
                    RoundedRectangle(cornerRadius:9,style:.continuous)
                        .fill(style.selection).matchedGeometryEffect(id:"tab",in:selection)
                } else if hovered {
                    RoundedRectangle(cornerRadius:9,style:.continuous).fill(style.ink.opacity(0.07))
                }
            }
        }.buttonStyle(Feedback()).help(title).accessibilityLabel(title)
            .accessibilityAddTraits(active ? .isSelected:[])
            .onHover{hovered = $0}.animation(style.fade,value:hovered)
    }
}

private struct Workspace:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) var style
    @State private var previous = Page.home
    private var page:Page {store.nav.page}
    private func travel(_ current:Page) -> CGFloat {
        if current.section == previous.section {
            if case .instance = previous {return -1}
            return current == .home ? -1:1
        }
        return SectionID.allCases.firstIndex(of:current.section)! < SectionID.allCases.firstIndex(of:previous.section)! ? -1:1
    }
    private var transition:AnyTransition {
        guard style.motion else {return .identity}
        let sign = travel(page)
        return .asymmetric(insertion:.opacity.combined(with:.offset(y:22*sign)).combined(with:.scale(scale:0.96)),
                           removal:.opacity.combined(with:.offset(y:-16*sign)).combined(with:.scale(scale:0.94)).animation(style.fade))
    }
    var body:some View {
        GeometryReader {box in
            let inset:CGFloat = box.size.width > 890 ? 24:18
            let side:CGFloat = page == .home ? 280:216
            HStack(spacing:0) {
                if page == .home {
                    HomePanel().frame(width:side).frosted().padding(inset)
                        .transition(style.motion ? .opacity.combined(with:.scale(scale:0.96,anchor:.leading)):.identity)
                } else {
                    Sidebar(page:page).frame(width:side).frosted().padding(.leading,inset).padding(.vertical,inset)
                    VStack(alignment:.leading,spacing:0) {
                        HStack(spacing:9) {
                            if store.nav.canGoBack {
                                IconAction(symbol:"chevron.left",help:"返回",size:28) {store.nav.back()}
                            }
                            Text(page.title).font(.system(size:23,weight:.semibold)).lineLimit(1)
                                .id(page.title).transition(.opacity)
                        }.padding(.leading,26).padding(.trailing,store.work == nil ? 75:255)
                            .frame(height:76)
                        ZStack {
                            PageBody(page:page).id(page).transition(transition)
                        }.frame(maxWidth:.infinity,maxHeight:.infinity).clipped()
                    }
                    .transition(transition)
                }
            }
            .frame(width:box.size.width,height:box.size.height,alignment:.leading)
            .animation(style.motion ? .spring(response:0.40,dampingFraction:0.91):nil,value:page)
            .onChange(of:page){previous = $0}
        }
    }
}

private struct PageBody:View {
    @EnvironmentObject var store:WorkbenchStore
    let page:Page
    var body:some View {
        Group {
            switch page {
            case .home:EmptyView()
            case .library: LibraryContent()
            case .instance(let id,let pane):InstanceContent(id:id,pane:pane)
            case .download(let type):DownloadContent(kind:type)
            case .favorites:FavoritesContent()
            case .servers:ServerPage()
            case .settings(let pane):SettingsPage(pane:pane)
            case .tools(let tool):ToolsPage(tool:tool)
            }
        }.allowsHitTesting(store.nav.page == page).accessibilityHidden(store.nav.page != page)
    }
}
