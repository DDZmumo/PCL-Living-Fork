// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

struct AccountLaunchSupport:Sendable,CustomStringConvertible {
    let endpoint,metadata,uuid:String
    var worker:OfflineSkinWorker?
    var description:String {"AccountLaunchSupport"}
}

extension AccountSession {
    var logSecrets:[String] {
        var values = [String]()
        if accessToken != "0" && !accessToken.isEmpty {values.append(accessToken)}
        if let support = launchSupport {
            values.append(support.endpoint)
            values.append(support.metadata)
            values.append(Data(support.metadata.utf8).base64EncodedString())
        }
        return values
    }

    func applyAccountFields(to fields:inout Parameters) {
        guard let support = launchSupport else {return}
        fields["accountProvider"] = support.worker == nil ? "external":"offlineSkin"
        fields["accountEndpoint"] = support.endpoint
        fields["accountMetadata"] = support.metadata
        fields["uuid"] = support.uuid
        if support.worker == nil {fields["approvedServer"] = support.endpoint}
    }

    func attachSkinService(to pid:Int32?) {launchSupport?.worker?.attach(to:pid)}
}

// One pipe per game, never a persistent system service. Until Process.run()
// succeeds, closing the pipe or cancelling the launch stops the worker.
final class OfflineSkinWorker:@unchecked Sendable {
    private struct Handshake:Decodable {let available:Bool;let address,metadata,uuid:String?}
    private let process = Process()
    private let input = Pipe()
    private let lock = NSLock()
    private var attached = false
    private static let failure = WorkbenchError("本地皮肤服务未能启动。请检查离线角色的皮肤和披风，或在皮肤库恢复默认外观。")
    private init() {}

    static func prepare(_ account:GameAccount,root:URL) async throws -> AccountLaunchSupport? {
        guard account.mode == .offline,
              FileManager.default.fileExists(atPath:root.appendingPathComponent("SkinLibrary/OfflineAppearances.json").path)
        else {return nil}
        try Task.checkCancellation()
        let worker = OfflineSkinWorker()
        let task = Task.detached(priority:.userInitiated) {
            try worker.start(account,root:root)
        }
        let support:AccountLaunchSupport?
        do {
            support = try await withTaskCancellationHandler(operation:{try await task.value},onCancel:{task.cancel()})
        } catch where Task.isCancelled {throw CancellationError()}
        try Task.checkCancellation()
        return support
    }

    private func start(_ account:GameAccount,root:URL) throws -> AccountLaunchSupport? {
        let data = try JSONSerialization.data(withJSONObject:["root":root.path,"player":account.name,"uuid":account.gameUUID])
        process.executableURL = Package.resources.appendingPathComponent("Core/WorkbenchCore")
        process.arguments = ["--local-skin-service"]
        process.environment = ["LANG":"en_US.UTF-8","DOTNET_EnableDiagnostics":"0"]
        let output = Pipe()
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        let writer = input.fileHandleForWriting
        let reader = output.fileHandleForReading
        guard fcntl(writer.fileDescriptor,F_SETNOSIGPIPE,1) == 0 else {throw Self.failure}
        try Task.checkCancellation()
        try process.run()
        defer {try? reader.close()}
        do {
            try writer.write(contentsOf:data+Data([10]))
            // Foundation may wait for all 4 KiB or EOF. The server sends one
            // short line, then intentionally keeps the pipe open for the PID.
            var reply = Data()
            var bytes = [UInt8](repeating:0,count:4096)
            var channel = pollfd(fd:reader.fileDescriptor,events:Int16(POLLIN),revents:0)
            let deadline = ContinuousClock.now + .seconds(25)
            while reply.last != 10 {
                try Task.checkCancellation()
                guard ContinuousClock.now < deadline else {throw Self.failure}
                let ready = poll(&channel,1,100)
                if ready == 0 || (ready < 0 && errno == EINTR) {continue}
                guard ready > 0 else {throw Self.failure}
                let count = Darwin.read(reader.fileDescriptor,&bytes,bytes.count)
                if count < 0 && errno == EINTR {continue}
                guard count > 0,reply.count+count <= 16384 else {throw Self.failure}
                reply.append(contentsOf:bytes.prefix(count))
            }
            let value = try JSONDecoder().decode(Handshake.self,from:reply)
            guard value.available else {return nil}
            guard let address = value.address,let url = URL(string:address),url.scheme == "http",url.host == "127.0.0.1",
                  let metadata = value.metadata,let uuid = value.uuid,
                  uuid == account.gameUUID || account == .demo else {throw Self.failure}
            return .init(endpoint:address,metadata:metadata,uuid:uuid,worker:self)
        } catch {throw Self.failure}
    }

    func attach(to pid:Int32?) {
        lock.lock();defer {lock.unlock()}
        guard !attached,let pid,pid > 1 else {return}
        let writer = input.fileHandleForWriting
        do {
            try writer.write(contentsOf:Data((String(pid)+"\n").utf8))
            attached = true
        } catch {if process.isRunning {process.terminate()}}
        try? writer.close()
    }
    deinit {
        try? input.fileHandleForWriting.close()
        if !attached && process.isRunning {process.terminate()}
    }
}
