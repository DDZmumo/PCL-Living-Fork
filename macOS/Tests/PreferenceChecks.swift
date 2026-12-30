// SPDX-License-Identifier: MPL-2.0
import AppKit
import Foundation

@MainActor enum PreferenceChecks {
    static func run(_ directory:URL) async throws {
        let base=directory.appendingPathComponent("设置配置 "+UUID().uuidString).resolvingSymlinksInPath()
        let files=FileManager.default
        try files.createDirectory(at:base,withIntermediateDirectories:true)
        defer {try? files.removeItem(at:base)}
        let check=WorkbenchTests.require
        let profile=ProfileStorage(directory:base)
        var prefs=Preferences()
        prefs.theme = .light
        prefs.liquidGlass = false
        prefs.transfers=TransferPreferences(files:.official,catalog:.mirror,threads:4,speed:21)
        prefs.defaultJava="/not-shared/JDK"
        prefs.playerID="not-shared-account"
        prefs.gameRoot="/not-shared/Minecraft"
        prefs.homeContent=HomeConfiguration(source:.online,url:"https://test.invalid/not-shared")
        prefs.worldPolicy=PointPolicy(automatic:false,limit:2,keepAll:false)
        prefs.fillDependencies=true
        prefs.launchTiming=true
        prefs.resourceNaming=4
        prefs.width=16000
        prefs.language="en"
        let url=base.appendingPathComponent("设置.json")
        try SettingsPreview.export(prefs,to:url)
        let exported=try String(contentsOf:url,encoding:.utf8)
        try check(!exported.contains("not-shared") && !exported.contains("fillDependencies") &&
                  !exported.contains("worldPolicy") && !exported.contains("assistant"),"导出白名单保留本机隐私与写入许可")
        try check((try? SettingsPreview.export(Preferences(),to:url)) == nil,"拒绝覆盖已有导出")
        let alias=base.appendingPathComponent("快捷方式.json")
        try files.createSymbolicLink(at:alias,withDestinationURL:url)
        var local=Preferences()
        local.playerID="local-player"
        local.gameRoot="/local/game"
        local.overrides=["test":InstanceSettings(memory:2048)]
        local.wallpaper="/local/image.png"
        try profile.save(local)
        try check((try? SettingsPreview.read(alias,current:local)) == nil,"设置文件拒绝链接")
        let plan=try SettingsPreview.read(url,current:local)
        try check(local.liquidGlass == nil && plan.names.contains("液态玻璃") && plan.after.liquidGlass == false,
                  "旧设置保留系统默认，新设置可导入关闭液态玻璃的选择")
        try check(plan.names.contains("外观主题") && plan.names.contains("下载源和限速") && plan.after.theme == .light &&
                  plan.after.transfers?.threads==4 && plan.after.resourceNaming==4,"设置差异预览")
        try check((try profile.load()) == local && plan.after.playerID==local.playerID &&
                   plan.after.gameRoot==local.gameRoot && plan.after.overrides==local.overrides &&
                   plan.after.wallpaper==local.wallpaper && plan.after.fillDependencies == nil,"预览不写文件，保留本机配置")
        try check((try? plan.commit(profile,current:Preferences())) == nil,"拒绝过期的设置预览")
        let committed=try plan.commit(profile,current:local)
        let backups=try files.contentsOfDirectory(at:base.appendingPathComponent("SettingsBackups"),includingPropertiesForKeys:nil)
        try check(backups.count==1 && committed == plan.after && (try? profile.load()) == committed,"落盘前保留一份配置")
        let undo=try SettingsPreview.read(backups[0],current:committed)
        try check(undo.after==local,"导入前的备份可以还原偏好")
        for invalid:Parameters in [["key":"x"],["gameRoot":"/malformed"],["playerID":"account"],["command":"unsafe"],
                                    ["motionRate":999],["defaultJava":"/tmp"],["language":"xx"],["width":0],
                                    ["resourceNaming":5],["modTitleStyle":-1],["memory":"1"],["transfers":["files":"unknown"]],
                                    ["resourcePageSize":-1],["homeContent":["source":"online"]]] {
            let data=try JSONSerialization.data(withJSONObject:["format":"PCLLF-macOS","schema":1,"values":invalid])
            try check((try? SettingsPreview.decode(data,current:local)) == nil,"拒绝越权或无效字段")
        }
        try check((try? SettingsPreview.decode(Data(repeating:0,count:131073),current:local)) == nil,"设置文件大小上限")
        let store=WorkbenchStore(storage:profile,service:AccountService(clientID:""))
        try check(NativeText.active=="en","启动时使用导入的语言")
        store.settings.language="zh-Hans"
        try check(NativeText.active=="zh-Hans","语言选择立即生效")
        try await checkCache(base,store:store)
        try await checkReset(profile,store:store)
        try await instanceReset(base)
        print("PASS 32 preference export, preview, rollback, input limits, scoped resets, cache cleanup and replaced paths")
        try await experiments(store)
    }

    private static func checkCache(_ base:URL,store:WorkbenchStore) async throws {
        let files=FileManager.default
        let check=WorkbenchTests.require
        let location=try CacheLocation.make(in:base)
        store.settings.cache=location
        let root=try store.cacheRoot()
        let pages=root.appendingPathComponent("PageCache")
        let texts=root.appendingPathComponent("DescriptionTranslations")
        let page=pages.appendingPathComponent(String(repeating:"a",count:64)+".xml")
        let text=texts.appendingPathComponent(String(repeating:"b",count:64)+".json")
        let protected=pages.appendingPathComponent("我自己的文件.xml")
        let linked=pages.appendingPathComponent(String(repeating:"0",count:64)+".xml")
        for dir in [pages,texts] {try files.createDirectory(at:dir,withIntermediateDirectories:false)}
        for file in [page,text,protected] {try Data("cache".utf8).write(to:file)}
        try files.createSymbolicLink(at:linked,withDestinationURL:protected)
        let plan=try CachePlan(root:root)
        try check(plan.entries.count==2 && plan.size==10,"只选取约定文件名和类型的缓存")
        try Data("replace".utf8).write(to:text,options:.atomic)
        var removed=0
        let attempt:Void?=try? plan.clear{_ in removed+=1}
        try check(attempt==nil && removed==0,"预览后变化时不执行清理")
        let current=try CachePlan(root:root)
        try current.clear{try files.removeItem(at:$0)}
        try check(!files.fileExists(atPath:text.path) && !files.fileExists(atPath:page.path) &&
                   files.fileExists(atPath:protected.path) && files.fileExists(atPath:linked.path),"清理保留个人文件和链接目标")
        try files.moveItem(at:root,to:base.appendingPathComponent("旧缓存"))
        try files.createDirectory(at:root,withIntermediateDirectories:false)
        try check((try? store.cacheRoot()) == nil,"阻止同路径替换的缓存目录")
        try files.removeItem(at:root)
        try files.createSymbolicLink(at:root,withDestinationURL:base)
        try check((try? CacheLocation.make(in:base)) == nil,"不接收缓存目录链接")
        try files.removeItem(at:root)
    }

    private static func checkReset(_ profile:ProfileStorage,store:WorkbenchStore) async throws {
        let check=WorkbenchTests.require
        let pages=SettingsPane.allCases.filter{$0.resetNote != nil}
        try check(pages.count==6,"与现代版设置侧栏一致的六个重置入口")
        let approvals=try LaunchApprovalStore(storage:profile,root:store.root,instance:nil)
        var fields=LaunchFields()
        fields.title="已确认标题"
        try approvals.saveConfirmed(fields)
        let before=store.settings
        try store.resetPage(.launch)
        try check((try approvals.read())==LaunchFields() && store.settings.width==Preferences().width &&
                  store.settings.language==before.language && store.settings.transfers==before.transfers,"启动页重置仅清除全局启动项")
        store.settings.effects=false
        store.settings.liquidGlass=false
        store.settings.fastLaunch=true
        store.settings.worldPolicy=PointPolicy()
        store.settings.debugMode=true
        for page in [SettingsPane.resources,.backup,.general,.appearance,.experiments] {try store.resetPage(page)}
        try check(store.settings.cache == nil && store.settings.debugMode == nil && store.settings.worldPolicy == nil &&
                  store.settings.effects && store.settings.liquidGlass == nil && store.settings.fastLaunch == nil && store.settings.transfers == nil &&
                  store.settings.playerID==before.playerID && store.settings.overrides==before.overrides &&
                  store.settings.gameRoot==before.gameRoot,"六页重置保留账号、实例和本机目录")
        try check((try? store.resetPage(.storage)) == nil,"不提供重置游戏目录的入口")
        store.settings.debugDelay=true
        var entered=false
        let job=store.perform("检查延迟"){_ in entered=true;return "未取消"}
        try await Task.sleep(for:.milliseconds(20))
        if let job {store.cancel(job)}
        for _ in 0..<100 where !store.jobs.isEmpty {try await Task.sleep(for:.milliseconds(10))}
        try check(job != nil && !entered && store.jobs.isEmpty,"增加调试延迟时仍能取消任务")
    }

    private static func instanceReset(_ base:URL) async throws {
        let files=FileManager.default,check=WorkbenchTests.require
        let profile=ProfileStorage(directory:base.appendingPathComponent("实例初始化"))
        let store=WorkbenchStore(storage:profile,service:AccountService(clientID:""))
        let item=Instance(id:"Local",version:"1.21.1",loader:"原版",java:21,ready:true,needsJava:false,reason:"")
        let folder=store.root.appendingPathComponent("versions/Local")
        try files.createDirectory(at:folder,withIntermediateDirectories:true)
        try Data(#"{"id":"Local","clientVersion":"1.21.1","libraries":[]}"#.utf8).write(to:folder.appendingPathComponent("Local.json"))
        store.sample([item])
        store.nav.visit(.instance(item.id,.setup))
        let key=store.key(item.id)
        store.settings.overrides[key]=InstanceSettings(java:"/fake/jdk",memory:2048,note:"保留",playerID:"local-id",shared:true)
        let secure=try LaunchApprovalStore(storage:profile,root:store.root,instance:item.id)
        var fields=LaunchFields()
        fields.title="独立标题"
        try secure.saveConfirmed(fields)
        let first=try InstanceSettingsReset(id:item.id,store:store)
        store.resourcesChanged()
        try check((try? first.commit(store))==nil && (try? secure.read())==fields,"失效的版本设置确认不能删除钥匙串选项")
        let second=try InstanceSettingsReset(id:item.id,store:store)
        try second.commit(store)
        for _ in 0..<200 where store.scanning {try await Task.sleep(for:.milliseconds(20))}
        let saved=try profile.load().overrides[key]
        try check((try secure.read())==LaunchFields() && saved?.memory==nil && saved?.java==nil &&
                  saved?.playerID=="local-id" && saved?.shared==true && saved?.note=="保留",
                  "版本初始化仅重置启动偏好，保留存档位置、说明和角色")
        try check(InstancePane.allCases.filter(\.offersRefresh).count==11 && !InstancePane.setup.offersRefresh,
                  "核对 Windows 新版实例页的刷新入口")
    }

    private static func experiments(_ store:WorkbenchStore) async throws {
        let check=WorkbenchTests.require
        var timer=LaunchClock(2)
        try check(timer.finish("预启动检查",at:2.25)==nil,"重复进度不重置计时")
        try check(timer.finish("登录",at:2.5)?.contains("500 ms · 累计 500 ms")==true &&
                  timer.finish("处理文件",at:3.25)?.contains("750 ms · 累计 1250 ms")==true,"按启动阶段累计耗时")
        guard let source=NSImage(contentsOf:Package.resources.appendingPathComponent("PCLLF.png")) else {
            throw WorkbenchError("缺少测试壁纸")
        }
        var previous:NSImage?
        for backend in [SurfaceRenderer.cpu,.gpu,.automatic] {
            let result=WallpaperScene.texture(for:source,quality:false,backend:backend)
            let cached=WallpaperScene.texture(for:source,quality:false,backend:backend)
            try check(result !== source && result === cached && result !== previous && result.isValid,"切换磨砂渲染并重建缓存 "+backend.title)
            previous=result
        }
        print("PASS 29 measured startup stages and CPU, GPU and automatic Core Image rendering")
    }
}
