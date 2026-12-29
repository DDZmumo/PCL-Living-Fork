// SPDX-License-Identifier: MPL-2.0
// Native layout of modern/Main/Glass/GlassLauncherView.xaml. The same Desk,
// navigation actions and core services are used by both PCLLF shells.
import SwiftUI
import AppKit

// One blurred wallpaper plane for all visible glass panels, using their
// actual bounds as a mask. This keeps the frost aligned while scrolling.
private struct GlassRegions:PreferenceKey {
    static let defaultValue:[Anchor<CGRect>]=[]
    static func reduce(value:inout [Anchor<CGRect>],nextValue:()->[Anchor<CGRect>]) {value.append(contentsOf:nextValue())}
}
extension View {
    func glassRegion() -> some View {anchorPreference(key:GlassRegions.self,value:.bounds){[$0]}}
}
private struct WorkbenchKey:EnvironmentKey {static let defaultValue=false}
extension EnvironmentValues {
    var workbench:Bool {
        get {self[WorkbenchKey.self]}
        set {self[WorkbenchKey.self]=newValue}
    }
}
enum GlassLayout {
    static func element(_ name:String) -> XamlElement {classic.node("GlassLauncherView",name)}
    static func value(_ key:String) -> CGFloat {classic.property("Glass"+key)}
    static let space="PCLLF.Workspace"
    static var navigation:[(Screen,String,String)] {
        let source=classic.pages["GlassLauncherView"] ?? []
        let icons=["NavLaunch":"Play","NavDownload":"Download","NavFavorites":"Heart","NavLink":"Link","NavSettings":"Settings","NavOther":"More"]
        return source.compactMap {button in
            guard let icon=icons[button.controlName],let page=Screen.byTag[button["Tag"] ?? ""] else {return nil}
            return (page,element(button.controlName+"Text").caption,"Glass"+icon)
        }
    }
    static func factor(_ width:CGFloat) -> CGFloat {
        let low=value("CompactWorkspaceWidth")
        return max(0,min(1,(width-low)/max(1,value("StandardWorkspaceWidth")-low)))
    }
    static func width(home:Bool,progress:CGFloat) -> CGFloat {
        let group=home ? "Home":"Page"
        return value(group+"Base")+value(group+"Extra")*progress
    }
}
// Bitmap faces and skin thumbnails use nearest-neighbour sampling even in
// masked glass cards. SwiftUI can otherwise smooth the 8 × 8 face on Retina.
struct WorkbenchPixels:View {
    let image:CGImage
    var body:some View {
        Canvas {context,size in
            context.withCGContext {cg in
                cg.interpolationQuality = .none
                cg.translateBy(x:0,y:size.height)
                cg.scaleBy(x:1,y:-1)
                cg.draw(image,in:CGRect(origin:.zero,size:size))
            }
        }.aspectRatio(CGFloat(image.width)/CGFloat(image.height),contentMode:.fit)
    }
}

struct GlassColors {
    let light:Bool
    var ink:Color {Color(light ? 0x1A2738:0xF4F7FF)}
    var chrome:Color {Color(light ? 0xD1E4F8:0x152550)}
    var card:Color {Color(light ? 0xF0F5FB:0x18243A)}
    var stroke:Color {Color(light ? 0x26384A:0xF0F6FF,alpha:light ? 0.13:0.145)}
    var hover:Color {ink.opacity(light ? 0.07:0.09)}
    var selection:Color {ink.opacity(light ? 0.095:0.15)}
    var accent:Color {Color(light ? 0x22272D:0xE9E9EA)}
    var onAccent:Color {Color(light ? 0xF7F8F9:0x171819)}
}
struct GlassShape:ViewModifier {
    @EnvironmentObject var desk:Desk
    let fill:Color
    var radius:CGFloat=12
    func body(content:Content) -> some View {
        let shape=RoundedRectangle(cornerRadius:radius,style:.continuous)
        return content.background(fill,in:shape).clipShape(shape)
            .overlay(shape.strokeBorder(GlassColors(light:desk.isLight).stroke,lineWidth:1).allowsHitTesting(false))
    }
}
struct GlassTool<Label:View>:View {
    @EnvironmentObject var desk:Desk
    @State private var hovered=false
    let name:String
    let selected:Bool
    let size:CGFloat?
    let height:CGFloat
    let close:Bool
    let action:()->Void
    let label:Label
    init(_ name:String,selected:Bool=false,size:CGFloat?=36,height:CGFloat?=nil,close:Bool=false,action:@escaping ()->Void,@ViewBuilder label:()->Label) {
        self.name=name;self.selected=selected;self.size=size;self.height=height ?? size ?? 36
        self.close=close;self.action=action;self.label=label()
    }
    var body:some View {
        let palette=GlassColors(light:desk.isLight)
        Button(action:action) {
            label.frame(width:size,height:height)
                .frame(maxWidth:size==nil ? .infinity : nil)
                .foregroundStyle(hovered && close ? Color.white:palette.ink)
                .background(selected ? palette.selection : (hovered ? (close ? Color(0xC94D50):palette.hover):Color.clear),
                            in:RoundedRectangle(cornerRadius:8,style:.continuous))
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).onHover{hovered=$0}.keyboardHelp(name)
    }
}

struct Workbench:View {
    @EnvironmentObject private var desk:Desk
    @Environment(\.accessibilityReduceMotion) private var reduced
    @Environment(\.nativeGlass) private var native
    @State private var expanded=false
    @State private var tint:RailTint.Sample?
    private var chrome:Color {tint?.chrome(light:desk.isLight) ?? palette.chrome}
    private var palette:GlassColors {GlassColors(light:desk.isLight)}
    private var rail:CGFloat {GlassLayout.value(expanded ? "RailExpandedWidth":"RailCollapsedWidth")}
    var body:some View {
        GeometryReader {box in
            let margin=GlassLayout.element("WorkspaceGrid")
            let progress=GlassLayout.factor(box.size.width-(rail-GlassLayout.value("RailCollapsedWidth")))
            HStack(spacing:GlassLayout.value("RailGap")) {
                WorkbenchRail(expanded:$expanded,chrome:chrome).frame(width:rail)
                GeometryReader {body in
                    workspace(body.size,progress)
                }
            }.padding(.vertical,margin.inset(1)).padding(.trailing,margin.inset(2))
                .overlay(alignment:.topTrailing){windowControls}
        }
        .foregroundStyle(palette.ink)
        .animation(reduced || !desk.prefs.uiAnimation ? nil:.easeInOut(duration:0.23),value:expanded)
        .environment(\.workbench,true)
        .task(id:"\(desk.prefs.uiBackgroundMode)|\(desk.prefs.wallpaper)|\(desk.prefs.lastWallpaperChange)") {
            let path=desk.prefs.wallpaper
            guard !path.isEmpty,desk.prefs.uiBackgroundMode==0 else {tint=nil;return}
            let color=await Task.detached(priority:.utility){RailTint.read(URL(fileURLWithPath:path))}.value
            if !Task.isCancelled {tint=color}
        }
    }
    private func workspace(_ size:CGSize,_ progress:CGFloat) -> some View {
        let corner=GlassLayout.element("BodyFrame").units("CornerRadius",12)
        let shape=RoundedRectangle(cornerRadius:corner,style:.continuous)
        let pad=16+8*progress
        let home=desk.screen == .home
        let side=GlassLayout.width(home:home,progress:progress)-pad
        let hasSide=home || ![Screen.link,.about,.console,.account].contains(desk.screen)
        let panelHeight=max(0,size.height-2*pad)
        let panel=hasSide ? CGRect(x:pad,y:pad,width:side,height:panelHeight):nil
        let frost=ClassicBackdrop(size:size,frosted:true)
        let logVisible=desk.showLog || (desk.prefs.forInstance(desk.current?.id).launchShowLog && desk.loadingGame)
        return ZStack(alignment:.topLeading) {
            WindowSurface(size:size,radius:corner,panel:panel)
            WindowDragRegion()
            HStack(alignment:.top,spacing:0) {
                if hasSide {
                    Group {
                        if home {WorkbenchHome()}
                        else {WorkbenchSide()}
                    }.frame(width:side,height:panelHeight)
                        .background(alignment:.topLeading) {
                            ZStack(alignment:.topLeading) {
                                if !native {frost.offset(x:-pad,y:-pad)}
                                palette.card.opacity(desk.prefs.uiPanelOpacity/1000*(native ? 0.44:(desk.isLight ? 0.86:0.76)))
                            }.allowsHitTesting(false)
                        }
                        .modifier(GlassShape(fill:.clear))
                        .padding(.leading,pad).padding(.vertical,pad)
                }
                if desk.screen == .account {
                    AccountsPage()
                } else if !home || logVisible {
                    VStack(alignment:.leading,spacing:0) {
                        header(pad)
                        PageContent()
                    }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.topLeading)
                } else {Spacer(minLength:0)}
            }.frame(width:size.width,height:size.height)
            .backgroundPreferenceValue(GlassRegions.self) { regions in
                if !regions.isEmpty {
                    GeometryReader {geometry in
                        frost.mask {
                            Canvas {ctx,_ in
                                for region in regions {
                                    let bounds=geometry[region]
                                    guard bounds.intersects(CGRect(origin:.zero,size:size)) else {continue}
                                    ctx.fill(Path(roundedRect:bounds,cornerRadius:14),with:.color(.white))
                                }
                            }
                        }
                    }.allowsHitTesting(false)
                }
            }
        }.frame(width:size.width,height:size.height).coordinateSpace(name:GlassLayout.space)
            .clipShape(shape).overlay(shape.strokeBorder(palette.stroke).allowsHitTesting(false))
    }
    private func header(_ inset:CGFloat) -> some View {
        let hasBack=desk.screen.detail || (desk.screen == .download && desk.selectedDownload != nil)
        return HStack(spacing:6) {
            if hasBack {
                GlassTool("返回",action:{
                    if desk.screen == .download {desk.selectedDownload=nil} else {desk.back()}
                }) {LFIcon("GlassBack",18)}
            }
            Text(WorkbenchSide.heading(desk)).lineLimit(1)
                .font(.system(size:GlassLayout.element("PageTitleText").units("FontSize",24),weight:.semibold))
                .shadow(color:palette.card.opacity(0.8),radius:6)
                .allowsHitTesting(false)
            Spacer(minLength:0)
        }.padding(.leading,inset).padding(.trailing,126).padding(.top,22)
            .frame(height:GlassLayout.element("PageHeaderRow").units("Height",60))
    }
    private var windowControls:some View {
        HStack(spacing:4) {
            GlassTool(desk.isLight ? "夜间外观":"日间外观",action:{desk.prefs.light.toggle()}) {
                LFIcon(desk.isLight ? "GlassThemeMoon":"GlassThemeSun",16)
            }
            GlassTool("最小化",action:{NSApp.mainWindow?.miniaturize(nil)}) {
                Rectangle().frame(width:14,height:1.5)
            }
            GlassTool("关闭",close:true,action:{NSApp.terminate(nil)}) {LFIcon("GlassClose",15)}
        }.padding(6).modifier(GlassShape(fill:chrome.opacity(0.94)))
    }
}

// Use the dominant non-neutral hue of a custom wallpaper. Mirror the
// 32 x 20 sample grid and 24 hue buckets of GlassSidebarPalette.
enum RailTint {
    struct Sample:Equatable,Sendable {
        let red:Double,green:Double,blue:Double
        func chrome(light:Bool) -> Color {
            let base=light ? 0.77:0.057,amount=light ? 0.22:0.25
            return Color(red:base+red*amount,green:base+green*amount,blue:base+blue*amount)
        }
    }
    static func read(_ url:URL) -> Sample? {
        guard let image=LFFrame.photo(url,maxSize:240) else {return nil}
        return sample(image)
    }
    static func sample(_ image:CGImage) -> Sample? {
        let flags=CGImageAlphaInfo.premultipliedLast.rawValue|CGBitmapInfo.byteOrder32Big.rawValue
        guard let ctx=CGContext(data:nil,width:32,height:20,bitsPerComponent:8,bytesPerRow:128,
                                space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:flags),let bytes=ctx.data else {return nil}
        ctx.interpolationQuality = .low
        ctx.draw(image,in:CGRect(x:0,y:0,width:32,height:20))
        let p=bytes.assumingMemoryBound(to:UInt8.self)
        var buckets=Array(repeating:SIMD4<Double>.zero,count:24)
        var neutral=SIMD4<Double>.zero
        for i in stride(from:0,to:2560,by:4) {
            let alpha=Double(p[i+3])
            guard alpha>=26 else {continue}
            let r=Double(p[i])/alpha,g=Double(p[i+1])/alpha,b=Double(p[i+2])/alpha
            let value=SIMD4<Double>(r,g,b,1)*alpha
            neutral+=value
            let peak=max(r,g,b),delta=peak-min(r,g,b)
            guard delta>=14/255.0 else {continue}
            let hue=peak==r ? (g-b)/delta:peak==g ? 2+(b-r)/delta:4+(r-g)/delta
            buckets[(Int((hue*4).rounded())+24)%24]+=value*delta
        }
        guard neutral.w>0 else {return nil}
        let strongest=buckets.max(by:{$0.w<$1.w}) ?? neutral
        let v=strongest.w>0 ? strongest:neutral
        return Sample(red:v.x/v.w,green:v.y/v.w,blue:v.z/v.w)
    }
}

private struct WorkbenchRail:View {
    @EnvironmentObject var desk:Desk
    @Binding var expanded:Bool
    let chrome:Color
    @State private var accounts=false
    var body:some View {
        let account=GlassLayout.element("AccountCardSurface")
        let row=GlassLayout.element("NavLaunch").units("Height",42)
        VStack(spacing:12) {
            VStack(spacing:0) {
                HStack(spacing:10) {
                    LFIcon("PCLLF.Logo",GlassLayout.element("AppLogoImage").units("Width",32))
                    if expanded {Text(GlassLayout.element("RailBrandText").caption).font(.system(size:15.5,weight:.semibold)).lineLimit(1)}
                    Spacer(minLength:0)
                }.padding(.leading,16).frame(height:GlassLayout.element("NavigationHeaderEndcap").units("Height",62))
                    .background(WindowDragRegion())
                ScrollView(.vertical,showsIndicators:false) {
                    VStack(spacing:GlassLayout.value("NavRowHeight")-row) {
                        ForEach(GlassLayout.navigation,id:\.0.id) { screen,title,icon in
                            if !desk.prefs.hiddenTabs.contains(screen.rawValue) {
                                GlassTool(title,selected:desk.screen==screen,size:nil,height:row,action:{
                                    if desk.screen == screen && screen == .download {desk.downloads()}
                                    else {desk.change(screen)}
                                }) { railItem(icon,title) }
                            }
                        }
                    }.padding(.top,16).padding(.bottom,4)
                }.padding(.horizontal,8)
                GlassTool(expanded ? "收起侧栏":"展开侧栏",size:nil,height:40,action:{expanded.toggle()}) {
                    railItem("GlassBack","收起侧栏",small:true)
                }.padding(.horizontal,8).padding(.bottom,5)
            }.modifier(GlassRailBackground(chrome:chrome))
            Button {accounts.toggle()} label:{
                HStack(spacing:9) {
                    AccountPortrait(size:32).clipShape(RoundedRectangle(cornerRadius:6))
                    if expanded {
                        VStack(alignment:.leading,spacing:3) {
                            Text(desk.accountLabel).lineLimit(1).font(.system(size:14,weight:.semibold))
                            Text(desk.accountHint).lineLimit(1).font(.system(size:10)).opacity(0.78)
                        }
                        Spacer(minLength:0)
                    }
                }.frame(maxWidth:.infinity).padding(.horizontal,12).frame(height:account.units("Height",64))
                    .modifier(GlassRailBackground(chrome:chrome)).contentShape(Rectangle())
            }.buttonStyle(PressStyle()).keyboardHelp("账号与皮肤库")
                .popover(isPresented:$accounts,arrowEdge:.trailing){WorkbenchAccounts(shown:$accounts)}
        }
    }
    private func railItem(_ icon:String,_ title:String,small:Bool=false) -> some View {
        HStack(spacing:0) {
            LFIcon(icon,small ? 16 : (icon=="GlassLink" ? 23:18))
                .rotationEffect(.degrees(small && expanded ? 180:0))
                .frame(width:48)
            if expanded {Text(title).font(.system(size:13.5)).lineLimit(1);Spacer(minLength:0)}
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
}
