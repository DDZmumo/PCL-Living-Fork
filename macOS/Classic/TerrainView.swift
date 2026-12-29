// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import SceneKit

// A read-only height-field mesh, with no material or geometry from the client.
struct ReliefView:NSViewRepresentable {
    let map:TerrainMap
    static func mesh(_ map:TerrainMap) -> SCNGeometry {
        let w = map.area.side, step = w > 256 ? 2 : 1, n = w/step
        let mid = CGFloat(map.minimum+map.maximum)/2
        let scale = min(1/CGFloat(w),0.62/CGFloat(max(1,map.maximum-map.minimum)))
        let linear:[Float] = (0..<256).map { value in
            let channel = Float(value)/255
            return channel <= 0.04045 ? channel/12.92 : pow((channel+0.055)/1.055,2.4)
        }
        var vertices = [SCNVector3](),colors = [Float](),indices = [UInt32]()
        vertices.reserveCapacity(n*n)
        colors.reserveCapacity(n*n*4)
        indices.reserveCapacity(6*n*n)
        for z in 0..<n {
            for x in 0..<n {
                let p = (z*w+x)*step
                let h = map.heights[p]
                let y:CGFloat = h == TerrainMap.missing ? 0 : (CGFloat(h)-mid)*scale
                vertices.append(SCNVector3(CGFloat(x)/CGFloat(n)-0.5,y,CGFloat(z)/CGFloat(n)-0.5))
                colors.append(linear[Int(map.colors[p*4])])
                colors.append(linear[Int(map.colors[p*4+1])])
                colors.append(linear[Int(map.colors[p*4+2])])
                colors.append(1)
                if x+1 < n && z+1 < n && h != TerrainMap.missing && map.heights[p+step] != TerrainMap.missing &&
                    map.heights[p+step*w] != TerrainMap.missing && map.heights[p+step*w+step] != TerrainMap.missing {
                    let a = UInt32(z*n+x), b = a+1, c = a + UInt32(n), d = c+1
                    indices += [a,c,b,b,c,d]
                }
            }
        }
        let src = SCNGeometrySource(vertices:vertices)
        let tint = SCNGeometrySource(data:colors.withUnsafeBytes {Data($0)},semantic:.color,vectorCount:vertices.count,
            usesFloatComponents:true,componentsPerVector:4,bytesPerComponent:4,dataOffset:0,dataStride:16)
        let element = SCNGeometryElement(indices:indices,primitiveType:.triangles)
        let result = SCNGeometry(sources:[src,tint],elements:[element])
        let material = SCNMaterial()
        material.lightingModel = .constant
        material.isDoubleSided = true
        material.diffuse.contents = NSColor.white
        result.materials = [material]
        return result
    }
    static func viewer(_ map:TerrainMap,frame:NSRect = .zero) -> SCNView {
        let view = SCNView(frame:frame)
        view.backgroundColor = NSColor(red:0.06,green:0.12,blue:0.20,alpha:1)
        view.preferredFramesPerSecond = 30
        view.antialiasingMode = .multisampling2X
        let scene = SCNScene()
        scene.background.contents = view.backgroundColor
        let land = SCNNode(geometry:Self.mesh(map))
        scene.rootNode.addChildNode(land)
        let camera = SCNNode()
        camera.camera = SCNCamera()
        camera.camera?.zNear = 0.01
        camera.camera?.zFar = 100
        camera.camera?.fieldOfView = 52
        camera.position = SCNVector3(0.82,1.02,1.29)
        camera.look(at:SCNVector3Zero)
        scene.rootNode.addChildNode(camera)
        view.scene = scene
        view.pointOfView = camera
        view.allowsCameraControl = true
        view.defaultCameraController.interactionMode = .orbitTurntable
        view.defaultCameraController.automaticTarget = false
        view.defaultCameraController.target = SCNVector3Zero
        return view
    }
    func makeNSView(context:Context) -> SCNView { Self.viewer(map) }
    func updateNSView(_ view:SCNView,context:Context) {}
    static func dismantleNSView(_ view:SCNView,coordinator:()) {
        view.scene = nil
    }
}

struct TerrainSheet:View {
    @Environment(\.dismiss) private var dismiss
    @Environment(\.colorScheme) private var scheme
    let world:World
    @State private var relief = false
    @State private var area = WorldSquare()
    @State private var home = WorldSquare()
    @State private var ready = false
    @State private var map:TerrainMap?
    @State private var raster:CGImage?
    @State private var loading = true
    @State private var failure = ""
    @State private var progress:Double = 0
    @State private var position:String = ""
    @State private var camera = UUID()
    @State private var targetX = ""
    @State private var targetZ = ""
    @State private var invalid = false
    private var p:Palette {Palette(light:scheme == .light)}
    private let size:CGFloat = 430
    private func select(_ new:WorldSquare) {
        area = new
        position = ""
        invalid = false
        targetX = String(new.x)
        targetZ = String(new.z)
        camera = UUID()
    }
    private func go() {
        guard let x = Int(targetX.trimmed), let z = Int(targetZ.trimmed),
              (-30_000_000...30_000_000).contains(x),(-30_000_000...30_000_000).contains(z) else {invalid = true;return}
        select(WorldSquare(x:x,z:z,side:area.side))
    }
    private func address(_ pt:CGPoint) -> (x:Int,z:Int,index:Int) {
        let i = min(area.side-1,max(0,Int(pt.x*CGFloat(area.side)/size)))
        let j = min(area.side-1,max(0,Int(pt.y*CGFloat(area.side)/size)))
        return (area.left+i,area.top+j,j*area.side+i)
    }
    @ViewBuilder private var mapView:some View {
        ZStack {
            Color(0x102039)
            if loading {
                VStack(spacing:14) {
                    ProgressView(value:progress).frame(width:210)
                    Text("正在读取已保存的区块").font(.system(size:13)).foregroundStyle(Color.white.opacity(0.82))
                }
            } else if let map = map, map.hasTerrain, map.area == area, let image = raster {
                if relief {
                    ReliefView(map:map).id(camera)
                } else {
                    Image(decorative:image,scale:1,orientation:.up).interpolation(.none)
                        .resizable().frame(width:size,height:size)
                        .contentShape(Rectangle())
                        .onContinuousHover { event in
                            switch event {
                            case .active(let point):
                                let at = address(point)
                                guard map.heights.indices.contains(at.index) else { return }
                                let h = map.heights[at.index]
                                let value = h == TerrainMap.missing ? "—" : String(h)
                                position = "X \(at.x)    Y \(value)    Z \(at.z)"
                            case .ended: position = ""
                            }
                        }
                        .gesture(DragGesture(minimumDistance:0).onEnded{ value in
                            let point = address(value.location)
                            select(WorldSquare(x:point.x,z:point.z,side:area.side))
                        })
                    VStack {
                        HStack { Spacer(); Label("北",systemImage:"location.north.fill") }
                        Spacer()
                        HStack {
                            Text(position.isEmpty ? "\(area.side) × \(area.side) 方块" : position).monospacedDigit()
                            Spacer()
                        }
                    }.font(.system(size:12,weight:.semibold)).padding(15).foregroundStyle(Color.white)
                        .shadow(color:.black,radius:3).shadow(color:.black,radius:2).allowsHitTesting(false)
                }
            } else {
                VStack(spacing:12) {
                    Image(systemName:"map").font(.system(size:35,weight:.light))
                    Text(failure.isEmpty ? "这里还没有可预览的区块" : failure).frame(maxWidth:300)
                    Text("可尝试移动位置或扩大范围").font(.caption).opacity(0.76)
                }.foregroundStyle(Color.white).multilineTextAlignment(.center)
            }
        }.frame(width:size,height:size).clipShape(RoundedRectangle(cornerRadius:15,style:.continuous))
    }
    @ViewBuilder private var inspector:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("预览范围 · 方块").font(.system(size:13,weight:.semibold))
            Segment(choices:[128,256,512],selected:Binding(get:{area.side},set:{w in
                select(WorldSquare(x:area.x,z:area.z,side:w))
            }),title:{String($0)})
            Divider()
            HStack {
                Text("X")
                TextField("横坐标",text:$targetX)
                Text("Z")
                TextField("纵坐标",text:$targetZ)
                GlyphButton("arrow.right.circle.fill","定位"){go()}
            }.textFieldStyle(.roundedBorder).onSubmit{go()}
            if invalid {Text("坐标应为 ±30000000 以内的整数").font(.caption).foregroundStyle(p.warning)}
            HStack(spacing:4) {
                GlyphButton("arrow.left","向西移动"){select(area.moved(-1,0))}
                GlyphButton("arrow.up","向北移动"){select(area.moved(0,-1))}
                GlyphButton("arrow.down","向南移动"){select(area.moved(0,1))}
                GlyphButton("arrow.right","向东移动"){select(area.moved(1,0))}
                Spacer()
                GlyphButton("scope","回到初始位置"){select(home)}
            }
            Divider()
            HStack {
                Text("海拔配色").font(.system(size:13,weight:.semibold))
                Spacer()
                if let map = map, map.hasTerrain {
                    Text("Y \(map.minimum) – \(map.maximum)").monospacedDigit().font(.caption)
                }
            }
            LinearGradient(colors:[Color(0x367c92),Color(0xa3ca7d),Color(0x428469),Color(0xb4967a),Color(0xf9fcff)],
                           startPoint:.leading,endPoint:.trailing).frame(height:9).clipShape(Capsule())
            Text("蓝色水面为估算，深色空白表示没有数据。地形按高度着色。").font(.caption).lineSpacing(3).foregroundStyle(p.muted).fixedSize(horizontal:false,vertical:true)
            Spacer(minLength:0)
            if let map = map {
                Text("已读取 \(map.loaded) 个区块" + (map.skipped > 0 ? " · 跳过 \(map.skipped) 个" : "")).font(.caption).foregroundStyle(p.muted)
            }
            if relief {
                ActionButton("重置视角","arrow.counterclockwise"){camera = UUID()}
            } else {
                Text("移动指针查看坐标，点击地图重新定位。").font(.caption).foregroundStyle(p.muted)
            }
        }.padding(16).frame(width:264,height:size,alignment:.topLeading).tile(p)
    }
    var body:some View {
        VStack(spacing:17) {
            HStack(spacing:12) {
                Image(systemName:"map.fill").font(.system(size:24)).foregroundStyle(p.tint)
                VStack(alignment:.leading,spacing:4){
                    Text(world.name).font(.system(size:17,weight:.semibold)).lineLimit(1)
                    Text(relief ? "只读地形 · 拖动旋转，滚动缩放" : "只读地形 · 主世界").font(.caption).foregroundStyle(p.muted)
                }
                Spacer()
                Segment(choices:[false,true],selected:$relief,title:{$0 ? "3D 地形":"2D 俯瞰"})
                Button("完成"){dismiss()}.keyboardShortcut(.cancelAction)
            }
            HStack(spacing:16) { mapView;inspector }
        }.padding(21).foregroundStyle(p.title)
        .background(scheme == .light ? Color(0xebf3ff):Color(0x142340))
        .task {
            let folder = world.folder
            let initial = await Task.detached(priority:.userInitiated){WorldSquare.initial(folder)}.value
            if Task.isCancelled {return}
            home = initial
            select(initial)
            ready = true
        }
        .task(id:ready ? area : nil) {
            guard ready else {return}
            let square = area, folder = world.folder
            loading = true;failure = "";map = nil;raster = nil;progress = 0
            let report:Report = { _,fraction in
                Task { @MainActor in if area == square {progress = fraction} }
            }
            let worker = Task.detached(priority:.userInitiated){try TerrainMap.read(folder,area:square,report:report)}
            do {
                let result = try await withTaskCancellationHandler(operation:{try await worker.value},onCancel:{worker.cancel()})
                guard !Task.isCancelled, area == square else {return}
                map = result
                raster = result.raster()
                if !result.hasTerrain && result.skipped > 0 { failure = "该区域的区块格式不受支持或数据不完整" }
            } catch {
                guard !Task.isCancelled, area == square else {return}
                failure = localError(error)
            }
            loading = false
        }
    }
}

