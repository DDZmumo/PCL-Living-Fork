// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum SchematicChecks {
    // A raw, big-endian Sponge v2 NBT file. The fixture palette fits in one-byte VarInts.
    private static func sponge(_ width:Int, _ height:Int, _ length:Int, _ blocks:[UInt8]) -> Data {
        var data = Data()
        func number<T:FixedWidthInteger>(_ value:T) {
            withUnsafeBytes(of:value.bigEndian) {data.append(contentsOf:$0)}
        }
        func tag(_ type:UInt8, _ name:String) {
            data.append(type)
            number(UInt16(name.utf8.count))
            data.append(contentsOf:name.utf8)
        }
        let palette = ["air","stone","oak_stairs[facing=east]","cave_air","void_air","structure_void","oak_stairs[facing=west]",
                       "grass_block","oak_log","oak_planks","red_terracotta","glass","gold_block","oak_leaves","water"]
        tag(10,"Schematic")
        tag(3,"Version"); number(Int32(2))
        tag(3,"DataVersion"); number(Int32(3955))
        tag(2,"Width"); number(Int16(width))
        tag(2,"Height"); number(Int16(height))
        tag(2,"Length"); number(Int16(length))
        tag(3,"PaletteMax"); number(Int32(palette.count))
        tag(10,"Palette")
        for (index,name) in palette.enumerated() {
            tag(3,"minecraft:"+name)
            number(Int32(index))
        }
        data.append(0)
        tag(7,"BlockData"); number(Int32(blocks.count))
        data.append(contentsOf:blocks)
        data.append(0)
        return data
    }

    static func run(_ directory:URL,out:URL) async throws {
        let manager = FileManager.default
        let root = directory.appendingPathComponent("投影测试 "+UUID().uuidString)
        let instance = root.appendingPathComponent("versions/Local")
        let folder = instance.appendingPathComponent("schematics")
        try manager.createDirectory(at:folder,withIntermediateDirectories:true)
        defer {try? manager.removeItem(at:root)}
        try Data(#"{"id":"Local","clientVersion":"1.21.1","libraries":[]}"#.utf8).write(to:instance.appendingPathComponent("Local.json"))
        let file = folder.appendingPathComponent("双层 台阶.schem")
        let base:Parameters = ["root":root.path,"id":"Local","kind":"schematics"]
        func selection() async throws -> Parameters {
            let inventory:LocalInventory = try await Core.call(.localResources,base)
            guard let row = inventory.items.first(where:{$0.id==file.lastPathComponent}) else {
                throw WorkbenchError("投影文件未出现在资源列表中")
            }
            return base.merging(["file":row.id,"stamp":row.stamp]) {_,new in new}
        }
        func reject(_ input:Parameters,_ message:String) async throws {
            do {
                let _:SchematicModel = try await Core.call(.schematicPreview,input)
            } catch is WorkbenchError {return}
            throw WorkbenchError("投影预览应拒绝"+message)
        }

        // Sponge stores X fastest, then Z, then Y. The two stair states share one material.
        let bytes = sponge(3,2,2,[1,2,0,3,4,5, 1,0,0,1,1,6])
        try bytes.write(to:file)
        let request = try await selection()
        let scene:SchematicModel = try await Core.call(.schematicPreview,request)
        try WorkbenchTests.require(scene.info.contains(file.lastPathComponent) && scene.dimensions=="3 × 2 × 2" && scene.warning==nil,"投影详情与三轴尺寸")
        try WorkbenchTests.require(scene.count==6 && scene.scale==1 && scene.voxels.count==24,"过滤空气、洞穴空气、虚空空气和结构空位")
        try WorkbenchTests.require(scene.palette.map(\.name)==["minecraft:stone","minecraft:oak_stairs"] &&
            scene.palette.map(\.count)==[4,2],"按材料合并不同朝向的重复方块")
        let points = Set(stride(from:0,to:scene.voxels.count,by:4).map {Array(scene.voxels[$0..<$0+4])})
        try WorkbenchTests.require(points==[[0,0,0,0],[1,0,0,1],[0,1,0,0],[0,1,1,0],[1,1,1,0],[2,1,1,1]],"投影坐标与调色板索引")
        let repeated:SchematicModel = try await Core.call(.schematicPreview,request)
        try WorkbenchTests.require(repeated.voxels==scene.voxels && (try Data(contentsOf:file))==bytes,"重复预览保持文件及几何数据不变")
        try await VoxelSceneChecks.schematic(request,instance:instance,out:out)

        try sponge(2,1,1,[0,3]).write(to:file,options:.atomic)
        try await reject(request,"已被替换的文件")
        let empty:SchematicModel = try await Core.call(.schematicPreview,try await selection())
        try WorkbenchTests.require(empty.count==0 && empty.palette.isEmpty && empty.voxels.isEmpty &&
            empty.dimensions=="2 × 1 × 1" && empty.warning != nil,"纯空气投影保留声明尺寸和提示")
        try sponge(25,20,25,[UInt8](repeating:1,count:12500)).write(to:file,options:.atomic)
        let large:SchematicModel = try await Core.call(.schematicPreview,try await selection())
        try WorkbenchTests.require(large.scale==2 && large.voxels.count==13*10*13*4 && large.count==12500 &&
            large.palette.first?.count==12500,"缩小预览网格时保留准确材料数量")
        // Build a tiny covered bridge to exercise the complete reader-to-Canvas path.
        var structure = [UInt8]()
        for y in 0..<9 {
            for z in -6...6 {
                for x in -8...8 {
                    let a = abs(x), b = abs(z)
                    var block:UInt8 = 0
                    if y == 0 {block = a>5 ? 7:14}
                    if y == 1 && b<3 {block = a>5 ? 1:9}
                    if y == 2 && b==2 {block = 9}
                    if b==2 && (a==5 || a==1) && (2...5).contains(y) {block = 8}
                    if a<7 && b<=3 && y==8-b {block = b==0 ? 12:10}
                    if a>5 && b>=4 && (x<0 || z<0) && y>0 && y<=4 {
                        if a==7 && b==5 {block = y<3 ? 8:13}
                        else if (2...3).contains(y) {block = 13}
                    }
                    structure.append(block)
                }
            }
        }
        try sponge(17,9,13,structure).write(to:file,options:.atomic)
        let bridge:SchematicModel = try await Core.call(.schematicPreview,try await selection())
        try await PresentationChecks.run(bridge,out:out)
        try await ExplorerPresentationChecks.run(bridge:bridge,input:try await selection(),out:out)
        try sponge(1,1,1,[31]).write(to:file,options:.atomic)
        try await reject(try await selection(),"越界调色板索引")

        // Keep the target inode and its contents intact, changing only the path to a link.
        try bytes.write(to:file,options:.atomic)
        let beforeLink = try await selection()
        let target = root.appendingPathComponent(file.lastPathComponent)
        try manager.moveItem(at:file,to:target)
        try manager.createSymbolicLink(at:file,withDestinationURL:target)
        try await reject(beforeLink,"指向实例外同一文件的链接")
        let afterLink:LocalInventory = try await Core.call(.localResources,base)
        try WorkbenchTests.require(afterLink.items.isEmpty,"投影资源列表排除链接")
        print("PASS Sponge preview, voxel coordinates, exact material counts, repeated reads, air filtering, scaling, malformed palette, stale selection and symlink refusal")
    }
}
