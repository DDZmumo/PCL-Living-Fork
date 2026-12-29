// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct SchematicMetalView:View {
    @Environment(\.workbench) private var style
    let model:SchematicModel
    let input:Parameters
    @ObservedObject var state:VoxelViewportState
    @State private var cut:Int?
    @State private var single=false
    @State private var expanded=false
    private var floor:Int {model.bottom ?? 0}
    private var ceiling:Int {model.top ?? 0}
    private var level:Int {cut ?? ceiling}
    private var taskID:String {"\(level)/\(single)/\(state.smooth)/\(state.textures)/\(state.reload)"}

    var body:some View {
        VStack(alignment:.leading,spacing:8) {
            HStack(spacing:5) {
                Text((model.dimensions ?? "")+" · "+NativeText.format("{0} 个方块",model.count.formatted()))
                    .font(.system(size:12.5,weight:.medium)).lineLimit(1)
                Spacer()
                IconAction(symbol:"cube",help:"正交投影",active:state.pose.orthographic,size:28){state.pose.orthographic.toggle()}
                IconAction(symbol:"sun.max",help:"方向光照",active:state.pose.light,size:28){state.pose.light.toggle()}
                IconAction(symbol:"square.and.arrow.up",help:"导出 PNG",size:28){state.export("Schematic")}
                    .disabled(state.loading || state.renderer == nil)
                IconAction(symbol:"arrow.up.left.and.arrow.down.right",help:"放大预览",size:28){expanded=true}
            }
            if expanded {Color.clear.frame(height:211)}
            else {VoxelViewport(state:state,compact:true).frame(height:211)}
            if floor<ceiling {SchematicSlice(first:floor,last:ceiling,level:$cut,single:$single)}
            Text(state.status.isEmpty ? NativeText.localized("拖动旋转，按住 Shift 拖动平移，双指缩放。"):state.status)
                .font(.caption).opacity(0.84).lineLimit(2).help(state.status)
        }
        .task(id:taskID) {
            var command=input
            if single {command["firstLayer"]=level}
            command["lastLayer"]=level
            await state.load(.schematicPreview,input:command)
        }
        .sheet(isPresented:$expanded) {
            SchematicInspector(model:model,state:state,cut:$cut,single:$single){expanded=false}
                .onDisappear {if state.pose.freeEye != nil {state.fit()}}
        }
    }
}

struct SchematicInspector:View {
    @Environment(\.workbench) private var style
    let model:SchematicModel
    @ObservedObject var state:VoxelViewportState
    @Binding var cut:Int?
    @Binding var single:Bool
    let dismiss:()->Void
    private var floor:Int {model.bottom ?? 0}
    private var ceiling:Int {model.top ?? 0}
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            HStack {
                Text(NativeText.localized("投影预览 · ")+(model.dimensions ?? "")).font(.system(size:18,weight:.semibold))
                Spacer()
                Action(title:"导出 PNG",symbol:"square.and.arrow.up"){state.export("Schematic")}
                    .disabled(state.loading || state.renderer==nil)
                Action(title:"完成"){dismiss()}.keyboardShortcut(.cancelAction)
            }
            VoxelViewport(state:state).background {
                if state.pose.freeEye != nil {
                    FlightControls(reset:{state.fit()}) {change in
                        guard let mesh=state.renderer?.scene.mesh else {return}
                        state.pose.fly(change,extent:mesh.extent)
                    }
                }
            }
            if floor<ceiling {SchematicSlice(first:floor,last:ceiling,level:$cut,single:$single)}
            HStack(spacing:14) {
                Toggle("客户端和模组材质",isOn:$state.textures)
                Toggle("平滑光照",isOn:$state.smooth)
                Toggle("方向光照",isOn:$state.pose.light)
                Toggle("正交投影",isOn:$state.pose.orthographic).disabled(state.pose.freeEye != nil)
                if let mesh=state.renderer?.scene.mesh {
                    Action(title:state.pose.freeEye == nil ? "自由飞行":"退出飞行") {
                        if state.pose.freeEye == nil {state.pose.enterFlight(mesh.extent)} else {state.fit()}
                    }
                }
            }.toggleStyle(WorkbenchCheckBox())
            Text(state.pose.freeEye == nil ? state.status+NativeText.localized(" · 左键旋转，右键平移，滚轮或双指缩放。"):
                NativeText.localized("WASD 移动，Q / E 升降，Shift 加速，R 复位。")).font(.caption).opacity(0.82)
        }.padding(16).frame(width:846,height:606)
            .background(style.paper).foregroundStyle(style.ink)
            .environment(\.colorScheme,style.dark ? .dark:.light)
    }
}

private struct SchematicSlice:View {
    let first,last:Int
    @Binding var level:Int?
    @Binding var single:Bool
    var body:some View {
        HStack(spacing:8) {
            Text("Y \(level ?? last)").font(.system(size:12,design:.monospaced)).frame(minWidth:46,alignment:.leading)
            Slider(value:Binding(get:{Double(level ?? last)},set:{level=Int($0)}),in:Double(first)...Double(last),step:1)
                .accessibilityLabel("投影高度切片")
            Toggle("仅此层",isOn:$single).toggleStyle(WorkbenchCheckBox()).font(.callout)
            IconAction(symbol:"square.3.layers.3d",help:"显示全部层",size:27){level=nil;single=false}
        }
    }
}

extension VoxelScene.Packet {
    func tile(_ index:Int)->CGImage? {
        guard index>0,index<textures,index<2048,atlas.count>=1024*(index+1) else {return nil}
        return MapRaster.bitmap(atlas.subdata(in:(index*1024)..<(index*1024+1024)),width:16,height:16)
    }
}
