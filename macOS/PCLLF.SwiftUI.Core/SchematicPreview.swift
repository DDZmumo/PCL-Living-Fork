// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct SchematicModel:Decodable {
    let info:String
    let dimensions,warning:String?
    let count,scale:Int
    let palette:[Material]
    let voxels:[Int]
    var bottom,top:Int?

    struct Material:Decodable {
        let name:String
        let count:Int
        // Used when a state has no matching local texture.
        var color:Color {
            let colors:[(String,UInt32)] = [
                ("grass",0x80ac50),("leaves",0x5c9149),("water",0x5497de),("glass",0x93cdd4),
                ("sand",0xe1d295),("snow",0xe6f4fc),("dirt",0x946449),("quartz",0xe9e0d5),
                ("brick",0xaa5a48),("copper",0xc47c54),("dark_oak",0x654932),("birch",0xe6ce92),
                ("cherry",0xe7b2ad),("planks",0xc59257),("log",0x855f40),("deepslate",0x535766),
                ("stone",0x999fa5),("gold",0xf4c942),("iron",0xcad1d8),("black",0x333546),
                ("red",0xd05b4e),("blue",0x476cb2),("white",0xebe9df),("green",0x649661)
            ]
            if let value = colors.first(where:{name.contains($0.0)})?.1 {
                return Color(red:Double(value>>16)/255,green:Double((value>>8)&255)/255,blue:Double(value&255)/255)
            }
            let hue = name.utf8.reduce(0){($0*31+Int($1))%360}
            return Color(hue:Double(hue)/360,saturation:0.3,brightness:0.82)
        }
    }
}

struct SchematicPreview:View {
    @EnvironmentObject private var store:WorkbenchStore
    let scope:LocalScope
    let entry:ManagedEntry
    @State private var model:SchematicModel?
    @State private var issue:String?
    @State private var retry = 0

    var body:some View {
        Group {
            if let model {SchematicContents(model:model,input:scope.input.merging(entry.selection){_,new in new})}
            else if store.preview {Text(entry.info)}
            else {DownloadStatus(message:"正在解析投影…",error:issue){retry += 1}}
        }.task(id:retry) {
            guard !store.preview,scope.current(store) else {return}
            issue = nil
            do {
                let input = scope.input.merging(entry.selection){_,new in new}
                let loaded:SchematicModel = try await Core.call(.schematicPreview,input)
                guard !Task.isCancelled,scope.current(store) else {return}
                model = loaded
            } catch where Task.isCancelled {return}
            catch {issue = error.localizedDescription}
        }
    }
}

struct SchematicContents:View {
    let model:SchematicModel
    var input:Parameters?
    @StateObject private var gpu=VoxelViewportState()
    @State private var simple=false
    @State private var tab = 0
    @State private var angle = 0
    @State private var top = false
    @State private var filter = ""
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            WorkbenchSegments(title:"投影",selection:$tab,entries:[
                (0,"预览"),(1,"材料 (\(model.palette.count))"),(2,"详细信息")])
            if tab == 0 {
                if let warning = model.warning {
                    Text(warning).foregroundStyle(.secondary)
                    Text(verbatim:model.info).textSelection(.enabled)
                } else if let input,!simple {
                    SchematicMetalView(model:model,input:input,state:gpu)
                    if gpu.failure != nil {Action(title:"使用简化视图"){simple=true}}
                } else {
                    HStack {
                        Text([model.dimensions,"\(model.count.formatted()) 个方块"].compactMap{$0}.joined(separator:" · "))
                            .font(.callout).lineLimit(2)
                        Spacer()
                        IconAction(symbol:"rotate.left",help:"向左旋转",size:28){angle = (angle+3)%4}
                        IconAction(symbol:"rotate.right",help:"向右旋转",size:28){angle = (angle+1)%4}
                        IconAction(symbol:"square.3.layers.3d",help:top ? "立体视图":"俯视图",active:top,size:28){top.toggle()}
                    }
                    SchematicDrawing(model:model,angle:angle,top:top)
                        .frame(height:228).background(Color.primary.opacity(0.055),in:RoundedRectangle(cornerRadius:10))
                        .clipShape(RoundedRectangle(cornerRadius:10))
                        .accessibilityLabel("投影预览，\(model.count) 个方块")
                        .gesture(DragGesture(minimumDistance:18).onEnded {drag in
                            if abs(drag.translation.width)>abs(drag.translation.height) {
                                angle = (angle+(drag.translation.width > 0 ? 1:3))%4
                            }
                        })
                    Text(model.scale>1 ? "按 \(model.scale) 格合并显示，材料数量按原始投影统计。":"左右拖动旋转。方块按材质示意色显示。")
                        .font(.caption).foregroundStyle(.secondary)
                }
            } else if tab == 1 {
                TextField("搜索方块名称或 ID",text:$filter).glassInput()
                let labels=SchematicMaterialRow.index(gpu.renderer?.scene.mesh.states ?? [])
                let matches = model.palette.filter{filter.isEmpty || $0.name.localizedCaseInsensitiveContains(filter) ||
                    labels[$0.name]?.label.localizedCaseInsensitiveContains(filter)==true}
                if matches.isEmpty {Text("没有匹配的材料").foregroundStyle(.secondary)}
                LazyVGrid(columns:[GridItem(.adaptive(minimum:200),spacing:12)],alignment:.leading,spacing:8) {
                    ForEach(matches,id:\.name) {item in
                        SchematicMaterialRow(item:item,state:labels[item.name],mesh:gpu.renderer?.scene.mesh,
                                             textures:gpu.textures)
                    }
                }
                .task {
                    // Switching tabs can cancel the first scene's render task.
                    // Still fetch the material index for a direct list visit.
                    if let input,gpu.renderer==nil,gpu.failure==nil,model.warning==nil,!simple {
                        await gpu.load(.schematicPreview,input:input)
                    }
                }
            } else {
                Text(verbatim:model.info).font(.callout).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
            }
        }
    }
}

struct SchematicMaterialRow:View {
    @Environment(\.workbench) private var style
    let item:SchematicModel.Material
    let state:VoxelScene.Material?
    let mesh:VoxelScene.Packet?
    let textures:Bool

    // Count by block ID, preferring a textured orientation for the thumbnail.
    static func index(_ states:[VoxelScene.Material])->[String:VoxelScene.Material] {
        Dictionary(states.map{($0.name,$0)},uniquingKeysWith:{first,next in first.textured ? first:next})
    }
    static func missing(_ state:VoxelScene.Material?,textures:Bool)->Bool {
        textures && state?.textured==false
    }
    var body:some View {
        let absent=Self.missing(state,textures:textures)
        let reason=NativeText.localized("没有找到对应材质，预览以示意色显示。")
        let label=state?.label ?? (item.name.hasPrefix("minecraft:") ? String(item.name.dropFirst(10)):item.name)
        HStack(spacing:8) {
            if let state,state.textured,let sprite=mesh?.tile(state.tile) {
                Image(decorative:sprite,scale:1).resizable().interpolation(.none).frame(width:24,height:24)
            } else {
                RoundedRectangle(cornerRadius:4).fill(item.color).frame(width:24,height:24)
                    .overlay {if absent {Image(systemName:"questionmark").font(.caption.bold()).foregroundStyle(.white).shadow(radius:1)}}
            }
            Text(verbatim:label).font(.callout).textSelection(.enabled).lineLimit(1)
                .truncationMode(.tail).frame(maxWidth:.infinity,alignment:.leading)
            Text(item.count.formatted()).monospacedDigit()
            IconAction(symbol:"doc.on.doc",help:"复制方块 ID",size:24){copyText(item.name)}
        }
        .foregroundStyle(absent ? (style.dark ? Color(red:1,green:0.54,blue:0.5):Color(red:0.77,green:0.17,blue:0.11)):style.ink)
        .frame(minHeight:28)
        .padding(.horizontal,4).padding(.vertical,1)
        .help(absent ? item.name+"\n"+reason:item.name)
        .accessibilityHint(absent ? reason:"")
    }
}

// Orthographic projection of actual block coordinates. Only draw exposed faces,
// working from the farthest grid plane towards the camera.
private struct SchematicDrawing:View {
    struct Block:Hashable {let x,y,z:Int}
    let model:SchematicModel
    let angle:Int
    let top:Bool
    var body:some View {
        Canvas(rendersAsynchronously:true) {context,size in
            let values = model.voxels
            var grid:[Block:Int] = [:]
            for index in stride(from:0,to:values.count-3,by:4) {
                var x = values[index],z = values[index+2]
                for _ in 0..<angle {(x,z) = (-z-1,x)}
                let b = Block(x:x,y:values[index+1],z:z)
                grid[b] = values[index+3]
            }
            guard !grid.isEmpty else {return}
            let colors = model.palette.map(\.color)
            let blocks = grid.keys.sorted {a,b in
                top ? a.y < b.y : a.x+a.y+a.z < b.x+b.y+b.z
            }
            func point(_ x:Int,_ y:Int,_ z:Int)->CGPoint {
                if top {return CGPoint(x:x,y:z)}
                return CGPoint(x:CGFloat(x-z)*0.8660254,y:CGFloat(x+z)*0.5-CGFloat(y))
            }
            var bounds = CGRect.null
            for b in blocks {
                let p = point(b.x,b.y,b.z)
                let rect = top ? CGRect(x:p.x,y:p.y,width:1,height:1) :
                    CGRect(x:p.x-0.8660254,y:p.y-1,width:1.7320508,height:2)
                bounds = bounds.union(rect)
            }
            let zoom = min((size.width-28)/bounds.width,(size.height-28)/bounds.height)
            guard zoom.isFinite,zoom>0 else {return}
            context.translateBy(x:size.width/2,y:size.height/2)
            context.scaleBy(x:zoom,y:zoom)
            context.translateBy(x:-bounds.midX,y:-bounds.midY)
            for b in blocks {
                guard let index = grid[b], colors.indices.contains(index) else {continue}
                let color = colors[index]
                let x=b.x,y=b.y,z=b.z
                func face(_ corners:[CGPoint],shade:Double) {
                    var path = Path()
                    path.addLines(corners)
                    path.closeSubpath()
                    context.fill(path,with:.color(color))
                    if shade>0 {context.fill(path,with:.color(.black.opacity(shade)))}
                    context.stroke(path,with:.color(.black.opacity(0.15)),lineWidth:min(0.045,0.6/zoom))
                }
                if grid[Block(x:x,y:y+1,z:z)] == nil {
                    face([point(x,y+1,z),point(x+1,y+1,z),point(x+1,y+1,z+1),point(x,y+1,z+1)],shade:0)
                }
                if !top && grid[Block(x:x+1,y:y,z:z)] == nil {
                    face([point(x+1,y,z),point(x+1,y,z+1),point(x+1,y+1,z+1),point(x+1,y+1,z)],shade:0.32)
                }
                if !top && grid[Block(x:x,y:y,z:z+1)] == nil {
                    face([point(x,y,z+1),point(x+1,y,z+1),point(x+1,y+1,z+1),point(x,y+1,z+1)],shade:0.16)
                }
            }
        }
    }
}
