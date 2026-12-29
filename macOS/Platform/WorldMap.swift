// SPDX-License-Identifier: MPL-2.0
import Foundation
import CoreGraphics

// The viewer never creates terrain or opens a region for writing.
struct WorldSquare: Hashable, Sendable {
    var x:Int
    var z:Int
    var side:Int
    init(x:Int = 0,z:Int = 0,side:Int = 256) {
        self.x = max(-30_000_000,min(30_000_000,x))
        self.z = max(-30_000_000,min(30_000_000,z))
        self.side = [128,256,512].contains(side) ? side : 256
    }
    var left:Int { (x >> 4) * 16 - side/2 }
    var top:Int { (z >> 4) * 16 - side/2 }
    func moved(_ dx:Int,_ dz:Int) -> Self { Self(x:x+dx*side/2,z:z+dz*side/2,side:side) }
    static func initial(_ folder:URL) -> Self {
        if let url = try? folder.confined("level.dat"), let summary = try? World.info(url),
           let x = summary.spawnX,let z = summary.spawnZ { return Self(x:x,z:z) }
        return Self()
    }
}

private final class AnvilRegion {
    let handle:FileHandle
    let locations:Data
    let size:Int64
    init(_ url:URL) throws {
        let attrs = try url.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey])
        guard attrs.isRegularFile == true,attrs.isSymbolicLink == false,let length = attrs.fileSize,
              length >= 8192 else {throw Issue("区域文件不完整。")}
        let file = try FileHandle(forReadingFrom:url)
        guard let bytes = try file.read(upToCount:4096),bytes.count == 4096 else {
            try? file.close()
            throw Issue("无法读取区域索引。")
        }
        handle = file
        size = Int64(length)
        locations = bytes
    }
    deinit { try? handle.close() }
    func chunk(x:Int,z:Int) throws -> NBTReader? {
        let p = ((x & 31) + (z & 31)*32) * 4
        let sector = locations[p..<(p+3)].reduce(0) { ($0 << 8) | Int($1) }
        let allocated = Int(locations[p+3])*4096
        if sector == 0 && allocated == 0 { return nil }
        let offset = sector * 4096
        guard sector >= 2, allocated >= 4096, Int64(offset+allocated) <= size else { throw Issue("区域偏移无效。") }
        try handle.seek(toOffset:UInt64(offset))
        guard let frame = try handle.read(upToCount:5),frame.count == 5 else { throw Issue("区块头不完整。") }
        let len = frame.prefix(4).reduce(0) { ($0 << 8) | Int($1) }
        guard len > 1, len + 4 <= allocated, let body = try handle.read(upToCount:len-1), body.count == len-1 else {
            throw Issue("区块数据损坏。")
        }
        let bytes:Data
        switch frame[4] {
        case 1: bytes = try Compressed.inflate(body,window:31,limit:4*1024*1024)
        case 2: bytes = try Compressed.inflate(body,window:15,limit:4*1024*1024)
        case 3: bytes = body
        default: throw Issue("暂不支持这种区域压缩方式。")
        }
        var reader = NBTReader(data:bytes,terrain:true)
        _ = try reader.scan()
        guard reader.surface.count == 37 else { throw Issue("缺少可读取的区块高度图。") }
        return reader
    }
}

struct TerrainMap:Sendable {
    static let missing = Int16.min
    let area:WorldSquare
    let heights:[Int16]
    let depths:[UInt8]
    let loaded:Int
    let skipped:Int
    let minimum:Int
    let maximum:Int
    let colors:Data
    init(area:WorldSquare, heights:[Int16], depths:[UInt8], loaded:Int, skipped:Int) throws {
        guard [128,256,512].contains(area.side) else { throw Issue("地图范围无效。") }
        let count = area.side * area.side
        guard heights.count == count,depths.count == count else { throw Issue("地图尺寸无效。") }
        self.area = area;self.heights = heights;self.depths = depths;self.loaded = loaded;self.skipped = skipped
        var lowest = Int16.max,highest = Int16.min
        for y in heights where y != Self.missing { lowest = min(lowest,y); highest = max(highest,y) }
        minimum = highest == Self.missing ? 0 : Int(lowest)
        maximum = highest == Self.missing ? 0 : Int(highest)
        colors = try Self.paint(heights,depths,side:area.side)
    }
    var hasTerrain:Bool { loaded > 0 && maximum >= minimum && heights.contains(where:{$0 != Self.missing}) }
    static func read(_ folder:URL,area:WorldSquare,report:Report = {_,_ in}) throws -> TerrainMap {
        guard !folder.isLink,folder.folder,[128,256,512].contains(area.side),
              (-30_000_000...30_000_000).contains(area.x),(-30_000_000...30_000_000).contains(area.z) else { throw Issue("请选择有效的世界目录与坐标。") }
        let modern = try folder.confined("dimensions/minecraft/overworld/region")
        let regions = try modern.folder ? modern : folder.confined("region")
        guard regions.folder else { throw Issue("没有主世界区域文件，请在游戏中生成并保存世界后重试。") }
        let w = area.side, span = w/16
        var heights = [Int16](repeating:missing,count:w*w)
        var depths = [UInt8](repeating:0,count:w*w)
        var opened:[String:AnvilRegion] = [:], absent = Set<String>(), bad = Set<String>()
        var valid = 0,skipped = 0
        for j in 0..<span {
            try Task.checkCancellation()
            report("读取主世界",Double(j)/Double(span))
            for i in 0..<span {
                try Task.checkCancellation()
                let x = (area.left >> 4)+i, z = (area.top >> 4)+j
                let key = "r.\(x >> 5).\(z >> 5).mca"
                if absent.contains(key) { continue }
                if bad.contains(key) { skipped += 1;continue }
                if opened[key] == nil {
                    do {
                        let source = try regions.confined(key)
                        if !source.exists {absent.insert(key); continue}
                        opened[key] = try AnvilRegion(source)
                    } catch { bad.insert(key); skipped += 1;continue }
                }
                do {
                    guard let chunk = try opened[key]?.chunk(x:x,z:z) else { continue }
                    let base = chunk.baseY ?? (chunk.legacyLevel ? 0 : -64)
                    let floor = chunk.floor, surface = chunk.surface
                    for index in 0..<256 {
                        let k = index/7, shift = (index%7)*9
                        let encoded = Int((surface[k] >> shift) & 511)
                        guard encoded > 0 else {continue}
                        let height = base + encoded - 1
                        let dest = (j*16+index/16)*w + i*16+index%16
                        heights[dest] = Int16(height)
                        // Sea level with a lower solid floor is only an estimate of water.
                        if floor.count == 37 && height == 62 {
                            let bed = Int((floor[k] >> shift) & 511)
                            if bed > 0 && bed < encoded {depths[dest] = UInt8(clamping:encoded-bed)}
                        }
                    }
                    valid += 1
                } catch { skipped += 1 }
            }
        }
        try Task.checkCancellation()
        report("绘制地形",1)
        return try TerrainMap(area:area,heights:heights,depths:depths,loaded:valid,skipped:skipped)
    }
    // Original elevation palette. No game textures or biome data are needed.
    private static func paint(_ heights:[Int16],_ depths:[UInt8],side:Int) throws -> Data {
        var bytes = [UInt8](repeating:0,count:heights.count*4)
        let ramp:[(Int,Int,Int,Int)] = [
            (-64,51,79,99),(36,53,133,134),(61,86,168,146),(63,219,206,148),
            (67,163,202,125),(83,80,165,114),(105,66,132,105),(133,165,164,118),
            (157,180,150,122),(188,161,164,179),(210,220,234,239),(280,249,252,255)
        ]
        let colors:[(Int,Int,Int)] = (-64...280).map { height in
            let high = ramp.firstIndex(where:{$0.0 >= height}) ?? (ramp.count-1)
            let b = ramp[high],a = ramp[max(0,high-1)]
            func mix(_ start:Int,_ end:Int) -> Int { start + (end-start)*(height-a.0)/max(1,b.0-a.0) }
            return (mix(a.1,b.1),mix(a.2,b.2),mix(a.3,b.3))
        }
        for z in 0..<side {
            if z%16 == 0 { try Task.checkCancellation() }
            for x in 0..<side {
                let p = z*side+x
                if heights[p] == missing { continue }
                let h = Int(heights[p])
                func at(_ i:Int) -> Int { heights[i] == missing ? h : Int(heights[i]) }
                let dx = (x+1<side ? at(p+1):h) - (x>0 ? at(p-1):h)
                let dz = (z+1<side ? at(p+side):h) - (z>0 ? at(p-side):h)
                let shade = max(-70,min(46,(dx+dz)*8))
                var (r,g,b) = colors[max(0,min(344,h+64))]
                let depth = Int(depths[p])
                if depth > 0 {
                    r = max(27,69-depth*2)
                    g = max(84,185-depth*3)
                    b = max(153,210-depth)
                }
                let scale = 256 + (depth > 0 ? shade/3:shade)
                bytes[p*4] = UInt8(clamping:r*scale/256)
                bytes[p*4+1] = UInt8(clamping:g*scale/256)
                bytes[p*4+2] = UInt8(clamping:b*scale/256)
                bytes[p*4+3] = 255
            }
        }
        return Data(bytes)
    }
    func raster() -> CGImage? {
        guard let provider = CGDataProvider(data:colors as CFData) else {return nil}
        return CGImage(width:area.side,height:area.side,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:area.side*4,
                       space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGBitmapInfo(rawValue:CGImageAlphaInfo.premultipliedLast.rawValue),
                       provider:provider,decode:nil,shouldInterpolate:false,intent:.defaultIntent)
    }
}

