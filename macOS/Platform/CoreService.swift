// SPDX-License-Identifier: MPL-2.0
// The bundled macOS arm64 host runs LF's PCLCS.dll. No listeners or system .NET dependency.
import Foundation
import Darwin

struct CoreMemory:Decodable,Sendable {
    let automatic:Double
    let steps:[Double]
    var amount:Int { max(1024,min(Preferences.maxRAM,Int((automatic*1024).rounded()))) }
}
struct DependencyResult:Decodable,Identifiable,Sendable {
    struct Finding:Decodable,Sendable {
        let isError:Bool
        let kind:String
        let id:String?
        let message:String?
        let source:String?
    }
    var id:String {summary}
    let summary:String
    let hasErrors:Bool
    let metadataIncomplete:Bool
    let count:Int
    let issues:[Finding]
    var missing:[String] {
        Array(Set(issues.compactMap { item -> String? in
            guard item.isError,item.kind == "MissingRequired",let id = item.id,identifier(id),
                  !["java","minecraft","fabricloader","forge","neoforge","quilt_loader"].contains(id) else {return nil}
            return id
        })).sorted()
    }
}
struct LFSkin:Decodable,Identifiable,Hashable,Sendable {
    var id:String
    var name:String
    var width:Int
    var height:Int
    var model:Int
}
struct LFSkinBank:Decodable,Sendable {
    struct Assignment:Decodable,Sendable {
        let skinId:String?
        let capeId:String?
    }
    var entries:[LFSkin]
    var appearance:Assignment?
    var directory:String
}
enum CoreBridge {
    enum Operation:String {case identity,manifest,loaders,versions,instances,name,ram,modcheck,world,skin,locks,luck,search,favorites,map,schematic,options,linkComponent,history}
    static var binary:URL {
        #if PCLLF_TESTS
        let res = URL(fileURLWithPath:CommandLine.arguments[1]).plus("Resources")
        #else
        let res = Bundle.main.resourceURL!
        #endif
        return res.plus("MacCore/PCLLF.MacCore")
    }
    private static func execute(_ op:Operation,bytes:Data,exit:ChildExit) throws -> Data {
        let host = binary
        guard fs.isExecutableFile(atPath:host.path),!host.isLink else {throw Issue("找不到 PCLLF 核心，请检查应用文件。")}
        guard bytes.count < 26_214_400 else {throw Issue("提交给 PCLLF 的数据过大。")}
        let process = Process()
        process.executableURL = host
        process.arguments = [op.rawValue]
        let input = Pipe(),output = Pipe()
        _ = fcntl(input.fileHandleForWriting.fileDescriptor,F_SETNOSIGPIPE,1)
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        process.environment = ["PATH":"/usr/bin:/bin","HOME":fs.homeDirectoryForCurrentUser.path,
                               "TMPDIR":fs.temporaryDirectory.path,"LANG":"zh_CN.UTF-8",
                               "DOTNET_EnableDiagnostics":"0","DOTNET_MULTILEVEL_LOOKUP":"0",
                               "DOTNET_CLI_TELEMETRY_OPTOUT":"1"]
        try exit.start(process)
        let watchdog = DispatchWorkItem { [weak exit] in exit?.cancel() }
        DispatchQueue.global(qos:.utility).asyncAfter(deadline:.now()+(op == .linkComponent || op == .history ? 620:(op == .modcheck ? 135:35)),execute:watchdog)
        defer {
            watchdog.cancel()
            try? input.fileHandleForWriting.close()
            try? output.fileHandleForReading.close()
            if process.isRunning {exit.cancel()}
        }
        if op != .identity {try input.fileHandleForWriting.write(contentsOf:bytes)}
        try input.fileHandleForWriting.close()
        var data = Data()
        while let chunk = try output.fileHandleForReading.read(upToCount:65536),!chunk.isEmpty {
            if data.count+chunk.count > 32*1024*1024 { throw Issue("PCLLF 核心返回的数据过大。") }
            data.append(chunk)
        }
        guard exit.wait(8) else {throw Issue("等待 PCLLF 核心退出超时，请重试。")}
        guard !data.isEmpty,let json = try? parseObject(data) else {throw Issue("PCLLF 核心未返回结果（\(process.terminationStatus)）。")}
        guard process.terminationStatus == 0,json.flag("ok") else {throw Issue(json.str("error").word ?? "PCLLF 核心操作失败。")}
        return try JSONSerialization.data(withJSONObject:json.obj("value"))
    }
    static func response(_ op:Operation,_ payload:Object = [:]) async throws -> Data {
        try Task.checkCancellation()
        let bytes = try JSONSerialization.data(withJSONObject:payload,options:.withoutEscapingSlashes)
        let exit = ChildExit()
        // Only interrupt read-only queries. A restore, a component install or a
        // settings update must finish its writes even if its caller goes away.
        let canStop = [.identity,.manifest,.loaders,.versions,.instances,.name,.ram,.modcheck,.world,.search,.map,.schematic].contains(op)
        let result = try await withTaskCancellationHandler {
            do {
                return try await Task.detached(priority:.userInitiated){try execute(op,bytes:bytes,exit:exit)}.value
            } catch {
                try Task.checkCancellation()
                throw error
            }
        } onCancel: {
            if canStop {exit.cancel()}
        }
        try Task.checkCancellation()
        return result
    }
    static func call(_ op:Operation,_ payload:Object = [:]) async throws -> Object {
        try parseObject(await response(op,payload))
    }
    static func releases(_ data:Data) async throws -> [Release] {
        guard let text = String(data:data,encoding:.utf8) else {throw Issue("无法读取版本清单。")}
        return try Release.parse(await call(.manifest,["payload":text]))
    }
    static var totalGiB:Double {Double(ProcessInfo.processInfo.physicalMemory)/1073741824}
    static var availableGiB:Double {
        var info = vm_statistics64()
        var size = mach_msg_type_number_t(MemoryLayout<vm_statistics64_data_t>.stride / MemoryLayout<integer_t>.stride)
        let host = mach_host_self()
        defer {mach_port_deallocate(mach_task_self_,host)}
        let result = withUnsafeMutablePointer(to:&info) { ptr in
            ptr.withMemoryRebound(to:integer_t.self,capacity:Int(size)) {
                host_statistics64(host, HOST_VM_INFO64, $0, &size)
            }
        }
        if result != KERN_SUCCESS {return totalGiB/2}
        let pages = Double(info.free_count)+Double(info.inactive_count)
        return min(totalGiB,pages*Double(vm_kernel_page_size)/1073741824)
    }
    static func memory(_ entry:Instance?) async throws -> CoreMemory {
        var query:Object = ["total":totalGiB,"available":availableGiB]
        if let entry = entry,entry.loader != .vanilla {
            let dir = try entry.game.confined("mods")
            query["count"] = dir.children().filter{["jar","zip","litemod"].contains($0.pathExtension.lowercased()) && !$0.isLink}.count
        }
        query["optifine"] = entry?.name.localizedCaseInsensitiveContains("optiFine") == true
        return try JSONDecoder().decode(CoreMemory.self,from:await response(.ram,query))
    }
    static func dependencies(_ entry:Instance) async throws -> DependencyResult {
        let payload:Object = ["folder":try entry.game.confined("mods").path,"minecraft":entry.base,
                              "java":String(entry.java),"loader":entry.loader.slug,"loaderVersion":entry.loaderVersion]
        return try JSONDecoder().decode(DependencyResult.self,from:await response(.modcheck,payload))
    }
    static func skins(_ layout:Layout,player:String,cape:Bool = false,operation:String = "list",extra:Object = [:]) async throws -> LFSkinBank {
        var request = extra
        request["root"] = try layout.home.confined("PCL/Skins").path
        request["player"] = player
        request["operation"] = operation
        request["cape"] = cape
        return try JSONDecoder().decode(LFSkinBank.self,from:await response(.skin,request))
    }
}
