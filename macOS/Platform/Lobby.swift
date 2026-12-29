// SPDX-License-Identifier: MPL-2.0
import Foundation
import SwiftUI

// One private pipe per lobby. Room codes are never put on the command line or written to the log.
actor LobbyPipe {
    private var child:Process?
    private var completion:ChildExit?
    private var input:FileHandle?
    private var output:FileHandle?
    private func start() throws {
        guard CoreBridge.binary.exists,!CoreBridge.binary.isLink else {throw Issue("无法找到 PCLLF 核心。")}
        let host = Process(),write = Pipe(),read = Pipe()
        _ = fcntl(write.fileHandleForWriting.fileDescriptor,F_SETNOSIGPIPE,1)
        host.executableURL = CoreBridge.binary
        host.arguments = ["lobby"]
        host.environment = ["PATH":"/usr/bin:/bin","HOME":fs.homeDirectoryForCurrentUser.path,
                            "LANG":"zh_CN.UTF-8","TMPDIR":fs.temporaryDirectory.path,"DOTNET_EnableDiagnostics":"0"]
        // The private C# controller always talks to a literal 127.0.0.1 endpoint.
        // Avoid a dual-mode IPv6 socket for this one local HTTP client.
        host.environment?["DOTNET_SYSTEM_NET_DISABLEIPV6"] = "1"
        host.standardInput = write;host.standardOutput = read;host.standardError = FileHandle.nullDevice
        let exit = ChildExit()
        try exit.start(host)
        completion = exit
        child = host;input = write.fileHandleForWriting;output = read.fileHandleForReading
    }
    func request(_ payload:Data,open:Bool) throws -> Data {
        if open {close();try start()}
        guard let child,child.isRunning,let input,let output else {throw Issue("陶瓦联机会话已结束。")}
        var request = payload;request.append(10)
        let timeout = DispatchWorkItem{ [weak completion] in completion?.cancel() }
        DispatchQueue.global().asyncAfter(deadline:.now()+30,execute:timeout)
        defer{timeout.cancel()}
        try input.write(contentsOf:request)
        var result = Data()
        while result.count < 2048*1024 {
            let part = output.availableData
            guard !part.isEmpty else {break}
            result.append(part)
            if part.last == 10 && result.count<=2048*1024 {return result}
        }
        throw Issue("陶瓦联机没有报告有效状态。")
    }
    func close() {
        try? input?.close()
        if let completion,!completion.wait(6) {
            completion.cancel()
            _ = completion.wait(2)
        }
        try? output?.close()
        child = nil;input = nil;output = nil;completion = nil
    }
}
@MainActor final class LinkLobby:ObservableObject {
    static let upstream = "https://github.com/burningtnt/Terracotta"
    static let file = "terracotta-0.4.2-macos-arm64"
    @Published private(set) var room:Object = [:]
    @Published private(set) var progress = ""
    @Published var problem = ""
    @Published var join = false
    @Published var code = ""
    @Published var updates = false
    @Published var installed = false
    private let pipe = LobbyPipe()
    private var timer:Task<Void,Never>?
    private var generation = UUID()
    var state:String {room.str("state")}
    var waiting:Bool {state == "waiting"}
    var host:Bool {state.hasPrefix("host-")}
    var connected:Bool {["host-ok","guest-ok"].contains(state)}
    var active:Bool {!room.isEmpty}
    var isIdle:Bool {progress.isEmpty}
    var share:String {connected ? room.str(host ? "room":"url"):""}
    var title:String {
        if !active {return isIdle ? "和好友一起联机":"正在准备陶瓦联机"}
        if waiting {return join ? "加入好友的世界":"邀请好友来你的世界"}
        if connected {return host ? "房间已就绪":"已加入房间"}
        if state == "exception" {return "联机已中断"}
        return host ? "正在开设房间":"正在连接房主"
    }
    var message:String {
        if !progress.isEmpty {return progress}
        switch state {
        case "waiting":return join ? "粘贴房主分享的房间码，即可加入对方的世界。":"在游戏中对局域网开放存档后创建房间，再把房间码发给好友。"
        case "host-scanning":return "正在查找已对局域网开放的 Minecraft 存档…"
        case "host-starting":return "已找到存档，正在创建房间…"
        case "host-ok":return "把房间码发给好友，对方在陶瓦、HMCL 或 PCL CE 中输入即可加入。"
        case "guest-starting","guest-connecting":return "正在连接房主…"
        case "guest-ok":return "在 Minecraft 的多人游戏中添加下面的地址，或直接从列表进入。"
        case "exception":
            switch room.num("type") {
            case 0:return "无法连接房主，请确认房间还在开放。"
            case 1:return "与房主的连接已中断。"
            case 2,3:return "联机组网进程已退出。"
            case 4:return "房主的 Minecraft 存档已关闭。"
            case 5:return "房间未能完成 Scaffolding 协议协商。"
            default:return "陶瓦联机会话遇到异常。"
            }
        default:return installed ? "组件已在本机，启用后即可创建或加入房间。":"陶瓦联机为可选组件，下载启用后即可创建或加入房间。"
        }
    }
    func folder(_ layout:Layout) throws -> URL {try layout.home.confined("PCL/Terracotta")}
    func checkLocal(_ layout:Layout){installed = (try? folder(layout).confined(Self.file).exists) == true}
    func component(_ desk:Desk,repair:Bool = false,verify:Bool = false,archive:URL? = nil) {
        guard isIdle,!desk.preview else {return}
        let install = repair || !installed && !verify
        if install && !desk.confirm("陶瓦联机",archive == nil ? "将从陶瓦联机官方发布页下载 macOS arm64 组件（0.4.2），校验通过后启用。联机功能由 Terracotta 提供。":"安装所选的陶瓦联机 0.4.2 组件包，校验通过后启用。",ok:archive == nil ? "下载并启用":"安装并使用"){return}
        problem = "";progress = "正在准备陶瓦联机组件…"
        let stamp = UUID();generation = stamp
        timer?.cancel()
        Task {
            do {
                if active {await pipe.close();room = [:]}
                let dir = try folder(desk.layout)
                var request:Object = ["folder":dir.path,"install":install]
                if let archive {request["archive"] = archive.path}
                _ = try await CoreBridge.call(.linkComponent,request)
                guard generation == stamp else {return}
                installed = true
                if verify {desk.notify("组件校验通过。");progress = "";return}
                room = try await send(["action":"enable","folder":dir.path],open:true)
                guard generation == stamp else {await pipe.close();return}
                updates = false;progress = ""
                watch(stamp)
            } catch {
                guard generation == stamp else {return}
                progress = "";problem = localError(error);room = [:];await pipe.close()
                checkLocal(desk.layout)
            }
        }
    }
    private func send(_ payload:Object,open:Bool = false) async throws -> Object {
        let data = try JSONSerialization.data(withJSONObject:payload)
        let answer = try parseObject(await pipe.request(data,open:open))
        guard answer.flag("ok") else {throw Issue(answer.str("error").word ?? "陶瓦联机操作失败。")}
        return answer.obj("value")
    }
    func command(_ action:String,player:String) {
        guard active,isIdle else {return}
        let stamp = generation
        let invite = code.trimmed
        if action == "join" && (invite.isEmpty || invite.utf16.count > 512) {problem = "请输入有效的联机房间码。";return}
        progress = action == "create" ? "正在发起建房…":action == "join" ? "正在加入房间…":"正在退出房间…"
        problem = ""
        Task {
            defer{if generation == stamp {progress = ""}}
            do {
                let data = try await send(["action":action,"player":player,"code":invite])
                if generation == stamp {room = data;if action == "leave" {code = ""}}
            } catch {if generation == stamp {problem = localError(error)}}
        }
    }
    private func watch(_ stamp:UUID) {
        timer = Task { [weak self] in
            var errors = 0
            while !Task.isCancelled {
                do {
                    try await Task.sleep(nanoseconds:900_000_000)
                    guard let self,self.generation == stamp else {return}
                    if !self.isIdle {continue}
                    let latest = try await self.send(["action":"state"])
                    guard self.generation == stamp else {return}
                    if latest.num("index") > self.room.num("index") {self.room = latest}
                    errors = 0
                } catch {
                    guard let self,!Task.isCancelled,self.generation == stamp else {return}
                    errors += 1
                    if errors >= 3 {self.problem = localError(error);await self.shutdown();return}
                }
            }
        }
    }
    func shutdown() async {
        timer?.cancel();timer = nil;generation = UUID();room = [:];code = "";progress = ""
        await pipe.close()
    }
}
