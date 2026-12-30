// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor private final class TestApplication:NSObject,NSApplicationDelegate {
    // The command-line runner must finish the assertions after the simulated close.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender:NSApplication)->Bool {false}
    func applicationShouldTerminate(_ sender:NSApplication)->NSApplication.TerminateReply {.terminateCancel}
}

@main @MainActor enum WorkbenchTests {
    static var checks = 0
    static func require(_ condition:Bool,_ message:String) throws {
        if !condition {throw WorkbenchError("检查失败 · "+message)}
        checks += 1
    }
    static func main() {
        let app = NSApplication.shared
        let delegate = TestApplication()
        app.delegate = delegate
        Task { @MainActor in
            await runChecks()
            exit(0)
        }
        // Drive AppKit until the test task finishes, including across window closures.
        withExtendedLifetime(delegate) {app.run()}
        exit(1)
    }
    static func runChecks() async {
        let out = URL(fileURLWithPath:CommandLine.arguments[2],isDirectory:true)
        let directory = out.appendingPathComponent("验收 "+UUID().uuidString,isDirectory:true)
        defer {try? FileManager.default.removeItem(at:directory)}
        do {
            try FileManager.default.createDirectory(at:directory,withIntermediateDirectories:true)
            if let path = ProcessInfo.processInfo.environment["WORKBENCH_LIVE_ROOT"],
               let version = ProcessInfo.processInfo.environment["WORKBENCH_LIVE_VERSION"] {
                try await LiveLaunch.run(URL(fileURLWithPath:path,isDirectory:true),version:version,out:out)
            }
            try WorkspaceChecks.motion()
            try ColorPickerChecks.run()
            try AuthoredHelpChecks.run(directory)
            try await SettingsControlChecks.run()
            try await PreferenceChecks.run(directory)
            try await LaunchSettingsChecks.run(directory)
            try await LanguageChecks.run(directory,out:out)
            try await VideoWallpaperChecks.run(directory)
            try await PersonalizationChecks.run(directory)
            try await TransferQueueTests.run()
            try await ArchiveQueueChecks.run()
            try await ResourceManagerChecks.run(directory)
            try await ResourceExportChecks.run(directory)
            try await SelectionDockChecks.run()
            try await SchematicChecks.run(directory,out:out)
            try await WorldPreviewChecks.run(directory)
            try VersionDownloadChecks.run()
            try ResourcePageTests.run()
            try await WorkspaceChecks.removal(directory)
            try await WorkspaceChecks.identities(directory)
            try await AccountTests.run()
            print("PASS Microsoft session and Keychain adapter (mocked)")
            try await GameProcessTests.run(directory)
            try await LaunchTaskChecks.run(directory)
            print("PASS Java argument pipe, child lifetime and redaction")
            try await LibraryTests.run(directory)
            try await ProtectionChecks.run(directory)
            try await LobbyChecks.run(directory)
            try await HomeGuideChecks.run(directory)
            try await AssistantChecks.run(directory)
            try await ApplicationUpdateChecks.run(directory)
            try await instanceMigrationChecks()
            try await DependencyTests.run(directory)
            try await CurseTests.run(directory)
            try await RunReportTests.run(directory)
            try await GameLogTests.run()
            print("PASS recent save, instance clone, collision refusal and isolated worlds")
            try await LocalTests.run(directory)
            try await ModpackTests.run(directory)
            print("PASS local worlds, backup, non-destructive restore and mod management")
            if let disk = ProcessInfo.processInfo.environment["WORKBENCH_TEST_VOLUME"] {
                let mount = URL(fileURLWithPath:disk,isDirectory:true)
                try await LibraryTests.run(mount)
                try await LocalTests.run(mount)
                try await ModpackTests.run(mount)
                print("PASS library tests on secondary volume")
            }
            try await pathChecks(directory)
            try await render(directory,out:out)
            print("PASS \(checks) workbench checks")
        } catch {
            try? FileManager.default.removeItem(at:directory)
            fputs("FAILED \(error.localizedDescription)\n",stderr)
            exit(1)
        }
    }

    static func pathChecks(_ directory:URL) async throws {
        let scope = ProfileStorage(directory:directory)
        let root = scope.defaultRoot
        let files = FileManager.default
        try files.createDirectory(at:root,withIntermediateDirectories:true)
        let empty:Scan = try await Core.call(.scan,["root":root.path])
        try require(empty.instances.isEmpty,"首次启动不注入演示实例")
        let absent = directory.appendingPathComponent("已断开的磁盘")
        do {
            let _:Scan = try await Core.call(.scan,["root":absent.path])
            throw WorkbenchError("未拦截失联目录")
        } catch let error as WorkbenchError {try require(error.localizedDescription.contains("不可用"),"失联目录错误")}
        try require(!files.fileExists(atPath:absent.path),"不能在失联位置重建外部目录")
        do {
            let _:Scan = try await Core.call(.scan,["root":root.path,"gameVolume":"another-disk"])
            throw WorkbenchError("未拒绝同挂载点的其他磁盘")
        } catch let error as WorkbenchError {try require(error.localizedDescription.contains("磁盘"),"校验卷身份")}
        let alias = directory.appendingPathComponent("link")
        try files.createSymbolicLink(at:alias,withDestinationURL:root)
        do {
            let _:Scan = try await Core.call(.scan,["root":alias.path])
            throw WorkbenchError("错误接受未解析的链接")
        } catch let error as WorkbenchError {try require(error.localizedDescription.contains("链接"),"链接目录拒绝")}
        let server:ServerAddress = try await Core.call(.server,["address":"[::1]:25565"])
        try require(server.address == "[::1]:25565","IPv6 地址与端口")
        var prefs = Preferences()
        prefs.defaultJava = "/Library/Java/default"
        prefs.overrides[root.appendingPathComponent("游戏").path] = .init(java:"/Volumes/外置 盘/JDK",memory:4096)
        try scope.save(prefs)
        let read = try scope.load()
        try require(read.executable("游戏",in:root) == "/Volumes/外置 盘/JDK","指定实例优先")
        try require(read.executable("游戏",in:directory) == prefs.defaultJava,"目录之间隔离")
        prefs.gameVolume = "Volume-A"
        prefs.overrides[prefs.instanceKey("游戏",in:root)] = .init(java:"/Volumes/A/Java",memory:nil)
        prefs.gameVolume = "Volume-B"
        try require(prefs.executable("游戏",in:root) == prefs.defaultJava,"相同挂载点的不同磁盘独立配置")
        prefs.gameRoot = #"C:\Games\.minecraft"#
        try scope.save(prefs)
        do {
            _ = try scope.load()
            throw WorkbenchError("误将 Windows 盘符当成相对路径")
        } catch let error as WorkbenchError {try require(error.localizedDescription.contains("绝对路径"),"拒绝盘符路径")}
        try files.removeItem(at:scope.file)

        // Exercise a real cold start and directory switch without touching the user's profile.
        let live = WorkbenchStore(storage:scope,service:AccountService(clientID:""))
        func settled() async throws {
            for _ in 0..<300 where live.scanning || live.readingAccounts {
                try await Task.sleep(for:.milliseconds(30))
            }
            try require(!live.scanning && !live.readingAccounts,"等待核心完成扫描")
        }
        live.start()
        try await settled()
        try require(live.failure == nil && live.homeAction == .install && files.fileExists(atPath:scope.runtime.path),"真实首次启动和运行时目录")
        let volume = directory.appendingPathComponent("外置 盘")
        try files.createDirectory(at:volume,withIntermediateDirectories:true)
        try ProfileStorage.validateGameDirectory(volume)
        try require(try files.contentsOfDirectory(atPath:volume.path).isEmpty,"选择空目录不创建游戏文件")
        try files.createDirectory(at:volume.appendingPathComponent("versions/Pack"),withIntermediateDirectories:true)
        try ProfileStorage.validateGameDirectory(volume)
        live.nav.push(.instance("Pack",.overview))
        live.nav.push(.settings(.storage))
        live.changeRoot(volume.path)
        try await settled()
        try require(live.current?.id == "Pack" && !live.nav.canGoBack,"切换目录清除旧实例导航")
        try require(live.homeAction == .manage,"损坏的实例导向检查")
        try files.moveItem(at:volume,to:directory.appendingPathComponent("已移走"))
        live.refresh()
        try await settled()
        try require(live.homeAction == .storage && live.current == nil && !files.fileExists(atPath:volume.path),"失联后等待重连")
        live.changeRoot("")
        try await settled()
        try require(live.current == nil && live.rootError == nil && live.homeAction == .install,"回到原目录")
        try files.removeItem(at:scope.file)
    }

    static func render(_ directory:URL,out:URL) async throws {
        let store = WorkbenchStore(storage:ProfileStorage(directory:directory),service:AccountService(clientID:""),preview:true)
        let window = WorkbenchWindow(frame:NSRect(x:0,y:0,width:1080,height:660))
        window.isOpaque = false
        window.backgroundColor = .clear
        let view = NSHostingView(rootView:WorkbenchView().environmentObject(store))
        window.contentView = view
        defer {window.contentView = nil}
        let previews = out.appendingPathComponent("Previews")
        try FileManager.default.createDirectory(at:previews,withIntermediateDirectories:true)
        func materials(_ root:NSView) -> [Vibrancy.Layer] {
            if let layer = root as? Vibrancy.Layer {return [layer]}
            return root.subviews.flatMap(materials)
        }
        func capture(_ name:String) async throws {
            window.layoutIfNeeded()
            try await Task.sleep(for:.milliseconds(600))
            view.layoutSubtreeIfNeeded()
            guard let bitmap = view.bitmapImageRepForCachingDisplay(in:view.bounds) else {throw WorkbenchError("无法取得窗口位图")}
            view.cacheDisplay(in:view.bounds,to:bitmap)
            let data = bitmap.representation(using:.png,properties:[:])!
            try require(data.count>12000,"窗口应包含可见内容 "+name)
            try data.write(to:previews.appendingPathComponent(name+".png"))
            print("PASS",name,Int(view.bounds.width),Int(view.bounds.height),materials(view).count,"native materials")
        }
        try require(store.homeAction == .install,"空目录主操作")
        try await capture("first-launch")
        store.goGuide(.offer)
        try await capture("onboarding")
        store.goGuide(.tour,index:1)
        try await capture("tour")
        store.goGuide(.complete)
        let items = ["1.21.4","1.21.1","1.20.1","1.19.4"].map {
            Instance(id:$0,version:$0,loader:$0 == "1.21.4" ? "Fabric 0.16.10":$0 == "1.21.1" ? "NeoForge 21.1.90":$0 == "1.20.1" ? "Forge 47.3.0":"原版",java:$0.hasPrefix("1.21") ? 21:17,
                     ready:true,needsJava:false,reason:"")
        }
        store.sample(items)
        try require(store.homeAction == .play,"可启动实例主操作")
        try await capture("home")
        if WorkbenchStyle.supportsLiquidGlass {
            store.settings.liquidGlass = false
            try await capture("home-frosted")
            store.settings.liquidGlass = true
            try await capture("home-liquid")
            try require(store.nav.page == .home && store.homeAction == .play,"切换玻璃样式保留当前实例和操作")
        }
        store.settings.homeContent=HomeConfiguration(source:.preset)
        try await capture("homepage")
        store.settings.homeContent=nil
        store.nav.visit(.tools(.assistant))
        try await capture("assistant-settings")
        store.settings.assistant=AssistantOptions(enabled:true)
        store.assistant.open=true
        store.nav.visit(.home)
        try await capture("assistant-chat")
        store.assistant.open=false
        store.settings.assistant=nil
        store.downloadHistory.catalog = [
            GameRelease(id:"25w02a",type:"snapshot",date:"2025-01-08"),
            GameRelease(id:"1.21.4",type:"release",date:"2024-12-03"),
            GameRelease(id:"1.21.1",type:"release",date:"2024-08-08"),
            GameRelease(id:"24w14potato",type:"special",date:"2024-04-01"),
            GameRelease(id:"b1.8",type:"old_beta",date:"2011-09-14",canInstall:false)]
        store.openAccounts(.offline)
        try await capture("accounts")
        store.accountMode = .microsoft
        try await capture("microsoft")
        store.accountMode = .external
        try await capture("external")
        store.accountMode = .offline
        store.skinLibraryOpen = true
        try await capture("skins")
        store.goBack()
        store.goBack()
        try require(store.nav.page == .home && !store.nav.accountsVisible,"账号关闭后回到启动")
        let native = materials(view)
        if !NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency && !NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast {
            try require(native.count == 3 && native.allSatisfy{$0.blendingMode == .behindWindow && $0.hitTest(.zero) == nil},"原生毛玻璃和点击穿透")
        } else {
            try require(native.isEmpty,"降低透明度或增强对比度时关闭面板磨砂")
        }
        store.nav.push(.library)
        try await capture("library")
        store.nav.push(.instance(items[1].id,.overview))
        store.nav.replace(.instance(items[1].id,.worlds))
        try require(store.current == items.first,"查看详情不切换当前实例")
        store.nav.back()
        try require(store.nav.page == .library,"详情返回真实来源")
        store.nav.back()
        try require(store.nav.page == .home,"实例列表回到启动")
        store.toggleFavorite(items[1])
        store.nav.visit(.favorites)
        store.nav.push(.instance(items[1].id,.overview))
        try require(store.nav.active == .saved,"收藏来源保持可见")
        try await capture("instance")
        store.nav.replace(.instance(items[1].id,.setup))
        try await capture("instance-setup")
        store.nav.replace(.instance(items[1].id,.history))
        try await capture("history")
        store.nav.replace(.instance(items[1].id,.components))
        try await capture("components")
        store.nav.replace(.instance(items[1].id,.packUpdate))
        try await capture("pack-update")
        store.nav.replace(.instance(items[1].id,.packExport))
        try await capture("pack-export")
        for (pane,file) in [(InstancePane.mods,"mods"),(.packs,"packs"),(.shaders,"shaders"),(.worlds,"worlds"),(.screenshots,"screenshots"),(.schematics,"schematics")] {
            store.nav.replace(.instance(items[1].id,pane))
            try await capture(file)
            if pane == .mods {
                store.previewSelectionCount = 1
                store.resourcesChanged()
                try await capture("mods-selection")
                store.previewSelectionCount = 4
                store.resourcesChanged()
                try await capture("mods-selection-mixed")
                store.previewSelectionCount = 0
            }
        }
        store.nav.replace(.instance(items[1].id,.login))
        try await capture("instance-login")
        store.openAccounts(.offline,for:items[1].id)
        store.usePlayer(GameAccount.demo.id)
        try require(!store.nav.accountsVisible && store.settings.overrides[store.key(items[1].id)]?.playerID == GameAccount.demo.id,"按实例指定角色")
        try require(store.current == items.first,"为其他实例选账号保留当前实例")
        store.pinPlayer(nil,to:items[1].id)
        store.nav.replace(.instance(items[1].id,.clone))
        try await capture("clone")
        store.nav.back()
        try require(store.nav.page == .favorites,"返回收藏")
        store.nav.visit(.download(.game))
        try await capture("download")
        store.nav.push(.install(GameRelease(id:"1.21.5",type:"release",date:"2025-03-25")))
        try await capture("install")
        store.nav.back()
        try require(store.nav.page == .download(.game),"安装页原路返回")
        try await FlowPreview.pages(store:store,out:previews,capture:capture)
        store.nav.replace(.download(.modpack))
        try await capture("modpack")
        store.nav.replace(.download(.map))
        try await capture("maps")
        store.nav.visit(.favorites)
        try await capture("favorites")
        store.nav.visit(.servers)
        try await capture("lobby")
        store.lobbyPage = .join
        try await capture("join")
        store.lobbyPage = .updates
        try await capture("lobby-updates")
        store.lobbyPage = .join
        store.lobbyPage = .create
        store.nav.visit(.settings(.launch))
        try await capture("launch")
        store.nav.visit(.settings(.java))
        try await capture("java-full")
        store.nav.visit(.settings(.sync))
        try await capture("sync")
        store.nav.visit(.settings(.update))
        try await capture("launcher-update")
        store.nav.visit(.settings(.experiments))
        try await capture("experiments")
        for (page,file) in [(SettingsPane.general,"general"),(.backup,"backup-settings"),
                            (.resources,"resource-settings"),(.storage,"storage-settings"),(.language,"language")] {
            store.nav.visit(.settings(page))
            try await capture(file)
        }
        store.settings.language="en"
        try await capture("language-en")
        store.settings.language="zh-Hans"
        for (page,file) in [(Tool.toolbox,"toolbox"),(.help,"help"),(.links,"links"),(.about,"about"),(.console,"logs"),(.tasks,"tasks")] {
            store.nav.visit(.tools(page))
            try await capture(file)
        }
        store.nav.visit(.settings(.appearance))
        try await capture("appearance-dark")
        store.settings.visualPreset = .performance
        try await Task.sleep(for:.milliseconds(250))
        try require(materials(view).isEmpty,"性能模式关闭面板磨砂")
        store.settings.visualPreset = .balanced
        store.settings.theme = .light
        try await capture("appearance")
        store.nav.visit(.home)
        try await capture("home-light")
        // Optional visual comparison. These files are explicitly chosen for
        // the test profile and are never app resources or release defaults.
        if let folder=ProcessInfo.processInfo.environment["WORKBENCH_TEST_WALLPAPERS"] {
            let original=store.settings
            let root=URL(fileURLWithPath:folder,isDirectory:true)
            func sample()throws ->[CGFloat] {
                guard let bitmap=view.bitmapImageRepForCachingDisplay(in:view.bounds) else {
                    throw WorkbenchError("无法采样背景")
                }
                view.cacheDisplay(in:view.bounds,to:bitmap)
                var result:[CGFloat]=[]
                for x in [53,63,73,83,93] {
                    for y in [18,32,46,60,74] {
                        guard let color=bitmap.colorAt(x:x*bitmap.pixelsWide/100,y:y*bitmap.pixelsHigh/100)?.usingColorSpace(.sRGB)
                        else {throw WorkbenchError("无法读取背景颜色")}
                        result += [color.redComponent,color.greenComponent,color.blueComponent]
                    }
                }
                return result
            }
            func difference(_ left:[CGFloat],_ right:[CGFloat])->CGFloat {
                zip(left,right).map{abs($0-$1)}.reduce(0,+)/CGFloat(left.count)
            }
            for (theme,label) in [(Theme.light,"light"),(.dark,"dark")] {
                store.settings.theme=theme
                try await Task.sleep(for:.milliseconds(600))
                let empty=try sample()
                let chosen=root.appendingPathComponent(label+".png")
                guard NSImage(contentsOf:chosen) != nil else {throw WorkbenchError("请提供浅色和深色测试图片。")}
                store.settings.wallpaper=chosen.path
                store.settings.pictureOpacity=1
                try await capture("selected-home-"+label)
                try require(difference(empty,try sample())>0.045,"用户选择的图片在主页可见")
                store.nav.visit(.settings(.appearance))
                try await capture("selected-appearance-"+label)
                store.settings.wallpaper=""
                store.nav.visit(.home)
                try await Task.sleep(for:.milliseconds(650))
                try require(difference(empty,try sample())<0.03,"清空用户壁纸应还原相同的主题背景")
            }
            store.settings=original
            print("PASS real SwiftUI backdrop pixels, custom picture and restoration in both themes")
        }
        store.settings.offlineProfiles = [LocalPlayer(id:"aabbccddeeff40118090987654321012",name:"Traveler"),
            LocalPlayer(id:"ffeeddccbbaa482286290123456789ab",name:"Sky")]
        store.settings.playerID = store.localPlayers[0].id
        store.openAccounts()
        try await capture("accounts-light")
        store.goBack()
        store.settings.playerID = GameAccount.demo.id
        store.settings.offlineProfiles = nil
        store.nav.visit(.settings(.appearance))
        store.settings.material = false
        store.settings.expanded = true
        store.settings.effects = false
        window.setContentSize(.init(width:950,height:560))
        try await capture("compact")
        store.nav.push(.instance(items[1].id,.mods))
        try await capture("mods-compact")
        store.previewSelectionCount = 1
        store.resourcesChanged()
        try await capture("mods-selection-compact")
        store.previewSelectionCount = 0
        store.nav.back()
        store.openAccounts(.offline)
        try await capture("accounts-compact")
        store.goBack()
        try require(materials(view).isEmpty,"关闭原生毛玻璃")
        for tab in SectionID.allCases {
            store.nav.visit(tab.landing)
            try require(store.nav.active == tab && !store.nav.canGoBack,"顶级入口 "+tab.rawValue)
        }
        store.nav.visit(.settings(.java))
        try await capture("java")
        store.choose(items[2])
        try require(store.nav.page == .home && store.current == items[2],"选用后回到启动")
        let broken = Instance(id:"Pack",version:"1.21.1",loader:"原版",java:21,ready:false,needsJava:true,reason:"未找到 Java")
        store.sample([broken])
        store.startButton()
        try require(store.nav.page == .settings(.java),"未指定实例 Java 时进入全局设置")
        store.nav.back()
        store.settings.overrides[store.key(broken.id)] = .init(java:"/Volumes/已断开/Java",memory:nil)
        store.startButton()
        try require(store.nav.page == .instance(broken.id,.java),"实例 Java 失效时进入实例设置")
        store.sample(items)
        store.settings.playerID = "unavailable"
        store.startButton()
        try require(store.nav.accountsVisible && store.panel == nil,"所选账号不可访问时重新选择账号")
        store.nav.visit(.home)
        store.settings.playerID = GameAccount.demo.id
        store.settings.theme = .dark
        store.settings.expanded = false
        store.settings.material = true
        store.settings.effects = true
        store.sample(items)
        window.setContentSize(.init(width:1080,height:660))
        try await Task.sleep(for:.milliseconds(700))
        if ProcessInfo.processInfo.environment["WORKBENCH_VIDEO"] == "1" {
            try await MotionPreview.record(window,view:view,store:store,out:out)
            try await Task.sleep(for:.milliseconds(640))
        }
        try await WorkspaceChecks.controls(window,view,store:store)
    }
}
