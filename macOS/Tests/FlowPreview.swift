// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

// Deterministic workbench fixtures for the standalone checks executable.
// No account, instance or task data is injected into the application.
@MainActor enum FlowPreview {
    static let items:[Project] = [
        Project(id:"sampleA",title:"松林手册",author:"Workbench",summary:"在游戏内检索群系和合成配方。",kind:"mod",downloads:245781,gameVersions:["1.21.1","1.21.4"],loaders:["fabric","neoforge"],tags:["utility","library"],updated:"2025-03-21"),
        Project(id:"sampleB",title:"地形观察",author:"Terrain Lab",summary:"在调试界面中显示地形与高度信息。",kind:"mod",downloads:76250,gameVersions:["1.21.4"],loaders:["fabric"],tags:["worldgen"],updated:"2025-03-12"),
        Project(id:"sampleC",title:"星光",author:"Sky Studio",summary:"优化夜空与环境光照的显示。",kind:"mod",downloads:41180,gameVersions:["1.21.4"],loaders:["fabric"],tags:["decoration"],updated:"2025-02-10"),
        Project(id:"sampleD",title:"行囊",author:"Workbench",summary:"为背包物品添加分类和检索。",kind:"mod",downloads:29105,gameVersions:["1.21.4"],loaders:["fabric"],tags:["storage"],updated:"2025-02-06"),
        Project(id:"sampleE",title:"林间小屋",author:"Workbench",summary:"探索、生存和建筑主题的轻量整合包。",kind:"modpack",downloads:5837,gameVersions:["1.21.4"],loaders:["fabric"],tags:["adventure"],updated:"2025-02-20")
    ]
    static func launch(_ progress:Double)->WorkItem {
        let phases:[(String,Double)] = [("预启动检查",0.02),("检查模组依赖",0.07),("登录",0.13),("分配内存",0.23),("检查 Java 环境",0.29),("校验客户端与支持库",0.39),("获取启动参数",0.69),("启动进程",0.72),("等待游戏窗口出现",0.77),("结束处理",0.99)]
        var task = WorkItem(title:"Minecraft 启动",canCancel:progress<1,kind:.launch,steps:phases.map(\.0))
        for (name,start) in phases where start <= progress {task.advance(name,progress)}
        return task
    }
    static func transfer(_ progress:Double=0.6827)->WorkItem {
        var item = WorkItem(title:"安装 1.21.4-Fabric 0.16.10",canCancel:true,kind:.transfer)
        item.advance("读取 Minecraft 版本清单",0.01)
        item.advance("读取 Fabric Loader 配置",0.025)
        item.advance("校验并下载客户端和依赖库（132/132）",0.32)
        item.advance("校验资源索引",0.33)
        item.advance("校验并下载游戏资源（2041/3869）",progress)
        item.apply(.init(downloadRate:6841520,readRate:16546110,writeRate:8302512,remainingFiles:1828,
                         activeDownloads:6,downloadLimit:8))
        return item
    }
    static let output = [
        "正在启动 1.21.4 …","[PCL] 检查模组依赖","[PCL] 登录","[PCL] 检查 Java 环境",
        "[PCL] 1.21.4 · Java 21 · 4096 MiB","[PCL] 启动进程",
        "[18:05:28] [main/INFO] [FabricLoader/GameProvider]: Loading Minecraft 1.21.4 with Fabric Loader 0.16.10",
        "[18:05:29] [main/DEBUG]: Loading resource packs",
        "[18:05:29] [Render thread/INFO]: Setting user: Player",
        "[18:05:30] [Render thread/INFO]: Backend library: LWJGL version 3.3.3",
        "[18:05:31] [Worker-Main-1/WARN]: Skipping optional resource",
        "[18:05:32] [Render thread/INFO]: OpenAL initialized",
        "[18:05:32] [Render thread/INFO]: Created: 1024x1024 textures/atlas/blocks-atlas",
        "Minecraft 启动成功。"
    ]
    static func pages(store:WorkbenchStore,out:URL,capture:(String)async throws->Void) async throws {
        store.settings.projects = items
        let project = items[0]
        store.downloadHistory.previewVersions[project.id] = [
            ResourceRelease(id:"fixtureA",number:"1.4.2",channel:"release",games:["1.21.4"],loaders:["fabric"],date:"2025-03-21",size:1420300,required:[],file:"guide.jar"),
            ResourceRelease(id:"fixtureB",number:"1.4.1",channel:"beta",games:["1.21.4"],loaders:["fabric"],date:"2025-03-16",size:1412000,required:[],file:"guide-beta.jar")]
        store.nav.visit(.download(.mod))
        try await capture("resources")
        store.nav.push(.project(project))
        try await capture("resource-detail")
        store.nav.back()
        try WorkbenchTests.require(store.nav.page == .download(.mod),"资源详情返回原分类")
        store.previewTask(transfer())
        store.openTaskManager()
        try await capture("tasks-active")
        store.previewJobs(parallelJobs())
        try await capture("parallel")
        var failed = WorkItem(title:"下载资源包",canCancel:true)
        failed.advance("查找兼容版本",0.02)
        failed.advance("下载并校验资源",0.85)
        failed.fail("下载文件校验失败，已保留原文件。")
        store.previewTask(nil,failed:[failed])
        try await capture("tasks-failed")
        store.previewTask(nil)
        store.nav.visit(.home)
        store.previewTask(launch(0.4532))
        try await capture("launching")
        store.previewTask(nil)
        if let current = store.current {
            var record = GameRunRecord(id:current.id,folder:store.folder(current.id),version:current.version,started:Date().addingTimeInterval(-94),reachedWindow:true)
            store.previewLog(output,run:record)
            let log = WorkbenchWindow(frame:.init(x:0,y:0,width:980,height:620))
            let view = NSHostingView(rootView:GameLogView().environmentObject(store))
            log.contentView = view
            defer {log.contentView = nil}
            for (name,width,height) in [("game-log",980,620),("game-log-compact",720,400)] {
                log.setContentSize(.init(width:width,height:height))
                log.layoutIfNeeded()
                try await Task.sleep(for:.milliseconds(720))
                view.layoutSubtreeIfNeeded()
                guard let bitmap = view.bitmapImageRepForCachingDisplay(in:view.bounds) else {throw WorkbenchError("无法捕获游戏日志窗口")}
                view.cacheDisplay(in:view.bounds,to:bitmap)
                try WorkbenchTests.require(Int(view.bounds.width) == width && Int(view.bounds.height) == height,"日志窗口尺寸 "+name)
                try bitmap.representation(using:.png,properties:[:])!.write(to:out.appendingPathComponent(name+".png"))
            }
            record.finish(0)
            store.previewLog(output+["游戏退出，代码 0"],run:record)
        }
        store.nav.visit(.download(.game))
    }
}

extension FlowPreview {
    static func parallelJobs()->[WorkItem] {
        var second = WorkItem(title:"下载资源包",canCancel:true,kind:.transfer)
        second.advance("下载并校验资源",0.45)
        second.apply(.init(downloadRate:2073330,writeRate:2073330,remainingFiles:1,activeDownloads:1,downloadLimit:1))
        var third = WorkItem(title:"安装 26.3",canCancel:true,kind:.transfer)
        third.advance("校验客户端与支持库",0.22)
        return [transfer(),second,third]
    }
}
