// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum LobbyChecks {
    static func run(_ base:URL) async throws {
        let files=FileManager.default
        let folder=base.appendingPathComponent("Terracotta-"+UUID().uuidString)
        try files.createDirectory(at:folder,withIntermediateDirectories:false)
        defer{try? files.removeItem(at:folder)}
        let check=WorkbenchTests.require
        func guest(_ host:String)->LobbyRoom {
            LobbyRoom(state:"guest-ok",index:2,room:nil,address:host,difficulty:nil,error:nil,players:[])
        }
        try check(guest("127.0.0.1:1234").localAddress=="127.0.0.1:1234" &&
                  guest("192.0.2.1:100").localAddress==nil && guest("127.0.0.1:0").localAddress==nil,"陶瓦直连限本机转发端口")
        let root=folder.path
        let initial:LobbyComponent=try await Core.call(.terracotta,["root":root])
        try check(initial.health=="missing" && !initial.ready,"陶瓦首次使用不自动联网")
        do {
            let _:LobbyComponent=try await Core.call(.terracotta,["root":root,"action":"install"])
            throw WorkbenchError("未确认的陶瓦安装不应启动。")
        } catch let err as WorkbenchError {
            try check(err.localizedDescription.contains("请确认安装"),"安装许可检查")
        }
        print("PASS 09 local component state, launch permission and loopback-only handoff")
        guard ProcessInfo.processInfo.environment["WORKBENCH_LOBBY_LIVE"]=="1" else {return}
        let installed:LobbyComponent=try await Core.call(.terracotta,["root":root,"action":"install","approved":true])
        try check(installed.ready,"下载并校验 ARM64 组件")
        let pipe=LobbyPipe(root:folder)
        do {
            let state=try await pipe.request("start")
            try check(state.state=="waiting","上游组件进入本地大厅")
            let next=try await pipe.request("state")
            try check(next.state=="waiting" && !next.active,"仅轮询，不对外创建房间")
            await pipe.close()
        } catch {await pipe.close();throw error}
        let removed:LobbyComponent=try await Core.call(.terracotta,["root":root,"action":"remove","approved":true])
        try check(!removed.ready && removed.health=="missing","已关闭后台组件并卸载")
        print("PASS 09 live macOS arm64 component, private local lobby, poll, stop and uninstall (no public room)")
    }
}
