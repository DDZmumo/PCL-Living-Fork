// SPDX-License-Identifier: MPL-2.0
#if WORKBENCH_CHECKS
import AppKit
import Foundation

// Explicit live test only. Use a downloaded, isolated vanilla game directory.
// Neither the user's saved launcher preferences nor the login Keychain is used.
@MainActor enum LiveLaunch {
    // Ask only about the known component's class in the child started by this
    // test. Do not inspect system properties, command line or other JVMs.
    private static func checkAppearance(_ pid:Int32) async throws {
        let name="moe.yushi.authlibinjector.AuthlibInjector"
        let verifier=Process()
        verifier.executableURL=URL(fileURLWithPath:"/usr/bin/jcmd")
        verifier.arguments=[String(pid),"VM.class_hierarchy",name]
        let output=Pipe()
        verifier.standardOutput=output
        verifier.standardError=FileHandle.nullDevice
        try verifier.run()
        defer {if verifier.isRunning {verifier.terminate()}}
        for _ in 0..<100 where verifier.isRunning {try await Task.sleep(for:.milliseconds(100))}
        guard !verifier.isRunning,verifier.terminationStatus==0 else {throw WorkbenchError("无法检查本次游戏的验证组件。")}
        let data=try output.fileHandleForReading.read(upToCount:65536) ?? Data()
        guard String(decoding:data,as:UTF8.self).contains(name) else {throw WorkbenchError("没有在试玩客户端找到离线外观组件。")}
    }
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
        let measure = ProcessInfo.processInfo.environment["WORKBENCH_LIVE_TIMING"] == "1"
        prefs.fastLaunch = measure
        prefs.launchTiming = measure
        let localLook = ProcessInfo.processInfo.environment["WORKBENCH_LIVE_APPEARANCE"] == "1"
        if localLook {
            let player=LocalPlayer(id:UUID().uuidString.replacingOccurrences(of:"-",with:"").lowercased(),name:"Local_Demo")
            prefs.playerID=player.id
            prefs.offlineProfiles=[player]
            let file=Package.resources.appendingPathComponent("Steve.png")
            for cape in [false,true] {
                var input:Parameters=["root":profile.path,"player":player.name,"action":"import","cape":cape,"files":[file.path]]
                let result:Wardrobe=try await Core.call(.skins,input)
                guard let texture=result.picked else {throw WorkbenchError("未能导入离线测试外观。")}
                input["action"]="apply"
                input["id"]=texture
                let _:Wardrobe=try await Core.call(.skins,input)
            }
            try record("Prepared a temporary offline skin and cape, demo restrictions retained")
        }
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
                    if localLook,let pid=ownPID,store.gamePID==pid {
                        try await checkAppearance(pid)
                        try record("PASS local appearance class loaded inside this game JVM")
                    }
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
        if localLook && success {
            let lines=store.output.joined(separator:"\n")
            guard store.player.mode == .offline,store.player.isDemo,store.player.name=="Local_Demo"
            else {throw WorkbenchError("离线外观试玩角色与测试选择不一致。")}
            guard !lines.contains("http://127.0.0.1:"),!lines.contains("authlibinjector.yggdrasil.prefetched=")
            else {throw WorkbenchError("离线外观日志仍含临时验证地址或预取参数。")}
            try record("PASS local appearance agent, trial identity, log privacy and game readiness")
        }
        if let failed=store.failedTasks.first {
            try record("FAIL "+failed.title+" · "+(failed.error ?? "未返回原因"))
        }
        if measure && success {
            let phases=store.output.filter{$0.hasPrefix("[启动性能]")}
            guard phases.count >= 2 else {throw WorkbenchError("实机测试未记录多个启动阶段。")}
            for phase in phases {try record(phase)}
            try record("PASS accelerated launch and measured phases")
        }
        if success,store.lastRun?.code==0,store.lastRun?.manuallyStopped != true {
            let reply:HistoryList = try await Core.call(.history,["action":"list","root":root.path,"id":version])
            guard reply.points.first?.healthy == true,store.failedTasks.isEmpty else {
                throw WorkbenchError("游戏已退出，但启动还原点未被标为正常。")
            }
            try record("PASS pre-launch snapshot and clean-exit health marker")
        }
        try record(success ? "PASS live demo readiness and child exit":"FAIL game readiness or shutdown")
        guard success else {throw WorkbenchError("实机试玩未完成，请检查隔离目录的游戏日志。")}
    }
}
#endif
