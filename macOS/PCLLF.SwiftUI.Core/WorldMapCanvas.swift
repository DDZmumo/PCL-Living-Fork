// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct MapProjection {
    let center:CGPoint
    let scale:CGFloat
    let x,z:Int
    init(_ camera:MapRequest,_ size:CGSize,offset:CGSize = .zero,pinch:CGFloat=1) {
        center = .init(x:size.width/2+offset.width,y:size.height/2+offset.height)
        scale = max(0.001,max(size.width/704,size.height/480)*pinch/pow(2,CGFloat(camera.zoom)))
        x=camera.x;z=camera.z
    }
    func pixel(_ x:Int,_ z:Int)->CGPoint {
        .init(x:center.x+CGFloat(x-self.x)*scale,y:center.y+CGFloat(z-self.z)*scale)
    }
    func block(_ point:CGPoint)->(Int,Int) {
        (x+Int(floor((point.x-center.x)/scale)),z+Int(floor((point.y-center.y)/scale)))
    }
}

private struct MapArtwork:View {
    let camera:MapRequest
    let image:CGImage
    let raster:MapRaster
    let markers:[ExplorerPoint]
    let selected:ExplorerPoint?
    let names:[Int:String]
    let grid,labels:Bool
    var offset=CGSize.zero
    var pinch:CGFloat=1
    var watermark:String?

    private func label(_ text:String,at origin:CGPoint,in context:inout GraphicsContext,size:CGFloat=11) {
        let value=context.resolve(Text(verbatim:text).font(.system(size:size,weight:.medium)).foregroundColor(.white))
        let measured=value.measure(in:.init(width:210,height:size*2))
        let panel=CGRect(x:origin.x-measured.width/2-5,y:origin.y-measured.height/2-3,width:measured.width+10,height:measured.height+6)
        context.fill(Path(roundedRect:panel,cornerRadius:5),with:.color(.black.opacity(0.63)))
        context.draw(value,at:origin)
    }

    var body:some View {
        Canvas {context,size in
            let transform=MapProjection(camera,size,offset:offset,pinch:pinch)
            let corner=transform.pixel(raster.left,raster.top)
            let unit=transform.scale*CGFloat(raster.step)
            let bounds=CGRect(origin:.zero,size:size)
            context.fill(Path(bounds),with:.color(Color(red:0.085,green:0.117,blue:0.155)))
            context.draw(Image(decorative:image,scale:1).interpolation(.none),
                         in:CGRect(origin:corner,size:.init(width:CGFloat(raster.width)*unit,height:CGFloat(raster.height)*unit)))
            if grid {
                var lines=Path()
                let space=16*transform.scale
                if space>=5 {
                    let at=transform.pixel(0,0)
                    for x in stride(from:at.x.truncatingRemainder(dividingBy:space),through:size.width,by:space) {
                        lines.move(to:.init(x:x,y:0));lines.addLine(to:.init(x:x,y:size.height))
                    }
                    for y in stride(from:at.y.truncatingRemainder(dividingBy:space),through:size.height,by:space) {
                        lines.move(to:.init(x:0,y:y));lines.addLine(to:.init(x:size.width,y:y))
                    }
                    context.stroke(lines,with:.color(.black.opacity(0.33)),lineWidth:0.7)
                }
            }
            var occupied=[CGRect]()
            let visible=bounds.insetBy(dx:-6,dy:-6)
            for marker in markers {
                let at=transform.pixel(marker.x,marker.z)
                guard visible.contains(at) else {continue}
                let width:CGFloat=marker.kind>0 ? 8:11
                let dot=CGRect(x:at.x-width/2,y:at.y-width/2,width:width,height:width)
                let shade:Color=marker.kind == -3 ? .green:marker.kind==0 ? .orange:marker.kind<0 ? .cyan:Color(red:0.84,green:0.25,blue:0.36)
                context.fill(Path(ellipseIn:dot),with:.color(shade))
                context.stroke(Path(ellipseIn:dot),with:.color(.white),lineWidth:1.4)
                let region=CGRect(x:at.x-37,y:at.y-26,width:74,height:30)
                if !occupied.contains(where:{$0.intersects(region)}) {
                    occupied.append(region)
                    label(String(marker.name.prefix(15)),at:.init(x:at.x,y:at.y-18),in:&context)
                }
            }
            if labels {
                var used=Set<Int>()
                for y in stride(from:CGFloat(52),to:size.height-25,by:91) {
                    for x in stride(from:CGFloat(63),to:size.width-45,by:116) {
                        let location=CGPoint(x:x,y:y)
                        let (bx,bz)=transform.block(location)
                        let area=CGRect(x:x-42,y:y-13,width:84,height:26)
                        guard let (key,_,_)=raster.sample(x:bx,z:bz),let title=names[key],
                              !occupied.contains(where:{$0.intersects(area)}),used.insert(key).inserted else {continue}
                        occupied.append(area)
                        label(title,at:location,in:&context,size:12)
                    }
                }
            }
            let cross=transform.center
            var lines=Path()
            lines.move(to:.init(x:cross.x-6,y:cross.y));lines.addLine(to:.init(x:cross.x+6,y:cross.y))
            lines.move(to:.init(x:cross.x,y:cross.y-6));lines.addLine(to:.init(x:cross.x,y:cross.y+6))
            context.stroke(lines,with:.color(.black.opacity(0.5)),lineWidth:3)
            context.stroke(lines,with:.color(.white),lineWidth:1)
            if let selected {
                let at=transform.pixel(selected.x,selected.z)
                let ring=Path(ellipseIn:CGRect(x:at.x-9,y:at.y-9,width:18,height:18))
                context.stroke(ring,with:.color(.black.opacity(0.5)),lineWidth:4)
                context.stroke(ring,with:.color(.white),lineWidth:2)
            }
            let units=[1,2,5,10,20,50,100,200,500,1000,2000,5000,10000].last{CGFloat($0)*transform.scale<=105} ?? 1
            let length=CGFloat(units)*transform.scale
            var bar=Path()
            bar.move(to:.init(x:16,y:size.height-20))
            bar.addLine(to:.init(x:16,y:size.height-14))
            bar.addLine(to:.init(x:16+length,y:size.height-14))
            bar.addLine(to:.init(x:16+length,y:size.height-20))
            context.stroke(bar,with:.color(.black.opacity(0.52)),lineWidth:4)
            context.stroke(bar,with:.color(.white),lineWidth:2)
            label("\(units) 格",at:.init(x:16+max(22,length/2),y:size.height-33),in:&context)
            label("北 ↑",at:.init(x:size.width-29,y:22),in:&context)
            if let watermark {label(watermark,at:.init(x:size.width/2,y:size.height-26),in:&context,size:12)}
        }
    }
}

struct WorldMapCanvas:View {
    @ObservedObject var model:WorldExplorerModel
    @GestureState private var drag=CGSize.zero
    @GestureState private var scale:CGFloat=1
    @State private var hover:CGPoint?

    var body:some View {
        GeometryReader {box in
            let frame=MapProjection(model.camera,box.size,offset:drag,pinch:scale)
            ZStack(alignment:.topLeading) {
                Color(red:0.085,green:0.117,blue:0.155)
                if model.image == nil && model.busy {
                    ProgressView("正在绘制地图…").frame(maxWidth:.infinity,maxHeight:.infinity)
                }
                if let image=model.image,let raster=model.raster {
                    MapArtwork(camera:model.camera,image:image,raster:raster,markers:model.markers,
                               selected:model.selected,names:model.names,grid:model.grid,labels:model.labels,offset:drag,pinch:scale)
                    if let hover {
                        let (x,z)=frame.block(hover)
                        Text(hoverText(x,z,raster)).font(.system(size:11.5,weight:.medium,design:.monospaced))
                            .foregroundStyle(.white).padding(.horizontal,9).padding(.vertical,6)
                            .background(.black.opacity(0.65),in:RoundedRectangle(cornerRadius:7)).padding(10)
                            .allowsHitTesting(false)
                    }
                    if model.info?.saved == true,raster.loaded==0,!model.camera.overlay,!model.busy {
                        Text("这里没有已保存的区块。拖动地图，或前往出生点。").font(.callout)
                            .foregroundStyle(.white).padding(10).background(.black.opacity(0.58),in:Capsule())
                            .frame(maxWidth:.infinity,maxHeight:.infinity).allowsHitTesting(false)
                    }
                }
            }.contentShape(Rectangle()).clipped()
                .onContinuousHover {phase in
                    if case .active(let location)=phase {hover=location} else {hover=nil}
                }
                .gesture(DragGesture(minimumDistance:0).updating($drag){value,state,_ in state=value.translation}
                    .onEnded{value in
                        let normal=MapProjection(model.camera,box.size)
                        if hypot(value.translation.width,value.translation.height)<4 {
                            let (x,z)=normal.block(value.location)
                            if let pin=model.markers.first(where:{point in
                                let p=normal.pixel(point.x,point.z)
                                return hypot(p.x-value.location.x,p.y-value.location.y)<13
                            }) {model.pick(pin.x,pin.z,name:pin.name,y:pin.y)}
                            else {model.pick(x,z)}
                        } else {
                            let x=model.camera.x-Int((value.translation.width/normal.scale).rounded())
                            let z=model.camera.z-Int((value.translation.height/normal.scale).rounded())
                            model.camera.center(x,z)
                        }
                    })
                .simultaneousGesture(MagnificationGesture().updating($scale){v,state,_ in state=min(4,max(0.25,v))}
                    .onEnded{value in zoom(value>1 ? -1:1,at:hover,size:box.size)})
                .background(MapWheel {delta,point in zoom(delta,at:point,size:box.size)})
                .overlay(alignment:.bottomTrailing) {
                    HStack(spacing:4) {
                        IconAction(symbol:"minus",help:"缩小地图",size:30){zoom(1,at:nil,size:box.size)}
                            .disabled(model.camera.zoom>=6)
                        Text("×"+String(format:"%g",pow(2.0,Double(-model.camera.zoom))))
                            .font(.system(size:12,weight:.medium)).monospacedDigit()
                        IconAction(symbol:"plus",help:"放大地图",size:30){zoom(-1,at:nil,size:box.size)}
                            .disabled(model.camera.zoom <= -2)
                    }.padding(4).frosted(radius:10).padding(10)
                }
        }.clipShape(RoundedRectangle(cornerRadius:13))
            .accessibilityLabel("世界地图，可拖动平移、缩放或点击查看方块")
    }

    private func hoverText(_ x:Int,_ z:Int,_ raster:MapRaster)->String {
        var text="X \(x)  Z \(z)"
        if let (key,y,actual)=raster.sample(x:x,z:z) {
            if let y {text += "  Y "+String(y)}
            if let name=model.names[key] {text += " · "+name}
            if model.info?.saved == true && !actual {text += model.camera.overlay ? " · 预测":" · 未探索"}
        }
        return text
    }
    private func zoom(_ delta:Int,at point:CGPoint?,size:CGSize) {
        if model.automatic && delta<0 && model.camera.zoom == -2 {model.mode=1;return}
        let maxZoom=model.info?.saved == true ? 5:6
        let next=min(maxZoom,max(-2,model.camera.zoom+delta))
        guard next != model.camera.zoom else {return}
        let location=point ?? CGPoint(x:size.width/2,y:size.height/2)
        var camera=model.camera
        let before=MapProjection(camera,size).block(location)
        camera.zoom=next
        let after=MapProjection(camera,size).block(location)
        camera.center(camera.x+before.0-after.0,camera.z+before.1-after.1)
        model.camera=camera
    }
}

struct MapWheel:NSViewRepresentable {
    var zoom:(Int,CGPoint)->Void
    final class Wheel:NSView {
        var action:((Int,CGPoint)->Void)?
        private var observer:Any?
        private var delta:CGFloat=0
        override func hitTest(_ point:NSPoint)->NSView? {nil}
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let observer {NSEvent.removeMonitor(observer);self.observer=nil}
            guard window != nil else {return}
            observer=NSEvent.addLocalMonitorForEvents(matching:.scrollWheel) { [weak self] event in
                guard let self,let window=self.window,event.window===window else {return event}
                let at=self.convert(event.locationInWindow,from:nil)
                guard self.bounds.contains(at) else {return event}
                if event.phase == .began {self.delta=0}
                if !event.momentumPhase.isEmpty {return nil}
                self.delta += event.scrollingDeltaY
                if abs(self.delta)>=(event.hasPreciseScrollingDeltas ? 26:0.5) {
                    self.action?(self.delta>0 ? -1:1,CGPoint(x:at.x,y:self.bounds.height-at.y))
                    self.delta=0
                }
                return nil
            }
        }
        deinit {if let observer {NSEvent.removeMonitor(observer)}}
    }
    func makeNSView(context:Context)->Wheel {let view=Wheel();view.action=zoom;return view}
    func updateNSView(_ view:Wheel,context:Context) {view.action=zoom}
}

@MainActor enum ExplorerExport {
    static func png(_ image:CGImage,filename:String) throws -> Bool {
        let panel=NSSavePanel()
        panel.allowedContentTypes=[.png]
        panel.title=NativeText.localized("导出 PNG 图像")
        panel.nameFieldStringValue=filename+".png"
        guard panel.runModal() == .OK,let url=panel.url else {return false}
        let target=try ExclusiveFile(url)
        let data=NSMutableData()
        guard let destination=CGImageDestinationCreateWithData(data,UTType.png.identifier as CFString,1,nil) else {
            throw WorkbenchError("无法创建 PNG 编码器。")
        }
        CGImageDestinationAddImage(destination,image,nil)
        guard CGImageDestinationFinalize(destination) else {throw WorkbenchError("PNG 编码失败。")}
        try target.publish(data as Data)
        NSWorkspace.shared.activateFileViewerSelecting([url])
        return true
    }

    static func snapshot(_ model:WorldExplorerModel)->CGImage? {
        guard let image=model.image,let raster=model.raster else {return nil}
        let info=(model.info?.seed.map{"Seed "+$0+" · "} ?? "")+"X \(model.camera.x) Z \(model.camera.z)"
        let artwork=MapArtwork(camera:model.camera,image:image,raster:raster,markers:model.markers,
            selected:model.selected,names:model.names,grid:model.grid,labels:model.labels,watermark:model.watermark ? info:nil)
        let renderer=ImageRenderer(content:artwork.frame(width:1408,height:960))
        renderer.scale=1
        return renderer.cgImage
    }
}
