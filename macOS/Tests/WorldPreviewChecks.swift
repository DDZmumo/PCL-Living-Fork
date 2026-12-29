// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor enum WorldPreviewChecks {
    private static func verify(_ pass:Bool,_ name:String) throws {
        if !pass {throw WorkbenchError("世界探索器检查失败 · "+name)}
    }

    // A negative region containing two vertical sections, next to one invalid
    // location record. Nothing here is taken from a user's Minecraft directory.
    static func chunkFixture()->Data {
        var bytes=Data()
        func number<T:FixedWidthInteger>(_ n:T) {withUnsafeBytes(of:n.bigEndian){bytes.append(contentsOf:$0)}}
        func text(_ value:String) {number(UInt16(value.utf8.count));bytes.append(contentsOf:value.utf8)}
        func tag(_ kind:UInt8,_ label:String) {bytes.append(kind);text(label)}
        tag(10,"")
        tag(3,"DataVersion");number(Int32(3955))
        tag(3,"xPos");number(Int32(-1))
        tag(3,"zPos");number(Int32(-1))
        tag(8,"Status");text("minecraft:full")
        tag(9,"sections");bytes.append(10);number(Int32(2))
        for (level,block) in [(3,"stone"),(4,"grass_block")] {
            tag(1,"Y");bytes.append(UInt8(level))
            tag(10,"block_states")
            tag(9,"palette");bytes.append(10);number(Int32(1))
            tag(8,"Name");text("minecraft:"+block)
            bytes.append(0);bytes.append(0)
            tag(10,"biomes")
            tag(9,"palette");bytes.append(8);number(Int32(1))
            text("minecraft:plains")
            bytes.append(0);bytes.append(0)
        }
        tag(10,"structures")
        tag(10,"starts")
        for (key,id,chunkX) in [("village","minecraft:village_plains",-1),("stronghold","INVALID",-1),("mansion","minecraft:mansion",8)] {
            tag(10,key)
            tag(8,"id");text(id)
            tag(3,"ChunkX");number(Int32(chunkX))
            tag(3,"ChunkZ");number(Int32(-1))
            bytes.append(0)
        }
        bytes.append(0);bytes.append(0)
        bytes.append(0)
        var region=Data(repeating:0,count:12288)
        region[4094]=2;region[4095]=1
        region[4090]=99;region[4091]=1
        withUnsafeBytes(of:Int32(bytes.count+1).bigEndian){region.replaceSubrange(8192..<8196,with:$0)}
        region[8196]=3
        region.replaceSubrange(8197..<(8197+bytes.count),with:bytes)
        return region
    }

    static func run(_ temp:URL) async throws {
        let folder=temp.appendingPathComponent("WorldExplorer-"+UUID().uuidString)
        let home=folder.appendingPathComponent("profile")
        let archive=folder.appendingPathComponent("versions/Local/saves/Test")
        let regions=archive.appendingPathComponent("region")
        let fm=FileManager.default
        try fm.createDirectory(at:home,withIntermediateDirectories:true)
        defer {try? fm.removeItem(at:folder)}
        try cacheScope(folder)
        try fm.createDirectory(at:regions,withIntermediateDirectories:true)
        try Data("{}".utf8).write(to:folder.appendingPathComponent("versions/Local/Local.json"))
        let level=Data(base64Encoded:"H4sIAAAAAAAC/+NiYOBiYHFJLEnkYOD0SS1LzfFLzE1lYHs2d9+zedO5GNjDUouKM/PzOBhYIBKGekaGeoYMLAxcPonFJQE5iZWpKQwMjN3nn2YATRIIzy/KSXFPzQtOLSnJzEsvZmFgKU5NTfkPAs7zNjEwMAAA9wCWY3IAAAA=")!
        try level.write(to:archive.appendingPathComponent("level.dat"))
        let region=chunkFixture()
        let filename=regions.appendingPathComponent("r.-1.-1.mca")
        try region.write(to:filename)

        let catalog=try await ExplorerCatalog.read()
        try verify(catalog.versions.contains("1.21.4") && catalog.versions.contains("26.3") &&
                   Set(catalog.versions).count==catalog.versions.count && catalog.structures.count==25,"原生版本与结构清单")
        try await vanillaFallback(folder:folder,storage:home)
        let source=ExplorerInput(seed:"12345",version:"1.21.4",storage:home)
        let model=WorldExplorerModel(source)
        await model.initialize()
        try verify(model.info?.spawn?.x==96 && model.info?.spawn?.z == -32,"cubiomes 出生点")
        for dim in [0,-1,1] {
            var input=model.fields("map")
            input["dimension"]=dim;input["width"]=128;input["height"]=128
            let tile:MapRaster=try await Core.call(.worldPreview,input)
            let image=try tile.image()
            try verify(image.width==128 && tile.pixels.contains(where:{$0 != 0}),"三维度预测地图")
        }
        var probe=model.fields("probe")
        probe["x"] = -1;probe["z"]=0;probe["y"]=64
        let point:ExplorerProbe=try await Core.call(.worldPreview,probe)
        try verify(point.biome=="ocean" && !point.saved && point.slime != nil,"海洋群系与史莱姆区块")
        struct Found:Decodable {let point:ExplorerPoint?}
        probe["biome"]="ocean"
        let hit:Found=try await Core.call(.worldSearch,probe)
        try verify(hit.point?.x == -1 && hit.point?.z == 0,"按切片高度搜索群系")
        probe["biome"]=nil;probe["type"]=5;probe["x"] = -1408;probe["z"] = -1264
        let village:Found=try await Core.call(.worldSearch,probe)
        try verify(village.point?.x == -1408 && village.point?.z == -1264,"最近村庄")
        var sceneRequest=model.fields("scene")
        sceneRequest["radius"]=1;sceneRequest["depth"]=18
        let terrain:VoxelScene=try await Core.call(.worldPreview,sceneRequest)
        try verify(terrain.projected==9 && terrain.actual==0 && terrain.mesh.width==48,"三维种子区块")
        try VoxelSceneChecks.render(terrain)
        struct Pins:Decodable {let pins:[ExplorerPoint]}
        var pin=model.fields("savePin")
        pin["confirmed"]=true;pin["note"]="示例标记"
        let added:Pins=try await Core.call(.worldPreview,pin)
        try verify(added.pins.count==1,"保存标记")
        pin["action"]="removePin"
        let cleared:Pins=try await Core.call(.worldPreview,pin)
        try verify(cleared.pins.isEmpty,"删除标记")

        var save:Parameters=["root":folder.path,"id":"Local","storage":home.path,"world":"Test",
                             "x":-8,"z":-8,"width":128,"height":128,"zoom":0,"overlay":false,"action":"open"]
        let info:ExplorerInfo=try await Core.call(.worldPreview,save)
        try verify(info.saved && info.seed != nil,"只读 level.dat")
        save["expected"]=info.key
        save["action"]="map"
        let actual:MapRaster=try await Core.call(.worldPreview,save)
        let sample=actual.sample(x:-8,z:-8)
        try verify(sample?.1==79 && sample?.2 == true && actual.loaded==1 && actual.skipped>=1,"负坐标 Anvil 区块与损坏记录")
        let warm:MapRaster=try await Core.call(.worldPreview,save)
        try verify(warm.hits >= 1 && actual.pixels==warm.pixels,"地表缓存")
        var survey=save
        survey["action"]="survey";survey["radius"]=4
        let records:SavedArea=try await Core.call(.worldSearch,survey)
        try verify(records.regions==1 && records.loaded==1 && records.skipped>=1 && records.structures.count==1 &&
            records.structures.first?.name=="minecraft:village_plains" && records.markers.first?.x == -8 &&
            records.biomes.first?.count==16 && records.biomes.first?.name.contains("plains")==true,
            "存档结构起始区块和真实群系索引")
        save["overlay"]=true
        let forecast:MapRaster=try await Core.call(.worldPreview,save)
        func pixel(_ frame:MapRaster,_ x:Int,_ z:Int)->Data {
            let offset=((z-frame.top)*frame.width+x-frame.left)*4
            return frame.pixels.subdata(in:offset..<offset+4)
        }
        try verify(pixel(actual,-8,-8)==pixel(forecast,-8,-8) &&
            pixel(actual,8,8) != pixel(forecast,8,8),"预测仅补充未探索区域")
        save["action"]="probe";save["y"]=50
        let low:ExplorerProbe=try await Core.call(.worldPreview,save)
        try verify(low.saved && low.block=="minecraft:stone" && low.height==50,"读取下层真实方块")
        save["y"]=79
        let high:ExplorerProbe=try await Core.call(.worldPreview,save)
        try verify(high.saved && high.block=="minecraft:grass_block" && high.height==79,"读取地表方块")
        save["action"]="scene";save["overlay"]=false;save["radius"]=1
        let scene:VoxelScene=try await Core.call(.worldPreview,save)
        try verify(scene.actual==1 && scene.projected==0 && scene.mesh.blocks==8192,"存档三维场景保留原始方块")
        try VoxelSceneChecks.render(scene)
        try verify(try Data(contentsOf:filename)==region && Data(contentsOf:archive.appendingPathComponent("level.dat"))==level,"原存档不应改变")
        try verify(!fm.fileExists(atPath:archive.appendingPathComponent("WorldExplorer").path),"缓存和标记不写入存档")
        let original=archive.deletingLastPathComponent().appendingPathComponent("Moved")
        try fm.moveItem(at:archive,to:original)
        try fm.createSymbolicLink(at:archive,withDestinationURL:original)
        do {
            let _:ExplorerProbe = try await Core.call(.worldPreview,save)
            throw WorkbenchError("不应读取链接存档")
        } catch let e as WorkbenchError where !e.localizedDescription.contains("不应读取") {}
        print("PASS native seed, all dimensions, structures, biome, pins, Anvil cache, negative coordinates, overlay and no save writes")
    }

    private static func vanillaFallback(folder:URL,storage:URL) async throws {
        let local=folder.appendingPathComponent("versions/26.3")
        try FileManager.default.createDirectory(at:local,withIntermediateDirectories:true)
        let client=local.appendingPathComponent("26.3.jar")
        let invalid=Data("Not an official game client".utf8)
        try invalid.write(to:client)
        var input=ExplorerInput(seed:"12345",version:"26.3",storage:storage).parameters
        input["action"]="open"
        let info:ExplorerInfo=try await Core.call(.worldPreview,input)
        try verify(info.version=="26.3" && info.generation=="26.2" && info.exactJava==25,"精确版本与预测版本分开")
        input["root"]=folder.path
        input["action"]="inspectVanilla"
        input["expected"]=info.key
        let status:VanillaCheck=try await Core.call(.worldPreview,input)
        try verify(!status.ready && status.approval==nil && status.missing.isEmpty,"拒绝非官方客户端，不下载资源")
        input["action"]="scene"
        input["radius"]=1
        input["x"]=96
        input["z"] = -32
        input["exact"]=true
        input["textures"]=false
        let fallback:VoxelScene=try await Core.call(.worldPreview,input)
        try verify(fallback.generated==0 && fallback.notice != nil && fallback.projected==9 && fallback.sample==nil,
                   "缺失原版应显式回退到预测")
        input["dimension"] = -1
        do {
            let _:VoxelScene=try await Core.call(.worldPreview,input)
            throw WorkbenchError("不应伪造下界预测高度")
        } catch let e as WorkbenchError where !e.localizedDescription.contains("不应伪造") {}
        try verify(try Data(contentsOf:client)==invalid,"未通过校验的客户端保持原样")
        print("PASS local vanilla hash rejection, explicit forecast fallback, no invented Nether heights")
    }

    private static func cacheScope(_ temp:URL) throws {
        let root=temp.appendingPathComponent("Cache profile")
        let directory=root.appendingPathComponent("WorldExplorer")
        let fm=FileManager.default
        let key=String(repeating:"A",count:64)
        func file(_ relative:String)throws->URL {
            let url=directory.appendingPathComponent(relative)
            try fm.createDirectory(at:url.deletingLastPathComponent(),withIntermediateDirectories:true)
            try Data([1,2,3]).write(to:url)
            return url
        }
        let area="Generated/"+key+"/0/r.-1.0/"
        let chunk=try file(area+"c.-1.0.nbtz")
        let other=try file(area+"c.100.0.nbtz")
        let pin=try file("pins.json")
        let note=try file(area+"notes.txt")
        _=try file("Cache/"+key+"/-1/r.-1.0.tilecache")
        _=try file("Runtime/"+String(repeating:"b",count:40))
        try fm.createSymbolicLink(at:directory.appendingPathComponent(area+"c.-2.0.nbtz"),withDestinationURL:pin)
        try fm.linkItem(at:note,to:directory.appendingPathComponent(area+"c.-3.0.nbtz"))
        let branch=directory.appendingPathComponent("Generated/"+key)
        try fm.createSymbolicLink(at:branch.appendingPathComponent("1"),withDestinationURL:branch.appendingPathComponent("0"))
        let plan=try WorldCache.terrain.scan(root)
        // URL directory enumeration can expand /var to /private/var even if
        // the caller's temporary URL kept the shorter spelling.
        guard let only=plan.entries.first,let expected=CachePlan.Entry(chunk) else {throw WorkbenchError("未识别测试区块。")}
        try verify(plan.entries.count==1 && only.inode==expected.inode && only.device==expected.device &&
                   LaunchCommand.absolutePath(only.url)==LaunchCommand.absolutePath(chunk),
                   "拒绝软链接、硬链接和其他区域文件")
        try verify(try WorldCache.surfaces.scan(root).entries.count==1 && WorldCache.support.scan(root).entries.count==1,
                   "分开识别地表和官方支持文件")
        try Data([9,8]).write(to:chunk,options:.atomic)
        var touched=false
        do {try plan.clear{_ in touched=true};throw WorkbenchError("不应清理被替换的区块")}
        catch let e as WorkbenchError where !e.localizedDescription.contains("不应清理") {}
        try verify(!touched,"删除前拒绝缓存替换")
        try WorldCache.terrain.scan(root).clear {try fm.moveItem(at:$0,to:temp.appendingPathComponent("Moved cache"))}
        try verify(!fm.fileExists(atPath:chunk.path) && [pin,other,note].allSatisfy{fm.fileExists(atPath:$0.path)},
                   "只移动已确认的区块，保留标记和无关文件")
        let original=directory.appendingPathComponent("Generated")
        let moved=root.appendingPathComponent("Moved")
        _=try file(area+"c.-4.0.nbtz")
        try fm.moveItem(at:original,to:moved)
        try fm.createSymbolicLink(at:original,withDestinationURL:moved)
        try verify(try WorldCache.terrain.scan(root).entries.isEmpty,"拒绝链接缓存根目录")
        print("PASS preview cache scope, hard links, symlinks, replacement guard, pinned marks and unrelated files")
    }
}
