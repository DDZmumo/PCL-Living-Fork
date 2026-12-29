// SPDX-License-Identifier: MPL-2.0
// Small synthetic Anvil worlds for tests and UI captures. No player save is involved.
import Foundation
import zlib

enum MapFixture {
    static func number<T:FixedWidthInteger>(_ value:T)->Data {
        var n = value.bigEndian
        return withUnsafeBytes(of:&n) {Data($0)}
    }
    static func string(_ value:String) -> Data {
        number(UInt16(value.utf8.count)) + Data(value.utf8)
    }
    static func field(_ kind:UInt8,_ name:String,_ body:Data) -> Data {
        Data([kind]) + string(name) + body
    }
    static func compound(_ name:String,_ body:Data) -> Data { field(10,name,body+Data([0])) }
    static func level(modern:Bool,x:Int,z:Int) -> Data {
        var meta = field(8,"LevelName",string("山海之间"))
        meta += compound("Version",field(8,"Name",string(modern ? "26.2":"1.21.11")))
        meta += field(3,"GameType",number(Int32(0)))
        if modern {
            let pos = number(Int32(3))+number(Int32(x))+number(Int32(78))+number(Int32(z))
            meta += compound("spawn",field(11,"pos",pos))
        } else {
            meta += field(3,"SpawnX",number(Int32(x))) + field(3,"SpawnZ",number(Int32(z)))
        }
        return compound("",compound("Data",meta))
    }
    static func elevation(_ x:Int,_ z:Int) -> Int {
        let a = Double(x),b = Double(z)
        func hill(_ u:Double,_ v:Double,_ scale:Double) -> Double {
            exp(-((a-u)*(a-u)+(b-v)*(b-v))/(scale*scale))
        }
        let rock = 123*hill(-61,-68,44) + 84*hill(-93,-26,32) + 104*hill(75,64,49)
        let ridges = 44*hill(92,-83,54) + 48*hill(-22,103,38) + 37*hill(60,-49,36)
        let variation = 5*sin(a/10+b/20) + 4*cos(b/6) + 8*sin(b/19-a/21) + 2*cos(a/2)*sin(b/3)
        let shore = a - 31*sin(b/36) + 7*cos(b/12)
        let valley = 44*exp(-shore*shore/410)
        return Int(70 + rock + ridges + variation - valley)
    }
    static func chunk(x:Int,z:Int,raw:Bool) throws -> Data {
        var surface = [UInt64](repeating:0,count:37),floor = surface
        for i in 0..<256 {
            let h = elevation(x*16+i%16,z*16+i/16)
            surface[i/7] |= UInt64(max(62,h)+65) << ((i%7)*9)
            floor[i/7] |= UInt64(h+65) << ((i%7)*9)
        }
        func words(_ name:String,_ values:[UInt64]) -> Data {
            var buf = number(Int32(values.count))
            for value in values {buf.append(number(value))}
            return field(12,name,buf)
        }
        let height = words("WORLD_SURFACE",surface) + words("OCEAN_FLOOR",floor)
        var data = field(3,"xPos",number(Int32(x))) + field(3,"zPos",number(Int32(z)))
        data += field(3,"yPos",number(Int32(-4)))
        data += field(9,"sections",Data([10,0,0,0,1]) + field(8,"name",string("example")) + Data([0]))
        data += compound("Heightmaps",height)
        let nbt = compound("",data)
        if raw { return Data([3])+nbt }
        var length = compressBound(uLong(nbt.count))
        var bytes = [UInt8](repeating:0,count:Int(length))
        let code = nbt.withUnsafeBytes { input in compress2(&bytes,&length,input.bindMemory(to:Bytef.self).baseAddress,uLong(input.count),1) }
        guard code == Z_OK else { throw Issue("Test region compression") }
        return Data([2]) + Data(bytes.prefix(Int(length)))
    }
    // A local, synthetic structure. The single-block variant checks the parser,
    // the larger one makes framing and transparency visible in window captures.
    static func schematic(_ file:URL,pavilion:Bool=false) throws {
        func integer(_ i:Int)->Data {number(Int32(i))}
        func vector(_ label:String,_ x:Int,_ y:Int,_ z:Int)->Data {
            field(9,label,Data([3])+integer(3)+integer(x)+integer(y)+integer(z))
        }
        func list(_ label:String,_ items:[Data])->Data {
            var data=Data([10])+integer(items.count)
            for item in items {data+=item;data.append(0)}
            return field(9,label,data)
        }
        let palette=pavilion ? ["grass_block","stone_bricks","spruce_log","oak_planks","dark_prismarine","gold_block","red_terracotta"]:["stone"]
        let edge=pavilion ? 17:1
        var blocks=[Data]()
        func block(_ x:Int,_ y:Int,_ z:Int,_ material:Int) {
            blocks.append(vector("pos",x,y,z)+field(3,"state",integer(material)))
        }
        if pavilion {
            for x in 0..<edge {for z in 0..<edge {
                let r=max(abs(x-8),abs(z-8))
                if abs(x-8)+abs(z-8)<=13 {block(x,0,z,r<=5 || abs(x-8)<=1 || abs(z-8)<=1 ? 1:0)}
                if r<=4 {block(x,1,z,r==4 ? 1:3)}
                if abs(x-8)==3 && abs(z-8)==3 {for y in 2...6 {block(x,y,z,2)}}
                else if r==3 {block(x,6,z,6)}
                if r<=5 {block(x,12-r,z,r==5 ? 2:4)}
            }}
            block(8,13,8,5)
        } else {block(0,0,0,0)}
        var body=field(3,"DataVersion",integer(3465))
        body+=vector("size",edge,pavilion ? 14:1,edge)
        body+=list("palette",palette.map{field(8,"Name",string("minecraft:"+$0))})
        body+=list("blocks",blocks)
        body+=list("entities",[])
        let nbt=compound("",body)
        guard let gz=gzopen(file.path,"wb") else {throw Issue("could not create schematic")}
        let written=nbt.withUnsafeBytes{gzwrite(gz,$0.baseAddress,UInt32($0.count))}
        guard gzclose(gz)==Z_OK && written==nbt.count else {throw Issue("schematic compression")}
    }
    static func make(_ world:URL,modern:Bool,side:Int = 128,x:Int = 0,z:Int = 0) throws {
        let base = world.plus(modern ? "dimensions/minecraft/overworld/region":"region")
        try base.makeDir()
        try level(modern:modern,x:x,z:z).write(to:world.plus("level.dat"))
        if modern {
            let seed = world.plus("data/minecraft/world_gen_settings.dat")
            try seed.up.makeDir()
            try compound("",compound("data",field(4,"seed",number(Int64(-100))))).write(to:seed)
        }
        var regions:[String:Data] = [:]
        for j in (-side/32)..<(side/32) {
            for i in (-side/32)..<(side/32) {
                let key = "r.\(i >> 5).\(j >> 5).mca"
                let blob = try chunk(x:i,z:j,raw:(i+j)%2 == 0)
                guard blob.count + 4 <= 4096 else { throw Issue("Test region sector limit") }
                var file = regions.removeValue(forKey:key) ?? Data(count:8192)
                let index = ((i & 31)+(j & 31)*32)*4
                file.replaceSubrange(index..<(index+4),with:number(UInt32((file.count/4096)*256+1)))
                file.append(number(UInt32(blob.count)))
                file.append(blob)
                file.append(Data(count:4096-4-blob.count))
                regions[key] = file
            }
        }
        for (key,file) in regions { try file.write(to:base.plus(key)) }
    }
}

