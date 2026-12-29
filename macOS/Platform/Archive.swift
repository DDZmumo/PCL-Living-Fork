// SPDX-License-Identifier: MPL-2.0
import Foundation
import zlib

enum Compressed {
    static func inflate(_ input:Data, window:Int32, limit:Int) throws -> Data {
        guard !input.isEmpty, input.count <= 536_870_912, limit >= 0, limit <= 268_435_456 else { throw Issue("压缩数据大小超出限制。") }
        var stream = z_stream()
        guard inflateInit2_(&stream,window,ZLIB_VERSION,Int32(MemoryLayout<z_stream>.size)) == Z_OK else { throw Issue("初始化解压失败。") }
        defer { inflateEnd(&stream) }
        return try input.withUnsafeBytes { (raw:UnsafeRawBufferPointer) -> Data in
            stream.avail_in = uInt(input.count)
            stream.next_in = UnsafeMutablePointer(mutating:raw.bindMemory(to:Bytef.self).baseAddress)
            var output = Data()
            var buffer = [UInt8](repeating:0,count:32768)
            while true {
                let status = buffer.withUnsafeMutableBytes { data -> Int32 in
                    stream.next_out = data.bindMemory(to:Bytef.self).baseAddress
                    stream.avail_out = uInt(data.count)
                    return zlib.inflate(&stream,Z_NO_FLUSH)
                }
                let written = buffer.count - Int(stream.avail_out)
                guard output.count + written <= limit else { throw Issue("解压数据超过上限。") }
                output.append(contentsOf:buffer.prefix(written))
                if status == Z_STREAM_END { return output }
                guard status == Z_OK, written > 0 || stream.avail_in > 0 else { throw Issue("压缩数据已损坏。") }
            }
        }
    }
    static func crc(_ data:Data) -> UInt32 {
        data.withUnsafeBytes { (bytes:UnsafeRawBufferPointer) in UInt32(crc32(0,bytes.bindMemory(to:Bytef.self).baseAddress,uInt(bytes.count))) }
    }
}

// Central-directory reader for archive metadata. Never extracts an archive to the file system.
struct ZipReader {
    struct Member {
        let offset: Int, compressed: Int, length: Int, method:Int, crc:UInt32, symlink:Bool
    }
    let data:Data
    let members:[String:Member]
    private static func word(_ d:Data,_ p:Int) -> Int {
        Int(d[p]) + (Int(d[p+1]) << 8)
    }
    private static func number(_ d:Data,_ p:Int) -> Int {
        word(d,p) + (word(d,p+2) << 16)
    }
    init(_ file:URL) throws {
        guard !file.isLink, file.bytes >= 22, file.bytes <= 536_870_912 else { throw Issue("压缩包不存在或超出 512 MB。") }
        try self.init(data: Data(contentsOf:file,options:.mappedIfSafe))
    }
    init(data d:Data) throws {
        let error = Issue("压缩包格式不支持或已损坏。")
        guard d.count >= 22 else { throw error }
        var tail = d.count - 22
        let lower = max(0,tail-65535)
        while tail >= lower {
            if Self.number(d,tail) == 0x06054b50 && tail + 22 + Self.word(d,tail+20) == d.count { break }
            tail -= 1
        }
        guard tail >= lower,Self.word(d,tail+4) == 0,Self.word(d,tail+6) == 0 else { throw error }
        let count = Self.word(d,tail+10)
        var pos = Self.number(d,tail+16), map:[String:Member] = [:]
        guard count < 65535, pos + Self.number(d,tail+12) <= tail else { throw error }
        for _ in 0..<count {
            guard pos+46 <= tail, Self.number(d,pos) == 0x02014b50, Self.word(d,pos+8) & 1 == 0 else { throw error }
            let n = Self.word(d,pos+28),extra = Self.word(d,pos+30),comment = Self.word(d,pos+32)
            let end = pos + 46 + n + extra + comment
            guard end <= tail, n <= 4096 else { throw error }
            if let name = String(data:d[(pos+46)..<(pos+46+n)],encoding:.utf8), !name.hasSuffix("/") {
                guard map[name] == nil else { throw Issue("压缩包有重名条目。") }
                map[name] = Member(offset:Self.number(d,pos+42),compressed:Self.number(d,pos+20),
                                   length:Self.number(d,pos+24),method:Self.word(d,pos+10),
                                   crc:UInt32(Self.number(d,pos+16)),symlink:Self.word(d,pos+40) & 0xf000 == 0xa000)
            }
            pos = end
        }
        data = d
        members = map
    }
    func read(_ key:String,limit:Int = 2_097_152) throws -> Data {
        guard let entry = members[key], !entry.symlink, entry.length <= limit, entry.compressed <= max(limit*2,32768),
              entry.offset + 30 <= data.count, Self.number(data,entry.offset) == 0x04034b50 else { throw Issue("无法读取包内文件 \(key)。") }
        let start = entry.offset + 30 + Self.word(data,entry.offset+26) + Self.word(data,entry.offset+28)
        guard start + entry.compressed <= data.count else { throw Issue("压缩文件偏移无效。") }
        let raw = data.subdata(in:start..<(start+entry.compressed))
        let output:Data
        switch entry.method {
        case 0: output = raw
        case 8: output = try Compressed.inflate(raw,window:-15,limit:entry.length)
        default: throw Issue("不支持这种压缩方式。")
        }
        guard output.count == entry.length,Compressed.crc(output) == entry.crc else { throw Issue("压缩文件校验失败。") }
        return output
    }
}

