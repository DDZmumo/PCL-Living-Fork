// SPDX-License-Identifier: MPL-2.0
import Foundation

struct InstanceMetadata:Decodable,Sendable {
    let id:String
    let version:String
    let valid:Bool
    let reliable:Bool
    let isSnapshot:Bool
    let isFool:Bool
    let hasOptiFine:Bool
    let drop:Int
    let loaders:[String:String]
}
extension Instance {
    func enriched(_ info:InstanceMetadata?) -> Instance {
        guard let info = info else {return self}
        let identified = info.loaders.keys.map(Loader.parse).first{$0 != .vanilla}
        let type = loader == .vanilla ? identified ?? loader:loader
        let ver = loaderVersion.word ?? info.loaders[type.rawValue] ?? ""
        let key = (info.valid && info.reliable && info.version != "Unknown") ? info.version:base
        return Instance(root:root,name:name,game:game,base:key,loader:type,loaderVersion:ver,java:java,
                        kind:info.isFool ? "fool":info.isSnapshot ? "snapshot":kind,origin:origin,problem:problem)
    }
}
extension CoreBridge {
    static func identify(_ items:[Instance]) async throws -> [String:InstanceMetadata] {
        struct Result:Decodable {let entries:[InstanceMetadata]}
        var batch = [Object](),answer = [String:InstanceMetadata](),bytes = 0
        func send(_ group:[Object]) async throws -> [InstanceMetadata] {
            try JSONDecoder().decode(Result.self,from:await response(.instances,["entries":group])).entries
        }
        if items.isEmpty {
            let status = try await call(.identity)
            guard status.str("arch") == "Arm64",status.str("assembly") == "PCLCS",status.str("version") == Product.version else {
                throw Issue("PCLLF 核心版本与启动器不一致。")
            }
        }
        for item in items where item.origin != .prism {
            guard let data = try? VersionInfo.read(root:item.root,name:item.name).json,
                  let size = try? JSONSerialization.data(withJSONObject:data).count, size < 16_777_216 else {continue}
            if !batch.isEmpty && size + bytes > 6_291_456 {
                for info in try await send(batch) {answer[info.id] = info}
                batch = [];bytes = 0
            }
            batch.append(["name":item.name,"json":data,"id":item.id])
            bytes += size
        }
        if !batch.isEmpty {
            for info in try await send(batch) {answer[info.id] = info}
        }
        return answer
    }
}
