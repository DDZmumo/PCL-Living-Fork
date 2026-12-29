// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

@MainActor
final class GameProcess {
    private var current: Process?
    var pid:Int32? {current?.processIdentifier}
    var isRunning:Bool {current?.isRunning == true}

    func start(plan: LaunchPlan, session: AccountSession,
               onLine: @escaping @MainActor (String) -> Void,
               onExit: @escaping @MainActor (Int32) -> Void,
               onObservation:@escaping @MainActor (LaunchObservation)->Void = {_ in}) throws {
        guard current == nil else { throw WorkbenchError("游戏已经在运行。") }
        let payload:Data
        let arguments:[String]
        if plan.legacyJava8 == true {
            (arguments,payload) = try Self.legacyArguments(plan.arguments,token:session.accessToken)
        } else {
            payload = try Self.arguments(plan.arguments, token: session.accessToken)
            arguments = ["@/dev/stdin"]
        }
        guard [plan.java, plan.workingDirectory, plan.scratch].allSatisfy({ $0.hasPrefix("/") && !$0.utf8.contains(0) }) else {
            throw WorkbenchError("Java、实例和临时目录均须使用绝对路径。")
        }
        guard FileManager.default.isExecutableFile(atPath: plan.java) else {
            throw WorkbenchError("Java 不存在或没有执行权限。请检查所选运行环境和磁盘挂载状态。")
        }
        let process = Process()
        let java = URL(fileURLWithPath: plan.java)
        let bin = java.deletingLastPathComponent()
        process.executableURL = java
        process.currentDirectoryURL = URL(fileURLWithPath: plan.workingDirectory, isDirectory: true)
        process.arguments = arguments
        var environment = ProcessInfo.processInfo.environment.filter {
            ["HOME", "USER", "LOGNAME", "LANG", "LC_CTYPE", "__CF_USER_TEXT_ENCODING"].contains($0.key)
        }
        // Finder launches can lack the terminal's UTF-8 locale. Java 17 decodes
        // paths and @file contents with the platform encoding at startup.
        if environment["LANG"]?.isEmpty != false { environment["LANG"] = "en_US.UTF-8" }
        environment["LC_CTYPE"] = "en_US.UTF-8"
        let systemPath = "/usr/bin:/bin:/usr/sbin:/sbin"
        environment["PATH"] = bin.path.contains(":") ? systemPath : bin.path + ":" + systemPath
        environment["TMPDIR"] = plan.scratch.hasSuffix("/") ? plan.scratch : plan.scratch + "/"
        environment["JAVA_HOME"] = bin.deletingLastPathComponent().path
        process.environment = environment

        let input = Pipe(), output = Pipe()
        let writer = input.fileHandleForWriting, reader = output.fileHandleForReading
        // A JVM which exits before reading its input must not signal the launcher.
        guard fcntl(writer.fileDescriptor, F_SETNOSIGPIPE, 1) == 0 else {
            throw WorkbenchError("无法创建游戏参数管道。")
        }
        process.standardInput = input
        process.standardOutput = output
        process.standardError = output
        try process.run()
        current = process
        DispatchQueue.global(qos: .userInitiated).async {
            defer { try? writer.close() }
            // A large classpath can fill the pipe before the JVM starts reading.
            try? writer.write(contentsOf: payload)
        }

        let mask=GameLogMask(secrets:session.logSecrets,authentication:session.launchSupport != nil)
        let stream = AsyncStream<GameEvent>(bufferingPolicy: .bufferingNewest(48)) { sink in
            DispatchQueue.global(qos: .utility).async {
                var log = GameLog(mask:mask)
                log.read(reader, process: process, into: sink)
            }
        }
        Task {
            for await event in stream {
                switch event {
                case .lines(let text,let observation):
                    onLine(text)
                    onObservation(observation)
                case .exit(let status):
                    current = nil
                    onExit(status)
                }
            }
        }
    }

    func stop() {
        guard let process = current, process.isRunning else { return }
        process.terminate()
        Task { [weak self, weak process] in
            try? await Task.sleep(nanoseconds: 15_000_000_000)
            if let process, self?.current === process, process.isRunning {
                _ = kill(process.processIdentifier, SIGKILL)
            }
        }
    }

    // Java's @file parser reads one quoted argument per line. No shell, process
    // argument, environment variable or temporary file ever carries the token.
    nonisolated static func arguments(_ values: [String], token: String) throws -> Data {
        let marker = "${auth_access_token}"
        guard !token.isEmpty, let index = values.firstIndex(of: "--accessToken"),
              values.indices.contains(index + 1), values[index + 1] == marker,
              values.filter({ $0 == "--accessToken" || $0.hasPrefix("--accessToken=") }).count == 1,
              values.filter({ $0.contains(marker) }).count == 1 else {
            throw WorkbenchError("启动计划中的账号参数无效。")
        }
        var data = Data()
        for (i, value) in values.enumerated() {
            let argument = i == index + 1 ? token : value
            guard !argument.utf8.contains(0) else { throw WorkbenchError("启动参数含有无效字符。") }
            let quoted = argument.replacingOccurrences(of: "\\", with: "\\\\")
                .replacingOccurrences(of: "\"", with: "\\\"")
                .replacingOccurrences(of: "\r", with: "\\r")
                .replacingOccurrences(of: "\n", with: "\\n")
                .replacingOccurrences(of: "\t", with: "\\t")
            data.append(contentsOf: "\"\(quoted)\"\n".utf8)
        }
        return data
    }
}

private enum GameEvent: Sendable {
    case lines(String,LaunchObservation)
    case exit(Int32)
}

struct GameLogMask:Sendable {
    private let secrets:[String]
    private let authentication:Bool
    init(secrets:[String],authentication:Bool) {
        self.secrets=secrets.filter{!$0.isEmpty}.sorted{$0.count>$1.count}
        self.authentication=authentication
    }
    func apply(_ input:String)->String {
        var line=secrets.reduce(input){text,value in text.replacingOccurrences(of:value,with:"[已隐藏]",options:.literal)}
        // authlib also starts an independent local forwarding server whose
        // port is chosen inside the JVM, after the launcher hands off the plan.
        if authentication && line.contains("127.0.0.1:") {
            line=line.replacingOccurrences(of:#"(?i)https?://127\.0\.0\.1:\d{1,5}(?:/[^\s<>"',;]*)?"#,
                                            with:"[已隐藏]",options:.regularExpression)
        }
        if authentication && line.localizedCaseInsensitiveContains("authlibinjector.yggdrasil.prefetched") {
            line=line.replacingOccurrences(of:#"(?i)authlibinjector\.yggdrasil\.prefetched=[^\s<>"',;]*"#,
                                            with:"[已隐藏]",options:.regularExpression)
        }
        return line
    }
}

private struct GameLog {
    let mask:GameLogMask
    private var bytes = [UInt8]()
    private var overflow = false
    private var batch = [String]()
    private var length = 0
    private var skipped = 0
    private var observation = LaunchObservation()
    private var events = Log4jEvents()

    init(mask:GameLogMask) {self.mask=mask}

    // Always redact a complete line before truncating it, including when a credential
    // straddles two reads. Discard overlong records without publishing a partial secret.
    private mutating func endLine(_ sink: AsyncStream<GameEvent>.Continuation) {
        defer {
            overflow = false
            bytes.removeAll(keepingCapacity: true)
        }
        if overflow {
            for line in events.finish() {publish(line, to:sink)}
            skipped += 1
            return
        }
        let raw = mask.apply(String(decoding:bytes,as:UTF8.self))
        for line in events.accept(raw) {publish(line, to:sink)}
    }

    private mutating func publish(_ text:String,to sink:AsyncStream<GameEvent>.Continuation) {
        // Entity decoding or adjacent CDATA sections may reassemble a secret.
        var line = mask.apply(text)
        if line.contains("/ERROR] ["),line.contains("]: Unable to launch"),!line.contains("[CHAT]") {
            observation.read("/ERROR]: Unable to launch")
        }
        observation.read(line)
        if line.utf8.count > 8192 { line = String(decoding: line.utf8.prefix(8192), as: UTF8.self) + "…" }
        if batch.count >= 192 || length + line.utf8.count > 8192 {flush(sink)}
        batch.append(line)
        length += line.utf8.count
    }

    private mutating func flush(_ sink: AsyncStream<GameEvent>.Continuation) {
        if skipped > 0 { batch.insert("已略过 \(skipped) 条日志。", at: 0) }
        skipped = 0
        if !batch.isEmpty, case .dropped(.lines(let old,_)) = sink.yield(.lines(batch.joined(separator: "\n"),observation)) {
            skipped = old.split(separator:"\n").count
        }
        batch.removeAll(keepingCapacity: true)
        length = 0
    }

    mutating func read(_ reader: FileHandle, process: Process, into sink: AsyncStream<GameEvent>.Continuation) {
        var buffer = [UInt8](repeating: 0, count: 16384)
        var descriptor = pollfd(fd: reader.fileDescriptor, events: Int16(POLLIN), revents: 0)
        var lastUpdate = DispatchTime.now().uptimeNanoseconds
        var tailBytes = 0
        var tailStart:UInt64?
        var carriageReturn = false
        while true {
            let ready = poll(&descriptor, 1, 120)
            if ready < 0 && errno == EINTR { continue }
            if ready < 0 || ready == 0 && !process.isRunning { break }
            if ready > 0 {
                let count = Darwin.read(descriptor.fd, &buffer, buffer.count)
                if count < 0 && errno == EINTR { continue }
                if count <= 0 { break }
                for byte in buffer.prefix(count) {
                    if byte == 10 || byte == 13 {
                        if !(byte == 10 && carriageReturn) {endLine(sink)}
                    } else if bytes.count < 16384 {bytes.append(byte)}
                    else {overflow = true}
                    carriageReturn = byte == 13
                }
                // A descendant may retain stdout after Java exits. Never wait indefinitely for its EOF.
                if !process.isRunning {
                    let now = DispatchTime.now().uptimeNanoseconds
                    let start = tailStart ?? now
                    tailStart = start
                    tailBytes += count
                    if tailBytes > 1024 * 1024 || now - start >= 360_000_000 {
                        // Do not publish an incomplete credential from a descendant.
                        if !bytes.isEmpty {overflow = true}
                        break
                    }
                }
            }
            let now = DispatchTime.now().uptimeNanoseconds
            if now - lastUpdate >= 120_000_000 {
                flush(sink)
                lastUpdate = now
            }
        }
        try? reader.close()
        if !bytes.isEmpty || overflow {endLine(sink)}
        for line in events.finish() {publish(line,to:sink)}
        flush(sink)
        process.waitUntilExit()
        sink.yield(.exit(process.terminationStatus))
        sink.finish()
    }
}
