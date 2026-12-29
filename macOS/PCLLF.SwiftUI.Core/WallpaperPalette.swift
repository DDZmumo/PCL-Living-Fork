// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

enum WallpaperPosition:Int,Codable,CaseIterable {
    case topLeading,top,topTrailing,leading,center,trailing,bottomLeading,bottom,bottomTrailing
    var title:String {["左上","中上","右上","左中","居中","右中","左下","中下","右下"][rawValue]}
    var alignment:Alignment {
        [Alignment.topLeading,.top,.topTrailing,.leading,.center,.trailing,.bottomLeading,.bottom,.bottomTrailing][rawValue]
    }
}

struct WallpaperEffects:Codable,Equatable {
    struct Tint:Codable,Equatable {
        enum Source:String,Codable,CaseIterable {
            case theme,wallpaper,custom
            var title:String {
                switch self {case .theme:return "跟随主题";case .wallpaper:return "壁纸取色";case .custom:return "自定义"}
            }
        }
        var source = Source.theme
        var swatch = 0
        var custom = SelectionTone()
        func resolve(_ samples:[SelectionTone])->SelectionTone? {
            switch source {
            case .theme:return nil
            case .wallpaper:return samples.indices.contains(swatch) ? samples[swatch]:samples.first
            case .custom:return custom.normalized
            }
        }
    }
    var position = WallpaperPosition.center
    var rail = Tint(source:.wallpaper)
    var strength = 0.75
    var spectrum = Tint(source:.wallpaper)
}

// A 32 × 20 sample and 24 independent hue buckets follow GlassSidebarPalette.
// Keep the palette with the image (or video poster), never with a mutable URL.
@MainActor enum WallpaperPalette {
    private final class Swatches:NSObject {
        let values:[SelectionTone]
        init(_ colors:[SelectionTone]) {values = colors}
    }
    private static let cache = NSMapTable<NSImage,Swatches>.weakToStrongObjects()
    private struct Cluster {
        var sum = SIMD3<Double>(repeating:0)
        var weight = 0.0
        mutating func add(_ pixel:SIMD3<Double>,_ amount:Double) {
            sum += pixel*amount
            weight += amount
        }
        var tone:SelectionTone {
            let rgb = sum/max(weight,0.001)
            return WallpaperPalette.tone(NSColor(srgbRed:rgb.x,green:rgb.y,blue:rgb.z,alpha:1))
        }
    }

    nonisolated static func tone(_ value:NSColor)->SelectionTone {
        guard let rgb = value.usingColorSpace(.sRGB) else {return SelectionTone()}
        return SelectionTone(hue:rgb.hueComponent*360,saturation:rgb.saturationComponent,brightness:rgb.brightnessComponent).normalized
    }

    static func samples(_ image:NSImage?)->[SelectionTone] {
        guard let image else {return []}
        if let palette = cache.object(forKey:image) {return palette.values}
        guard let cg = image.cgImage(forProposedRect:nil,context:nil,hints:nil) else {return []}
        let width = min(32,cg.width),height = min(20,cg.height)
        guard width>0,height>0,let space = CGColorSpace(name:CGColorSpace.sRGB),
              let context = CGContext(data:nil,width:width,height:height,bitsPerComponent:8,bytesPerRow:width*4,
                  space:space,bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue),
              let pixels = context.data?.assumingMemoryBound(to:UInt8.self) else {return []}
        context.interpolationQuality = .medium
        context.draw(cg,in:CGRect(x:0,y:0,width:width,height:height))
        var buckets = [Cluster](repeating:Cluster(),count:24),neutral = Cluster()
        for index in stride(from:0,to:width*height*4,by:4) {
            let opacity = Double(pixels[index+3])
            guard opacity>=25.5 else {continue}
            let rgb = SIMD3(Double(pixels[index]),Double(pixels[index+1]),Double(pixels[index+2]))/opacity
            neutral.add(rgb,opacity)
            let maximum = max(rgb.x,rgb.y,rgb.z),spread = maximum-min(rgb.x,rgb.y,rgb.z)
            guard spread >= 14/255.0 else {continue}
            let hue = maximum == rgb.x ? (rgb.y-rgb.z)/spread:
                maximum == rgb.y ? 2+(rgb.z-rgb.x)/spread:4+(rgb.x-rgb.y)/spread
            let bucket = (Int((hue*4).rounded())+24)%24
            buckets[bucket].add(rgb,opacity*spread)
        }
        var palette:[SelectionTone] = []
        var active:[Int] = []
        for index in buckets.indices.sorted(by:{buckets[$0].weight>buckets[$1].weight}) {
            guard buckets[index].weight>0,active.count<6 else {break}
            if active.contains(where:{min(abs(index-$0),24-abs(index-$0))<2}) {continue}
            active.append(index)
            palette.append(buckets[index].tone)
        }
        if palette.isEmpty && neutral.weight>0 {palette.append(neutral.tone)}
        let base = palette
        if !base.isEmpty {
            for i in 0..<12 where palette.count<6 {
                var shade = base[(i/2)%base.count]
                shade.brightness = i.isMultiple(of:2) ? 1-(1-shade.brightness)*0.62:shade.brightness*0.68
                if i.isMultiple(of:2) {shade.saturation *= 0.65}
                if !palette.contains(where:{$0.hex == shade.hex}) {palette.append(shade)}
            }
        }
        cache.setObject(Swatches(palette),forKey:image)
        return palette
    }

    static func rail(settings:Preferences,dark:Bool,picture:NSImage?)->Color? {
        let prefs = settings.wallpaperEffects ?? WallpaperEffects()
        guard prefs.rail.source != .theme,prefs.strength > 0 else {return nil}
        guard let picture,var tone = prefs.rail.resolve(samples(picture)) else {return nil}
        // Bound the palette's luminance so the rail retains contrast with the
        // theme's text even when the selected source is bright or near black.
        tone.brightness = dark ? 0.18+tone.brightness*0.21 : 0.87+tone.brightness*0.12
        tone.saturation = min(dark ? 0.82:0.30,tone.saturation)
        let original = dark ? SIMD3<Double>(repeating:32.0/255):SIMD3(248.0/255,249.0/255,251.0/255)
        guard let tint = NSColor(tone.color).usingColorSpace(.sRGB) else {return nil}
        let rgb = SIMD3(Double(tint.redComponent),Double(tint.greenComponent),Double(tint.blueComponent))
        let level = min(1,max(0,prefs.strength))
        let value = original*(1-level)+rgb*level
        return Color(red:value.x,green:value.y,blue:value.z)
    }
}
