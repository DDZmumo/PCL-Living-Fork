// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum TransferQueueTests {
    // Hold workers at named gates. Assertions depend on observed queue state,
    // never on the order in which two newly submitted Tasks first run.
    @MainActor private final class Gates {
        var started = Set<String>()
        var released = Set<String>()
        var active = Set<String>()
        var highWater = 0
        var reports:[String:ProgressUpdate] = [:]
        var samples:[String:@Sendable (TransferMetrics)->Void] = [:]

        func enter(_ name:String,report:@escaping ProgressUpdate,rate:Int64) async throws -> String {
            started.insert(name)
            active.insert(name)
            defer {active.remove(name)}
            highWater = max(highWater,active.count)
            reports[name] = report
            samples[name] = TaskSignals.sample
            report("阶段 "+name,Double(rate)/1000)
            TaskSignals.sample?(.init(downloadRate:rate,readRate:rate*2,writeRate:rate*3,
                                      remainingFiles:Int(rate/100),activeDownloads:1,downloadLimit:2))
            while !released.contains(name) {try await Task.sleep(for:.milliseconds(5))}
            if name == "failure" {throw WorkbenchError("模拟下载失败")}
            return "完成 "+name
        }
    }

    private static func check(_ condition:Bool,_ title:String) throws {
        if !condition {throw WorkbenchError("并行下载测试失败 · "+title)}
    }
    private static func until(_ title:String,_ condition:()->Bool) async throws {
        let deadline = ContinuousClock.now + .seconds(5)
        while !condition() {
            try check(ContinuousClock.now < deadline,"等待 "+title)
            try await Task.sleep(for:.milliseconds(5))
        }
    }

    static func run() async throws {
        let workspace = FileManager.default.temporaryDirectory.appendingPathComponent("PCLLF-queue-"+UUID().uuidString)
        let store = WorkbenchStore(storage:ProfileStorage(directory:workspace),service:AccountService(clientID:""),preview:true)
        let gates = Gates()
        defer {for item in store.jobs {store.cancel(item.id)}}
        func submit(_ name:String,_ rate:Int64 = 100,scope:String? = nil,group:Bool = false) throws -> UUID {
            guard let id = store.perform(name,kind:.transfer,key:name,scope:scope,writesGroup:group, { report in
                try await gates.enter(name,report:report,rate:rate)
            }) else {throw WorkbenchError("未接受下载 · "+name)}
            return id
        }

        try check(store.transferLimit == 3,"默认并行上限")
        store.settings.parallelTransfers = 99
        try check(store.transferLimit == 6,"上限约束")
        store.settings.parallelTransfers = 0
        try check(store.transferLimit == 1,"下限约束")
        store.settings.parallelTransfers = 2
        let first = try submit("first",200,scope:"Pack")
        let second = try submit("second",400,scope:"Pack")
        let queued = try submit("queued",300)
        let failed = try submit("failure",500)
        let refused = store.perform("重复",kind:.transfer,key:"first"){_ in "重复"}
        let duplicate = store.perform("重复排队",kind:.transfer,key:"queued"){_ in "重复排队"}
        let exclusive = store.perform("本地操作"){_ in "意外执行"}
        try check(refused == nil && duplicate == nil && exclusive == nil && store.jobs.count == 4,"拒绝重复键和并行独占操作")
        try await until("两项独立进度") {
            store.job(first)?.fraction == 0.2 && store.job(second)?.fraction == 0.4 && store.currentMetrics?.downloadRate == 600
        }
        try check(store.job(queued)?.queued == true && store.job(failed)?.queued == true &&
                  gates.active == ["first","second"] && gates.highWater == 2,"并行上限与等待队列")
        try check(store.job(first)?.metrics.writeRate == 600 && store.job(second)?.metrics.writeRate == 1200 &&
                  store.currentMetrics?.remainingFiles == 6 && store.currentMetrics?.activeDownloads == 2 &&
                  store.currentMetrics?.readRate == 1200 && store.currentMetrics?.downloadLimit == 4,"任务指标分别采样并汇总")
        store.openTaskManager()
        store.cancel(queued)
        try check(store.job(queued) == nil && !store.isDownloading("queued") && !gates.started.contains("queued"),"排队取消不执行操作")
        store.cancel(first)
        try await until("释放并行槽") {store.job(first) == nil && store.job(failed)?.metrics.downloadRate == 500}
        try check(gates.active == ["second","failure"] && store.currentMetrics?.downloadRate == 900,"取消一个任务不影响其他任务")
        gates.released.insert("failure")
        try await until("独立失败卡片") {store.job(failed) == nil && store.failedTasks.first?.id == failed}
        try check(store.failedTasks[0].error == "模拟下载失败" && store.job(second)?.fraction == 0.4 &&
                  store.currentMetrics?.downloadRate == 400 && store.taskManagerActive,"失败隔离与保留任务详情")
        store.dismissFailedTask(failed)
        try check(store.taskManagerActive && store.failedTasks.isEmpty,"关闭失败任务时仍有活动工作")
        gates.reports["first"]?("过期进度",1)
        gates.samples["first"]?(.init(downloadRate:999))
        gates.reports["second"]?("第二阶段",0.63)
        try await until("活动任务后续进度") {store.job(second)?.fraction == 0.63}
        try check(store.currentMetrics?.downloadRate == 400 && store.job(second)?.currentStage == "第二阶段","丢弃已取消任务的迟到回调")
        gates.released.insert("second")
        try await until("全部结束") {store.jobs.isEmpty}
        try check(store.currentMetrics == nil && store.totalFraction == 1 && store.nav.page == .home &&
                  !gates.started.contains("queued") && !store.locked,"全部结束后清理状态并返回来源")
        let retried = try submit("queued")
        try await until("取消后同键重试") {store.job(retried)?.fraction == 0.1}
        gates.released.insert("queued")
        try await until("重试完成") {store.jobs.isEmpty}

        // An earlier ordinary write must drain before a group starts. A later
        // single file must not jump ahead of that group. Other instances run.
        store.settings.parallelTransfers = 3
        let before = try submit("before",scope:"A")
        let group = try submit("group",scope:"A",group:true)
        let after = try submit("after",scope:"A")
        let other = try submit("other",scope:"B",group:true)
        try await until("独立实例并行") {gates.active == ["before","other"]}
        try check(store.job(group)?.queued == true && store.job(after)?.queued == true &&
                  store.job(before)?.queued == false && store.job(other)?.queued == false,"同实例组写入排队，不阻塞其他实例")
        gates.released.insert("before")
        try await until("等待中的组优先运行") {gates.active == ["group","other"]}
        try check(!gates.started.contains("after") && store.job(after)?.queued == true,"组写入期间串行化单个写入")
        store.cancel(group)
        try await until("取消组后释放实例") {gates.active == ["after","other"]}
        try check(store.job(other)?.stopping == false && store.job(group) == nil,"取消组不影响其他实例")
        gates.released.formUnion(["after","other"])
        try await until("实例作业结束") {store.jobs.isEmpty}

        let holding = try submit("holding",scope:"C")
        let barrier = try submit("barrier",scope:"C",group:true)
        let delayed = try submit("delayed",scope:"C")
        store.cancel(barrier)
        try await until("删除排队组后可运行普通写入") {gates.active == ["holding","delayed"]}
        try check(!gates.started.contains("barrier") && store.job(holding) != nil && store.job(delayed)?.queued == false,"移除等待屏障")
        gates.released.formUnion(["holding","delayed"])
        try await until("队列最终清空") {store.jobs.isEmpty}
        try check(!FileManager.default.fileExists(atPath:workspace.path),"测试未写入用户配置")
        print("PASS concurrent transfer limits, metrics, queue cancellation, key reuse, group barriers and failure isolation")
    }
}
