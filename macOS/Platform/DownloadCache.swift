// SPDX-License-Identifier: MPL-2.0
import Foundation

// Reuse completed, digest-verified inputs when an installation is interrupted.
// Only immutable Mojang/Maven files go here, never auth responses, user files,
// generated patches or unverified catalogs. The stage remains disposable.
struct VerifiedDownloads:Sendable {
    let directory:URL
    static let sources:Set<String> = [
        "piston-data.mojang.com","launcher.mojang.com","libraries.minecraft.net",
        "maven.minecraftforge.net","maven.neoforged.net"
    ]
    init(_ layout:Layout) throws {
        directory = try layout.cache.confined("verified-installer-v1")
    }
    static func accepts(_ item:RemoteFile) -> Bool {
        guard item.fixed,item.size>0,item.size<=512*1024*1024,!item.executable,
              let address=URL(string:item.address) else {return false}
        return OriginPolicy.valid(address,hosts:Self.sources)
    }
    func cached(_ item:RemoteFile)throws -> RemoteFile {
        guard Self.accepts(item) else {
            throw Issue("未识别或缺少校验信息的安装文件。")
        }
        return RemoteFile(item.address,try directory.confined(item.hash+".blob"),item.hash,item.size,displayName:item.local.leaf).reusing(item.reuseKey)
    }
    func transfer(_ files:[RemoteFile],title:String,network:Bool,report:@escaping Report) async throws {
        var pending = [(source:RemoteFile,target:RemoteFile)]()
        for target in files {
            try Task.checkCancellation()
            if !target.good(true) {pending.append((try cached(target),target))}
        }
        guard !pending.isEmpty else {report(title,1);return}
        try directory.makeDir()
        defer {prune()}
        try await Batch.transfer(pending.map(\.source),title:title,full:true,network:network,report:Batch.scale(report,0,0.94))
        for (source,target) in pending {
            try Task.checkCancellation()
            guard !source.local.isLink,source.local.bytes==Int64(target.size),
                  !target.local.isLink,!target.local.up.isLink else {throw Issue("安装文件路径或大小已改变。")}
            let bytes = try Data(contentsOf:source.local,options:.mappedIfSafe)
            try Digest.check(bytes,target.hash,target.size)
            try target.local.up.makeDir()
            try bytes.write(to:target.local,options:.atomic)
            try? fs.setAttributes([.modificationDate:Date()],ofItemAtPath:source.local.path)
        }
        report(title,1)
    }
    // Keep only recognized cache objects and never follow links. An older
    // cache entry can always be re-created from its original verified source.
    func prune(limit:Int64 = 768*1024*1024) {
        guard directory.folder,!directory.isLink else {return}
        let oldest = Date().addingTimeInterval(-30*86400)
        let items = directory.children().compactMap { file -> (URL,Int64,Date)? in
            let key = file.deletingPathExtension().leaf
            guard file.pathExtension=="blob",key.isHex,[40,64,128].contains(key.count),!file.isLink,
                  (try? file.resourceValues(forKeys:[.isRegularFileKey]).isRegularFile)==true else {return nil}
            return (file,max(0,file.bytes),file.modified)
        }.sorted{$0.2 > $1.2}
        var total:Int64 = 0
        for (file,size,time) in items {
            if time<oldest || size>limit-total {
                guard !file.isLink,!file.folder,file.inside(directory) else {continue}
                try? fs.removeItem(at:file)
            } else {total+=size}
        }
    }
}
