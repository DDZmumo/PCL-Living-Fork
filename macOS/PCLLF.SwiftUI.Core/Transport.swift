// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

// Each invocation owns its pipes. A cancellation before run() cannot orphan a child.
private final class OperationChild: @unchecked Sendable {
    private let lock = NSLock()
    private let process = Process()
    private var interrupted = false
    func cancel() {
        lock.lock(); defer {lock.unlock()}
        interrupted = true
        if process.isRunning { process.interrupt() }
    }
    func request(_ command: Operation, data: Data, report: @escaping ProgressUpdate,
                 sample:(@Sendable (TransferMetrics)->Void)?) throws -> Data {
        let tool = Package.resources.appendingPathComponent("Core/WorkbenchCore")
        guard FileManager.default.isExecutableFile(atPath:tool.path) else {throw WorkbenchError("找不到工作台核心，请检查应用包。")}
        let input = Pipe(), output = Pipe()
        process.executableURL = tool
        process.arguments = [command.rawValue]
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        var env = ProcessInfo.processInfo.environment.filter {
            ["PATH","HOME","TMPDIR","LANG","JAVA_HOME","USER","LOGNAME","SSL_CERT_FILE"].contains($0.key)
        }
        env["DOTNET_EnableDiagnostics"] = "0"
        #if WORKBENCH_CHECKS
        env["PCLLF_BACKUP_SUPPORT"] = LaunchCommand.absolutePath(Package.resources.deletingLastPathComponent()
            .appendingPathComponent("Test Backup Locations"))
        #endif
        process.environment = env
        lock.lock()
        if interrupted { lock.unlock();throw CancellationError() }
        do {try process.run()} catch {lock.unlock();throw error}
        lock.unlock()
        defer {
            try? input.fileHandleForWriting.close()
            try? output.fileHandleForReading.close()
            if process.isRunning {process.terminate()}
        }
        _ = fcntl(input.fileHandleForWriting.fileDescriptor,F_SETNOSIGPIPE,1)
        try input.fileHandleForWriting.write(contentsOf:data)
        try input.fileHandleForWriting.close()
        var buffer = Data()
        var reply:Data?
        var failure:String?
        while true {
            let block = output.fileHandleForReading.availableData
            if block.isEmpty {break}
            buffer.append(block)
            if buffer.count > 24 * 1024 * 1024 {throw WorkbenchError("核心返回的数据量过大。")}
            while let newline = buffer.firstIndex(of:10) {
                let line = buffer.prefix(upTo:newline)
                defer {buffer.removeSubrange(...newline)}
                if line.isEmpty {continue}
                if let record = try JSONSerialization.jsonObject(with:line) as? Parameters {
                    if command == .agent,let text=record["assistantText"] as? String {report(text,0)}
                    if let sample,let snapshot = record["metrics"] as? Parameters {
                        sample(try JSONDecoder().decode(TransferMetrics.self,from:JSONSerialization.data(withJSONObject:snapshot)))
                    }
                    if let value = record["progress"] as? Double, let title = record["title"] as? String {report(title,value)}
                    if let result = record["result"] {reply = try JSONSerialization.data(withJSONObject:result)}
                    if let error = record["error"] as? String {failure = error}
                }
            }
        }
        process.waitUntilExit()
        if let reply,process.terminationStatus == 0 {return reply}
        lock.lock(); let stopped = interrupted; lock.unlock()
        if stopped {throw CancellationError()}
        throw WorkbenchError(failure ?? "工作台核心未完成操作（\(process.terminationStatus)）。")
    }
}

enum Core {
    static func call<Value:Decodable>(_ command:Operation, _ parameters:Parameters = [:],
                                      report:@escaping ProgressUpdate = {_,_ in}) async throws -> Value {
        try Task.checkCancellation()
        var request = TransferPreferences.attach(TaskSignals.transfers,to:parameters,for:command)
        CommunitySource.attach(command,to:&request)
        try CurseAccess.attach(to:&request)
        if let path = parameters["root"] as? String {
            guard path.hasPrefix("/"),!path.utf8.contains(0) else {throw WorkbenchError("请选择 Mac 上的绝对路径。")}
            var info = stat()
            guard lstat(path,&info) == 0 else {throw WorkbenchError("目录不可用。请连接原来的磁盘或重新选择目录。")}
            if let volume = parameters["gameVolume"] as? String,!volume.isEmpty {
                let current = try? URL(fileURLWithPath:path).resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString
                guard current == volume else {throw WorkbenchError("原游戏磁盘已断开或挂载位置已变化，请重新连接或选择目录。")}
            }
            request["rootDevice"] = UInt32(bitPattern:info.st_dev)
            request["rootInode"] = info.st_ino
        }
        let child = OperationChild()
        let sample = TaskSignals.sample
        sample?(TransferMetrics())
        let data = try JSONSerialization.data(withJSONObject:request,options:.withoutEscapingSlashes)
        let payload:Data = try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { answer in
                DispatchQueue.global(qos:.userInitiated).async {
                    answer.resume(with:Result {try child.request(command,data:data,report:report,sample:sample)})
                }
            }
        } onCancel: {child.cancel()}
        // An operation that published its files just before cancellation still succeeded.
        return try JSONDecoder().decode(Value.self,from:payload)
    }
}
