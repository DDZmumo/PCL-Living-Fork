// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct ExplorerInput:Identifiable {
    let id = UUID()
    let parameters:Parameters
    let title:String
    let assets:Parameters?
    init(seed:String,version:String,storage:URL,assets:Parameters?=nil) {
        parameters = ["seed":seed,"version":version,"storage":storage.path]
        title = "Java "+version
        self.assets=assets
    }
    init(scope:InstanceRevision,world:Details.World,storage:URL) {
        parameters = scope.input.merging(["world":world.id,"storage":storage.path]) {_,new in new}
        title = world.name
        assets=scope.input
    }
}

struct ExplorerCatalog:Decodable {
    struct Structure:Decodable,Identifiable {
        let type,dimension:Int
        let name:String
        var id:Int {type}
    }
    let versions:[String]
    let structures:[Structure]
    static func read() async throws -> Self {try await Core.call(.worldPreview,["action":"catalog"])}
}

struct ExplorerPoint:Decodable,Identifiable,Hashable {
    let x,z:Int
    let name:String
    let kind:Int
    var y:Int?
    var dimension:Int = 0
    var id:String {"\(dimension)/\(kind)/\(x)/\(y ?? -9999)/\(z)/"+name}
    var label:String {"X \(x)"+(y.map{"   Y \($0)"} ?? "")+"   Z \(z)"}
    var coordinates:String {"\(x) "+(y.map(String.init) ?? "~")+" \(z)"}
}

struct ExplorerInfo:Decodable {
    struct Biome:Decodable,Identifiable {
        let key:Int
        let name:String
        var id:Int {key}
        var title:String {ExplorerInfo.title(name)}
    }
    let key,title,version:String
    let seed,generation:String?
    let exactJava:Int?
    let saved,experimental,legacy:Bool
    let player,spawn:ExplorerPoint?
    let biomes:[Biome]
    let pins:[ExplorerPoint]
    let pinWarning:String?
    static func title(_ key:String)->String {
        let name = key.hasPrefix("minecraft:") ? String(key.dropFirst(10)):key
        return translated[name] ?? name.replacingOccurrences(of:"_",with:" ")
    }
    // LF's modern explorer uses the canonical biome identifier as fallback.
    private static let translated:[String:String] = [
        "plains":"平原","sunflower_plains":"向日葵平原","forest":"森林","flower_forest":"繁花森林",
        "desert":"沙漠","badlands":"恶地","wooded_badlands":"疏林恶地","eroded_badlands":"风蚀恶地",
        "savanna":"热带草原","savanna_plateau":"热带高原","jungle":"丛林","bamboo_jungle":"竹林",
        "sparse_jungle":"稀疏的丛林","swamp":"沼泽","mangrove_swamp":"红树林沼泽","taiga":"针叶林",
        "snowy_taiga":"积雪的针叶林","snowy_plains":"积雪的平原","cherry_grove":"樱花树林","grove":"雪林",
        "pale_garden":"苍白之园","dark_forest":"黑森林","birch_forest":"桦木森林","old_growth_birch_forest":"原始桦木森林",
        "meadow":"草甸","mushroom_fields":"蘑菇岛","ocean":"海洋","deep_ocean":"深海",
        "river":"河流","frozen_river":"冻河","beach":"沙滩","snowy_beach":"积雪的沙滩",
        "warm_ocean":"暖水海洋","lukewarm_ocean":"温水海洋","cold_ocean":"冷水海洋","frozen_ocean":"冻洋",
        "ice_spikes":"冰刺之地","stony_peaks":"裸岩山峰","frozen_peaks":"冰封山峰","jagged_peaks":"尖峭山峰",
        "snowy_slopes":"积雪的山坡","dripstone_caves":"溶洞","lush_caves":"繁茂洞穴","deep_dark":"深暗之域",
        "sulfur_caves":"硫磺洞穴","nether_wastes":"下界荒地","crimson_forest":"绯红森林","warped_forest":"诡异森林",
        "basalt_deltas":"玄武岩三角洲","soul_sand_valley":"灵魂沙峡谷","the_end":"末地","end_highlands":"末地高地",
        "end_midlands":"末地内陆","end_barrens":"末地荒地","small_end_islands":"末地小型岛屿",
    ]
}

struct MapRequest:Hashable {
    var x=0,z=0,dimension=0,zoom=2
    var y:Int?
    var shade=true,borders=false,slime=false,overlay=true
    var opacity=0.65
    var focus:Int?
    var features:Set<Int> = [5,8,13,18,19,20]
    var refresh=0
    var parameters:Parameters {
        let down = max(0,-zoom)
        var fields:Parameters = ["x":x,"z":z,"dimension":dimension,"zoom":max(0,zoom),
            "width":704>>down,"height":480>>down,"overlay":overlay,"opacity":opacity,
            "shading":shade,"slime":slime,"borders":borders,"structures":features.sorted()]
        fields["y"] = y
        fields["focusBiome"] = focus
        return fields
    }
    mutating func center(_ x:Int,_ z:Int) {
        self.x = min(29_999_984,max(-29_999_984,x))
        self.z = min(29_999_984,max(-29_999_984,z))
    }
}

struct MapRaster:Decodable {
    let width,height,left,top,step,loaded,skipped,hits:Int
    let pixels,biomes,heights,actual:Data
    let markers:[ExplorerPoint]
    static func bitmap(_ data:Data,width:Int,height:Int)->CGImage? {
        guard width>0,height>0,width<=8192,height<=8192,data.count == width*height*4,
              let provider = CGDataProvider(data:data as CFData) else {return nil}
        return CGImage(width:width,height:height,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:width*4,
            space:CGColorSpaceCreateDeviceRGB(),
            bitmapInfo:[.byteOrder32Little,CGBitmapInfo(rawValue:CGImageAlphaInfo.premultipliedFirst.rawValue)],
            provider:provider,decode:nil,shouldInterpolate:false,intent:.defaultIntent)
    }
    func image() throws -> CGImage {
        guard let image=Self.bitmap(pixels,width:width,height:height),step>0,step<=64,
              biomes.count==width*height*4,heights.count==width*height*2,actual.count==width*height else {
            throw WorkbenchError("地图像素或坐标信息不完整。")
        }
        return image
    }
    func sample(x:Int,z:Int)->(Int,Int?,Bool)? {
        let dx=x-left,dz=z-top
        guard dx>=0,dz>=0,dx<width*step,dz<height*step else {return nil}
        let index=dz/step*width+dx/step
        let id=biomes.withUnsafeBytes{$0.loadUnaligned(fromByteOffset:index*4,as:Int32.self)}
        let y=heights.withUnsafeBytes{$0.loadUnaligned(fromByteOffset:index*2,as:Int16.self)}
        return (Int(id),y == Int16.min ? nil:Int(y),actual[index] != 0)
    }
}

struct ExplorerProbe:Decodable {
    let x,z:Int
    let height:Int?
    let block,biome:String
    let saved,known:Bool
    let slime:Bool?
    var generated:Bool?
}

@MainActor final class WorldExplorerModel:ObservableObject {
    let source:ExplorerInput
    @Published var catalog:ExplorerCatalog?
    @Published var info:ExplorerInfo?
    @Published var camera=MapRequest()
    @Published var raster:MapRaster?
    @Published var image:CGImage?
    @Published var selected:ExplorerPoint?
    @Published var probe:ExplorerProbe?
    @Published var pins=[ExplorerPoint]()
    @Published var survey:SavedArea?
    @Published var showSurvey=true
    @Published var busy=false
    @Published var searching=false
    @Published var saving=false
    @Published var problem:String?
    @Published var notice:String?
    @Published var labels=false
    @Published var grid=false
    @Published var watermark=false
    @Published var mode=0
    @Published var automatic=false
    @Published var biome=""
    @Published var structure="5"
    private var probeTask:Task<Void,Never>?
    private var searchTask:Task<Void,Never>?
    var names:[Int:String] = [:]
    var structures:[ExplorerCatalog.Structure] {(catalog?.structures ?? []).filter{$0.dimension==camera.dimension}}
    var height:ClosedRange<Int> {
        switch camera.dimension {case -1:return 0...127;case 1:return 0...255;default:return info?.legacy == true ? 0...255 : -64...319}
    }
    var top:Int {camera.dimension == -1 ? 110:height.upperBound}
    var markers:[ExplorerPoint] {
        let global = [info?.spawn,info?.player].compactMap{$0}
        let selected = (raster?.markers ?? []).filter{$0.kind>0}
        let observed=showSurvey ? survey?.markers ?? []:[]
        return (global+pins+observed+selected).filter{$0.dimension==camera.dimension}
    }
    init(_ source:ExplorerInput) {self.source = source}

    func fields(_ action:String)->Parameters {
        var input = source.parameters.merging(camera.parameters){_,new in new}
        input["expected"] = info?.key
        input["action"] = action
        return input
    }
    func initialize() async {
        busy=true
        problem=nil
        defer {if !Task.isCancelled {busy=false}}
        do {
            if catalog == nil {catalog = try await ExplorerCatalog.read()}
            var input = source.parameters
            input["action"] = "open"
            let result:ExplorerInfo = try await Core.call(.worldPreview,input)
            try Task.checkCancellation()
            names = Dictionary(result.biomes.map{($0.key,$0.title)},uniquingKeysWith:{value,_ in value})
            let origin=result.player ?? result.spawn
            camera.dimension = origin?.dimension ?? 0
            camera.center(origin?.x ?? 0,origin?.z ?? 0)
            camera.zoom=result.saved ? 0:2
            camera.overlay = result.seed != nil
            pins = result.pins
            notice = result.pinWarning
            info=result
            structure=String(structures.first?.id ?? 5)
            biome=result.biomes.first(where:{$0.name == "plains"})?.name ?? result.biomes.first?.name ?? ""
        } catch where Task.isCancelled {}
        catch {problem=error.localizedDescription}
    }

    func render(_ request:MapRequest) async {
        guard info != nil,mode == 0 else {return}
        busy=true
        defer {if !Task.isCancelled {busy=false}}
        do {
            try await Task.sleep(for:.milliseconds(90))
            let result:MapRaster = try await Core.call(.worldPreview,fields("map"))
            try Task.checkCancellation()
            guard request == camera,mode == 0 else {return}
            let next = try result.image()
            problem=nil
            raster=result
            image=next
        } catch is CancellationError {}
        catch {if !Task.isCancelled {problem=error.localizedDescription}}
    }
    func changeDimension(_ dimension:Int) {
        guard dimension != camera.dimension else {return}
        cancelSearch();probeTask?.cancel()
        camera.dimension=dimension
        camera.y=nil;camera.focus=nil
        selected=nil;probe=nil;raster=nil;image=nil;survey=nil
        camera.center(0,0)
        structure=String(structures.first?.id ?? 5)
        if let origin = [info?.player,info?.spawn].compactMap({$0}).first(where:{$0.dimension==dimension}) {
            camera.center(origin.x,origin.z)
        }
    }
    func inspect(_ voxel:VoxelPick,in scene:VoxelScene) {
        guard scene.mesh.states.indices.contains(voxel.state) else {return}
        let state=scene.mesh.states[voxel.state]
        guard let biome=scene.generatedBiome(at:voxel) else {
            pick(voxel.x,voxel.z,name:state.label,y:voxel.y)
            return
        }
        probeTask?.cancel()
        selected=ExplorerPoint(x:voxel.x,z:voxel.z,name:state.label,kind:0,y:voxel.y,dimension:camera.dimension)
        probe=ExplorerProbe(x:voxel.x,z:voxel.z,height:voxel.y,block:state.name,biome:biome,
                            saved:false,known:true,slime:nil,generated:true)
    }
    func pick(_ x:Int,_ z:Int,name:String="选中位置",y:Int?=nil) {
        probeTask?.cancel()
        probe=nil
        selected = .init(x:x,z:z,name:name,kind:0,y:y,dimension:camera.dimension)
        var request=fields("probe")
        request["x"]=x;request["z"]=z
        if let y {request["y"]=y}
        probeTask=Task { [weak self] in
            do {
                let result:ExplorerProbe=try await Core.call(.worldPreview,request)
                guard let self,!Task.isCancelled else {return}
                self.probe=result
                if y == nil {self.selected?.y = result.height}
            } catch where Task.isCancelled {}
            catch {self?.notice=error.localizedDescription}
        }
    }
    func go(_ point:ExplorerPoint) {
        changeDimension(point.dimension)
        camera.center(point.x,point.z)
        if let y=point.y,height.contains(y) {camera.y=y}
        pick(point.x,point.z,name:point.name,y:point.y)
    }
    func search(biome findBiome:Bool) {
        guard !searching,info?.seed != nil else {return}
        var request=fields("find")
        if findBiome {request["biome"]=biome}
        else {request["type"]=Int(structure)}
        searching=true
        notice=nil
        searchTask=Task { [weak self] in
            struct Result:Decodable {let point:ExplorerPoint?}
            defer {if !Task.isCancelled {self?.searching=false}}
            do {
                let result:Result=try await Core.call(.worldSearch,request)
                guard let self,!Task.isCancelled else {return}
                if let point=result.point {
                    self.camera.overlay=true
                    if point.kind>0 {self.camera.features.insert(point.kind)}
                    self.go(point)
                    self.notice="已定位种子预测结果。实际生成位置可能不同。"
                } else {self.notice="当前版本或搜索范围内没有找到目标。"}
            } catch where Task.isCancelled {}
            catch {self?.notice=error.localizedDescription}
        }
    }
    func cancelSearch() {searchTask?.cancel();searching=false}
    func inspectSavedArea(radius:Int) {
        guard !searching,info?.saved==true else {return}
        var input=fields("survey")
        input["radius"]=radius
        searching=true
        notice=nil
        searchTask=Task { [weak self] in
            defer {if !Task.isCancelled {self?.searching=false}}
            do {
                let data:SavedArea=try await Core.call(.worldSearch,input)
                guard let self,!Task.isCancelled,data.dimension==self.camera.dimension else {return}
                self.survey=data
                self.showSurvey=true
                for biome in data.biomes {self.names[biome.key]=ExplorerInfo.title(biome.name)}
            } catch where Task.isCancelled {}
            catch {self?.notice=error.localizedDescription}
        }
    }
    func cancel() {cancelSearch();probeTask?.cancel()}
    func edit(_ point:ExplorerPoint,note:String,remove:Bool=false) {
        guard !saving,let height=point.y else {return}
        var request=fields(remove ? "removePin":"savePin")
        request["confirmed"]=true
        request["note"]=note
        request["x"]=point.x;request["z"]=point.z;request["y"]=height
        request["dimension"]=point.dimension
        saving=true
        Task {
            struct Reply:Decodable {let pins:[ExplorerPoint]}
            defer {saving=false}
            do {
                let result:Reply=try await Core.call(.worldPreview,request)
                pins=result.pins
                notice=remove ? "标记已移除":"已保存到启动器的本地标记。"
            } catch {notice=error.localizedDescription}
        }
    }
}
