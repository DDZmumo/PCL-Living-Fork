// SPDX-License-Identifier: MPL-2.0
#if WORKBENCH_CHECKS
import AppKit
import Foundation

// Explicit live test only. Use a downloaded, isolated vanilla game directory.
// Neither the user's saved launcher preferences nor the login Keychain is used.
@MainActor enum LiveLaunch {
    static func run(_ root:URL,version:String,out:URL) async throws {
        let files = FileManager.default
        guard root.isFileURL,out.isFileURL,!version.isEmpty,version.count<=80,
              version.allSatisfy({$0.isASCII && ($0.isLetter || $0.isNumber || ".-_".contains($0))}) else {
            throw WorkbenchError("实机测试参数无效。")
        }
        try ProfileStorage.validateGameDirectory(root)
        try files.createDirectory(at:out,withIntermediateDirectories:true)
        let profile = out.appendingPathComponent("game-profile-"+UUID().uuidString)
        try files.createDirectory(at:profile,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        defer {try? files.removeItem(at:profile)}
        let control = out.appendingPathComponent("close-game")
        let pidFile = out.appendingPathComponent("game.pid")
        let journal = out.appendingPathComponent("live-launch.log")
        guard !files.fileExists(atPath:control.path) else {throw WorkbenchError("测试关闭标记已存在，请使用新的输出目录。")}
        let start = ContinuousClock.now
        var entries = [String]()
        func record(_ line:String) throws {
            let elapsed = start.duration(to:.now).components.seconds
            let marker = "[\(elapsed)s] "+line
            entries.append(marker)
            try (entries.joined(separator:"\n")+"\n").write(to:journal,atomically:true,encoding:.utf8)
            print(marker)
            fflush(stdout)
        }
        try record("Starting isolated demo check")
        try Data().write(to:pidFile,options:.atomic)
        let storage = ProfileStorage(directory:profile)
        var prefs = Preferences()
        prefs.gameRoot = root.resolvingSymlinksInPath().path
        prefs.gameVolume = try root.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString
        prefs.playerID = GameAccount.demo.id
        prefs.openLog = false
        try storage.save(prefs)
        let store = WorkbenchStore(storage:storage,service:AccountService(clientID:""))
        store.start()
        while store.scanning || store.readingAccounts {
            if start.duration(to:.now) > .seconds(30) {throw WorkbenchError("实机测试扫描超时。")}
            try await Task.sleep(for:.milliseconds(100))
        }
        guard store.rootError == nil,store.player.isDemo,!store.accounts.isConfigured,
              let item = store.scan.instances.first(where:{$0.id == version && $0.version == version && $0.loader == "原版"}),
              item.ready else {
            try record("FAIL no matching ready vanilla instance")
            throw WorkbenchError("未找到指定版本的可启动原版实例。")
        }
        store.choose(item)
        guard store.current?.id == item.id,store.homeAction == .play else {throw WorkbenchError("无法选中实机测试目标。")}
        try record("Demo profile selected, Minecraft \(version), Java \(item.java)")
        store.startButton()
        var ownPID:Int32?
        var readyAt:ContinuousClock.Instant?
        var milestones:Set<String> = []
        let deadline = ContinuousClock.now.advanced(by:.seconds(120))
        let signals = ["LWJGL version","OpenAL initialized","-atlas","Found animation info","Minecraft 启动成功。"]
        var failure:Error?
        do {
            while store.locked && ContinuousClock.now < deadline {
                if ownPID == nil,let pid = store.gamePID,pid>0,store.running == item.id {
                    ownPID = pid
                    try "\(pid)\n".write(to:pidFile,atomically:true,encoding:.utf8)
                    try record("Started gamePID=\(pid)")
                }
                for signal in signals where !milestones.contains(signal) && store.output.contains(where:{$0.localizedCaseInsensitiveContains(signal)}) {
                    milestones.insert(signal)
                    try record("Observed "+signal)
                }
                if store.launchFailed || store.lastRun?.crashed == true {break}
                if store.gameReady && readyAt == nil {
                    readyAt = .now
                    try record("READY game window or texture milestone")
                }
                if let readyAt,readyAt.duration(to:.now) >= .seconds(45) {break}
                if files.fileExists(atPath:control.path) {break}
                try await Task.sleep(for:.milliseconds(200))
            }
        } catch {failure = error}
        if let pid=ownPID,store.running == item.id,store.gamePID == pid {
            // Do not look up or terminate any application by name or saved PID.
            if let app=NSRunningApplication(processIdentifier:pid),!app.isTerminated {
                _ = app.terminate()
                for _ in 0..<50 where store.gamePID == pid {try? await Task.sleep(for:.milliseconds(100))}
            }
            if store.gamePID == pid && store.running == item.id {store.stopGame()}
        } else if store.launching && ownPID == nil {store.cancel()}
        for _ in 0..<220 where store.locked {try? await Task.sleep(for:.milliseconds(100))}
        if let failure {throw failure}
        let success = readyAt != nil && store.lastRun?.reachedWindow == true && !store.locked && !store.launchFailed && store.lastRun?.crashed != true
        try record("Exit code "+(store.lastRun?.code.map{String($0)} ?? "unknown"))
        try record(success ? "PASS live demo readiness and child exit":"FAIL game readiness or shutdown")
        guard success else {throw WorkbenchError("实机试玩未完成，请检查隔离目录的游戏日志。")}
    }
}
#endif
