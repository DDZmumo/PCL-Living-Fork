// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

struct ForgeChoice:Identifiable,Decodable,Hashable,Sendable {
    let id:String
    let version:String
    let beta:Bool
}

extension Loader {
    var forgelike:Bool { self == .forge || self == .neo }
}

// Coordinates are derived locally. Neither a version JSON nor a mod pack
// may point the installer at an arbitrary server, program, or processor.
struct ForgeRelease:Sendable {
    let loader:Loader
    let minecraft:String
    let version:String

    init(_ loader:Loader,_ minecraft:String,_ version:String) throws {
        guard loader.forgelike,Self.validBase(minecraft),identifier(version),
              version.range(of:#"^[0-9]{1,6}(?:\.[0-9]{1,6}){2,3}(?:-(?:alpha|beta)(?:\.[0-9]{1,6})?)?$"#,options:.regularExpression) != nil else {
            throw Issue("该加载器版本无效。")
        }
        self.loader=loader
        self.minecraft=minecraft
        self.version=version
    }
    static func validBase(_ id:String)->Bool {
        identifier(id) && id.range(of:#"^[0-9]{1,3}(?:\.[0-9]{1,3}){1,2}$"#,options:.regularExpression) != nil
    }
    static func repository(_ loader:Loader,_ minecraft:String)->String {
        if loader == .forge {return "https://maven.minecraftforge.net/net/minecraftforge/forge"}
        return "https://maven.neoforged.net/releases/net/neoforged/"+(minecraft == "1.20.1" ? "forge":"neoforge")
    }
    var fileVersion:String { loader == .forge || minecraft == "1.20.1" ? minecraft+"-"+version:version }
    var address:String {
        let artifact = loader == .forge || minecraft == "1.20.1" ? "forge":"neoforge"
        return Self.repository(loader,minecraft)+"/"+fileVersion+"/"+artifact+"-"+fileVersion+"-installer.jar"
    }
    static func versions(_ loader:Loader,_ base:String,metadata:Data? = nil) async throws -> [ForgeChoice] {
        guard loader.forgelike,validBase(base) else {return []}
        let xml:Data
        if let metadata = metadata {xml = metadata}
        else {xml = try await HTTP.fetch(repository(loader,base)+"/maven-metadata.xml",limit:3*1024*1024)}
        struct Result:Decodable {let versions:[ForgeChoice]}
        let data = try await CoreBridge.response(.loaders,["metadata":String(decoding:xml,as:UTF8.self),"minecraft":base,"loader":loader.slug])
        return try JSONDecoder().decode(Result.self,from:data).versions
    }
    func installer(cache:URL) async throws -> URL {
        let bytes = try await HTTP.fetch(address+".sha1",limit:512)
        let sha = String(String(decoding:bytes,as:UTF8.self).trimmed.prefix(while:{$0.isHexDigit})).lowercased()
        guard sha.count == 40,sha.isHex else {throw Issue("无法取得 \(loader.rawValue) 官方安装器校验值。")}
        let local = try cache.confined("loaders/\(sha).jar")
        let job = RemoteFile(address,local,sha)
        if !job.good(true) {
            let jar=try await RemoteFile.download(HTTP.url(address),sha,size:0,maximum:64*1024*1024)
            try local.up.makeDir()
            try jar.write(to:local,options:.atomic)
        }
        guard job.good(true) else {throw Issue("安装器校验失败。")}
        return local
    }
}

// Read only the two official client profiles. The interactive installer
// and the user's existing Minecraft launcher profiles are never opened.
struct ForgeProfile {
    let release:ForgeRelease
    let zip:ZipReader
    let spec:Object
    let child:Object
    let steps:[Object]
    let libraries:[String:Object]
    let runtime:Set<String>
    init(_ release:ForgeRelease,archive:URL) throws {
        let zip = try ZipReader(archive)
        let spec = try parseObject(zip.read("install_profile.json"))
        let child = try parseObject(zip.read("version.json"))
        let mc = release.minecraft
        let main = child.str("mainClass")
        let allowed = ["cpw.mods.bootstraplauncher.BootstrapLauncher","cpw.mods.modlauncher.Launcher",
                       "net.minecraftforge.bootstrap.ForgeBootstrap","net.neoforged.fml.startup.Client"]
        guard spec.num("spec")==1,spec.str("minecraft")==mc,child.str("inheritsFrom")==mc,allowed.contains(main),
              child.str("id").contains(release.version),!child.obj("arguments").isEmpty else {
            throw Issue("\(release.loader.rawValue) 安装信息与所选版本不符。")
        }
        let steps = spec.list("processors").filter{$0["sides"] == nil || $0.strings("sides").contains("client")}
        guard (1...32).contains(steps.count) else {throw Issue("不支持该安装器的处理步骤。")}
        let userLibs = MacRules.appleLibraries(child.list("libraries"))
        var table = [String:Object]()
        var runtime = Set(userLibs.map{$0.str("name")})
        for item in spec.list("libraries")+userLibs {
            let name = item.str("name"),art = item.obj("downloads").obj("artifact")
            let path = try InstallPlan.artifactPath(name)
            guard art.str("path")==path,art.str("sha1").count==40,art.str("sha1").isHex,
                  (1...268435456).contains(art.num("size")) else {throw Issue("安装器中的依赖信息无效：\(name)")}
            if let previous = table[name],previous.str("sha1") != art.str("sha1") {throw Issue("安装器依赖冲突：\(name)")}
            if !art.str("url").isEmpty {
                let url = try HTTP.url(art.str("url"))
                guard ["maven.minecraftforge.net","maven.neoforged.net","libraries.minecraft.net"].contains(url.host ?? ""),
                      url.path.hasSuffix("/"+path) else {throw Issue("加载器使用了未知的依赖来源。")}
            }
            // Older FML discovers these sidecars by Maven coordinate at runtime,
            // so they are needed even when absent from the Java class path.
            if name.hasPrefix("net.minecraftforge:") || name.hasPrefix("net.neoforged:") {
                let parts = name.components(separatedBy:":")
                if parts[2] == release.fileVersion || parts[2] == release.version {runtime.insert(name)}
            }
            table[name] = art
        }
        guard !runtime.isEmpty,table.count<=700 else {throw Issue("加载器依赖清单无效。")}
        self.release=release
        self.zip=zip
        self.spec=spec
        self.child=child
        self.steps=steps
        self.libraries=table
        self.runtime=runtime
    }
    // Only data paths from the verified archive enter the processor workspace.
    func stage(_ job:URL,layout:Layout,base:VersionInfo,network:Bool,report:@escaping Report) async throws -> [String:String] {
        let root = layout.game
        let local = try job.confined("libraries")
        try local.makeDir()
        var jobs = [RemoteFile]()
        for entry in libraries.values {
            try Task.checkCancellation()
            let path = entry.str("path")
            let target = try local.confined(path)
            let source = try root.confined("libraries/"+path)
            let file = RemoteFile(entry,target).reusing("libraries/"+path)
            if let _ = zip.members["maven/"+path] {
                let data = try zip.read("maven/"+path,limit:entry.num("size"))
                try Digest.check(data,file.hash,file.size)
                try target.up.makeDir()
                try data.write(to:target,options:.atomic)
            } else if !file.address.isEmpty {
                if RemoteFile(entry,source).good(true) {
                    try target.up.makeDir()
                    try fs.copyItem(at:source,to:target)
                }
                jobs.append(file)
            }
        }
        var values:[String:String] = ["SIDE":"client","ROOT":job.path,"LIBRARY_DIR":local.path,"MINECRAFT_VERSION":release.minecraft]
        for (key,item) in spec.obj("data") {
            guard identifier(key),values[key] == nil,key != "MINECRAFT_JAR",let raw = (item as? Object)?.str("client") else {
                throw Issue("加载器中有无效的安装参数。")
            }
            if raw.isEmpty { continue }
            if raw.hasPrefix("[") && raw.hasSuffix("]") {
                let path = try Self.bracket(raw,in:local)
                try path.up.makeDir()
                values[key] = path.path
            } else if raw.hasPrefix("/data/") {
                let resource = String(raw.dropFirst())
                let target = try job.confined(resource)
                try target.up.makeDir()
                try zip.read(resource,limit:128*1024*1024).write(to:target,options:.atomic)
                values[key] = target.path
            } else if raw.first=="'",raw.last=="'",raw.count>=2 {
                values[key] = String(raw.dropFirst().dropLast())
            } else { throw Issue("加载器参数 \(key) 格式不兼容。") }
        }
        if let output = values["MOJMAPS"] {
            let target = output.hasSuffix(".txt") ? URL(fileURLWithPath:output):try job.confined("client-mappings.txt")
            let mapping = base.json.obj("downloads").obj("client_mappings")
            let file = RemoteFile(mapping,target)
            guard file.fixed,target.inside(job),try HTTP.url(file.address).host=="piston-data.mojang.com" else {
                throw Issue("缺少可校验的官方客户端映射。")
            }
            jobs.append(file)
            values["RAW_MAPPINGS"] = target.path
        }
        try await VerifiedDownloads(layout).transfer(jobs,title:"准备 "+release.loader.rawValue+" 依赖",network:network,report:report)
        return values
    }
    static func bracket(_ token:String,in base:URL) throws -> URL {
        guard token.hasPrefix("["),token.hasSuffix("]") else {throw Issue("加载器依赖格式无效。")}
        return try base.confined(InstallPlan.artifactPath(String(token.dropFirst().dropLast())))
    }
}

extension ForgeProfile {
    // These are the official command-line entry points used by Forge and
    // NeoForge client processors. Never run the installer's shell scripts.
    private static let mains:Set<String> = [
        "net.minecraftforge.installertools.ConsoleTool", "net.neoforged.installertools.ConsoleTool",
        "net.minecraftforge.jarsplitter.ConsoleTool","net.neoforged.jarsplitter.ConsoleTool",
        "net.minecraftforge.fart.Main","net.neoforged.art.Main","net.neoforged.fart.Main",
        "net.minecraftforge.binarypatcher.ConsoleTool","net.neoforged.binarypatcher.ConsoleTool"
    ]
    private static func mainClass(_ jar:URL)throws -> String {
        let manifest = try ZipReader(jar).read("META-INF/MANIFEST.MF",limit:524288)
        let lines = String(decoding:manifest,as:UTF8.self).components(separatedBy:.newlines)
        guard let entry = lines.first(where:{$0.lowercased().hasPrefix("main-class:")}) else {throw Issue("找不到加载器处理工具的入口。")}
        let value = String(entry.dropFirst(11)).trimmed
        guard mains.contains(value) else {throw Issue("暂不支持加载器处理工具 \(jar.leaf)。")}
        return value
    }
    static func mapped(_ token:String,vars:[String:String],library:URL) throws -> String {
        if token.hasPrefix("[") {return try bracket(token,in:library).path}
        var tail = token[...],result = ""
        while let start = tail.firstIndex(of:"{") {
            result += tail[..<start]
            guard let end = tail[start...].firstIndex(of:"}"),let value = vars[String(tail[tail.index(after:start)..<end])] else {
                throw Issue("加载器参数无效：\(token)")
            }
            result += value
            tail = tail[tail.index(after:end)...]
        }
        return result+tail
    }
    static func processor(java:JVM,job:URL,classpath:[URL],main:String,arguments:[String],step:Int) async throws {
        try Task.checkCancellation()
        let cp = classpath.map(\.path)
        guard !cp.contains(where:{$0.contains(":")}),!job.path.contains(":") else {throw Issue("安装目录中不能有冒号。")}
        let log = try job.confined("step-\(step).txt")
        guard fs.createFile(atPath:log.path,contents:nil,attributes:[.posixPermissions:0o600]) else {throw Issue("无法写入安装日志。")}
        let out = try FileHandle(forWritingTo:log)
        defer {try? out.close()}
        let process = Process()
        process.executableURL = java.bin
        process.environment = ["PATH":"/usr/bin:/bin","HOME":job.path,"TMPDIR":job.path,"LANG":"en_US.UTF-8"]
        process.arguments = ["-Duser.home="+job.path,"-Djava.io.tmpdir="+job.path,"-Djava.awt.headless=true",
                             "-XX:ActiveProcessorCount=4","-Xmx1536m","-cp",cp.joined(separator:":"),main] + arguments
        process.currentDirectoryURL = job
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = out
        process.standardError = out
        let exit = ChildExit()
        try exit.start(process)
        let deadline = ProcessInfo.processInfo.systemUptime+360
        while !exit.wait(0) {
            if Task.isCancelled || ProcessInfo.processInfo.systemUptime >= deadline {
                exit.cancel()
                if !exit.wait(1.5),process.isRunning {
                    Darwin.kill(process.processIdentifier,SIGKILL)
                    _ = exit.wait(2)
                }
                try Task.checkCancellation()
                throw Issue("加载器处理超时（第 \(step) 步）。")
            }
            try? await Task.sleep(nanoseconds:150_000_000)
        }
        try Task.checkCancellation()
        guard process.terminationStatus==0 else {
            let text = log.bytes <= 4*1024*1024 ? (try? String(contentsOf:log,encoding:.utf8)) ?? "":""
            let reason = text.components(separatedBy:.newlines).first(where:{$0.has("exception") || $0.has("error:")})
            let detail = String((reason ?? "").replacingOccurrences(of:job.path,with:"…").prefix(160))
            throw Issue("加载器处理失败（第 \(step) 步，退出码 \(process.terminationStatus)）。\(detail)")
        }
    }
    func process(job:URL,java:JVM,values:[String:String],client:URL,report:@escaping Report) async throws {
        let local = try job.confined("libraries")
        var vars = values
        vars["MINECRAFT_JAR"] = client.path
        func argument(_ token:String) throws -> String {try Self.mapped(token,vars:vars,library:local)}
        for (index,step) in steps.enumerated() {
            try Task.checkCancellation()
            let current = index+1
            report("安装 \(release.loader.rawValue) · \(current) / \(steps.count)",Double(index)/Double(steps.count))
            let coords = [step.str("jar")] + step.strings("classpath")
            var cp:[URL] = try coords.map { name in
                guard let art = libraries[name] else {throw Issue("未找到安装依赖 \(name)。")}
                let file = try local.confined(art.str("path"))
                guard RemoteFile(art,file).good(true) else {throw Issue("安装依赖校验失败：\(file.leaf)")}
                return file
            }
            var main = try Self.mainClass(cp[0])
            var args = try step.strings("args").map(argument)
            if args.starts(with:["--task","DOWNLOAD_MOJMAPS"]) {
                guard let input = vars["RAW_MAPPINGS"],let output = vars["MOJMAPS"] else {throw Issue("缺少客户端映射。")}
                if args.contains("--sanitize") {
                    guard output.hasSuffix(".tsrg"),URL(fileURLWithPath:output).inside(local) else {throw Issue("不支持此映射格式。")}
                    main = "org.pcllf.macos.NormalizeMappings"
                    cp.insert(CoreBridge.binary.up.up.plus("ForgeTools"),at:0)
                    args = [input,output]
                } else if input==output {continue}
                else {throw Issue("不支持此客户端映射格式。")}
            }
            try await Self.processor(java:java,job:job,classpath:cp,main:main,arguments:args,step:current)
            for (name,hash) in step.obj("outputs") {
                guard let token = hash as? String else {throw Issue("安装产物校验值不完整。")}
                let output = URL(fileURLWithPath:try argument(name))
                let file = RemoteFile("",output,try argument(token))
                guard output.inside(local),file.fixed,file.good(true) else {throw Issue("安装产物校验失败：\(output.leaf)")}
            }
        }
        report("完成 \(release.loader.rawValue) 客户端处理",1)
    }
}


extension ForgeProfile {
    // Publish only runtime files. Scratch maps, installer processors, patched
    // intermediates and launcher profiles stay out of the user's game folder.
    func publish(job:URL,values:[String:String],layout:Layout,repair:Bool) throws -> [Object] {
        let staged = try job.confined("libraries")
        var targets = [String:RemoteFile]()
        for name in runtime {
            guard let art = libraries[name] else {throw Issue("找不到 \(name) 的安装信息。")}
            let path = art.str("path")
            let input = RemoteFile(art,try staged.confined(path))
            guard input.good(true) else {throw Issue("运行库校验失败：\(input.local.leaf)")}
            targets[path] = input
        }
        guard values["PATCHED"] != nil else {throw Issue("此加载器没有生成客户端。")}
        // 1.20.x Forge's patched client contains only changed classes. FML
        // loads all remaining classes directly from the remapped SRG client.
        for key in ["PATCHED","MC_EXTRA","MC_SRG"] {
            guard let path = values[key] else {continue}
            let input = URL(fileURLWithPath:path)
            guard input.inside(staged),path.hasPrefix(staged.path+"/"),input.pathExtension=="jar",
                  !input.isLink,input.bytes>0,input.bytes<536870912 else {throw Issue("加载器客户端文件无效。")}
            let relative = String(path.dropFirst(staged.path.count+1))
            if let official = values[key+"_SHA"],!official.isEmpty {
                let file = RemoteFile("",input,official)
                guard file.fixed,file.good(true) else {throw Issue("客户端文件校验失败：\(input.leaf)")}
            }
            let digest = try Digest.file(input,count:64)
            targets[relative] = RemoteFile("",input,digest,Int(input.bytes))
        }
        let backup = layout.backup.plus("libraries-"+UUID().uuidString)
        var extras = [Object]()
        for path in targets.keys.sorted() {
            try Task.checkCancellation()
            guard let source = targets[path] else {continue}
            let dest = try layout.game.confined("libraries/"+path)
            let check = RemoteFile("",dest,source.hash,source.size)
            if !check.good(true) {
                if dest.exists {
                    guard repair,!dest.folder,dest.bytes<536870912 else {
                        throw Issue("已有的 \(dest.leaf) 与官方版本不一致，已保留原文件。请先检查或备份该依赖。")
                    }
                    let old = try backup.confined(path)
                    try old.up.makeDir()
                    try fs.copyItem(at:dest,to:old)
                    try Data(contentsOf:source.local,options:.mappedIfSafe).write(to:dest,options:.atomic)
                } else {
                    try dest.up.makeDir()
                    let tmp = try dest.up.confined(".pcllf-"+UUID().uuidString)
                    defer {if tmp.exists && !tmp.isLink {try? fs.removeItem(at:tmp)}}
                    try fs.copyItem(at:source.local,to:tmp)
                    try tmp.commit(to:dest)
                }
                guard check.good(true) else {throw Issue("运行库写入后校验失败：\(dest.leaf)")}
            }
            if source.address.isEmpty || !child.list("libraries").contains(where:{$0.obj("downloads").obj("artifact").str("path")==path}) {
                extras.append(["path":path,"size":source.size,source.hash.count == 64 ? "sha256":"sha1":source.hash])
            }
        }
        return extras
    }
    func apply(_ base:VersionInfo,client:URL,java:JVM,layout:Layout,network:Bool,repair:Bool,report:@escaping Report) async throws -> VersionInfo {
        let job = try layout.cache.confined("process-"+UUID().uuidString)
        guard !job.exists,base.base==release.minecraft,base.java==java.major else {throw Issue("加载器与游戏或 Java 版本不匹配。")}
        try job.makeDir()
        defer {if !job.isLink && job.inside(layout.cache) {try? fs.removeItem(at:job)}}
        let vanilla = try job.confined("client.jar")
        try fs.copyItem(at:client,to:vanilla)
        let file = RemoteFile(base.json.obj("downloads").obj("client"),vanilla)
        guard file.fixed,file.good(true) else {throw Issue("原版客户端校验失败。")}
        let vars = try await stage(job,layout:layout,base:base,network:network,report:Batch.scale(report,0,0.40))
        try await process(job:job,java:java,values:vars,client:vanilla,report:Batch.scale(report,0.40,0.94))
        try Task.checkCancellation()
        var json = VersionInfo.merge(base.json,child)
        json["id"] = base.jarName
        json["jar"] = base.jarName
        json["pcllfBase"] = release.minecraft
        json["pcllfLoader"] = release.loader.slug
        json["pcllfLoaderVersion"] = release.version
        json["type"] = base.json.str("type")
        report("校验并保存加载器文件",0.95)
        json["pcllfSidecars"] = try publish(job:job,values:vars,layout:layout,repair:repair)
        let combined = VersionInfo.info(json,name:base.jarName)
        let plan = try InstallPlan(version:combined,root:layout.game,staging:client.up)
        try plan.checkSidecars(full:true)
        guard plan.libs.allSatisfy({$0.good(true)}) else {throw Issue("安装后的运行库不完整。")}
        report("完成安装",1)
        return combined
    }
}

