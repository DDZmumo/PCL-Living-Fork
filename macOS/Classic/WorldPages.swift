// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import ImageIO

// CoreGraphics only presents the frame, its contents come from LF's original world renderer.
enum LFFrame {
    static func read(_ object:Object) throws -> CGImage {
        let width = object.num("width"), height = object.num("height")
        guard (1...2048).contains(width),(1...2048).contains(height),
              let bytes = Data(base64Encoded:object.str("pixels")),bytes.count == width*height*4,
              let provider = CGDataProvider(data:bytes as CFData),
              let frame = CGImage(width:width,height:height,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:width*4,
                  space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:[.byteOrder32Little,CGBitmapInfo(rawValue:CGImageAlphaInfo.premultipliedFirst.rawValue)],
                  provider:provider,decode:nil,shouldInterpolate:false,intent:.defaultIntent) else {throw Issue("预览图数据不完整。")}
        return frame
    }
    static func photo(_ url:URL,maxSize:Int) -> CGImage? {
        guard !url.isLink,url.bytes > 0,url.bytes < 128*1024*1024,
              let source = CGImageSourceCreateWithURL(url as CFURL,nil) else {return nil}
        return CGImageSourceCreateThumbnailAtIndex(source,0,[
            kCGImageSourceCreateThumbnailFromImageAlways:true,
            kCGImageSourceCreateThumbnailWithTransform:true,kCGImageSourceThumbnailMaxPixelSize:maxSize
        ] as CFDictionary)
    }
}

struct SavesPage:View {
    @EnvironmentObject var desk:Desk
    @State private var search = ""
    @State private var map:World?
    @State private var terrain:World?
    var results:[World] {
        desk.worldList.filter{search.isEmpty || $0.name.localizedCaseInsensitiveContains(search) || $0.folder.leaf.localizedCaseInsensitiveContains(search)}
    }
    var body:some View {
        LFScroll {
            LFCard(padding:12) {
                HStack(spacing:8) {
                    SearchBox(prompt:"搜索存档",text:$search)
                    LFCheck(title:"查看备份",on:$desk.backups).fixedSize()
                    GlyphButton("arrow.clockwise","刷新"){desk.refreshWorlds()}
                    GlyphButton("folder","打开文件夹"){
                        if let entry = desk.current {desk.openFolder(World.directory(entry,desk.layout,backup:desk.backups))}
                    }
                }
            }
            LFCard((desk.backups ? "备份":"存档") + " (\(results.count))",padding:9) {
                if desk.worldLoading {ProgressView().controlSize(.small).padding()}
                else if results.isEmpty {Text(search.isEmpty ? "暂无存档":"没有找到符合条件的存档").foregroundStyle(.secondary).padding(9)}
                else {
                    LazyVStack(spacing:6){
                        ForEach(results) { world in
                            HStack(spacing:12){
                                SmallArtwork(data:world.icon,symbol:"globe",size:50)
                                VStack(alignment:.leading,spacing:5) {
                                    Text(world.name).font(.system(size:14)).lineLimit(1)
                                    Text([world.version,world.mode,world.folder.leaf].filter{!$0.isEmpty}.joined(separator:" · "))
                                        .font(.system(size:12)).lineLimit(1).foregroundStyle(.secondary)
                                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
                                    .onTapGesture{desk.worldDescription(world)}
                                if world.readable {
                                    GlyphButton("map","地图预览"){map = world}
                                    GlyphButton("cube","地形预览"){terrain = world}
                                }
                                GlyphButton("doc.on.doc",world.backup ? "恢复为新存档":"备份存档"){desk.copyWorld(world)}.disabled(!desk.canChange)
                                GlyphButton("folder","打开存档文件夹"){desk.openFolder(world.folder,create:false)}
                                if !world.backup && world.readable {
                                    GlyphButton("play.fill","启动该存档"){desk.launch(world:world.folder.leaf)}.disabled(!desk.canChange || desk.account == nil)
                                }
                            }.padding(6)
                        }
                    }
                }
            }
        }
        .onChange(of:desk.backups){_ in desk.refreshWorlds()}
        .sheet(item:$map){w in WorldMapPanel(world:w).environmentObject(desk)}
        .sheet(item:$terrain){w in TerrainSheet(world:w)}
    }
}
struct WorldMapPanel:View {
    @Environment(\.dismiss) private var close
    let world:World
    var body:some View {
        VStack(spacing:0) {
            HStack {
                Text(world.name).font(.system(size:16,weight:.semibold))
                Spacer()
                ActionButton("关闭"){close()}.keyboardShortcut(.cancelAction)
            }.padding(.horizontal,25).padding(.top,15)
            ClassicMap(world:world)
        }.frame(width:770,height:580)
    }
}

struct ClassicMap:View {
    @EnvironmentObject private var desk:Desk
    let world:World?
    @State private var seed = ""
    @State private var version = "1.21.4"
    @State private var versions = ["1.21.4"]
    @State private var structures = [String]()
    @State private var structure = 0
    @State private var biomes = [String]()
    @State private var biome = ""
    @State private var x = "0"
    @State private var z = "0"
    @State private var camera=ExplorerCamera()
    @State private var viewport=0
    @State private var locating=false
    @State private var session:MapSession?
    @State private var dimension = 0
    @State private var shade = true
    @State private var slime = false
    @State private var cut = false
    @State private var layer = 64
    @State private var loading = false
    @State private var showBiomes=false
    @State private var showStructures=false
    @State private var showDisplay=false
    @State private var showSlice=false
    @State private var frame:ExplorerFrame?
    @State private var note = ""
    @State private var failure = ""
    @State private var motion:Task<Void,Never>?
    @State private var job:Task<Void,Never>?
    @Environment(\.workbench) private var workbench
    var body:some View {
        Group {
            if workbench && world == nil {workbenchExplorer}
            else {
                GeometryReader {area in
                    let height=max(180,min(480,area.size.height-(world == nil ? 221:113)))
                    mapPage(height)
                }
            }
        }.onDisappear{
            job?.cancel();motion?.cancel();motion=nil;session?.stop();session=nil;loading=false;locating=false
        }
    }
    private func mapPage(_ height:CGFloat) -> some View {
        LFScroll {
            if world == nil {
                LFCard("种子探索器",padding:13){
                    HStack {
                        SearchBox(prompt:"世界种子",text:$seed,onSearch:{render(spawn:true)})
                        Picker("游戏版本",selection:$version) {
                            ForEach(versions,id:\.self){Text($0).tag($0)}
                        }.frame(width:170)
                        ActionButton("生成",primary:true){dimension = 0;render(spawn:true)}.disabled(locating)
                    }
                }
            }
            LFCard(padding:13) {
                ViewThatFits(in:.horizontal){
                    HStack(spacing:14) {coordinates; dimensions}
                    VStack(alignment:.leading,spacing:10){coordinates; dimensions}
                }.disabled(locating)
                HStack(alignment:.top,spacing:13) {
                    mapImage.frame(height:height)
                    VStack(alignment:.leading,spacing:height<365 ? 6:10) {
                        mapStatus
                        displayTools
                        sliceTools
                        if world == nil {
                            Divider()
                            structureTools
                            biomeTools
                        }
                        Divider()
                        ActionButton("出生点"){dimension = 0;render(spawn:true)}
                        if !note.isEmpty {Text(note).font(.system(size:12)).foregroundStyle(.secondary).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)}
                    }.frame(width:155,alignment:.leading).frame(minHeight:height,alignment:.leading).disabled(locating)
                }.padding(.top,12)
                if !failure.isEmpty {Text(failure).foregroundStyle(Palette(light:desk.isLight).warning).padding(.top,8).textSelection(.enabled)}
            }
        }
    }
    var coordinates:some View {
        HStack(spacing:6) {
            Text("X");SearchBox(prompt:"0",text:$x,onSearch:{render()}).frame(width:85)
            Text("Z");SearchBox(prompt:"0",text:$z,onSearch:{render()}).frame(width:85)
            ActionButton("定位"){render()}
        }
    }
    var dimensions:some View {
        HStack(spacing:5){
            dimensionPicker
            GlyphButton("minus","缩小"){interact(.zoom(-1,.zero))}.disabled(camera.scale>=ExplorerCamera.range.upperBound)
            Text(camera.ratio).monospacedDigit().font(.system(size:12)).frame(width:69).lineLimit(1)
            GlyphButton("plus","放大"){interact(.zoom(1,.zero))}.disabled(camera.scale<=ExplorerCamera.range.lowerBound)
            GlyphButton("arrow.clockwise","刷新"){render(refresh:true)}
        }
    }
    private var mapImage:some View {
        GeometryReader {proxy in
            let side = max(proxy.size.width,proxy.size.height)
            ZStack {
                Palette(light:desk.isLight).field
                MapSurface(frame:frame,camera:camera,input:interact)
                if frame != nil {
                    Image(systemName:"plus").font(.system(size:14,weight:.bold)).foregroundColor(.white)
                        .shadow(radius:2).allowsHitTesting(false)
                }
                if loading && (frame == nil || locating) {
                    ProgressView().controlSize(.small).padding().background(.ultraThinMaterial,in:RoundedRectangle(cornerRadius:8))
                        .allowsHitTesting(false)
                }
            }.frame(width:proxy.size.width,height:proxy.size.height).clipped()
                .onAppear{resize(side)}
                .onChange(of:side){resize($0)}
                .frame(maxWidth:.infinity,maxHeight:.infinity)
        }.frame(maxWidth:640)
    }
    private var mapStatus:some View {
        VStack(alignment:.leading,spacing:6) {
            if camera.threeD {
                HStack {
                    Text(world == nil ? "3D · 估算地形":"3D · 存档区块").font(.system(size:12,weight:.semibold))
                    Spacer(minLength:2)
                    GlyphButton("location.north","朝北 (N)"){interact(.north)}
                }
                Text("右键或按住 Shift 拖动旋转").font(.system(size:11)).foregroundStyle(.secondary)
            } else {
                ActionButton("距 3D 还剩 \(camera.stepsTo3D) 格"){
                    enterVolume()
                }.help("直接进入 3D")
            }
        }
    }
    private func resize(_ side:CGFloat) {
        guard side.isFinite,side>0 else {return}
        let new=max(128,min(640,Int(side.rounded())))
        let changed = viewport != new
        viewport=new
        // Request the first frame only once the map has a real size. An
        // initial 448-point render otherwise leaves blank sides on wide maps.
        if frame == nil && !loading {
            if seed.isEmpty {
                seed = world?.seed ?? String(Int64.random(in:Int64.min...Int64.max))
                if desk.preview && world == nil {seed = "12345"}
                if world != nil {camera.move(0,0,scale:0.6)}
            }
            render(spawn:true)
        } else if changed && frame != nil && !locating {render(moving:true)}
    }
    private func interact(_ event:ExplorerInput) {
        guard frame != nil,!locating else {return}
        var next=camera
        switch event {
        case .zoom(let amount,let cursor):next.zoom(steps:amount,at:cursor)
        case .pan(let delta):next.pan(delta)
        case .orbit(let angle):
            guard camera.threeD else {return}
            next.turn(to:camera.yaw+angle)
        case .north:next.turn(to:0)
        case .finish:
            if loading {render(settled:true)}
            return
        }
        changeView(next)
    }
    private func changeView(_ next:ExplorerCamera,settled:Bool=false) {
        guard next != camera,!locating else {return}
        camera=next
        x=String(Int(floor(next.x)));z=String(Int(floor(next.z)))
        if world == nil {note=""}
        render(moving:!settled,settled:settled)
    }
    private func motionFrame(_ renderer:MapSession,_ payload:Object) {
        guard motion == nil else {return}
        var args=payload
        args["motion"]=true
        motion = Task { @MainActor in
            defer {if !Task.isCancelled {motion=nil}}
            guard let result=try? await renderer.render(args),!Task.isCancelled,
                  camera.threeD==result.camera.threeD else {return}
            frame=result
        }
    }
    private func render(spawn:Bool=false,find:Bool=false,findBiome:Bool=false,refresh:Bool=false,
                        moving:Bool=false,settled:Bool=false) {
        let gesture=moving || settled
        if !gesture {
            guard let px=Int(x),let pz=Int(z),(-30000000...30000000).contains(px),(-30000000...30000000).contains(pz) else {
                failure="请输入有效的坐标。";return
            }
            if px != Int(floor(camera.x)) || pz != Int(floor(camera.z)) {
                camera.move(Double(px),Double(pz))
            }
        }
        let renderer=session ?? MapSession()
        if session == nil {session=renderer}
        let width=viewport
        var args:Object=["seed":seed,"version":version,"x":camera.x,"z":camera.z,"size":width,
                         "scale":camera.scale,"threeD":camera.threeD,"yaw":camera.yaw,"dimension":dimension,
                         "shade":shade,"slime":slime,"toSpawn":spawn,"refresh":refresh]
        if cut {args["slice"]=layer}
        if find {args["structure"]=structure}
        if findBiome {args["biome"]=biome}
        if let world {
            args["folder"]=world.folder.path
            do {args["cache"]=try desk.layout.home.confined("cache/WorldPreview").path}
            catch {failure=localError(error);return}
        }
        job?.cancel()
        loading=true;locating = spawn || find || findBiome || frame==nil
        failure=""
        if !moving {motion?.cancel();motion=nil}
        if moving,let frame {
            let delta=camera.offset(of:frame.center)
            if camera.threeD || max(abs(delta.x),abs(delta.y))>48 {
                motionFrame(renderer,args)
            }
        }
        job=Task { @MainActor in
            defer {if !Task.isCancelled {loading=false;locating=false}}
            do {
                if moving {
                    try await Task.sleep(nanoseconds:130_000_000)
                    motion?.cancel();motion=nil
                }
                if let world,spawn {
                    let info=try await Task.detached{try World.info(world.folder.confined("level.dat"))}.value
                    args["x"]=info.spawnX ?? 0;args["z"]=info.spawnZ ?? 0
                }
                try Task.checkCancellation()
                let result=try await renderer.render(args)
                try Task.checkCancellation()
                let data=result.values
                frame=result
                camera=result.camera
                versions=data["versions"] as? [String] ?? [version]
                structures=data["structures"] as? [String] ?? []
                biomes=data["biomes"] as? [String] ?? []
                if !biomes.contains(biome) {biome=""}
                x=String(Int(floor(camera.x)));z=String(Int(floor(camera.z)))
                let pin=data.obj("pin")
                note=pin.str("label").isEmpty ? "" : "\(pin.str("label"))\nX \(x)  Z \(z)"
                if world != nil {
                    note=data.num("loaded")==0 ? "此处没有已生成的区块" : "已载入 \(data.num("loaded")) 个区块"
                    if data.num("skipped")>0 {note+="\n已跳过 \(data.num("skipped")) 个区块"}
                } else if (find || findBiome) && pin.isEmpty {note="范围内没有找到匹配项"}
                if data.flag("experimental") {note+="\n实验性预测，结果可能有偏差。"}
                if width != viewport {render(moving:true)}
            } catch {if !Task.isCancelled {failure=localError(error)}}
        }
    }
}

// Layout of the workbench preview. Use the same controls, model and
// renderer as the classic page. Only the map receives wheel and drag events.
private extension ClassicMap {
    var tone:GlassColors {GlassColors(light:desk.isLight)}
    var barFill:Color {tone.card.opacity(desk.isLight ? 0.92:0.88)}

    var workbenchExplorer:some View {
        VStack(spacing:10) {
            HStack(spacing:7) {
                SearchBox(prompt:"世界种子",text:$seed,onSearch:{render(spawn:true)})
                    .frame(minWidth:82).help("输入数字或文本种子，按回车生成")
                Picker("游戏版本",selection:$version) {
                    ForEach(versions,id:\.self){Text($0).tag($0)}
                }.labelsHidden().frame(width:100)
                Button {dimension=0;render(spawn:true)} label:{
                    Text("生成").font(.system(size:13,weight:.medium))
                        .padding(.horizontal,13).frame(height:31)
                        .foregroundStyle(tone.onAccent).background(tone.accent,in:RoundedRectangle(cornerRadius:9))
                        .contentShape(Rectangle())
                }.buttonStyle(PressStyle())
                dimensionPicker
                GlassTool("世界出生点",size:31,action:{dimension=0;render(spawn:true)}) {
                    Image(systemName:"house").font(.system(size:15))
                }
                GlassTool("刷新",size:31,action:{render(refresh:true)}) {Image(systemName:"arrow.clockwise")}
            }.padding(.horizontal,10).padding(.vertical,7)
                .modifier(GlassShape(fill:tone.card.opacity(0.66))).glassRegion().disabled(locating)
            ZStack {
                mapImage
                VStack(spacing:0) {
                    HStack(spacing:10) {
                        Text(camera.threeD ? "3D · 估算地形":"2D · 俯视图")
                            .font(.system(size:12,weight:.medium)).padding(.horizontal,11).frame(height:36)
                            .modifier(GlassShape(fill:barFill)).allowsHitTesting(false)
                        Spacer(minLength:0)
                        if camera.threeD {
                            HStack(spacing:0) {
                                Text("右键或 Shift 拖动旋转").font(.system(size:11)).padding(.leading,10)
                                GlassTool("朝北 (N)",size:36,action:{interact(.north)}) {
                                    Image(systemName:"location.north").rotationEffect(.degrees(-camera.yaw))
                                }
                            }.modifier(GlassShape(fill:barFill))
                        } else {
                            GlassTool("直接进入 3D",size:130,height:36,action:enterVolume) {
                                Text("距 3D 还剩 \(camera.stepsTo3D) 格").font(.system(size:12.5,weight:.medium))
                            }.modifier(GlassShape(fill:barFill))
                        }
                    }
                    Spacer(minLength:0)
                    HStack {
                        VStack(spacing:2) {
                            GlassTool("查找生物群系",selected:showBiomes,size:34,action:{showBiomes.toggle()}) {Image(systemName:"leaf")}
                                .popover(isPresented:$showBiomes,arrowEdge:.trailing) {biomeTools.padding(14).frame(width:225)}
                            GlassTool("查找结构",selected:showStructures,size:34,action:{showStructures.toggle()}) {Image(systemName:"building.columns")}
                                .popover(isPresented:$showStructures,arrowEdge:.trailing) {structureTools.padding(14).frame(width:225)}
                            GlassTool("地图显示",selected:showDisplay,size:34,action:{showDisplay.toggle()}) {Image(systemName:"slider.horizontal.3")}
                                .popover(isPresented:$showDisplay,arrowEdge:.trailing) {displayTools.padding(14).frame(width:194)}
                        }.padding(3).modifier(GlassShape(fill:barFill))
                        Spacer(minLength:0)
                        GlassTool("高度切片",selected:cut,size:48,height:54,action:{showSlice.toggle()}) {
                            VStack(spacing:4) {
                                Image(systemName:"square.3.layers.3d")
                                Text(cut ? "Y \(layer)":"地表").font(.system(size:11)).monospacedDigit()
                            }
                        }.modifier(GlassShape(fill:barFill))
                        .popover(isPresented:$showSlice,arrowEdge:.leading) {sliceTools.padding(14).frame(width:206)}
                    }.font(.system(size:15))
                    Spacer(minLength:0)
                    HStack(spacing:8) {
                        coordinates.padding(.horizontal,8).frame(height:40).modifier(GlassShape(fill:barFill))
                        Spacer(minLength:0)
                        HStack(spacing:0) {
                            GlassTool("缩小",size:32,action:{interact(.zoom(-1,.zero))}) {Image(systemName:"minus")}
                                .disabled(camera.scale>=ExplorerCamera.range.upperBound)
                            Text(camera.ratio).font(.system(size:12)).monospacedDigit().frame(width:65).lineLimit(1)
                            GlassTool("放大",size:32,action:{interact(.zoom(1,.zero))}) {Image(systemName:"plus")}
                                .disabled(camera.scale<=ExplorerCamera.range.lowerBound)
                        }.padding(4).modifier(GlassShape(fill:barFill))
                    }
                }.padding(12).disabled(locating)
                if !failure.isEmpty || !note.isEmpty {
                    let warning = !failure.isEmpty
                    VStack {
                        Spacer()
                        Text(warning ? failure:note.replacingOccurrences(of:"\n",with:"  "))
                            .font(.system(size:12)).lineLimit(2).padding(.horizontal,11).padding(.vertical,6)
                            .foregroundStyle(warning ? Palette(light:desk.isLight).warning:tone.ink)
                            .modifier(GlassShape(fill:barFill))
                    }.padding(.horizontal,24).padding(.bottom,61).allowsHitTesting(false)
                }
            }.frame(maxWidth:.infinity,maxHeight:640) // The native 3D frame covers at most 640 points per edge.
                .modifier(GlassShape(fill:tone.card.opacity(0.32),radius:14))
        }.frame(maxWidth:640).padding(.horizontal,16).padding(.top,9).padding(.bottom,15)
            .frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.top)
    }

    func enterVolume() {
        var target=camera
        target.zoom(to:0.35)
        changeView(target,settled:true)
    }
    var dimensionPicker:some View {
        Picker("维度",selection:$dimension) {
            Text("主世界").tag(0);Text("下界").tag(-1);Text("末地").tag(1)
        }.labelsHidden().frame(width:95).onChange(of:dimension){_ in if !locating {render()}}
    }
    var displayTools:some View {
        VStack(alignment:.leading,spacing:10) {
            LFCheck(title:"地形阴影",on:$shade).onChange(of:shade){_ in render()}
            LFCheck(title:"史莱姆区块",on:$slime).onChange(of:slime){_ in render()}.disabled(camera.threeD)
        }
    }
    var sliceTools:some View {
        VStack(alignment:.leading,spacing:10) {
            LFCheck(title:"高度切片",on:$cut).onChange(of:cut){_ in render()}
            if cut {
                Stepper("Y  \(layer)",value:$layer,in:-64...319).onChange(of:layer){_ in render()}
            }
        }
    }
    var structureTools:some View {
        VStack(alignment:.leading,spacing:8) {
            Picker("结构",selection:$structure) {
                Text("选择结构").tag(0)
                ForEach(structures.indices.filter{$0>0 && !structures[$0].isEmpty},id:\.self){n in Text(structures[n]).tag(n)}
            }.labelsHidden().frame(maxWidth:.infinity)
            ActionButton("查找结构"){showStructures=false;render(find:true)}.disabled(structure == 0)
        }
    }
    var biomeTools:some View {
        VStack(alignment:.leading,spacing:8) {
            Picker("生物群系",selection:$biome) {
                Text("选择生物群系").tag("")
                ForEach(biomes,id:\.self){Text($0).tag($0)}
            }.labelsHidden().frame(maxWidth:.infinity)
            ActionButton("查找生物群系"){showBiomes=false;render(findBiome:true)}.disabled(biome.isEmpty)
        }
    }
}

private struct LocalAsset:Identifiable {
    let url:URL
    var id:String {url.path}
}
struct LocalFiles:View {
    @EnvironmentObject private var desk:Desk
    let entry:Instance
    let schematics:Bool
    @State private var files = [LocalAsset]()
    @State private var picked:LocalAsset?
    @State private var query = ""
    var directory:String {schematics ? "schematics":"screenshots"}
    var types:[String] {schematics ? ["litematic","schem","schematic","nbt"]:["png","jpg","jpeg"]}
    private var visible:[LocalAsset] {files.filter{query.isEmpty || $0.url.leaf.localizedCaseInsensitiveContains(query)}}
    var body:some View {
        LFScroll {
            LFCard(padding:12){
                HStack(spacing:8){
                    SearchBox(prompt:schematics ? "搜索投影":"搜索截图",text:$query)
                    if schematics {ActionButton("添加投影"){add()}.disabled(!desk.canChange)}
                    GlyphButton("arrow.clockwise","刷新"){refresh()}
                    GlyphButton("folder","打开文件夹"){desk.orReport{desk.openFolder(try entry.game.confined(directory))}}
                }
            }
            LFCard((schematics ? "投影/原理图":"截图") + " (\(visible.count))",padding:10) {
                if visible.isEmpty {Text(schematics ? "暂无投影":"暂无截图").foregroundStyle(.secondary).padding(8)}
                else if schematics {
                    LazyVStack(spacing:2) {
                        ForEach(visible){file in
                            HStack {
                                LFListRow(label:file.url.leaf,icon:"IconButtonOpen",
                                          detail:ByteCountFormatter.string(fromByteCount:file.url.bytes,countStyle:.file),height:48){picked = file}
                                GlyphButton("folder","打开文件位置"){desk.reveal(file.url)}
                            }
                        }
                    }
                } else {
                    LazyVGrid(columns:[.init(.adaptive(minimum:165),spacing:12)],spacing:15) {
                        ForEach(visible) { file in
                            Button {picked = file} label:{
                                VStack(alignment:.leading,spacing:7){
                                    LocalPhoto(path:file.url,size:480).aspectRatio(16/9,contentMode:.fit).clipped().cornerRadius(5)
                                    Text(file.url.leaf).font(.system(size:12)).lineLimit(1).truncationMode(.middle)
                                }
                            }.buttonStyle(PressStyle()).contextMenu {
                                Button("打开文件位置"){desk.reveal(file.url)}
                            }
                        }
                    }
                }
            }
        }.onAppear{refresh()}.sheet(item:$picked){item in
            AssetPreview(url:item.url,schematic:schematics).environmentObject(desk)
        }
    }
    func refresh(){
        desk.orReport {
            let folder = try entry.game.confined(directory)
            files = folder.children().filter{!$0.isLink && !$0.folder && types.contains($0.pathExtension.lowercased())}
                .sorted{$0.modified > $1.modified}.map(LocalAsset.init)
        }
    }
    func add(){
        let panel = NSOpenPanel()
        panel.title = "添加投影";panel.allowsMultipleSelection = true
        guard panel.runModal() == .OK else {return}
        defer {refresh()}
        desk.orReport {
            let folder = try entry.game.confined(directory)
            try folder.makeDir()
            for url in panel.urls {
                guard !url.isLink,!url.folder,types.contains(url.pathExtension.lowercased()) else {throw Issue("不支持此投影格式。")}
                let to = try folder.confined(url.leaf)
                guard !to.exists else {throw Issue("已有同名投影 \(url.leaf)")}
                try fs.copyItem(at:url,to:to)
            }
        }
    }
}
private struct LocalPhoto:View {
    let path:URL
    let size:Int
    @State private var picture:CGImage?
    var body:some View {
        Color.clear.overlay{
            if let picture {Image(decorative:picture,scale:1).resizable().scaledToFit()}
            else {Image(systemName:"photo").foregroundStyle(.secondary)}
        }.task(id:path.path){
            let next = await Task.detached(priority:.utility){LFFrame.photo(path,maxSize:size)}.value
            if !Task.isCancelled {picture = next}
        }
    }
}
struct AssetPreview:View {
    @EnvironmentObject var desk:Desk
    @Environment(\.dismiss) private var close
    let url:URL
    let schematic:Bool
    @State private var image:CGImage?
    @State private var detail = ""
    @State private var spinning = false
    @State private var angle = 45.0
    @State private var elevation = 32.0
    @State private var scale = 1.0
    @State private var task:Task<Void,Never>?
    @State private var dimensions = ""
    @State private var count = 0
    var body:some View {
        Group {
            if schematic && desk.prefs.modern {workbenchPreview}
            else {standardPreview}
        }.onAppear{if schematic {render()}}.onDisappear{task?.cancel()}
    }
    private var standardPreview:some View {
        VStack(alignment:.leading,spacing:13) {
            HStack {
                Text(url.leaf).font(.system(size:15,weight:.semibold)).lineLimit(1)
                Spacer()
                ActionButton("打开文件位置"){desk.reveal(url)}
                ActionButton("关闭"){close()}.keyboardShortcut(.cancelAction)
            }
            if schematic {
                HStack {
                    ZStack {
                        Palette(light:desk.isLight).field
                        picture
                    }
                    information.frame(width:200)
                }
                controls
            } else {LocalPhoto(path:url,size:2200)}
        }.padding(22).frame(width:760,height:515)
    }
    @ViewBuilder private var picture:some View {
        if let image {Image(decorative:image,scale:1).resizable().scaledToFit()}
        if spinning {ProgressView().controlSize(.small)}
    }
    private var information:some View {
        ScrollView {Text(detail).font(.system(size:12)).lineSpacing(5).textSelection(.enabled).frame(maxWidth:.infinity,alignment:.leading)}
    }
    private var controls:some View {
        HStack {
            Text("旋转")
            Slider(value:$angle,in:-180...180,onEditingChanged:{if !$0 {render()}})
            Text("俯仰")
            Slider(value:$elevation,in:-85...85,onEditingChanged:{if !$0 {render()}})
            Text("缩放")
            Slider(value:$scale,in:0.25...4,onEditingChanged:{if !$0 {render()}})
            GlyphButton("arrow.counterclockwise","重置"){angle = 45;elevation = 32;scale = 1;render()}
        }.disabled(spinning)
    }
    // Follow GlassSchematicPreview's strip, stage, overlaid controls and
    // details column. Both layouts use exactly the same camera and frame.
    private var workbenchPreview:some View {
        let palette=GlassColors(light:desk.isLight)
        let size=CGSize(width:850,height:500)
        return ZStack {
            ClassicBackdrop(size:size,frosted:true)
            VStack(spacing:10) {
                HStack(spacing:12) {
                    Button {close()} label:{LFIcon("GlassBack",16).frame(width:32,height:32).contentShape(Circle())}
                        .buttonStyle(.plain).keyboardShortcut(.cancelAction).keyboardHelp("返回")
                        .background(palette.selection,in:Circle())
                    Text(url.deletingPathExtension().leaf).font(.system(size:16,weight:.semibold)).lineLimit(1).truncationMode(.middle)
                    Text(url.pathExtension.uppercased()).font(.system(size:11.5,weight:.medium))
                        .padding(.horizontal,10).frame(height:23).background(palette.selection,in:Capsule())
                    Spacer(minLength:8)
                    Button("打开文件位置"){desk.reveal(url)}.buttonStyle(ProfilePill(active:false))
                }.padding(.horizontal,12).padding(.vertical,9).modifier(GlassShape(fill:palette.card.opacity(0.75)))
                HStack(spacing:10) {
                    ZStack(alignment:.bottom) {
                        ZStack {picture}.frame(maxWidth:.infinity,maxHeight:.infinity).padding(.bottom,36)
                        controls.font(.system(size:12)).padding(.horizontal,13).padding(.vertical,7)
                            .modifier(GlassShape(fill:palette.card.opacity(0.9))).padding(13)
                    }.modifier(GlassShape(fill:palette.card.opacity(0.32)))
                    VStack(alignment:.leading,spacing:15) {
                        if !dimensions.isEmpty {
                            HStack(alignment:.firstTextBaseline,spacing:8) {
                                metric("尺寸",dimensions)
                                Spacer(minLength:0)
                                metric("方块数",String(count))
                            }
                            Divider()
                        }
                        information
                    }.padding(16).frame(width:219).modifier(GlassShape(fill:palette.card.opacity(0.73)))
                }
            }.padding(14)
        }.frame(width:size.width,height:size.height).foregroundStyle(palette.ink)
            .environment(\.colorScheme,desk.isLight ? .light:.dark)
    }
    private func metric(_ title:String,_ value:String)->some View {
        VStack(alignment:.leading,spacing:6) {
            Text(value).font(.system(size:16,weight:.semibold)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.65)
            Text(title).font(.system(size:11.5)).opacity(0.75)
        }
    }
    func render(){
        spinning = true
        task = Task { @MainActor in
            defer {spinning = false}
            do {
                let reply = try await CoreBridge.call(.schematic,["path":url.path,"yaw":angle,"pitch":elevation,"scale":scale])
                image = try LFFrame.read(reply)
                detail = reply.str("description")
                dimensions = "\(reply.num("w")) × \(reply.num("h")) × \(reply.num("l"))"
                count = reply.num("blocks")
            } catch {detail = localError(error);dimensions = ""}
        }
    }
}
