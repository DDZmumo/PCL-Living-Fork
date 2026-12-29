// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum HomeGuideChecks {
    static func run(_ directory:URL) async throws {
        let files=FileManager.default
        let folder=directory.appendingPathComponent("引导 "+UUID().uuidString)
        try files.createDirectory(at:folder,withIntermediateDirectories:true)
        defer{try? files.removeItem(at:folder)}
        let check=WorkbenchTests.require
        let profile=ProfileStorage(directory:folder)
        let demo=WorkbenchStore(storage:profile,service:AccountService(clientID:""),preview:true)
        let local=Instance(id:"1.21.1",version:"1.21.1",loader:"原版",java:21,ready:true,needsJava:false,reason:"")
        demo.sample([local])
        demo.openHomeVersion("26.3")
        try check(demo.nav.page == .download(.game) && demo.downloadHistory.catalogQuery=="26.3" && demo.current==local,
                  "主页未安装版本打开筛选，保留当前实例")
        demo.openHomeVersion("1.21.1")
        try check(demo.nav.page == .home && demo.current==local,"主页版本链接定位到准确的实例")
        let store=WorkbenchStore(storage:profile,service:AccountService(clientID:""))
        store.goGuide(.account)
        store.guidePaused=true
        store.openAccounts(.offline)
        store.continueGuide()
        try check(store.guiding && store.settings.guide?.step == .install && !store.nav.accountsVisible,"引导从账号接续到安装")
        store.guidePaused=true
        store.nav.visit(.download(.modpack))
        store.continueGuide()
        for (i,stop) in TourStop.stops.enumerated() {
            store.goGuide(.tour,index:i)
            let saved=try profile.load()
            try check(saved.guide?.position==i && store.nav.page==stop.page,"引导位置和页面 "+stop.title)
        }
        store.goGuide(.complete)
        try check(!store.guiding && store.nav.page == .home,"结束引导并返回首页")
        let root=folder.path
        let file:LocalPath=try await Core.call(.homepage,["action":"example","root":root])
        let page:PageContent=try await Core.call(.homepage,["action":"local","path":file.path,"root":root])
        try check(page.parts.count==1 && page.parts[0].toggle && page.parts[0].children[0].children[1].action=="page","模板卡、折叠和页面行为")
        let input=folder.appendingPathComponent("sample.xaml")
        let localInput:Parameters=["action":"local","path":input.path,"root":root]
        try Data(#"<local:MyButton Text="不运行" EventType="打开文件" EventData="/bin/false" /><local:MyCard Title="第二张"/>"#.utf8).write(to:input)
        let safe:PageContent=try await Core.call(.homepage,localInput)
        try check(safe.parts.count==2 && safe.omitted==1 && safe.parts[0].action==nil,"忽略自定义卡片的本地执行")
        try Data(#"<!DOCTYPE test [<!ENTITY a SYSTEM "file:///etc/passwd">]><local:MyCard/>"#.utf8).write(to:input)
        do {
            let _:PageContent=try await Core.call(.homepage,localInput)
            throw WorkbenchError("不应加载文档类型")
        } catch let error as WorkbenchError {
            try check(error.localizedDescription != "不应加载文档类型","拒绝外部实体")
        }
        try check(HomeConfiguration.presets.count>10 && HomeConfiguration.presets[0].url.isEmpty,"内置及在线主页目录")
        try Data(#"<Image Source="https://images.example.org/page.png"/><Image Source="file:///tmp/private"/>"#.utf8).write(to:input)
        let images:PageContent=try await Core.call(.homepage,localInput)
        try check(images.parts.count==2 && images.parts.first?.source=="https://images.example.org/page.png" &&
                  images.parts.last?.source==nil,"卡片只接受允许的远程图片来源")
        for url in ["https://images.example.org/page.png","https://127.0.0.1/private"] {
            let params:Parameters=["root":root,"action":"image","approved":url.contains("127.0.0.1"),"url":url]
            let reply:DocumentImage.Payload?=try? await Core.call(.homepage,params)
            try check(reply==nil,"未确认或非公开地址不能加载图片")
        }
        let frame=try DocumentImage.decode(Data(contentsOf:Package.resources.appendingPathComponent("Steve.png")))
        try check(frame.width>0 && frame.height>0 && (try? DocumentImage.decode(Data("not an image".utf8)))==nil,
                  "读取图片首帧并拒绝伪造内容")
        print("PASS 27 onboarding resumption, tour targets, homepage example, static actions and external entity rejection")
        let localFolder:LocalPath=try await Core.call(.helpCatalog,["root":root,"action":"folder"])
        let guide=URL(fileURLWithPath:localFolder.path)
        try Data(#"{"Title":"离线帮助示例","Types":["我的帮助"],"Keywords":"Nebula"}"#.utf8)
            .write(to:guide.appendingPathComponent("first.json"))
        try files.copyItem(at:URL(fileURLWithPath:file.path),to:guide.appendingPathComponent("first.xaml"))
        let result:GuideSearchResult=try await Core.call(.helpCatalog,["root":root])
        try check(result.entries.count>=30 && result.groups.contains("我的帮助"),"帮助分类和本地条目")
        let search:GuideSearchResult=try await Core.call(.helpCatalog,["root":root,"query":"nebula","group":"我的帮助"])
        try check(search.entries.first?.id=="local:first","搜索本地帮助关键词")
        let document:PageContent=try await Core.call(.homepage,["root":root,"action":"help","name":"first"])
        try check(document.parts.first?.kind=="card","在 SwiftUI 读取帮助内容")
        try files.removeItem(at:guide.appendingPathComponent("first.json"))
        let next:GuideSearchResult=try await Core.call(.helpCatalog,["root":root,"query":"安装模组"])
        try check(!next.groups.contains("我的帮助") && next.entries.contains{$0.title.contains("Mod")},"刷新目录和近似搜索")
        try check(result.entries.filter{!$0.local}.compactMap(\.legacy).count==35,"Windows 公开帮助主题均有 Mac 对应入口")
        let subfolder=guide.appendingPathComponent("演示分类")
        try files.createDirectory(at:subfolder,withIntermediateDirectories:false)
        try Data(#"{"Title":"打开 Java","IsEvent":true,"EventType":"切换页面","EventData":"Setup|SetupJava"}"#.utf8)
            .write(to:subfolder.appendingPathComponent("选择.json"))
        try Data(#"{"Title":"忽略","IsEvent":true,"EventType":"打开文件","EventData":"/bin/false"}"#.utf8)
            .write(to:subfolder.appendingPathComponent("未知.json"))
        try Data(#"Minecraft/安装 Mod\.json # 隐藏指定内置项"#.utf8).write(to:guide.appendingPathComponent(".helpignore"))
        try files.createSymbolicLink(at:guide.appendingPathComponent("外部"),withDestinationURL:subfolder)
        let expanded:GuideSearchResult=try await Core.call(.helpCatalog,["root":root])
        try check(expanded.entries.contains{$0.id=="local:演示分类/选择"} && expanded.skipped>=2 &&
                  !expanded.entries.contains{$0.id=="builtin-5"},"子目录、受限事件、忽略规则和链接拒绝")
        let event:PageContent=try await Core.call(.homepage,["root":root,"action":"help","name":"演示分类\\选择"])
        try check(event.parts.first?.action=="page" && event.parts.first?.argument=="Setup|SetupJava","跨平台帮助文件名与安全事件")
        let outside:PageContent?=try? await Core.call(.homepage,["root":root,"action":"help","name":"../演示分类/选择"])
        try check(outside==nil,"帮助不能访问父目录")
        let observer=GuideWatcher()
        var notifications=0
        observer.start(guide){notifications+=1}
        defer {observer.stop()}
        try Data("{}".utf8).write(to:subfolder.appendingPathComponent("新增.json"))
        for _ in 0..<100 where notifications==0 {try await Task.sleep(for:.milliseconds(50))}
        try check(notifications>0,"嵌套帮助卡片写入触发系统刷新")
        print("PASS 31 bundled guides, local metadata, grouping, keyword ranking, loading and refresh")
    }
}
