// SPDX-License-Identifier: MPL-2.0
// FormMain.xaml. The 8-DIP transparent border is replaced by the NSWindow shadow.
import AppKit
import CoreImage
import SwiftUI

struct WindowDragRegion:NSViewRepresentable {
    final class DragView:NSView {
        override var mouseDownCanMoveWindow:Bool {true}
        override func mouseDown(with event:NSEvent) {window?.performDrag(with:event)}
    }
    func makeNSView(context: Context) -> DragView {DragView()}
    func updateNSView(_ view:DragView,context:Context) {}
}

private struct TitleBar:View {
    @EnvironmentObject var desk:Desk
    var p:Palette {Palette(light:desk.isLight)}
    func titleIcon(_ name:String,_ action:@escaping ()->Void)->some View {
        let el = classic.top(name)
        return LFIconButton(data:el.logo,label:el.caption,width:el.units("Width",28),glyph:18*el.units("LogoScale",1),title:true,action:action)
    }
    @ViewBuilder var titleLogo:some View {
        let el = classic.top("LabTitleLogo")
        switch desk.prefs.uiLogoType {
        case 0: EmptyView()
        case 3:
            if let ns = NSImage(contentsOfFile:desk.prefs.uiCustomLogo) {
                Image(nsImage:ns).resizable().scaledToFit().frame(maxWidth:165,maxHeight:34).padding(.leading,7)
            }
        default:
            Text(desk.prefs.uiLogoType == 1 ? classic.logo:desk.prefs.uiLogoText)
                .font(.system(size:el.units("FontSize",17))).foregroundStyle(.white)
                .lineLimit(1).frame(maxWidth:160,alignment:.leading).padding(.leading,el.inset(0))
        }
    }
    private var detail:String {
        if [.instance,.content,.worlds].contains(desk.screen) {
            return "实例设置 - " + (desk.current?.name ?? "")
        }
        return desk.screen.rawValue
    }
    var body:some View {
        ZStack {
            p.titleBar
            WindowDragRegion()
            HStack(spacing:0) {
                if desk.screen.detail {
                    titleIcon("BtnTitleInner"){desk.back()}.padding(.leading,12)
                    Text(detail).font(.system(size:classic.top("LabTitleInner").units("FontSize",15)))
                        .foregroundStyle(p.tone("TitleForeground")).padding(.leading,7).lineLimit(1)
                        .allowsHitTesting(false)
                } else {titleLogo.allowsHitTesting(false)}
                Spacer()
                HStack(spacing:4) {
                    titleIcon("BtnTitleTheme"){desk.prefs.light.toggle()}
                    titleIcon("BtnTitleMin"){NSApp.keyWindow?.miniaturize(nil)}
                    titleIcon("BtnTitleClose"){NSApp.terminate(nil)}
                }.padding(.trailing,classic.top("BtnTitleClose").inset(2))
            }
            if !desk.screen.detail {
                HStack(spacing:10) {
                    ForEach(classic.tabs,id:\.controlName) { el in
                        let target = Screen.byTag[el["Tag"] ?? ""] ?? .home
                        if !desk.prefs.hiddenTabs.contains(target.rawValue) {LFTab(element:el,selected:desk.screen == target){desk.change(target)}}
                    }
                }
            }
        }.frame(height:classic.top("PanTitle").units("Height",48))
    }
}

// A single reduced-resolution texture is shared by every workbench surface.
// No per-frame filtering, auxiliary wallpaper files or desktop capture.
private enum FrostTexture {
    static let renderer=CIContext(options:[.cacheIntermediates:false])
    static let images:NSCache<NSString,NSImage> = {
        let cache=NSCache<NSString,NSImage>();cache.countLimit=3;return cache
    }()
    static func make(_ image:NSImage,cacheKey:String) -> NSImage {
        let key=cacheKey as NSString
        if let cached=images.object(forKey:key) {return cached}
        guard let original=image.cgImage(forProposedRect:nil,context:nil,hints:nil) else {return image}
        let scale=min(1,640/CGFloat(max(original.width,original.height)))
        let source=CIImage(cgImage:original).transformed(by:CGAffineTransform(scaleX:scale,y:scale))
        let material=source.clampedToExtent().applyingGaussianBlur(sigma:9.5).cropped(to:source.extent)
        guard let pixels=renderer.createCGImage(material,from:source.extent) else {return image}
        let result=NSImage(cgImage:pixels,size:image.size)
        images.setObject(result,forKey:key)
        return result
    }
}

struct ClassicBackdrop:View {
    @EnvironmentObject var desk:Desk
    let size:CGSize
    var frosted=false
    var overGlass=false
    var p:Palette {Palette(light:desk.isLight)}
    private static let day = classic.image("Branding/DefaultBackground.png")
    private static let night = classic.image("Branding/DefaultBackgroundNight.png")
    var body:some View {
        let custom = desk.prefs.wallpaper.isEmpty ? nil:NSImage(contentsOfFile:desk.prefs.wallpaper)
        let image = custom ?? (desk.isLight ? Self.day:Self.night)
        let workbenchDefault=desk.prefs.modern && custom==nil && desk.prefs.backgroundFit==0
        let level=(desk.prefs.modern ? desk.prefs.workbenchBackgroundOpacity:desk.prefs.uiBackgroundOpacity)/1000
        let dim=desk.isLight || custom == nil ? 1.0:0.32
        // Only the wallpaper is attenuated. Keep some desktop visible through
        // the panel even when the rest of the wallpaper is completely opaque.
        let opacity=min(1,max(0,level*dim)) * (frosted && overGlass ? 0.74:1)
        let radius = desk.prefs.uiBackgroundBlur
        ZStack {
            LinearGradient(colors:[p.tone("Back0"),p.tone("Back1"),p.tone("Back2")],startPoint:.topTrailing,endPoint:.bottomLeading)
                .opacity(overGlass ? 0.22:1)
            if let image = image,desk.prefs.uiBackgroundMode == 0 {
                let cacheKey="\(desk.prefs.wallpaper)-\(desk.isLight)-\(desk.prefs.lastWallpaperChange)"
                LFBackdropImage(image:frosted ? FrostTexture.make(image,cacheKey:cacheKey):image,fit:workbenchDefault ? 5:desk.prefs.backgroundFit,size:CGSize(width:size.width+radius,height:size.height+radius))
                    .id(desk.prefs.lastWallpaperChange)
                    .opacity(opacity).blur(radius:radius*0.5)
            }
        }.frame(width:size.width,height:size.height).clipped().allowsHitTesting(false)
    }
}

struct ClassicWindow:View {
    @EnvironmentObject var desk:Desk
    @Environment(\.accessibilityReduceMotion) private var reduced
    @Environment(\.colorSchemeContrast) private var contrast
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    private var native:Bool {
        GlassPolicy.enabled(requested:desk.prefs.nativeGlass,reduceTransparency:reduceTransparency,increaseContrast:contrast == .increased)
    }
    @State private var startup = true
    private var showIntro:Bool {
        if desk.preview {return desk.previewStartup}
        return startup && !(desk.prefs.modern && desk.prefs.reduceClosing) && !reduced && contrast != .increased && desk.prefs.uiAnimation && desk.closingAt == nil
    }
    var p:Palette {Palette(light:desk.isLight)}
    private var sideWidth:CGFloat {
        switch desk.screen {
        case .home: return classic.pages["PageLaunchLeft"]?.first?.units("Width",300) ?? 300
        case .library: return 250
        case .download: return 150
        case .settings,.more: return 152
        case .account: return 152
        case .content,.worlds,.instance: return 184
        case .favorites: return 150
        case .link,.about,.console: return 0
        }
    }
    @ViewBuilder var left:some View {
        if desk.screen == .home {LaunchColumn()}
        if desk.screen != .home {PageSide()}
    }
    @ViewBuilder var right:some View {
        PageContent()
    }
    var body:some View {
        Group {
            if desk.prefs.modern {Workbench()}
            else {
                VStack(spacing:0) {
                    TitleBar().zIndex(1)
                    classicContent
                }
            }
        }.frame(minWidth:964,minHeight:544)
        .modifier(WindowOverlays(startup:$startup,showIntro:showIntro))
        .environment(\.nativeGlass,native)
    }
    private var classicContent:some View {
        GeometryReader { g in
            let margins = classic.top("PanLeft")
            let x = margins.inset(0),y = margins.inset(1)
            let corner=classic.top("SidebarCard").units("CornerRadius",6)
            let height=max(0,g.size.height-y-margins.inset(3))
            let panel=sideWidth>0 ? CGRect(x:x,y:y,width:sideWidth,height:height):nil
            ZStack(alignment:.topLeading) {
                WindowSurface(size:g.size,radius:0,panel:panel,panelRadius:corner,style:.circular)
                HStack(spacing:0) {
                    if sideWidth > 0 {
                        let box = RoundedRectangle(cornerRadius:corner)
                        left.frame(width:sideWidth,height:height)
                            .background(alignment:.topLeading) {
                                ZStack(alignment:.topLeading){
                                    if !native {
                                        ClassicBackdrop(size:g.size).blur(radius:18,opaque:true).offset(x:-x,y:-y)
                                    }
                                    p.tone("Card",alpha:desk.prefs.uiPanelOpacity/1000 * (native ? 0.44:classic.property("sidebarTint",0.72)))
                                }
                            }.clipShape(box).padding(.leading,x).padding(.vertical,y)
                    }
                    right.frame(maxWidth:.infinity,maxHeight:.infinity)
                }
            }.frame(width:g.size.width,height:g.size.height).clipped()
        }
    }
}

private struct WindowOverlays:ViewModifier {
    @EnvironmentObject var desk:Desk
    @Environment(\.accessibilityReduceMotion) var reduced
    @Binding var startup:Bool
    let showIntro:Bool
    var p:Palette {Palette(light:desk.isLight)}
    func body(content:Content) -> some View {
        content.font(.system(size:13)).foregroundStyle(p.title).tint(p.tint)
        .overlay(alignment:.bottomLeading){
            if let msg = desk.notice {
                Button {desk.notice = nil} label:{
                    Text(msg.text).multilineTextAlignment(.leading).lineLimit(5).font(.system(size:14)).padding(13)
                        .foregroundStyle(Color.white).background(msg.problem ? Color(0xCE4848):p.tint,in:RoundedRectangle(cornerRadius:6))
                }.buttonStyle(.plain).padding(13).frame(maxWidth:620,alignment:.leading)
            }
        }
        .overlay(alignment:.bottomTrailing){LFTaskHint()}
        .overlay {if showIntro {ClassicStartupSplash(visible:$startup)}}
        .modifier(ClassicClosing(started:desk.closingAt))
        .opacity(max(0.4,min(1,desk.prefs.windowOpacity/1000)))
        .modifier(ClassicDialogs())
        .clipShape(RoundedRectangle(cornerRadius:desk.prefs.modern ? 0:6)).ignoresSafeArea()
        .sheet(isPresented:$desk.addingOffline){OfflineInput().environmentObject(desk)}
        .environment(\.colorScheme,desk.isLight ? .light:.dark)
        .preferredColorScheme(desk.isLight ? .light:.dark)
        .onAppear{if !showIntro {startup = false};desk.start()}
        .onReceive(NotificationCenter.default.publisher(for:NSApplication.didBecomeActiveNotification)){ _ in
            if desk.foldersReady {desk.syncPortrait()}
        }
        .onChange(of:reduced){value in if value {startup = false}}
    }
}
