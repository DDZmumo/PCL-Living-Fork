// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import CoreImage
import Metal
import AVFoundation

// Geometry from modern/Main/Glass/GlassLauncherView.xaml, on the original 24-unit canvas.
struct LauncherGlyph:View {
    let symbol:String
    let size:CGFloat
    @ViewBuilder var body:some View {
        if let drawing = geometry {
            drawing.applying(.init(scaleX:size / 24,y:size / 24))
                .stroke(style:StrokeStyle(lineWidth:1.75 * size / 24,lineCap:.round,lineJoin:.round))
                .frame(width:size,height:size)
        } else {
            Image(systemName:symbol).font(.system(size:size * 0.85,weight:.regular))
                .frame(width:size,height:size)
        }
    }
    private var geometry:Path? {
        var path = Path()
        func point(_ x:CGFloat,_ y:CGFloat)->CGPoint {CGPoint(x:x,y:y)}
        func move(_ x:CGFloat,_ y:CGFloat) {path.move(to:point(x,y))}
        func line(_ x:CGFloat,_ y:CGFloat) {path.addLine(to:point(x,y))}
        func curve(_ x:CGFloat,_ y:CGFloat,_ a:CGFloat,_ b:CGFloat,_ c:CGFloat,_ d:CGFloat) {
            path.addCurve(to:point(x,y),control1:point(a,b),control2:point(c,d))
        }
        func circle(_ x:CGFloat,_ y:CGFloat,_ r:CGFloat) {
            path.addEllipse(in:CGRect(x:x-r,y:y-r,width:2*r,height:2*r))
        }
        switch symbol {
        case "play":move(7,4);line(19,12);line(7,20);path.closeSubpath()
        case "arrow.down.to.line":
            move(12,3);line(12,15);move(7,10);line(12,15);line(17,10);move(4,16);line(4,20);line(20,20);line(20,16)
        case "heart":
            move(12,20);curve(3,8,9,17,3,13);curve(12,7,3,3,9,2);curve(21,8,15,2,21,3);curve(12,20,21,13,15,17)
        case "link":
            move(10,13);line(14,9);move(8,16);line(7,17);curve(1.5,17,5.5,18.5,3,18.5)
            curve(1.5,11.5,0,15.5,0,13);line(6.5,6.5);curve(12,6.5,8,5,10.5,5)
            move(12,15.5);curve(17.5,15.5,13.5,17,16,17);line(22.5,10.5)
            curve(22.5,5,24,9,24,6.5);curve(17,5,21,3.5,18.5,3.5);line(16,6)
        case "gearshape":
            move(9,3)
            for (x,y) in [(15,3),(16,6),(19,7),(21,10),(19,12),(21,15),(19,18),(16,18),(14,21),
                          (10,21),(8,18),(5,18),(3,15),(5,12),(3,9),(5,6),(8,6)] {line(CGFloat(x),CGFloat(y))}
            path.closeSubpath();circle(12,12,3.5)
        case "ellipsis":for x:CGFloat in [4,12,20] {circle(x,12,0.85)}
        case "square.grid.2x2":
            for x:CGFloat in [3,14] {for y:CGFloat in [3,14] {path.addRect(CGRect(x:x,y:y,width:7,height:7))}}
        case "plus":move(12,3);line(12,21);move(3,12);line(21,12)
        case "chevron.left":move(15,5);line(8,12);line(15,19)
        case "sun.max":
            circle(12,12,4)
            for i in 0..<8 {
                let angle = CGFloat(i) * .pi / 4
                move(12+8*cos(angle),12+8*sin(angle));line(12+10*cos(angle),12+10*sin(angle))
            }
        default:return nil
        }
        return path
    }
}

struct WallpaperScene {
    static let defaultOpacity=0.748
    // One set of coordinates for the two rail panes and the workspace.
    // A video retains its single player layer in the workspace.
    @MainActor static func spanning(_ settings:Preferences,image:NSImage?,video:VideoWallpaper?,
                                    size:CGSize,style:WorkbenchStyle)->Self? {
        let effects=settings.wallpaperEffects ?? WallpaperEffects()
        guard style.liquidGlass,video == nil,effects.rail.source == .wallpaper,effects.strength>0,
              var scene=selected(settings,image:image,size:size,style:style) else {return nil}
        scene.spansRail=true
        return scene
    }
    @MainActor static func selected(_ settings:Preferences,image:NSImage?,video:VideoWallpaper?=nil,
                                    size:CGSize,style:WorkbenchStyle)->Self? {
        let poster=video?.poster
        guard let picture=poster ?? image else {return nil}
        let source=poster == nil ? settings.wallpaper:settings.videoWallpaper ?? ""
        guard !source.isEmpty else {return nil}
        let sample=style.glass ? texture(for:picture,quality:settings.visualPreset == .quality,
                                         backend:settings.surfaceRenderer ?? .automatic):picture
        return Self(picture:picture,texture:sample,size:size,fit:settings.pictureFit ?? .automatic,
                    opacity:settings.pictureOpacity ?? defaultOpacity,
                    blur:settings.visualPreset == .performance ? 0:settings.pictureBlur ?? 0,
                    identity:source,player:video?.player,paused:settings.videoPaused == true,
                    position:settings.wallpaperEffects?.position ?? .center)
    }

    let picture:NSImage
    let texture:NSImage
    let size:CGSize
    let fit:WallpaperFit
    let opacity:Double
    let blur:Double
    let identity:String
    var player:AVQueuePlayer?
    var paused = false

    var position = WallpaperPosition.center
    var spansRail = false

    struct Layout {
        let frame:CGSize
        let anchor:Alignment
        let tile:CGSize?
    }
    var layout:Layout {
        let source = CGSize(width:max(1,picture.size.width),height:max(1,picture.size.height))
        let ratio = source.width/source.height
        let fill = fit == .fit ? min(size.width,size.height*ratio) : max(size.width,size.height*ratio)
        let scaled = CGSize(width:fill,height:fill/ratio)
        let frame:CGSize
        let anchor:Alignment
        switch fit {
        case .original:frame = source;anchor = position.alignment
        case .stretch,.tile:frame = size;anchor = .center
        case .positioned:frame = scaled;anchor = position.alignment
        case .right:frame = scaled;anchor = .trailing
        case .automatic:frame = scaled;anchor = .leading
        case .center,.fit:frame = scaled;anchor = .center
        }
        return Layout(frame:frame,anchor:anchor,tile:fit == .tile ? source:nil)
    }
    // Scale once for the whole scene. Every material samples the same region of the
    // wallpaper that would be visible without the panel, including while scrolling.
    func layer(_ frosted:Bool) -> some View {
        let geometry = layout
        return Image(nsImage:frosted ? texture:picture).resizable(resizingMode:geometry.tile == nil ? .stretch:.tile)
            .interpolation(.high)
            .frame(width:geometry.frame.width,height:geometry.frame.height)
            .overlay {
                if !frosted,let player {
                    WallpaperVideoLayer(player:player,paused:paused,tileSize:geometry.tile).allowsHitTesting(false)
                }
            }
            .frame(width:size.width,height:size.height,alignment:geometry.anchor)
            .blur(radius:frosted ? 0:blur,opaque:true)
            .opacity(opacity).clipped().id(identity)
    }

    @MainActor static func texture(for image:NSImage, quality:Bool,backend:SurfaceRenderer = .automatic)->NSImage {
        if activeBackend != backend {
            releaseCachedTextures()
            switch backend {
            case .automatic:renderer=CIContext(options:[.cacheIntermediates:false])
            case .cpu:renderer=CIContext(options:[.useSoftwareRenderer:true,.cacheIntermediates:false])
            case .gpu:
                if let device=MTLCreateSystemDefaultDevice() {
                    renderer=CIContext(mtlDevice:device,options:[.cacheIntermediates:false])
                } else {renderer=CIContext(options:[.cacheIntermediates:false])}
            }
            activeBackend=backend
        }
        let key = (quality ? cacheFull:cacheSmall)
        if let value = key.object(forKey:image) {return value}
        guard let source = image.cgImage(forProposedRect:nil,context:nil,hints:nil) else {return image}
        let scale = min(1,CGFloat(quality ? 760:480) / CGFloat(max(source.width,source.height)))
        let sample = CIImage(cgImage:source).transformed(by:.init(scaleX:scale,y:scale))
        let frosted = sample.clampedToExtent().applyingGaussianBlur(sigma:quality ? 16:10)
        guard let cg = renderer.createCGImage(frosted,from:sample.extent.integral) else {return image}
        let result = NSImage(cgImage:cg,size:image.size)
        key.setObject(result,forKey:image)
        return result
    }
    @MainActor private static var activeBackend=SurfaceRenderer.automatic
    @MainActor private static var renderer = CIContext(options:[.cacheIntermediates:false])
    private static let cacheSmall = NSCache<NSImage,NSImage>()
    private static let cacheFull = NSCache<NSImage,NSImage>()
    @MainActor static func releaseCachedTextures() {
        cacheSmall.removeAllObjects()
        cacheFull.removeAllObjects()
        renderer.clearCaches()
    }
}

/// The modern shell has no built-in wallpaper. Let AppKit sample the windows
/// behind this one. Never open or copy the user's desktop image.
struct WorkbenchBackdrop:View {
    let style:WorkbenchStyle
    let scene:WallpaperScene?
    var body:some View {
        ZStack {
            if style.glass {Vibrancy(material:.underWindowBackground,dark:style.dark,density:style.windowDensity)}
            #if compiler(>=6.2) && canImport(SwiftUI, _version: 7.0)
            if #available(macOS 26.0,*),style.liquidGlass,scene == nil {
                // Diffuse small details behind the window before laying out text.
                Color.clear.glassEffect(.clear,in:RoundedRectangle(cornerRadius:12))
            }
            #endif
            style.paper.opacity(scene==nil ? style.backdropDensity:1)
            if let scene {
                if scene.spansRail {WallpaperRegion(scene:scene,frosted:false)}
                else {scene.layer(false).transition(.opacity)}
            }
            else if style.liquidGlass {
                // The desktop can be completely neutral. Give the native glass
                // a small amount of local color without replacing the live backdrop.
                let accent = style.glassAccent
                ZStack {
                    EllipticalGradient(colors:[accent.opacity(0.64),.clear],
                        center:UnitPoint(x:0.13,y:0.05),startRadiusFraction:0,endRadiusFraction:0.74)
                    EllipticalGradient(colors:[Color(red:0.38,green:0.29,blue:0.88).opacity(0.40),.clear],
                        center:UnitPoint(x:0.93,y:0.22),startRadiusFraction:0,endRadiusFraction:0.63)
                    EllipticalGradient(colors:[Color(red:0.08,green:0.74,blue:0.77).opacity(0.42),.clear],
                        center:UnitPoint(x:0.34,y:1.12),startRadiusFraction:0,endRadiusFraction:0.70)
                    EllipticalGradient(stops:[
                        .init(color:.clear,location:0.45),.init(color:accent.opacity(0.36),location:0.82),
                        .init(color:.white.opacity(0.25),location:0.91),.init(color:.clear,location:0.98)],
                        center:UnitPoint(x:0.04,y:-0.48),startRadiusFraction:0,endRadiusFraction:1.04)
                }.opacity(style.glassLight)
            }
        }.allowsHitTesting(false)
    }
}

private struct SceneKey:EnvironmentKey {static let defaultValue:WallpaperScene? = nil}
extension EnvironmentValues {
    var wallpaperScene:WallpaperScene? {
        get {self[SceneKey.self]}
        set {self[SceneKey.self] = newValue}
    }
}

struct WallpaperRegion:View {
    let scene:WallpaperScene
    let frosted:Bool
    @Environment(\.workbench) var style
    var body:some View {
        GeometryReader {proxy in
            let frame = proxy.frame(in:.named(scene.spansRail ? "WallpaperWindow":"WallpaperViewport"))
            // Invert the presentation scale before sampling a receding card.
            let local = proxy.size
            let sx = local.width / max(1,frame.width)
            let sy = local.height / max(1,frame.height)
            ZStack(alignment:.topLeading) {
                style.paper
                scene.layer(frosted)
                    .scaleEffect(x:sx,y:sy,anchor:.topLeading)
                    .offset(x:-frame.minX*sx,y:-frame.minY*sy)
                    .frame(width:local.width,height:local.height,alignment:.topLeading)
            }.frame(width:local.width,height:local.height).clipped()
        }.allowsHitTesting(false)
    }
}

struct SceneFrost:View {
    @Environment(\.wallpaperScene) var scene
    @Environment(\.workbench) var style
    var body:some View {
        if let scene,style.glass,scene.player == nil {
            WallpaperRegion(scene:scene,frosted:true)
        } else if style.glass {
            Rectangle().fill(.regularMaterial)
        } else {style.paper}
    }
}

struct CaptionFrost:View {
    @Environment(\.workbench) var style
    @Environment(\.wallpaperScene) var scene
    var body:some View {
        if scene != nil {
            ZStack {
                SceneFrost()
                style.paper.opacity(0.54)
            }.clipShape(RoundedRectangle(cornerRadius:9)).opacity(style.glass ? 0.88:1)
                .allowsHitTesting(false)
        } else if style.liquidGlass {
            style.paper.opacity(style.dark ? 0.36:0.28)
                .clipShape(RoundedRectangle(cornerRadius:9)).allowsHitTesting(false)
        }
    }
}
