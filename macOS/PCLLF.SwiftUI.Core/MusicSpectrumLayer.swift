// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct MusicSpectrumLayer:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.wallpaperScene) private var scene
    var body:some View {
        if store.musicOptions.visualize && style.motion && !store.musicOptions.tracks.isEmpty &&
            store.settings.visualPreset != .performance && !store.nav.accountsVisible {
            SpectrumSurface(player:store.musicPlayer,
                appearance:store.musicOptions.style,color:spectrumColor,
                quality:store.settings.visualPreset == .quality)
                .allowsHitTesting(false).accessibilityHidden(true)
        }
    }
    private var spectrumColor:Color {
        let palette = (store.settings.wallpaperEffects ?? WallpaperEffects()).spectrum
        let samples = palette.source == .wallpaper ? WallpaperPalette.samples(scene?.picture):[]
        guard var tone = palette.resolve(samples) else {return style.ink}
        if palette.source == .wallpaper {
            tone.brightness = style.dark ? max(0.85,tone.brightness):min(0.60,tone.brightness)
            tone.saturation = max(0.30,min(0.75,tone.saturation))
        }
        return tone.color
    }
}

private struct SpectrumSurface:View {
    @ObservedObject var player:BackgroundMusicPlayer
    let appearance:MusicPreferences.SpectrumStyle
    let color:Color
    let quality:Bool

    var body:some View {
        ZStack {
            if player.showingSpectrum {
                SpectrumCanvas(source:player.samples,appearance:appearance,color:color,quality:quality)
                    .transition(.opacity)
            }
        }.animation(.easeInOut(duration:player.playing ? 0.35:0.50),value:player.showingSpectrum)
    }
}

private struct SpectrumCanvas:View {
    let source:MusicSamples
    let appearance:MusicPreferences.SpectrumStyle
    let color:Color
    let quality:Bool
    @State private var analyzer = MusicSpectrum()
    var body:some View {
        TimelineView(.animation(minimumInterval:quality ? 1/40:1/25)) {timeline in
            Canvas {context,size in
                guard size.width>=10,size.height>=10 else {return}
                let count = min(200,Int((size.width+5)/10))
                let values = analyzer.frame(source:source,count:count,now:timeline.date.timeIntervalSinceReferenceDate)
                let height = size.height*0.38
                let fill = GraphicsContext.Shading.linearGradient(Gradient(colors:[color.opacity(0.52),color.opacity(0.06)]),
                    startPoint:CGPoint(x:0,y:size.height),endPoint:CGPoint(x:0,y:size.height-height))
                if appearance == .bars {
                    var bars = Path()
                    let width = size.width/CGFloat(count)
                    for (i,level) in values.enumerated() where level>0.003 {
                        let h = height*level
                        bars.addRoundedRect(in:CGRect(x:width*(CGFloat(i)+0.5)-2.5,y:size.height-h,
                                                     width:5,height:h+3),cornerSize:CGSize(width:2.5,height:2.5))
                    }
                    context.fill(bars,with:fill)
                } else {
                    let line = wave(values,size:size,height:height)
                    var area = line
                    area.addLine(to:CGPoint(x:size.width,y:size.height))
                    area.addLine(to:CGPoint(x:0,y:size.height))
                    area.closeSubpath()
                    context.opacity = 0.58
                    context.fill(area,with:fill)
                    context.opacity = 1
                    context.stroke(line,with:.color(color.opacity(0.20)),lineWidth:6)
                    context.stroke(line,with:.color(color.opacity(0.88)),lineWidth:2)
                }
            }
        }
    }
    private func wave(_ values:[Double],size:CGSize,height:CGFloat)->Path {
        var path = Path()
        var previous = CGPoint(x:0,y:size.height)
        path.move(to:previous)
        let segments = max(2,Int(size.width/40))
        for i in 1...segments {
            let low = (i-1)*values.count/segments,high = i*values.count/segments
            let peak = values[low..<high].max() ?? 0
            let next = CGPoint(x:size.width*CGFloat(i)/CGFloat(segments),y:size.height-peak*height)
            let control = (previous.x+next.x)*0.5
            path.addCurve(to:next,control1:CGPoint(x:control,y:previous.y),control2:CGPoint(x:control,y:next.y))
            previous = next
        }
        return path
    }
}
