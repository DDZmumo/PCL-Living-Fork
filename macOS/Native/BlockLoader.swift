// SPDX-License-Identifier: MPL-2.0
import SwiftUI

// Native drawing of PCLLF.WPF.Core/Glass/BlockCurveLoader. The 44 dots
// travel along the six edges, not a circle around the icon.
struct BlockLoader:View {
    @Environment(\.workbench) private var style
    @Environment(\.controlActiveState) private var focus
    var body:some View {
        let moving = style.motion && focus != .inactive
        TimelineView(.animation(minimumInterval:1/30,paused:!moving)) { clock in
            let t = moving ? clock.date.timeIntervalSinceReferenceDate:0
            Canvas {ctx,box in
                let mid = CGPoint(x:box.width/2,y:box.height/2)
                let size = min(box.width,box.height)
                let pulse = (sin(t*Double.pi*2/3.2)+1)/2
                let radius = (size*0.465)*(0.96+0.04*pulse)
                let ink = style.ink
                let corners:[CGPoint] = (0..<6).map {index in
                    let a = Double(index)*Double.pi/3-Double.pi/2
                    return CGPoint(x:mid.x+cos(a)*radius,y:mid.y+sin(a)*radius)
                }
                func polygon(_ points:[CGPoint])->Path {
                    var p = Path()
                    p.addLines(points)
                    p.closeSubpath()
                    return p
                }
                ctx.fill(polygon([corners[5],corners[0],corners[1],mid]),with:.color(ink.opacity(0.10)))
                ctx.fill(polygon([corners[1],corners[2],corners[3],mid]),with:.color(ink.opacity(0.04)))
                var edges = polygon(corners)
                for i in [1,3,5] {edges.move(to:mid);edges.addLine(to:corners[i])}
                ctx.stroke(edges,with:.color(ink.opacity(0.22)),style:StrokeStyle(lineWidth:1.2,lineCap:.round,lineJoin:.round))
                let head = moving ? (t/2.6).truncatingRemainder(dividingBy:1):0.1
                for i in (0..<44).reversed() {
                    let offset = Double(i)/43
                    let phase = (1 + head - 0.32*offset).truncatingRemainder(dividingBy:1)*6
                    let index = Int(phase)
                    let f = phase - Double(index)
                    let a = corners[index%6],b = corners[(index+1)%6]
                    let fade = pow(1-offset,0.56)
                    let dot = size*0.035*(0.25+0.75*fade)
                    let point = CGPoint(x:a.x+(b.x-a.x)*f,y:a.y+(b.y-a.y)*f)
                    let rect = CGRect(x:point.x-dot,y:point.y-dot,width:2*dot,height:2*dot)
                    ctx.fill(Path(ellipseIn:rect),with:.color(ink.opacity(0.04+0.96*fade)))
                }
            }
        }.accessibilityLabel("正在加载")
    }
}
