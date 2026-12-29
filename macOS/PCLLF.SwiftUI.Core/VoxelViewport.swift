// SPDX-License-Identifier: MPL-2.0
import MetalKit
import SwiftUI

struct VanillaCheck:Decodable {
    let ready:Bool
    let message:String?
    let missing:[String]
    let approval:String?
}

@MainActor final class VoxelViewportState:ObservableObject {
    @Published private(set) var renderer:VoxelRenderer?
    @Published var pose=VoxelPose()
    @Published private(set) var loading=false
    @Published var failure:String?
    @Published var smooth=true
    @Published var textures=true
    @Published var depth=40
    @Published var radius=3
    @Published var reload=0
    @Published var exact=false
    @Published private(set) var vanilla:VanillaCheck?
    @Published private(set) var progress:String?
    private var approval:String?
    private var request=UUID()

    func confirm(_ expected:String) {
        guard exact,!loading,expected==vanilla?.approval else {return}
        approval=expected
        reload += 1
    }

    func load(_ command:Operation,input:Parameters,reset:Bool=false) async {
        let run=UUID()
        request=run
        loading=true
        failure=nil
        progress=nil
        let confirmed=approval
        approval=nil
        let useVanilla=input["exact"] as? Bool == true
        if !useVanilla {vanilla=nil}
        let update:@Sendable (String,Double)->Void = { [weak self] title,_ in
            Task { @MainActor in
                guard let self,self.request==run,self.loading else {return}
                self.progress=title
            }
        }
        defer {if request==run {loading=false;progress=nil}}
        var parameters=input
        parameters["action"]="scene"
        parameters["lighting"]=smooth
        parameters["textures"]=textures
        parameters["depth"]=depth
        parameters["radius"]=radius
        do {
            try await Task.sleep(for:.milliseconds(140))
            if useVanilla {
                progress="正在检查原版客户端和 Java…"
                var check=parameters
                check["action"]=confirmed==nil ? "inspectVanilla":"installVanillaSupport"
                check["confirmed"]=confirmed != nil
                check["approval"]=confirmed
                let result:VanillaCheck=try await Core.call(.worldPreview,check,report:update)
                guard !Task.isCancelled,request==run else {return}
                vanilla=result
                parameters["exact"]=result.ready
                if !result.ready {
                    progress=nil
                    if (parameters["dimension"] as? Int) == -1 {
                        throw WorkbenchError(result.message ?? "下界预览需要原版客户端。")
                    }
                }
            }
            let scene:VoxelScene=try await Core.call(command,parameters,report:update)
            try Task.checkCancellation()
            let prepared=try await Task.detached(priority:.userInitiated){try VoxelRenderer(scene)}.value
            guard !Task.isCancelled,request==run else {return}
            if let eye=pose.freeEye,let previous=renderer?.scene.mesh {
                let next=scene.mesh
                let change=SIMD3(Float(previous.ox-next.ox),Float(previous.oy-next.oy),Float(previous.oz-next.oz))
                let shifted=eye+change
                if shifted.x>=0,shifted.z>=0,shifted.x<next.extent.x,shifted.z<next.extent.z {
                    pose.freeEye=shifted
                } else {pose.enterFlight(next.extent)}
            }
            renderer=prepared
            if reset {pose=VoxelPose()} else {pose.selection=nil}
        } catch where Task.isCancelled {}
        catch {
            guard request==run else {return}
            renderer=nil
            failure=error.localizedDescription
        }
    }

    var status:String {
        guard let scene=renderer?.scene else {return ""}
        let mesh=scene.mesh
        var values=[NativeText.format("{0} 个方块",mesh.blocks.formatted())]
        if scene.actual>0 {values.append(NativeText.format("存档 {0} 区块",scene.actual))}
        if let count=scene.generated,count>0 {
            values.append(NativeText.format("原版生成 {0} 区块",count))
            if let hits=scene.cacheHits,hits>0 {values.append(NativeText.format("缓存命中 {0} 区块",hits))}
        }
        if scene.projected>0 {values.append(NativeText.format("种子预测 {0} 区块",scene.projected))}
        if scene.skipped>0 {values.append(NativeText.format("跳过 {0} 个损坏区块",scene.skipped))}
        let exact=mesh.states.filter(\.textured).count
        if exact>0 {values.append(NativeText.format("已读取 {0} 种状态的贴图",exact))}
        if exact<mesh.states.count {values.append(NativeText.localized("缺少的贴图以材料色显示"))}
        if mesh.limited {values.append(NativeText.localized("部分资源无法读取"))}
        return values.joined(separator:" · ")
    }
    func fit() {
        let old=pose
        pose=VoxelPose()
        pose.light=old.light
        pose.orthographic=old.orthographic
    }
    func export(_ title:String) {
        guard let renderer,!loading else {return}
        do {_ = try ExplorerExport.png(renderer.snapshot(pose),filename:title)}
        catch {failure=error.localizedDescription}
    }
}

private final class VoxelLayer:NSView {
    var renderer:VoxelRenderer?
    var pose=VoxelPose()
    var fail:((String)->Void)?
    override func makeBackingLayer()->CALayer {
        let surface=CAMetalLayer()
        surface.pixelFormat = .bgra8Unorm
        surface.framebufferOnly=true
        surface.maximumDrawableCount=2
        surface.isOpaque=true
        return surface
    }
    override func hitTest(_ point:NSPoint)->NSView? {nil}
    override var wantsUpdateLayer:Bool {true}
    override func viewDidChangeBackingProperties() {super.viewDidChangeBackingProperties();needsDisplay=true}
    override func updateLayer() {
        guard let renderer,let surface=layer as? CAMetalLayer,bounds.width>1,bounds.height>1 else {return}
        if surface.device !== renderer.device {surface.device=renderer.device}
        let dpi=min(window?.backingScaleFactor ?? 1,2400/max(bounds.width,bounds.height))
        let size=CGSize(width:(bounds.width*dpi).rounded(),height:(bounds.height*dpi).rounded())
        if surface.drawableSize != size {surface.drawableSize=size}
        guard let frame=surface.nextDrawable() else {return}
        do {try renderer.render(frame.texture,pose:pose,present:frame)}
        catch {fail?(error.localizedDescription)}
    }
}

private struct NativeVoxelView:NSViewRepresentable,Animatable {
    let renderer:VoxelRenderer
    var pose:VoxelPose
    let fail:(String)->Void
    var animatableData:AnimatablePair<Float,AnimatablePair<Float,Float>> {
        get {.init(pose.yaw,.init(pose.pitch,pose.zoom))}
        set {pose.yaw=newValue.first;pose.pitch=newValue.second.first;pose.zoom=newValue.second.second}
    }
    func makeNSView(context:Context)->VoxelLayer {
        let view=VoxelLayer()
        view.wantsLayer=true
        view.layerContentsRedrawPolicy = .duringViewResize
        return view
    }
    func updateNSView(_ view:VoxelLayer,context:Context) {
        guard view.renderer !== renderer || view.pose != pose else {return}
        view.renderer=renderer
        view.pose=pose
        view.fail=fail
        view.needsDisplay=true
    }
}

// Keep live camera motion on the Metal layer. Once the view settles, render a
// supersampled Metal frame at the same aspect ratio for macOS compositing,
// including offscreen windows where a drawable may never become available.
private struct SettledVoxelFrame:View {
    struct Frame:Equatable {
        let object:ObjectIdentifier
        let pose:VoxelPose
        let size:CGSize
    }
    let renderer:VoxelRenderer
    let pose:VoxelPose
    let size:CGSize
    let fail:(String)->Void
    @State private var resolved:Frame?
    @State private var image:CGImage?
    var body:some View {
        let frame=Frame(object:ObjectIdentifier(renderer),pose:pose,size:size)
        Color.clear.overlay {
            if resolved==frame,let image {
                Image(decorative:image,scale:1).resizable().interpolation(.high)
            }
        }.allowsHitTesting(false)
        .task(id:frame) {
            guard size.width>1,size.height>1 else {return}
            do {
                try await Task.sleep(for:.milliseconds(160))
                let multiplier=min(2.0,2048/max(size.width,size.height))
                let width=max(1,Int((size.width*multiplier).rounded()))
                let height=max(1,Int((size.height*multiplier).rounded()))
                let output=try renderer.snapshot(pose,width:width,height:height,retainPicking:true)
                try Task.checkCancellation()
                image=output
                resolved=frame
            } catch is CancellationError {}
            catch {fail(error.localizedDescription)}
        }
    }
}

struct VoxelViewport:View {
    @Environment(\.workbench) private var style
    @ObservedObject var state:VoxelViewportState
    var compact=false
    var selected:((VoxelPick)->Void)?
    @State private var dragStart:VoxelPose?
    @State private var zoomStart:Float?
    @State private var panning=false

    private func updateDrag(_ value:DragGesture.Value,size:CGSize,renderer:VoxelRenderer) {
        if dragStart == nil {
            dragStart=state.pose
            panning=NSEvent.modifierFlags.contains(.shift) || state.pose.top
        }
        guard let initial=dragStart else {return}
        var pose=initial
        let dx=Float(value.translation.width),dy=Float(value.translation.height)
        if panning {
            let sizeFactor=simd_length(renderer.scene.mesh.extent)/(max(0.05,pose.zoom)*Float(max(1,min(size.height,size.width))))
            if pose.freeEye != nil {pose.fly(SIMD3(-dx,dy,0)*sizeFactor,extent:renderer.scene.mesh.extent)}
            else {pose.pan=initial.pan+SIMD2(-dx,dy)*sizeFactor}
        } else {
            pose.yaw=initial.yaw+dx*0.009
            pose.pitch=max(-1.55,min(1.55,initial.pitch+dy*0.008))
        }
        state.pose=pose
    }
    private func zoom(_ value:Float) {state.pose.zoom=min(30,max(0.22,value))}
    private func hit(_ point:CGPoint,size:CGSize,renderer:VoxelRenderer) {
        let pick=renderer.pick(u:point.x/size.width,v:point.y/size.height)
        state.pose.selection=pick
        if let pick {selected?(pick)}
    }
    @ViewBuilder private var overlay:some View {
        if let pick=state.pose.selection,let mesh=state.renderer?.scene.mesh,mesh.states.indices.contains(pick.state) {
            let value=mesh.states[pick.state]
            VStack(alignment:.leading,spacing:3) {
                Text(value.label).font(.system(size:13,weight:.semibold)).lineLimit(1)
                Text("X \(pick.x)  Y \(pick.y)  Z \(pick.z)").font(.system(size:11.5,design:.monospaced))
                if !compact,let properties=value.properties,!properties.isEmpty {
                    Text(properties).font(.system(size:11)).lineLimit(2)
                }
            }.frame(maxWidth:250,alignment:.leading).fixedSize(horizontal:true,vertical:false)
                .foregroundStyle(.white).padding(10).background(.black.opacity(0.66),in:RoundedRectangle(cornerRadius:9))
                .padding(9).allowsHitTesting(false)
        }
    }

    var body:some View {
        ZStack(alignment:.topLeading) {
            Color(red:0.079,green:0.115,blue:0.169)
            if let renderer=state.renderer {
                GeometryReader {box in
                    NativeVoxelView(renderer:renderer,pose:state.pose,fail:{message in
                        DispatchQueue.main.async {state.failure=message}
                    }).allowsHitTesting(false)
                    SettledVoxelFrame(renderer:renderer,pose:state.pose,size:box.size){state.failure=$0}
                    Color.clear.contentShape(Rectangle())
                        .gesture(DragGesture(minimumDistance:0).onChanged {value in
                            guard hypot(value.translation.width,value.translation.height)>3 else {return}
                            updateDrag(value,size:box.size,renderer:renderer)
                        }.onEnded {value in
                            if dragStart == nil {hit(value.location,size:box.size,renderer:renderer)}
                            dragStart=nil
                        })
                        .simultaneousGesture(MagnificationGesture().onChanged {value in
                            if zoomStart == nil {zoomStart=state.pose.zoom}
                            zoom((zoomStart ?? 1)*Float(value))
                        }.onEnded{_ in zoomStart=nil})
                        .background(MapWheel {direction,_ in zoom(state.pose.zoom*(direction<0 ? 1.15:1/1.15))})
                        .background(VoxelSecondaryDrag {delta in
                            let extent=renderer.scene.mesh.extent
                            let sizeFactor=simd_length(extent)/(state.pose.zoom*Float(max(1,min(box.size.width,box.size.height))))
                            if state.pose.freeEye != nil {
                                state.pose.fly(SIMD3(-Float(delta.width),Float(delta.height),0)*sizeFactor,extent:extent)
                            } else {
                                state.pose.pan += SIMD2(-Float(delta.width),Float(delta.height))*sizeFactor
                            }
                        })
                }
                overlay
                controls.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.bottomTrailing).padding(8)
            }
            if state.loading {
                HStack {
                    ProgressView().controlSize(.small)
                    Text(state.progress ?? "正在读取方块和材质…").font(.callout)
                    if state.exact {Action(title:"取消"){state.exact=false}}
                }.padding(12).frosted(radius:10).frame(maxWidth:.infinity,maxHeight:.infinity)
            } else if let message=state.failure {
                VStack(spacing:12) {
                    Text(message).font(.callout).fixedSize(horizontal:false,vertical:true).multilineTextAlignment(.center)
                    Action(title:"重试"){state.reload += 1}
                }.padding(14).frosted(radius:12).padding(18).frame(maxWidth:.infinity,maxHeight:.infinity)
            }
        }.clipShape(RoundedRectangle(cornerRadius:12))
            .accessibilityLabel("三维方块预览。拖动旋转，按住 Shift 拖动平移，滚轮或双指缩放，点击查看方块。")
    }
    private var controls:some View {
        HStack(spacing:2) {
            IconAction(symbol:"rotate.left",help:"向左旋转",size:28) {
                withAnimation(style.spring) {state.pose.top=false;state.pose.yaw -= .pi/4}
            }
            IconAction(symbol:"rotate.right",help:"向右旋转",size:28) {
                withAnimation(style.spring) {state.pose.top=false;state.pose.yaw += .pi/4}
            }
            IconAction(symbol:"square.3.layers.3d",help:"俯视图",active:state.pose.top,size:28){
                state.pose.freeEye=nil;state.pose.top.toggle()
            }
            IconAction(symbol:"minus",help:"缩小",size:28){withAnimation(style.spring){zoom(state.pose.zoom/1.25)}}
            IconAction(symbol:"scope",help:"复位相机",size:28){withAnimation(style.spring){state.fit()}}
            IconAction(symbol:"plus",help:"放大",size:28){withAnimation(style.spring){zoom(state.pose.zoom*1.25)}}
        }.padding(4).frosted(radius:10)
    }
}

// Capture only a secondary drag that started inside this renderer's own window.
private struct VoxelSecondaryDrag:NSViewRepresentable {
    let pan:(CGSize)->Void
    final class Track:NSView {
        var action:((CGSize)->Void)?
        private var token:Any?
        private var last:NSPoint?
        override func hitTest(_ point:NSPoint)->NSView? {nil}
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            stop()
            guard window != nil else {return}
            token=NSEvent.addLocalMonitorForEvents(matching:[.rightMouseDown,.rightMouseDragged,.rightMouseUp]) { [weak self] event in
                guard let self,let window=self.window,event.window===window else {return event}
                let position=self.convert(event.locationInWindow,from:nil)
                if event.type == .rightMouseDown {
                    self.last=self.bounds.contains(position) ? position:nil
                    return self.last == nil ? event:nil
                }
                guard let last=self.last else {return event}
                if event.type == .rightMouseUp {self.last=nil;return nil}
                self.action?(.init(width:position.x-last.x,height:last.y-position.y))
                self.last=position
                return nil
            }
        }
        func stop() {if let token {NSEvent.removeMonitor(token)};token=nil;last=nil}
        deinit {if let token {NSEvent.removeMonitor(token)}}
    }
    func makeNSView(context:Context)->Track {let view=Track();view.action=pan;return view}
    func updateNSView(_ view:Track,context:Context) {view.action=pan}
    static func dismantleNSView(_ view:Track,coordinator:()) {view.stop();view.action=nil}
}
