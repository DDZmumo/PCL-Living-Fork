// SPDX-License-Identifier: MPL-2.0
import AppKit
import Foundation
import Darwin

struct LobbyComponent:Decodable {
    let version,bundled,health:String
    let available,digest,notes,date:String?
    let size:Int64
    var ready:Bool {health=="intact"}
    var newer:Bool {
        guard let available,digest != nil else {return false}
        return version.compare(available,options:.numeric) == .orderedAscending
    }
}

struct LobbyRoom:Decodable,Equatable {
    struct Member:Decodable,Equatable {let name:String;let vendor,kind:String?}
    let state:String
    let index:Int64
    let room,address,difficulty:String?
    let error:Int?
    let players:[Member]
    var hosting:Bool {state.hasPrefix("host-")}
    var connected:Bool {state=="host-ok" || state=="guest-ok"}
    var active:Bool {state != "waiting" && state != "exception"}
    var share:String? {connected ? (hosting ? room:address):nil}
    var localAddress:String? {
        guard state=="guest-ok",let address else {return nil}
        if address=="127.0.0.1" {return address}
        let fields=address.split(separator:":",omittingEmptySubsequences:false)
        guard fields.count==2,fields[0]=="127.0.0.1",let port=Int(fields[1]),(1...65535).contains(port),String(port)==fields[1] else {return nil}
        return address
    }
    var description:String {
        switch state {
        case "waiting":return "陶瓦联机已就绪"
        case "host-scanning":return "正在查找已对局域网开放的 Minecraft 存档…"
        case "host-starting":return "已找到存档，正在创建房间…"
        case "host-ok":return "把房间码发给好友，对方在陶瓦、HMCL 或 PCL CE 中输入即可加入。"
        case "guest-connecting":return "正在联系房主，等待房间响应…"
        case "guest-starting":return "正在建立联机通道…"
        case "guest-ok":return "请在游戏的多人游戏列表中加入，或使用下方地址直连。"
        default:return "联机失败"+(error.map{"（\($0)）"} ?? "")+"，请检查网络和房间码后重试。"
        }
    }
}

// One private line protocol per session. The component is a child of our C#
// host. On quit an EOF lets the host stop its own helper and remove its files.
final class LobbyPipe:@unchecked Sendable {
    private let process=Process()
    private let input=Pipe(),output=Pipe()
    private let queue=DispatchQueue(label:"org.pcllf.terracotta")
    private let ended=DispatchSemaphore(value:0)
    private let root:URL
    private var started=false
    private var closed=false
    init(root:URL){self.root=root}
    private struct Response:Decodable {let result:LobbyRoom?;let error:String?}
    private func transact(_ data:Data) throws ->LobbyRoom {
        guard !closed else {throw CancellationError()}
        if !started {
            started=true
            process.executableURL=Package.resources.appendingPathComponent("Core/WorkbenchCore")
            process.arguments=["--terracotta-session"]
            process.environment=ProcessInfo.processInfo.environment.filter{["HOME","TMPDIR","PATH","LANG"].contains($0.key)}
            process.standardInput=input
            process.standardOutput=output
            process.standardError=FileHandle.nullDevice
            process.terminationHandler={ [ended] _ in ended.signal() }
            try process.run()
            _ = fcntl(input.fileHandleForWriting.fileDescriptor,F_SETNOSIGPIPE,1)
        }
        guard process.isRunning else {throw WorkbenchError("陶瓦联机进程已结束。")}
        try input.fileHandleForWriting.write(contentsOf:data)
        var received=Data()
        repeat {
            let bytes=output.fileHandleForReading.availableData
            guard !bytes.isEmpty, received.count+bytes.count<1_048_576 else {
                throw WorkbenchError("本地陶瓦联机进程返回异常。")
            }
            received.append(bytes)
        } while received.last != 10
        let envelope=try JSONDecoder().decode(Response.self,from:received)
        guard let room=envelope.result else {throw WorkbenchError(envelope.error ?? "陶瓦联机没有返回房间信息。")}
        return room
    }
    func request(_ action:String,code:String="",name:String="") async throws ->LobbyRoom {
        let data=try JSONSerialization.data(withJSONObject:["action":action,"root":root.path,"code":code,"player":name])+Data([10])
        return try await withCheckedThrowingContinuation {continuation in
            queue.async {continuation.resume(with:Result{try self.transact(data)})}
        }
    }
    func close() async {
        await withCheckedContinuation {continuation in
            queue.async {
                if !self.closed {
                    self.closed=true
                    try? self.input.fileHandleForWriting.close()
                    // Foundation waitUntilExit spins a thread-local run loop and can
                    // miss termination when this serial queue hops between threads.
                    if self.process.isRunning && self.ended.wait(timeout:.now()+6) == .timedOut && self.process.isRunning {
                        self.process.terminate()
                        _ = self.ended.wait(timeout:.now()+1)
                    }
                    try? self.output.fileHandleForReading.close()
                }
                continuation.resume()
            }
        }
    }
    deinit {try? input.fileHandleForWriting.close()}
}

@MainActor final class LobbyController:ObservableObject {
    @Published private(set) var component:LobbyComponent?
    @Published private(set) var latest:LobbyComponent?
    @Published private(set) var room:LobbyRoom?
    @Published private(set) var activity:String?
    @Published var message:String?
    @Published var code=""
    private var session:LobbyPipe?
    private var poll:Task<Void,Never>?
    var busy:Bool {activity != nil}
    var canManage:Bool {!busy && room?.active != true}
    func load(_ storage:ProfileStorage,checking:Bool=false) async {
        guard !busy else {return}
        activity=checking ? "正在检查更新…":"正在校验组件…"
        message=nil
        defer {activity=nil}
        do {
            let value:LobbyComponent=try await Core.call(.terracotta,["root":storage.directory.path,"action":checking ? "check":"status"])
            component=value
            if checking {latest=value}
        } catch where !Task.isCancelled {message=error.localizedDescription} catch {}
    }

    func modify(_ action:String,store:WorkbenchStore,enable:Bool=false) {
        guard canManage,!store.preview,!store.exclusiveBusy else {return}
        let label=action=="remove" ? "卸载陶瓦联机组件":action=="rollback" ? "恢复内置版本":"安装陶瓦联机组件"
        var args:Parameters=["root":store.storage.directory.path,"action":action=="upgrade" ? "install":action,"approved":true]
        if action=="upgrade" {
            guard let latest,let next=latest.available,let digest=latest.digest else {return}
            args["version"]=next;args["digest"]=digest
        } else if action=="install",let selected=component,selected.version != selected.bundled {
            // Repair a downloaded release only after rechecking its upstream identity.
            guard let latest,latest.available==selected.version,let digest=latest.digest else {
                message="请先检查上游版本，或恢复内置版本。";return
            }
            args["version"]=selected.version;args["digest"]=digest
        }
        let request=args
        message=nil
        let job=store.perform(label,kind:.transfer,key:"terracotta:install") { [self] progress in
            activity=label
            defer {activity=nil}
            await disconnect()
            let value:LobbyComponent=try await Core.call(.terracotta,request,report:progress)
            component=value
            if enable && value.ready {try await start(store.storage)}
            return label+"完成"
        }
        if job == nil {message="已有组件任务正在运行。"}
    }

    func enable(_ storage:ProfileStorage) {
        guard !busy,session==nil,component?.ready==true else {return}
        activity="正在启用陶瓦联机…";message=nil
        Task {
            defer {activity=nil}
            do {try await start(storage)}
            catch {message=error.localizedDescription;await disconnect()}
        }
    }

    private func start(_ storage:ProfileStorage) async throws {
        let connection=LobbyPipe(root:storage.directory)
        session=connection
        do {
            let value=try await connection.request("start")
            try Task.checkCancellation()
            guard session === connection else {throw CancellationError()}
            room=value
        } catch {await disconnect();throw error}
        poll=Task { [weak self] in
            while !Task.isCancelled {
                do {try await Task.sleep(for:.milliseconds(500))}
                catch {break}
                guard let self,self.session===connection else {break}
                if self.busy {continue}
                do {
                    let value=try await connection.request("state")
                    if self.session===connection,!self.busy,self.room != value {self.room=value}
                } catch where !Task.isCancelled {
                    self.message=error.localizedDescription
                    await self.disconnect()
                    break
                } catch {break}
            }
        }
    }

    func change(_ action:String,player:String="") {
        guard let session,!busy else {return}
        let invite=code.trimmingCharacters(in:.whitespacesAndNewlines)
        if action=="join" && (invite.isEmpty || invite.utf8.count>512) {message="请输入有效的房间码。";return}
        message=nil
        activity=action=="join" ? "正在加入房间…":action=="host" ? "正在发起建房…":"正在返回大厅…"
        Task {
            defer {activity=nil}
            do {
                let next=try await session.request(action,code:invite,name:player)
                guard session === self.session else {return}
                room=next
                if action=="join" || action=="leave" {code=""}
            } catch {message=error.localizedDescription}
        }
    }

    func disconnect() async {
        poll?.cancel()
        poll=nil
        let current=session
        session=nil
        code=""
        room=nil
        await current?.close()
    }
}
