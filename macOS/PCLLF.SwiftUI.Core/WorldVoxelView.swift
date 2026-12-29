// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import simd

struct WorldVoxelView:View {
    @ObservedObject var model:WorldExplorerModel
    @ObservedObject var state:VoxelViewportState
    private var viewKey:String {
        let camera=model.camera
        let key=[camera.x,camera.z,camera.dimension,camera.y ?? model.top,state.radius,state.depth,state.reload,camera.refresh]
        return key.map(String.init).joined(separator:"/")+"-\(camera.overlay)-\(state.smooth)-\(state.textures)-\(state.exact)"
    }
    var body:some View {
        VStack(alignment:.leading,spacing:7) {
            VoxelViewport(state:state) {pick in
                guard let scene=state.renderer?.scene,!state.loading else {return}
                model.inspect(pick,in:scene)
            }
            if let scene=state.renderer?.scene,!state.loading {
                if let warning=state.vanilla?.message ?? scene.notice {
                    Label(warning,systemImage:"exclamationmark.triangle").font(.caption)
                        .foregroundStyle(.orange).fixedSize(horizontal:false,vertical:true)
                }
                if scene.projected>0 {
                    Text("预测区块按种子估算地表高度和材质，无法还原洞穴、建筑与模组地形。")
                        .font(.caption).opacity(0.84).fixedSize(horizontal:false,vertical:true)
                } else if let count=scene.generated,count>0 {
                    Label("原版 \(model.info?.version ?? "") · 已生成 \(count) 个区块",systemImage:"checkmark.seal")
                        .font(.caption).opacity(0.88).fixedSize(horizontal:false,vertical:true)
                }
            }
        }
        .task(id:viewKey) {
            var input=model.fields("scene")
            if state.textures || state.exact,let settings=model.source.assets {input.merge(settings){_,new in new}}
            input["exact"]=state.exact && model.info?.exactJava != nil
            await state.load(.worldPreview,input:input)
        }
        .onChange(of:state.pose.zoom) {zoom in
            if state.pose.freeEye==nil && model.automatic && zoom<0.6 {model.camera.zoom=(-2);model.mode=0;state.fit()}
        }
        .onChange(of:model.camera.dimension){_ in state.fit()}
        .background {
            if state.pose.freeEye != nil {
                FlightControls(reset:{state.fit()}) {movement in
                    guard let mesh=state.renderer?.scene.mesh else {return}
                    state.pose.fly(movement,extent:mesh.extent)
                    guard !state.loading,let pos=state.pose.freeEye else {return}
                    let edge=min(16,Float(mesh.width)*0.28)
                    if min(pos.x,pos.z,Float(mesh.width)-pos.x,Float(mesh.length)-pos.z)<edge {
                        model.camera.center(mesh.ox+Int(pos.x),mesh.oz+Int(pos.z))
                    }
                }
            }
        }
    }
}

struct WorldVoxelControls:View {
    @ObservedObject var model:WorldExplorerModel
    @ObservedObject var state:VoxelViewportState
    @State private var showSupport=false

    @ViewBuilder private var generation:some View {
        if let info=model.info,let java=info.exactJava {
            Toggle("用原版客户端生成区块",isOn:$state.exact)
            if state.exact {
                Text("仅使用本机已校验的 Java 版 \(info.version) 和 Java \(java)+。不加载模组或数据包，也不会写入存档。")
                    .font(.caption).opacity(0.86).fixedSize(horizontal:false,vertical:true)
                if let check=state.vanilla,let approval=check.approval,!check.missing.isEmpty {
                    Action(title:"查看并补齐支持文件",symbol:"arrow.down.circle"){showSupport=true}
                        .disabled(state.loading).popover(isPresented:$showSupport) {
                            VStack(alignment:.leading,spacing:12) {
                                Text("原版支持文件").font(.headline)
                                Text("将从下列官方站点下载所列文件，校验后存入启动器缓存。游戏目录中的文件会保留。")
                                    .font(.callout).fixedSize(horizontal:false,vertical:true)
                                ScrollView {
                                    VStack(alignment:.leading,spacing:6) {
                                        ForEach(check.missing,id:\.self) {path in
                                            Text(path).font(.system(size:11.5,design:.monospaced)).textSelection(.enabled)
                                        }
                                    }.frame(maxWidth:.infinity,alignment:.leading)
                                }.frame(height:min(238,CGFloat(check.missing.count)*38))
                                HStack {
                                    Action(title:"取消"){showSupport=false}
                                    Spacer()
                                    Action(title:"确认下载",prominent:true){showSupport=false;state.confirm(approval)}
                                }
                            }.frame(width:348).padding(16)
                        }
                }
            } else {
                Text("启用后可查看洞穴与建筑。首次生成需启动本机 Java，最多使用 1 GiB 堆内存。")
                    .font(.caption).opacity(0.82).fixedSize(horizontal:false,vertical:true)
            }
        }
    }
    var body:some View {
        Group {
            generation
            if model.source.assets != nil {
                Toggle(state.exact ? "原版材质与方块模型":"实例材质与方块模型",isOn:$state.textures)
            }
            Toggle("平滑光照",isOn:$state.smooth)
            Toggle("方向光照",isOn:$state.pose.light)
            Toggle("正交投影",isOn:$state.pose.orthographic).disabled(state.pose.freeEye != nil)
            if let mesh=state.renderer?.scene.mesh {
                Action(title:state.pose.freeEye == nil ? "自由飞行":"退出飞行",symbol:"paperplane"){
                    if state.pose.freeEye == nil {state.pose.enterFlight(mesh.extent)} else {state.fit()}
                }
                if let pos=state.pose.freeEye {
                    Text("X \(mesh.ox+Int(pos.x))  Y \(mesh.oy+Int(pos.y))  Z \(mesh.oz+Int(pos.z))")
                        .font(.system(size:11.5,design:.monospaced)).monospacedDigit()
                    Text("WASD 移动，Q / E 升降，Shift 加速。拖动改变视角。").font(.caption).opacity(0.85)
                }
            }
            Divider()
            Text("三维区域").font(.system(size:14,weight:.semibold))
            HStack {
                Text("范围")
                Picker("区域范围",selection:$state.radius) {
                    ForEach([1,2,3,4,5],id:\.self) {r in Text("\(r*2+1) × \(r*2+1) 区块").tag(r)}
                }.labelsHidden()
            }
            Text("向下显示 \(state.depth) 格").font(.caption)
            Slider(value:Binding(get:{Double(state.depth)},set:{state.depth=Int($0)}),in:4...128,step:4)
                .accessibilityLabel("地形深度")
            Text("移动一个区块").font(.system(size:13,weight:.medium))
            HStack(spacing:8) {
                move("arrow.left","向西",-16,0)
                move("arrow.up","向北",0,-16)
                move("arrow.down","向南",0,16)
                move("arrow.right","向东",16,0)
            }
            Text(state.status).font(.caption).fixedSize(horizontal:false,vertical:true)
            Text("拖动旋转，按住 Shift 拖动平移。滚轮或双指缩放，点击方块可查看坐标。")
                .font(.caption).opacity(0.82).fixedSize(horizontal:false,vertical:true)
        }
    }
    private func move(_ icon:String,_ title:String,_ x:Int,_ z:Int)->some View {
        IconAction(symbol:icon,help:title,size:35) {
            let current=model.camera
            model.camera.center(current.x+x,current.z+z)
        }.frosted(radius:9)
    }
}

// Keyboard input is owned by the active flight view only. Resigning focus,
// opening a text field or removing the view releases every held key.
struct FlightControls:NSViewRepresentable {
    let reset:()->Void
    let move:(SIMD3<Float>)->Void
    final class FlightView:NSView {
        var move:((SIMD3<Float>)->Void)?
        var reset:(()->Void)?
        private var held:Set<UInt16>=[]
        private var fast=false
        private var last=ProcessInfo.processInfo.systemUptime
        private var timer:Timer?
        override var acceptsFirstResponder:Bool {true}
        override func hitTest(_ point:NSPoint)->NSView? {nil}
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            releaseKeys()
            if window != nil {DispatchQueue.main.async{[weak self] in
                guard let self else {return}
                self.window?.makeFirstResponder(self)
            }}
        }
        override func resignFirstResponder()->Bool {releaseKeys();return true}
        override func keyDown(with event:NSEvent) {
            if event.keyCode==15,event.modifierFlags.intersection([.command,.option,.control]).isEmpty {
                releaseKeys();reset?();return
            }
            guard [0,1,2,12,13,14].contains(event.keyCode),
                  event.modifierFlags.intersection([.command,.option,.control]).isEmpty else {
                super.keyDown(with:event);return
            }
            fast=event.modifierFlags.contains(.shift)
            held.insert(event.keyCode)
            if timer == nil {
                last=ProcessInfo.processInfo.systemUptime-0.02
                step()
                let clock=Timer(timeInterval:1.0/45,repeats:true){ [weak self] _ in
                    MainActor.assumeIsolated {self?.step()}
                }
                timer=clock
                RunLoop.main.add(clock,forMode:.common)
            }
        }
        override func flagsChanged(with event:NSEvent) {fast=event.modifierFlags.contains(.shift)}
        override func keyUp(with event:NSEvent) {
            if held.remove(event.keyCode) == nil {super.keyUp(with:event)}
            if held.isEmpty {releaseKeys()}
        }
        private func step() {
            guard let window,window.isKeyWindow,window.firstResponder===self else {releaseKeys();return}
            let now=ProcessInfo.processInfo.systemUptime
            let elapsed=Float(min(0.06,max(0,now-last)))
            last=now
            func key(_ value:UInt16)->Float {held.contains(value) ? 1:0}
            let delta=SIMD3(key(2)-key(0),key(14)-key(12),key(13)-key(1))
            if delta != .zero {move?(simd_normalize(delta)*(fast ? 36:11)*elapsed)}
        }
        func releaseKeys() {held.removeAll();timer?.invalidate();timer=nil}
    }
    func makeNSView(context:Context)->FlightView {let view=FlightView();view.move=move;view.reset=reset;return view}
    func updateNSView(_ view:FlightView,context:Context) {view.move=move;view.reset=reset}
    static func dismantleNSView(_ view:FlightView,coordinator:()) {view.releaseKeys();view.move=nil;view.reset=nil}
}
