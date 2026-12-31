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
    @State private var tonePreview:SelectionTone?
    @State private var video:VideoWallpaper?
    private struct MovieSelection:Equatable {
        let path:String?
        let motion:Bool
    }

    private var dark:Bool {store.settings.theme == .system ? system == .dark : store.settings.theme == .dark}
    private var style:WorkbenchStyle {
        WorkbenchStyle(dark:dark, glass:store.settings.material && store.settings.visualPreset != .performance && !reduceTransparency && contrast != .increased,
                       motion:store.settings.effects && store.settings.visualPreset != .performance && !reduceMotion && contrast != .increased,
                       strength:store.settings.transparency,
                       wantsLiquidGlass:store.settings.liquidGlass != false,
                       selectionTone:contrast == .increased ? nil:(tonePreview ?? store.settings.selectionTone),
                       railTint:contrast == .increased ? nil:WallpaperPalette.rail(settings:store.settings,dark:dark,picture:video?.poster ?? customPicture))
    }
    private func panes(_ palette:WorkbenchStyle,shared:WallpaperScene?)->some View {
        HStack(spacing:12) {
            NavigationRail()
                .transformEnvironment(\.workbench) { $0.navigationRail = true }
                .environment(\.wallpaperScene,shared)
                .frame(width:store.settings.expanded ? 168:64)
            GeometryReader { proxy in
                let scene=shared ?? WallpaperScene.selected(store.settings,image:customPicture,video:video,size:proxy.size,style:palette)
                ZStack {
                    WorkbenchBackdrop(style:palette,scene:scene)
                    MusicSpectrumLayer().allowsHitTesting(false)
                    if store.taskManagerActive && !store.nav.accountsVisible {
                        DownloadThreads().allowsHitTesting(false)
                    }
                    Workspace()
                        .modifier(WorkbenchMotion.Underlay(animatableData:store.nav.accountsVisible ? 1:0))
                        .disabled(store.nav.accountsVisible)
                        .allowsHitTesting(!store.nav.accountsVisible)
                        .accessibilityHidden(store.nav.accountsVisible)
                    if store.nav.accountsVisible {
                        AccountWorkspace()
                            .transition(palette.motion ? .asymmetric(insertion:.identity,removal:WorkbenchMotion.reveal(side:false)):.identity)
                    }
                }
                .frame(width:proxy.size.width,height:proxy.size.height)
                .clipShape(RoundedRectangle(cornerRadius:12))
                .overlay(RoundedRectangle(cornerRadius:12).strokeBorder(palette.border).allowsHitTesting(false))
                .overlay(alignment:.bottomTrailing) {MusicDockHost()}
                .environment(\.wallpaperScene,scene)
                .coordinateSpace(name:"WallpaperViewport")
            }
        }.coordinateSpace(name:"WallpaperWindow")
    }
    var body:some View {
        let palette = style
        GeometryReader { canvas in
            panes(palette,shared:WallpaperScene.spanning(store.settings,image:customPicture,video:video,
                                                        size:canvas.size,style:palette))
        }
        .padding(.vertical,10).padding(.trailing,10)
        .frame(minWidth:950,minHeight:560)
        .background(Color.clear)
        .animation(palette.motion ? WorkbenchMotion.side:nil,value:store.nav.accountsVisible)
        .overlay(alignment:.topTrailing) {chrome(palette)}
        .disabled(store.panel != nil || store.updatingApplication)
        .accessibilityHidden(store.panel != nil)
        .overlay {
            if let panel = store.panel {
                ZStack {
                    Color.black.opacity(0.25).ignoresSafeArea().onTapGesture {store.panel = nil}
                    WorkbenchPanel(panel:panel).shadow(color:.black.opacity(0.23),radius:24,y:8)
                }.transition(palette.motion ? .opacity.combined(with:.scale(scale:0.97)):.identity)
            }
        }
        .animation(palette.spring,value:store.panel?.id)
        .overlay(alignment:.bottom) {
            if let note = store.notification {
                Button {store.dismissNotice()} label:{
                    Text(NativeText.message(note.text)).font(.system(size:13,weight:.medium)).lineLimit(4)
                        .padding(.horizontal,16).padding(.vertical,12).frame(maxWidth:490)
                }.buttonStyle(Feedback()).frosted(radius:12).padding(.bottom,32)
                    .id(note.id).transition(palette.motion ? .opacity.combined(with:.offset(y:10)):.identity)
            }
        }
        .animation(palette.fade,value:store.notification?.id)
        .modifier(RunDiagnosticsNotice())
        .animation(palette.motion ? WorkbenchMotion.rail:nil,value:store.settings.expanded)
        .animation(palette.fade,value:dark)
        .transaction {transaction in
            if let speed=store.settings.motionRate,speed != 1,palette.motion {
                transaction.animation = transaction.animation?.speed(min(3,max(0.25,speed)))
            }
        }
        .allowsHitTesting(!store.guiding)
        .accessibilityHidden(store.guiding)
        .overlayPreferenceValue(GuideTargets.self) {frames in
            if let guide=store.settings.guide,guide.pending {
                FirstRun(anchors:frames,value:guide)
            }
        }
        .foregroundStyle(palette.ink)
        .alert(item:$store.failure) {
            Alert(title:Text("无法完成操作"),message:Text(NativeText.message($0.text)),dismissButton:.default(Text("知道了")))
        }
        .environment(\.workbench,palette)
        .environment(\.locale,NativeText.locale(store.settings.language))
        .id(NativeText.language(store.settings.language))
        .environment(\.tonePreview,$tonePreview)
        .environment(\.colorScheme,dark ? .dark:.light)
        .ignoresSafeArea()
        .onAppear {store.start()}
        .task(id:MovieSelection(path:store.settings.videoWallpaper,motion:palette.motion)) {
            video = nil
            guard let path = store.settings.videoWallpaper, path.hasPrefix("/") else {return}
            do {
                let movie = try await VideoWallpaper(url:URL(fileURLWithPath:path),motion:palette.motion)
                try Task.checkCancellation()
                video = movie
                while movie.usable {
                    try await Task.sleep(for:.seconds(2))
                }
            } catch where Task.isCancelled {return}
            catch {}
            guard !Task.isCancelled else {return}
            video = nil
            store.show("视频壁纸已移走或无法播放，已恢复静态背景。")
        }
        .task(id:store.settings.wallpaper) {
            let path = store.settings.wallpaper
            guard !path.isEmpty else {customPicture = nil;return}
            let bytes = await Task.detached(priority:.utility) {try? Data(contentsOf:URL(fileURLWithPath:path),options:.mappedIfSafe)}.value
            if !Task.isCancelled {customPicture = bytes.flatMap(NSImage.init(data:))}
        }
    }
    private func chrome(_ style:WorkbenchStyle)->some View {
        WindowControls(dark:dark,motion:style.motion) {store.settings.theme = dark ? .light:.dark}
            .frame(width:128,height:48)
            .background {
                if style.liquidGlass {
                    WorkbenchGlass(radius:24,tint:style.glassShade).allowsHitTesting(false)
                } else {
                    ZStack {
                        if style.glass {Rectangle().fill(.ultraThinMaterial)}
                        style.rail.opacity(style.glass ? 0.72:1)
                    }.clipShape(RoundedRectangle(cornerRadius:12))
                        .overlay(RoundedRectangle(cornerRadius:12).strokeBorder(style.border))
                        .allowsHitTesting(false)
                }
            }
    }

}

private struct NavigationRail:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) var style
    @Namespace private var selection
    private var wide:Bool {store.settings.expanded}
    var body:some View {
        GeometryReader {bounds in
            // GlassLauncherView reserves the identity card and the rail toggle
            // first, then fits the six navigation rows to the available space.
            let fixed:CGFloat = (wide ? 116:64) + 12 + 79 + 8 + 42 + 8
            let rowGap = min(10,max(0,(bounds.size.height-fixed-6*42)/5))
            // Keep the two background effects local. A container around the
            // whole rail can composite the symbols and account under the blur.
            rail(spacing:rowGap).frame(width:bounds.size.width,height:bounds.size.height)
        }
    }
    private func rail(spacing:CGFloat)->some View {
        VStack(spacing:12) {
            VStack(spacing:0) {
                HStack(spacing:10) {
                    Image(nsImage:Artwork.logo).resizable().renderingMode(.template).scaledToFit().frame(width:32,height:32)
                    if wide {Text("PCL-LF").font(.system(size:15.5,weight:.semibold)).lineLimit(1)}
                }.frame(maxWidth:.infinity,alignment:wide ? .leading:.center).padding(.leading,wide ? 8:0).frame(height:62).padding(.top,5).padding(.bottom,12)
                VStack(spacing:spacing) {
                    ForEach(SectionID.allCases.filter {store.guiding || store.showHiddenNavigation || store.settings.isVisible($0)}) { tab in
                        RailButton(symbol:tab.symbol,title:NativeText.localized(tab.rawValue),wide:wide,
                                   active:!store.nav.accountsVisible && store.nav.active == tab,selection:selection) {
                            store.showSection(tab)
                        }
                        .guideAnchor(.rail(tab))
                    }
                }.animation(style.motion ? WorkbenchMotion.selection:nil,value:store.nav.active)
                Spacer(minLength:8)
                RailButton(symbol:"chevron.left",title:NativeText.localized(wide ? "收起侧栏":"展开侧栏"),wide:wide,
                           active:false,selection:selection,rotate:wide) {store.settings.expanded.toggle()}
                    .padding(.bottom,8)
            }.padding(.horizontal,8).frosted(rail:true)
            Button {store.toggleAccounts()} label:{
                RailIdentity(expanded:wide)
            }.buttonStyle(Feedback()).help("游戏账号").accessibilityLabel("游戏账号")
                .accessibilityAddTraits(store.nav.accountsVisible ? .isSelected:[])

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
                LauncherGlyph(symbol:symbol,size:symbol == "chevron.left" ? 17:22).frame(width:48)
                    .rotationEffect(.degrees(rotate ? 180:0))
                if wide {
                    Text(title).font(.system(size:14,weight:.medium)).lineLimit(1).minimumScaleFactor(0.8)
                    Spacer(minLength:0)
                }
            }.frame(maxWidth:.infinity,minHeight:42)
            .background {
                if active {
                    RoundedRectangle(cornerRadius:style.liquidGlass ? 16:9,style:.continuous)
                        .fill(style.selection).matchedGeometryEffect(id:"tab",in:selection)
                } else if hovered {
                    RoundedRectangle(cornerRadius:style.liquidGlass ? 16:9,style:.continuous).fill(style.ink.opacity(0.07))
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
    // Leave the current page mounted under the task manager to keep scroll
    // positions, in-progress component choices and pending import leases.
    private var source:Page {
        if page == .tools(.tasks),let previous = store.nav.source {return previous}
        return page
    }
    private var pageIdentity:Page {
        if case .install = source {return .download(.game)}
        return source
    }
    private var transition:AnyTransition {
        style.motion ? WorkbenchMotion.swap(direction:page.travel(from:previous)):.identity
    }
    var body:some View {
        GeometryReader {box in
            let progress = min(1,max(0,(box.size.width+86-900)/60))
            let inset:CGFloat = 16+8*progress
            let side:CGFloat = (page == .home ? 284+20*progress:230+24*progress)-inset
            HStack(spacing:0) {
                if page == .home {
                    HomePanel().frame(width:side).frosted(navigation:true).padding(inset)
                        .transition(style.motion ? .opacity.combined(with:.scale(scale:0.96,anchor:.leading)):.identity)
                    HomeWorkspace(agent:store.assistant).frame(maxWidth:.infinity,maxHeight:.infinity)
                        .transition(style.motion ? WorkbenchMotion.swap(direction:-1):.identity)
                } else {
                    ZStack {
                        Group {
                            if page == .tools(.tasks) {TaskMeter()}
                            else {Sidebar(page:page)}
                        }.id(page.sidebarID)
                            .frame(width:side).frosted(navigation:true)
                            .transition(transition)
                    }.frame(width:side).padding(.leading,inset).padding(.vertical,inset)
                    VStack(alignment:.leading,spacing:0) {
                        HStack(spacing:9) {
                            if store.nav.showBackButton {
                                IconAction(symbol:"chevron.left",help:"返回",size:28) {store.nav.back()}
                            }
                            Text(page.localizedTitle).font(.system(size:24,weight:.bold)).lineLimit(1).minimumScaleFactor(0.8)
                                .background {CaptionFrost().padding(-8).blur(radius:8).opacity(0.7)}
                                .id(page.title).transition(.opacity)
                        }.padding(.leading,24).padding(.trailing,52)
                            .frame(height:36).padding(.top,40).padding(.bottom,12)
                        ZStack {
                            PageBody(page:source).id(pageIdentity)
                                .opacity(source == page ? 1:0).disabled(source != page)
                                .transition(transition)
                            if source != page {
                                StackPage {TaskList()}.transition(transition)
                            }
                        }.frame(maxWidth:.infinity,maxHeight:.infinity).clipped()
                    }
                    .transition(transition)
                }
            }
            .frame(width:box.size.width,height:box.size.height,alignment:.leading)
            .animation(style.motion ? WorkbenchMotion.page:nil,value:page)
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
            case .download(.game),.install:VersionWorkspace(page:page)
            case .download(let type):DownloadContent(kind:type)
            case .project(let project,let filter):StackPage {ResourceForm(project:project,packFilter:filter)}
            case .favorites:FavoritesContent()
            case .servers:LobbyPage(live:store.lobby)
            case .settings(let pane):SettingsPage(pane:pane).id(store.settingsRevision)
            case .tools(let tool):ToolsPage(tool:tool)
            }
        }.allowsHitTesting(store.nav.page == page).accessibilityHidden(store.nav.page != page)
    }
}
