// SPDX-License-Identifier: MPL-2.0
import Foundation
import CoreGraphics

extension Tests {
    // Two separated stone sections in chunk (0,0). The map test
    // reads real section palettes; the terrain-sheet fixture tests heightmaps.
    static func stoneColumn(_ folder:URL) throws {
        typealias N=MapFixture
        let typed=N.field(8,"Name",N.string("minecraft:stone")) + Data([0])
        let list=Data([10,0,0,0,1])
        let palette=N.field(9,"palette",list+typed)
        let blocks=N.compound("block_states",palette)
        func section(_ y:UInt8)->Data {N.field(1,"Y",Data([y]))+blocks+Data([0])}
        var data=N.field(3,"DataVersion",N.number(Int32(3953)))
        data+=N.field(8,"Status",N.string("minecraft:full"))
        data+=N.field(3,"xPos",N.number(Int32(0)))+N.field(3,"zPos",N.number(Int32(0)))
        data+=N.field(9,"sections",Data([10,0,0,0,2])+section(0)+section(3))
        let bytes=Data([3])+N.compound("",data)
        var file=Data(count:8192)
        file.replaceSubrange(0..<4,with:N.number(UInt32(513)))
        file.replaceSubrange(4096..<4100,with:N.number(UInt32(1234)))
        file.append(N.number(UInt32(bytes.count)))
        file.append(bytes)
        file.append(Data(count:12288-file.count))
        try folder.plus("region").makeDir()
        try file.write(to:folder.plus("region/r.0.0.mca"))
    }

    static func explorerChecks(_ layout:Layout) async throws {
        var c=ExplorerCamera()
        try expect(c.stepsTo3D==8 && c.scale==4 && !c.threeD,"original seed scale and countdown")
        let pivot=CGPoint(x:91.5,y:-44.25)
        c.move(-321.25,-16.75)
        let selected=c.ground(pivot)
        var scales=Set<Double>()
        for _ in 0..<24 {
            c.zoom(steps:1,at:pivot)
            scales.insert(c.scale)
            let fixed=c.ground(pivot)
            try expect(hypot(selected.x-fixed.x,selected.y-fixed.y)<0.0001,"zoom keeps cursor fixed across mode changes")
        }
        try expect(c.scale==0.03 && c.threeD && scales.count>=16,"deep zoom and lower bound")
        let old=c
        c.pan(CGPoint(x:0.25,y:-0.25))
        try expect(c.x != old.x && c.z != old.z,"sub-block panning")
        c.turn(to:43)
        let offset=c.offset(of:c.ground(pivot))
        try expect(hypot(offset.x-pivot.x,offset.y-pivot.y)<0.000001,"rotated projection inverts to screen point")
        c.zoom(to:0.649)
        try expect(c.threeD,"stable volume inside hysteresis band")
        c.zoom(to:0.65)
        try expect(!c.threeD && c.pitch==90,"3D exit threshold")
        c.zoom(to:0.451)
        try expect(!c.threeD && c.stepsTo3D==1,"plan inside hysteresis band")
        c.zoom(to:0.45)
        try expect(c.threeD && c.pitch==84,"3D entry threshold")
        c.zoom(steps:-30)
        try expect(c.scale==64 && !c.threeD,"upper bound")
        c.move(-30_000_012,30_000_029)
        try expect(c.x == -29_999_984 && c.z==29_999_984,"world boundaries")
        let session=MapSession()
        defer {session.stop()}
        func args(_ scale:Double,_ angle:Double=0,_ dim:Int=0,_ threeD:Bool=false)->Object {
            ["seed":"12345","version":"1.21.4","x":-450.25,"z":-140.75,"size":160,"scale":scale,
             "yaw":angle,"dimension":dim,"threeD":threeD]
        }
        func rgba(_ f:ExplorerFrame)->Data {f.image.dataProvider!.data! as Data}
        let far=try await session.render(args(64))
        try expect(!far.camera.threeD && far.pixelScale==64,"coarse tiles")
        let a=try await session.render(args(0.55))
        try expect(!a.camera.threeD && a.pixelScale==1 && a.camera.x == -450.25,"fractional map location")
        let b=try await session.render(args(0.45))
        try expect(b.camera.threeD && b.values.num("loaded")>0 && b.values.num("exact")==0,"seed voxel terrain")
        let h=try await session.render(args(0.55,0,0,true))
        try expect(h.camera.threeD && h.values.num("loaded")>0,"renderer keeps 3D until exit threshold")
        let z=try await session.render(args(0.65,0,0,true))
        try expect(!z.camera.threeD,"renderer returns to plan")
        let r=try await session.render(args(0.155,54))
        let s=try await session.render(args(0.155,112))
        try expect(r.camera.pitch<50 && r.image.width==320 && rgba(r) != rgba(s),"rotating the projected chunk volume")
        let n=try await session.render(args(0.155,54,-1))
        try expect(n.values.num("loaded")>0 && rgba(n) != rgba(r),"Nether has its own terrain")
        var end=args(0.12,0,1)
        end["x"]=0;end["z"]=0
        let island=try await session.render(end)
        try expect(island.camera.threeD && island.values.num("loaded")>0,"End island")
        var slice=args(0.155,54)
        slice["slice"]=35
        let underground=try await session.render(slice)
        try expect(rgba(underground) != rgba(r),"3D slice changes blocks")
        var other=args(0.155,54)
        other["seed"]="abc"
        let changed=try await session.render(other)
        try expect(rgba(changed) != rgba(r),"changing seed invalidates chunks")
        let restored=try await session.render(args(0.155,54))
        try expect(rgba(restored)==rgba(r),"restoring seed reproduces terrain")
        let folder=layout.cache.plus("地图真实方块测试")
        try stoneColumn(folder)
        var local:Object=["folder":folder.path,"cache":layout.cache.plus("Map Tests").path,
                          "x":8,"z":8,"size":128,"scale":0.04]
        let chunk=try await session.render(local)
        try expect(chunk.camera.threeD && chunk.values.num("exact")==1 && rgba(chunk).contains(where:{$0 != 0}),"saved block section is rendered")
        // At this angle both sections are visible. A previously distant
        // chunk retains only its surface until it re-enters the inner ring.
        var detail=local
        detail["scale"]=0.20;detail["size"]=420
        let near=try await session.render(detail)
        var distant=local
        distant["x"]=184;distant["size"]=480;distant["scale"]=0.45;distant["refresh"]=true
        let remote=try await session.render(distant)
        try expect(remote.values.num("loaded")==1,"outer ring contains the test column")
        let approached=try await session.render(detail)
        try expect(rgba(approached)==rgba(near),"approaching a surface-only chunk restores its lower sections")
        local["x"]=3000
        let missing=try await session.render(local)
        try expect(missing.values.num("loaded")==0 && !rgba(missing).contains(where:{$0 != 0}),"no invented chunks outside the save")
        local["scale"]=8
        let overview=try await session.render(local)
        try expect(!overview.camera.threeD && overview.pixelScale==8,"save zoom supports overview levels")
        session.stop()
        do {_=try await session.render(args(1));try expect(false,"disconnected map accepted another command")}
        catch is CancellationError {try expect(true,"closing map stops renderer")}
    }
}
