// SPDX-License-Identifier: MPL-2.0
// Native projection of ClassicStartupSplash.cs, ClassicFarewell.cs, WindowMotion.cs
// and WindowFigure.cs. Artwork and timing come from the pinned LF sources.
import SwiftUI
import AppKit

private func segment(_ t:Double,_ a:Double,_ b:Double)->Double {max(0,min(1,(t-a)/max(0.00001,b-a)))}
private func ease(_ t:Double)->Double {1-pow(1-t,3)}
private struct BurstingFoam:View {
    let elapsed:Double
    let closing:Bool
    var body:some View {
        Canvas {context,size in
            let spread = classic.property(closing ? "FarewellSpread":"SplashRevealSpread")
            let duration = classic.property(closing ? "FarewellGrow":"SplashRevealGrow")
            let lead = closing ? 0:classic.property("SplashBurstLead")
            guard elapsed>lead else {return}
            let spacing = max(size.width,size.height)/6.5
            let cx = size.width*0.5,cy = size.height*0.5
            let reach = hypot(cx,cy)
            guard spacing>0,reach>0 else {return}
            func noise(_ n:Double)->Double {let value = sin(n*48.233)*14638.691;return value-floor(value)}
            var holes = Path(),rim = Path()
            func hole(_ x:Double,_ y:Double,_ start:Double,_ r:Double) {
                let f = segment(elapsed,start,start+duration)
                if f<=0 {return}
                let radius = r*(closing ? (f<0.5 ? 4*f*f*f:1-pow(2-2*f,3)/2):ease(f))
                let rect = CGRect(x:x-radius,y:y-radius,width:2*radius,height:2*radius)
                holes.addEllipse(in:rect)
                if f<1 {rim.addEllipse(in:rect.insetBy(dx:-5,dy:-5))}
            }
            var i = 2.0
            for y in stride(from:-spacing*0.3,to:size.height+spacing*0.5,by:spacing*0.86) {
                for x in stride(from:-spacing*0.3,to:size.width+spacing*0.5,by:spacing) {
                    i += 4
                    let a = x+(noise(i)-0.5)*spacing*0.45
                    let b = y+(noise(i+1)-0.5)*spacing*0.45
                    let distance = min(1,hypot(a-cx,b-cy)/reach)
                    let start = closing ? spread*(1-distance)+0.04*noise(i+2):lead+0.1+spread*distance+0.05*noise(i+2)
                    hole(a,b,start,spacing*(0.86+0.3*noise(i+3)))
                }
            }
            hole(cx,cy,closing ? spread+0.06:lead+0.04,spacing*1.6)
            context.stroke(rim,with:.color(.primary.opacity(0.30)),lineWidth:1.4)
            context.blendMode = .destinationOut
            context.fill(holes,with:.color(.black))
        }.allowsHitTesting(false)
    }
}
struct ClassicClosing:ViewModifier {
    let started:Date?
    @ViewBuilder func body(content:Content)->some View {
        if let started {
            content.overlay {
                TimelineView(.animation(minimumInterval:1.0/40)) {clock in
                    BurstingFoam(elapsed:clock.date.timeIntervalSince(started),closing:true)
                }
            }.compositingGroup().allowsHitTesting(false)
        } else {content}
    }
}

private struct ClassicSurface:View {
    let time:Double
    let level:Double
    let ink:Color
    let dark:Bool
    var body:some View {
        Canvas {ctx,size in
            let w = size.width,h = size.height,d = hypot(w,h)
            guard w>0,h>0 else {return}
            let bubble = min(w,h)*0.052
            let reach = d*0.07+(d+bubble*0.4)*level
            let direction = -atan2(w,h)
            let appear = ease(segment(time,0,0.8))
            for back in [true,false] {
                var layer = ctx
                let advance = (reach+(back ? d*0.055:0))*appear
                layer.translateBy(x:w-advance*w/d,y:h-advance*h/d)
                layer.rotate(by:.radians(direction))
                let gap = bubble*(back ? 1.3:1.05)
                let scroll = (time*(back ? -9.0:13.0)).truncatingRemainder(dividingBy:gap)
                var path = Path(CGRect(x:-d,y:0,width:d*2,height:d*2))
                let count = Int(ceil(d/gap))
                for i in -count...count {
                    let wave = Double(i)*2.78+(back ? 0:1.8)
                    let radius = bubble*(back ? 1.15:1)*(0.95+0.24*cos(wave)+0.08*sin(time*2+wave))
                    let x = Double(i)*gap+scroll,y = sin(time*2.4+wave)*bubble*0.2
                    path.addEllipse(in:CGRect(x:x-radius,y:y-radius,width:2*radius,height:2*radius))
                }
                let opacity = back ? (dark ? 0.055:0.04):(dark ? 0.12:0.085)
                layer.fill(path,with:.color(ink.opacity(opacity)))
            }
        }
    }
}
private struct ClassicFigure:View {
    let progress:Double
    let scale:Double
    let ink:Color
    var body:some View {
        let figure = min(10000,Int(progress*10000))
        let major = scale*classic.property("SplashMajor")
        let minor = scale*classic.property("SplashMinor")
        let unit = scale*classic.property("SplashUnit")
        VStack(alignment:.trailing,spacing:2){
            Text(classic.title("ClassicStartupSplash","Loading")).font(.system(size:11.5,weight:.medium)).tracking(0.6).padding(.trailing,4)
            HStack(alignment:.firstTextBaseline,spacing:3*scale){
                Text(String(figure/100)).font(.system(size:major,weight:.bold))
                Text(String(format:".%02d",figure%100)).font(.system(size:minor,weight:.bold))
                Text("%").font(.system(size:unit,weight:.bold)).baselineOffset(major*0.38).padding(.leading,scale*3)
            }.fontWidth(.condensed).monospacedDigit().fixedSize().frame(height:major*0.82)
                .background {
                    FigureOutline(figure:figure,scale:scale,ink:ink)
                        .offset(x:5*scale,y:5*scale)
                }
        }.foregroundStyle(ink)
    }
}

private struct FigureOutline:View {
    let figure:Int
    let scale:Double
    let ink:Color
    var body:some View {
        Canvas {context,size in
            var path = Path()
            var x:CGFloat = 0
            let fonts:[(String,String,CGFloat)] = [(String(figure/100),"SplashMajor",0),(String(format:".%02d",figure%100),"SplashMinor",0),("%","SplashUnit",57*scale)]
            for (text,key,rise) in fonts {
                let font = NSFont.monospacedDigitSystemFont(ofSize:classic.property(key)*scale,weight:.bold)
                var chars = Array(text.utf16)
                var glyphs = [CGGlyph](repeating:0,count:chars.count)
                guard CTFontGetGlyphsForCharacters(font,&chars,&glyphs,chars.count) else {continue}
                for glyph in glyphs {
                    if let item = CTFontCreatePathForGlyph(font,glyph,nil) {
                        let transform = CGAffineTransform(a:1,b:0,c:0,d:-1,tx:x,ty:-rise)
                        path.addPath(Path(item),transform:transform)
                    }
                    x += font.advancement(forGlyph:NSGlyph(glyph)).width
                }
                x += 4*scale
            }
            let box = path.boundingRect
            guard !box.isEmpty else {return}
            let sx = size.width/box.width,sy = size.height/box.height
            let fit = CGAffineTransform(a:sx,b:0,c:0,d:sy,tx:-box.minX*sx,ty:-box.minY*sy)
            context.stroke(path.applying(fit),with:.color(ink.opacity(0.34)),lineWidth:1.8*scale)
        }.allowsHitTesting(false)
    }
}

struct ClassicStartupSplash:View {
    @EnvironmentObject var desk:Desk
    @Binding var visible:Bool
    @State private var begin = Date()
    @State private var leaving:Date?
    private let page = "ClassicStartupSplash"
    private var dark:Bool {!desk.isLight}
    private var ink:Color {dark ? Color(0xF6F6F8):Color(0x141418)}
    private var limit:Double {desk.scanning ? (desk.foldersReady ? 0.50:0.25):1}
    private var label:String {classic.title(page,desk.scanning ? (desk.foldersReady ? "Instance":"Folder"):"Ready")}
    private var fill:Double {classic.property("SplashFillSeconds")}
    private var delay:Double {classic.property("SplashFillDelay")}
    var body:some View {
        TimelineView(.animation(minimumInterval:1.0/40,paused:desk.preview)) {clock in
            let time = desk.preview ? 0.598:max(0,clock.date.timeIntervalSince(begin))
            let exit = leaving.map{clock.date.timeIntervalSince($0)} ?? -1
            let progress = min(limit,max(0,(time-delay)/fill))
            frame(time,progress,exit)
        }.task {
            if desk.preview {return}
            let origin = Date()
            begin = origin
            do {
                try await Task.sleep(nanoseconds:UInt64((fill+delay)*1_000_000_000))
                while desk.scanning && Date().timeIntervalSince(origin)<classic.property("SplashMaxSeconds") {
                    try await Task.sleep(nanoseconds:40_000_000)
                }
                leaving = Date()
                let seconds = classic.property("SplashRevealSpread")+classic.property("SplashRevealGrow")+classic.property("SplashBurstLead")+0.16
                try await Task.sleep(nanoseconds:UInt64(seconds*1_000_000_000))
                visible = false
            } catch {}
        }
    }
    private func frame(_ time:Double,_ progress:Double,_ exit:Double)->some View {
        let logo = ease(segment(time,0.03,0.32))
        let title = ease(segment(time,0.1,0.42))
        let figure = ease(segment(time,0.14,0.48))
        let depart = segment(exit,0,0.16)
        let water = min(1,(exit<0 ? progress:1)*ease(segment(time,delay,delay+0.65)))
        return GeometryReader {g in
            ZStack {
                (dark ? Color(0x0C0C0E):Color(0xF8F8F9))
                ClassicSurface(time:time,level:water,ink:ink,dark:dark)
                VStack(spacing:0) {
                    LFIcon("PCLLF.Logo",classic.property("SplashLogoSize"))
                        .scaleEffect((0.82+0.18*logo)*(1+0.75*ease(segment(exit,0,0.36))))
                        .opacity(logo*(1-segment(exit,0.06,0.32)))
                    VStack(spacing:12) {
                        Text(classic.title(page,"Name")).font(.system(size:26,weight:.semibold)).offset(y:16*(1-title)).opacity(title)
                        Text(label).font(.system(size:13)).opacity(0.62*segment(time,0.22,0.48))
                    }.padding(.top,22).opacity(1-segment(exit,0,0.15))
                }.padding(.bottom,36).foregroundStyle(ink)
                ClassicFigure(progress:progress,scale:max(0.72,min(1.35,g.size.height/720)),ink:ink)
                    .offset(y:34*(1-figure)-18*depart)
                    .opacity(figure*(1-depart))
                    .padding(.trailing,46).padding(.bottom,34)
                    .frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.bottomTrailing)
            }.frame(width:g.size.width,height:g.size.height)
                .overlay {if exit>0 {BurstingFoam(elapsed:exit,closing:false)}}
                .compositingGroup().clipped()
        }.contentShape(Rectangle()).accessibilityElement(children:.ignore).accessibilityLabel(label)
    }
}
