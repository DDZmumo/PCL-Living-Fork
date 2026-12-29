// SPDX-License-Identifier: MPL-2.0
import Foundation

struct LaunchSpec: Sendable {
    let binary: URL
    let game: URL
    let scratch: URL
    let log: URL
    let args: [String]
    let secret: String
    let version: String
    var argumentData: Data {
        // Use a pipe instead of command-line credentials or an on-disk argument file.
        let escaped = args.map {
            "\"" + $0.replacingOccurrences(of:"\\",with:"\\\\")
                .replacingOccurrences(of:"\"",with:"\\\"")
                .replacingOccurrences(of:"\n",with:"\\n")
                .replacingOccurrences(of:"\r",with:"\\r")
                .replacingOccurrences(of:"\t",with:"\\t") + "\""
        }.joined(separator:"\n") + "\n"
        return Data(escaped.utf8)
    }
    func redact(_ text:String) -> String {
        var line = text
        if secret.count > 3 { line = line.replacingOccurrences(of:secret,with:"[已隐藏]") }
        if line.localizedCaseInsensitiveContains("accessToken") || line.localizedCaseInsensitiveContains("authorization:") {
            return "[已隐藏登录参数]"
        }
        return line.replacingOccurrences(of:fs.homeDirectoryForCurrentUser.path,with:"~")
    }
}

enum Launch {
    // Forge Bootstrap asks Java ZIPFS to reopen module paths as URIs. Some
    // versions fail for non-ASCII characters or brackets even through aliases.
    // Copy only affected class-path entries to the per-launch scratch tree.
    static func zipFSCompatible(_ path:String)->Bool {
        path.utf8.allSatisfy{$0>=32 && $0<127 && ![35,58,63,91,93].contains($0)}
    }
    static func compatibleClassPath(_ files:[URL],scratch:URL) throws -> [URL] {
        guard zipFSCompatible(scratch.path) else {throw Issue("Forge 无法读取当前系统临时目录。")}
        return try files.enumerated().map { index,file in
            try Task.checkCancellation()
            if zipFSCompatible(file.path) {return file}
            guard !file.isLink,!file.folder,file.bytes>0 else {throw Issue("无法为 \(file.leaf) 准备 Forge 临时依赖。")}
            let name = zipFSCompatible(file.leaf) ? file.leaf:"client-\(index).jar"
            let dest = try scratch.confined("classpath/\(index)/"+name)
            try dest.up.makeDir()
            try fs.copyItem(at:file,to:dest)
            return dest
        }
    }
    static func prepare(_ entry:Instance,layout:Layout,prefs:Preferences,session:Session,
                        world:String? = nil,report:@escaping Report) async throws -> LaunchSpec {
        guard entry.origin != .prism else { throw Issue("请使用 Prism 启动该实例。") }
        if !entry.problem.isEmpty { throw Issue(entry.problem) }
        let v = try VersionInfo.read(root:entry.root,name:entry.name)
        let install = try InstallPlan(version:v,root:entry.root)
        try layout.prepare()
        report("检查 Java \(v.java)",0.01)
        let java = try await JVM.select(v,layout:layout,prefs:prefs,report:Batch.scale(report,0.01,0.28))
        let network = entry.origin == .owned && prefs.autoRepair
        try await install.ensure(network:network,full:false,cache:layout,report:Batch.scale(report,0.29,0.95))
        try Task.checkCancellation()
        guard !entry.game.isLink else { throw Issue("游戏目录不能是符号链接。") }
        try entry.game.makeDir()
        try await GameOptions.prepare(entry,preferences:prefs)
        let fallback = v.mainClass=="net.minecraftforge.bootstrap.ForgeBootstrap" && install.classpath.contains{!zipFSCompatible($0.path)}
        let native = try fallback ? fs.temporaryDirectory.confined("PCLLF-Forge-"+UUID().uuidString) :
            layout.cache.confined("natives/" + UUID().uuidString)
        guard !native.exists else {throw Issue("无法创建独立的启动目录。")}
        try native.makeDir()
        var ready = false
        defer {if !ready {try? fs.removeItem(at:native)}}
        let classpath = try fallback ? compatibleClassPath(install.classpath,scratch:native):install.classpath
        let log = try layout.logs.confined("launch-" + timestamp() + ".log")
        report("生成启动参数",0.96)
        var runtime = prefs
        if runtime.launchAutoRam {runtime.ram = try await CoreBridge.memory(entry).amount}
        let arguments = try parameters(for:entry,plan:install,natives:native,prefs:runtime,session:session,world:world,classpath:classpath)
        ready = true
        return LaunchSpec(binary:java.bin,game:entry.game,scratch:native,log:log,args:arguments,
                          secret:session.token,version:v.base)
    }
    static func parameters(for entry:Instance,plan:InstallPlan,natives:URL,prefs:Preferences,
                           session:Session,world:String? = nil,classpath:[URL]? = nil) throws -> [String] {
        let version = plan.version
        let args = version.json.obj("arguments")
        if let world = world {
            guard safeName(world), !session.demo, args.values("game").contains(where:{ ($0 as? Object)?.list("rules").contains(where: { $0.obj("features").flag("is_quick_play_singleplayer") }) == true }) else {
                throw Issue("该版本或账号不支持直接进入存档，请从游戏菜单打开。")
            }
        }
        let flags = ["is_demo_user":session.demo, "has_custom_resolution":true,
                     "has_quick_plays_support":world != nil, "is_quick_play_singleplayer":world != nil,
                     "is_quick_play_multiplayer":false,"is_quick_play_realms":false]
        let variables: [String:String] = [
            "natives_directory":natives.path, "library_directory":entry.root.plus("libraries").path,
            "classpath_separator":":", "classpath":(classpath ?? plan.classpath).map(\.path).joined(separator:":"),
            "launcher_name":"PCLLF", "launcher_version":Product.version, "version_name":entry.name,
            "game_directory":entry.game.path,"assets_root":entry.root.plus("assets").path,
            "game_assets":entry.root.plus("assets").path, "assets_index_name":version.assetID,
            "auth_player_name":session.player.name, "auth_uuid":session.player.id,"auth_access_token":session.token,
            "auth_session":session.token,"auth_xuid":session.xuid,"clientid":session.clientID,
            "client_id":session.clientID, "user_type":session.demo ? "legacy" : "msa",
            "version_type":entry.kind.word ?? "release","user_properties":"{}",
            "resolution_width":String(prefs.width),"resolution_height":String(prefs.height),
            "quickPlayPath":entry.game.plus("quickPlay/pcllf.json").path,"quickPlaySingleplayer":world ?? "",
            "path":plan.logConfig?.local.path ?? "",
            "primary_jar":plan.gameJar.local.path
        ]
        func substitute(_ token: String) throws -> String {
            var result = "", remainder = token[...]
            while let begin = remainder.range(of: "$" + "{") {
                result += remainder[..<begin.lowerBound]
                guard let end = remainder[begin.upperBound...].firstIndex(of:"}") else { throw Issue("启动参数不完整。") }
                let key = String(remainder[begin.upperBound..<end])
                guard let value = variables[key] else { throw Issue("无法处理启动参数 \(key)。") }
                result += value
                remainder = remainder[remainder.index(after:end)...]
            }
            result += remainder
            guard !result.contains("\0") else { throw Issue("启动参数包含无效字符。") }
            return result
        }
        var java = try MacRules.arguments(args.values("jvm"),flags).map(substitute)
        var game = try MacRules.arguments(args.values("game"),flags).map(substitute)
        if !java.contains("-XstartOnFirstThread") { java.insert("-XstartOnFirstThread",at:0) }
        if !java.contains("-cp") && !java.contains("-classpath") && !java.contains("--class-path") {
            java += ["-cp",variables["classpath"]!]
        }
        if plan.logConfig != nil, let log = version.json.obj("logging").obj("client").str("argument").word {
            java.append(try substitute(log))
        }
        java += try prefs.javaArguments(major:version.java)
        java.removeAll { $0.hasPrefix("-Xmx") || $0.hasPrefix("-Xms") }
        java += ["-Xms512M","-Xmx\(max(1024,min(prefs.ram,Preferences.maxRAM)))M","-Dfile.encoding=UTF-8","-Dlog4j2.formatMsgNoLookups=true"]
        if prefs.fullScreen && !game.contains("--fullscreen") { game.append("--fullscreen") }
        if session.demo && !game.contains("--demo") { game.append("--demo") }
        if !session.multiplayer && !game.contains("--disableMultiplayer") { game.append("--disableMultiplayer") }
        if !session.chat && !game.contains("--disableChat") { game.append("--disableChat") }
        guard version.mainClass.range(of:#"^[a-zA-Z_$][a-zA-Z0-9_$.]*$"#,options:.regularExpression) != nil,
              !java.contains(where:{$0.hasPrefix("@") || $0.lowercased().hasPrefix("-javaagent:") || $0.hasPrefix("-agentpath:") || $0.hasPrefix("-agentlib:")}) else {
            throw Issue("该配置要求额外的 Java 代理或非标准入口，请用原启动器检查。")
        }
        return java + [version.mainClass] + game
    }
}

struct ExitReport: Sendable {
    let code: Int32
    let lines: [String]
    let log: URL
    var diagnosis: String {
        let joined = lines.joined(separator:"\n").lowercased()
        if code == 0 { return "游戏已退出" }
        if joined.contains("outofmemoryerror") || joined.contains("could not reserve enough space") { return "游戏内存不足，请检查设置中的内存分配。" }
        if joined.contains("incompatible mods") || joined.contains("mod resolution encountered") || joined.contains("requires version") {
            return "模组存在冲突或缺少依赖，请在资源页检查模组。"
        }
        if joined.contains("unsupportedclassversionerror") { return "Java 版本不匹配，请使用自动选择。" }
        if joined.contains("unsatisfiedlinkerror") || joined.contains("incompatible architecture") { return "本机库架构不匹配，请检查 arm64 Java 和模组版本。" }
        if joined.contains("classnotfoundexception") || joined.contains("noclassdeffounderror") { return "找不到依赖库，请在实例页检查文件。" }
        if joined.contains("session.lock") { return "该存档可能正在被其他游戏使用。" }
        return "游戏退出，代码 \(code)。可以查看启动日志定位原因。"
    }
}

final class GameProcess: @unchecked Sendable {
    let task = Process()
    let spec: LaunchSpec
    private let output = Pipe()
    private let input = Pipe()
    private let log: FileHandle
    init(_ spec:LaunchSpec) throws {
        self.spec = spec
        guard fs.createFile(atPath:spec.log.path,contents:nil,attributes:[.posixPermissions:0o600]) else { throw Issue("无法创建启动日志。") }
        self.log = try FileHandle(forWritingTo:spec.log)
        task.executableURL = spec.binary
        task.currentDirectoryURL = spec.game
        task.arguments = ["@/dev/stdin"]
        task.standardOutput = output
        task.standardError = output
        task.standardInput = input
        _ = fcntl(input.fileHandleForWriting.fileDescriptor,F_SETNOSIGPIPE,1)
        var env = ProcessInfo.processInfo.environment.filter { ["PATH","HOME","USER","TMPDIR","LANG","LC_CTYPE","LC_ALL","SHELL","LOGNAME","__CF_USER_TEXT_ENCODING"].contains($0.key) }
        env["JAVA_HOME"] = spec.binary.up.up.path
        env["PATH"] = spec.binary.up.path + ":/usr/bin:/bin:/usr/sbin:/sbin"
        env["LANG"] = "en_US.UTF-8"
        task.environment = env
    }
    var running: Bool { task.isRunning }
    func stop() { if task.isRunning { task.terminate() } }
    func run(line: @escaping @Sendable (String) -> Void, ended: @escaping @Sendable (ExitReport) -> Void) throws {
        // Reading EOF and observing process exit are independent. Waiting with
        // Foundation's nested run loop on the reader thread can stall after EOF.
        let exit = DispatchGroup()
        exit.enter()
        task.terminationHandler = { _ in exit.leave() }
        do { try task.run() } catch {
            task.terminationHandler = nil
            exit.leave()
            try? log.close()
            try? fs.removeItem(at:spec.scratch)
            throw error
        }
        DispatchQueue.global(qos:.userInitiated).async { [self] in
            defer { try? input.fileHandleForWriting.close() }
            try? input.fileHandleForWriting.write(contentsOf:spec.argumentData)
        }
        DispatchQueue.global(qos:.utility).async { [self] in
            var tail = [String](), buffer = Data(), written = 0
            func receive(_ data: Data) {
                let raw = String(decoding:data,as:UTF8.self).trimmed
                guard !raw.isEmpty else { return }
                let safe = spec.redact(raw)
                let message = Data((safe+"\n").utf8)
                if written < 32*1024*1024 { try? log.write(contentsOf:message);written += message.count }
                if safe.hasPrefix("</") || safe.hasPrefix("<log4j:Event ") { return }
                var text = safe
                if let start = text.range(of:"<![CDATA["), let end = text.range(of:"]]>",options:.backwards),end.lowerBound >= start.upperBound {
                    text = String(text[start.upperBound..<end.lowerBound])
                }
                text = String(text.prefix(1600))
                tail.append(text)
                if tail.count > 200 { tail.removeFirst() }
                line(text)
            }
            let handle = output.fileHandleForReading
            while true {
                let chunk = handle.availableData
                if chunk.isEmpty { break }
                buffer.append(chunk)
                while let end = buffer.firstIndex(of:10) {
                    receive(Data(buffer[..<end]))
                    buffer.removeSubrange(...end)
                }
                if buffer.count > 512*1024 { buffer.removeAll();receive(Data("[超长日志已省略]".utf8)) }
            }
            if !buffer.isEmpty { receive(buffer) }
            try? log.close()
            try? handle.close()
            let recent = tail
            exit.notify(queue:.global(qos:.utility)) { [self] in
                try? fs.removeItem(at:spec.scratch)
                ended(ExitReport(code:task.terminationStatus,lines:recent,log:spec.log))
            }
        }
    }
}

