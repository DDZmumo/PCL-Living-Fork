// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

@MainActor enum LaunchTaskChecks {
    private static func check(_ value:Bool,_ text:String)throws {try WorkbenchTests.require(value,text)}
    private static func wait(_ text:String,until condition:()->Bool) async throws {
        for _ in 0..<250 {
            if condition() {return}
            try await Task.sleep(for:.milliseconds(24))
        }
        throw WorkbenchError("等待超时 · "+text)
    }
    static func run(_ directory:URL) async throws {
        try check(LaunchTide.percent(0.999999) == "99.99%" && LaunchTide.percent(1) == "100.00%","未完成的进度不进位")
        var state = LaunchObservation()
        state.read("[CHAT] Crash report saved to: Found animation info")
        try check(!state.crashed && state.level == 0,"聊天内容不能伪造启动信号")
        let markers = ["loading","Setting user: Player","Backend library: LWJGL version 3.3.3","OpenAL initialized","Created: 128x128 textures/atlas/blocks-atlas"]
        for (i,marker) in markers.enumerated() {
            state.read(marker)
            try check(state.level == i+1 && state.ready == (i == 4),"日志信号 \(i+1)")
        }
        for name in ["FML","SDL_app","Quilt Loader","GLFW window","Minecraft Launcher","Minecraft console"] {
            try check(!LaunchObservation.isGameTitle(name),"忽略非游戏窗口 "+name)
        }
        try check(LaunchObservation.isGameTitle("Minecraft 1.21.4"),"游戏窗口标题")
        var job = WorkItem(title:"下载实例",canCancel:true,kind:.transfer)
        job.advance("下载资源（1/9）",0.4)
        job.advance("下载资源（2/9）",0.52)
        job.advance("校验文件",0.51)
        try check(job.title == "下载实例" && job.stages.count == 2 && job.stages.first?.detail == "2/9","任务主标题与阶段分离")
        try check(job.fraction == 0.52 && job.stages.first?.state == .completed,"任务进度与已完成阶段")
        job.apply(.init(downloadRate:1200,readRate:8600,writeRate:0,remainingFiles:7))
        let later = job.currentMetrics(at:ProcessInfo.processInfo.systemUptime+5)
        try check(later.downloadRate == 0 && later.remainingFiles == 7,"停滞采样清除旧速率")
        job.fail("文件校验失败")
        try check(job.failed && job.stages.last?.state == .failed && !job.canCancel,"失败阶段保留")
        let root = directory.appendingPathComponent("启动测试 "+UUID().uuidString)
        let profile = ProfileStorage(directory:root)
        let store = WorkbenchStore(storage:profile,service:AccountService(clientID:""),preview:true)
        let item = Instance(id:"Local",version:"1.21.4",loader:"原版",java:21,ready:true,needsJava:false,reason:"")
        let files = FileManager.default
        let folder = store.folder(item.id)
        try files.createDirectory(at:folder,withIntermediateDirectories:true)
        defer {store.stopGame();try? files.removeItem(at:root)}
        store.sample([item])
        store.signIn()
        store.cancel()
        try await wait("即时取消登录") {store.work == nil}
        try check(!store.authorizing && store.loginCode == nil,"取消时复位授权状态")
        store.nav.visit(.download(.mod))
        store.perform("下载测试",kind:.transfer){send in
            send("校验文件（2/7）",0.32)
            TaskSignals.sample?(.init(downloadRate:2400,readRate:5600,writeRate:1300,remainingFiles:5))
            try await Task.sleep(for:.seconds(4))
            return "完成"
        }
        store.openTaskManager()
        try await wait("真实任务信号传递") {store.work?.metrics.remainingFiles == 5}
        try check(store.work?.metrics.downloadRate == 2400 && store.taskManagerActive,"任务采样与跳转")
        store.cancel()
        try await wait("取消任务") {store.work == nil}
        try check(store.nav.page == .download(.mod),"任务结束返回实际资源分类")
        store.perform("失败测试"){_ in throw WorkbenchError("fixture")}
        store.openTaskManager()
        try await wait("任务失败") {store.work == nil}
        try check(store.taskManagerActive && store.failedTasks.count == 1,"等待用户关闭失败任务")
        if let failure = store.failedTasks.first {store.dismissFailedTask(failure.id)}
        try check(store.nav.page == .download(.mod),"关闭失败卡片返回")
        store.nav.visit(.home)
        func child(_ script:String) throws {
            let stub = root.appendingPathComponent(UUID().uuidString)
            let scratch = root.appendingPathComponent(UUID().uuidString)
            try files.createDirectory(at:scratch,withIntermediateDirectories:true)
            try ("#!/bin/sh\n/bin/cat >/dev/null\n"+script).write(to:stub,atomically:true,encoding:.utf8)
            try files.setAttributes([.posixPermissions:0o700],ofItemAtPath:stub.path)
            let args = ["--accessToken","${auth_access_token}"]
            store.runTestChild(.init(java:stub.path,workingDirectory:folder.path,scratch:scratch.path,arguments:args),item:item)
        }
        try child("echo 'Setting user: Player'; exec /bin/sleep 6")
        try await wait("等待游戏进程") {store.gamePID != nil && store.output.contains("Setting user: Player")}
        try check(store.homeAction == .launching && !store.gameReady && store.work?.currentStage == "等待游戏窗口出现","Java 进程不等于启动成功")
        store.startButton()
        try await wait("终止启动") {!store.locked}
        try check(store.lastRun?.manuallyStopped == true && !store.launchFailed && !store.gameReady,"终止启动不误报崩溃")
        try child("echo 'exited before startup'; exit 37")
        try await wait("提前退出") {!store.locked}
        try check(store.launchFailed && store.lastRun?.code == 37 && !store.output.contains("Minecraft 启动成功。"),"启动失败保留退出码")
        try child("echo 'An exception was thrown, the game will display an error screen and halt.'; exec /bin/sleep 6")
        try await wait("崩溃窗口") {store.work == nil}
        try check(store.launchFailed && store.gamePID != nil && store.lastRun?.crashed == true,"崩溃时结束启动等待并保留进程控制")
        store.stopGame()
        try await wait("关闭错误窗口") {!store.locked}
        try child("echo 'Created 1024x1024 textures/atlas/blocks-atlas'; exec /bin/sleep 1.4")
        try await wait("材质加载完成") {store.gameReady && store.work == nil}
        try check(store.lastRun?.reachedWindow == true && store.output.contains("Minecraft 启动成功。"),"加载完成后更新启动状态")
        try await wait("正常退出") {!store.locked}
        guard let record = store.lastRun else {throw WorkbenchError("没有运行记录")}
        try profile.saveRun(record)
        try check(profile.previousRun()?.code == 0 && !record.manuallyStopped,"保存上一次运行记录")
        var interrupted = record
        interrupted.ended = nil
        interrupted.code = nil
        try profile.saveRun(interrupted)
        try check(profile.previousRun()?.interrupted == true,"不接管上次未收到退出通知的进程")
        print("PASS live task telemetry, cancellation, readiness, early exit, crash screen and run journal")
    }
}
