// SPDX-License-Identifier: MPL-2.0
import Darwin
import Foundation

struct PackageStatus:Decodable {
    let name,version,minecraft,loader:String
    let format,project,revision:String?
    let needsOriginal,backups:Bool
}

struct PackageReview:Decodable {
    struct Conflict:Decodable,Identifiable {
        let id:Int
        let key,mine,author:String
    }
    struct File:Decodable,Identifiable {
        let id:Int
        let path,title,reason:String
        let local:String?
        let conflict,chosen,canChoose,canSwitch,disabled,previewOnly:Bool
        let keys:[Conflict]?
        var needsChoice:Bool {canChoose || keys?.isEmpty == false || (canSwitch && disabled)}
    }
    struct Suggestion:Decodable {
        let path,kind,details:String
    }
    let proof,title,version,format,minecraft,loader:String
    let optiFine:String?
    let runtime,requiresInstaller,requiresLegacy,unknown:Bool
    let changes:[File]
    let skipped,warnings,errors:[String]
    let skippedCount:Int
    let suggestions:[Suggestion]
}

struct PackageFileChoice:Equatable {
    var chosen:Bool?
    var disabled:Bool?
    var keys:Set<Int> = []

    func request(id:Int)->Parameters {
        var result:Parameters = ["id":id]
        result["chosen"] = chosen
        result["disabled"] = disabled
        if !keys.isEmpty {result["keys"] = keys.sorted()}
        return result
    }
}

// The review keeps the exact selected ZIP alive, alongside the independently
// re-verified download cache. A local file supplied by the player is never owned.
struct PackageSource {
    let archive:URL
    var modrinth:PackLease?
    var curse:CurseLease?
    var title:String {modrinth?.title ?? curse?.title ?? archive.lastPathComponent}
    var project:String? {modrinth?.project ?? curse?.project}
    var revision:String? {modrinth?.revision ?? curse?.revision}
}

final class PackageSession:Identifiable {
    let id = UUID()
    let source:PackageSource
    let original:URL?
    let folder:URL
    private let descriptor:Int32
    private let cache:Parameters
    init(_ source:PackageSource,original:URL?) throws {
        self.source = source
        self.original = original
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("PCLLF-review-"+id.uuidString,isDirectory:true)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        let file = open(folder.path,O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        guard file >= 0 else {_ = rmdir(folder.path);throw WorkbenchError("无法创建整合包缓存。")}
        do {cache = try ResourceExport.destination(folder)}
        catch {close(file);_ = rmdir(folder.path);throw error}
        descriptor = file
    }

    func request(_ scope:InstanceRevision,action:String,proof:String? = nil,
                 edits:[Int:PackageFileChoice] = [:])->Parameters {
        var input = scope.input
        input["action"] = action
        input["archive"] = source.archive.path
        input["original"] = original?.path
        input["cache"] = cache
        input["project"] = source.project
        input["revision"] = source.revision
        input["proof"] = proof
        input["useCurseForge"] = source.archive.pathExtension.lowercased() == "zip" || original?.pathExtension.lowercased() == "zip"
        if !edits.isEmpty {input["choices"] = edits.sorted{$0.key < $1.key}.map{$0.value.request(id:$0.key)}}
        return input
    }

    deinit {
        let dir = folder
        let file = descriptor
        DispatchQueue.global(qos:.utility).async {
            defer {close(file)}
            var saved = stat(), current = stat()
            guard fstat(file,&saved) == 0,lstat(dir.path,&current) == 0,
                  saved.st_dev == current.st_dev,saved.st_ino == current.st_ino else {return}
            let names = (try? FileManager.default.contentsOfDirectory(atPath:dir.path)) ?? []
            for name in names where name.count == 69 && name.hasSuffix(".blob") && name.prefix(64).allSatisfy(\.isHexDigit) {
                _ = unlinkat(file,name,0)
            }
            if lstat(dir.path,&current) == 0,saved.st_dev == current.st_dev,saved.st_ino == current.st_ino {
                _ = rmdir(dir.path)
            }
        }
    }
}
