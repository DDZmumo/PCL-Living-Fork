// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor enum LanguageChecks {
    static func run(_ directory:URL,out:URL) async throws {
        let active = NativeText.active
        defer {NativeText.use(active)}
        let storage = ProfileStorage(directory:directory.appendingPathComponent("language-"+UUID().uuidString))
        defer {try? FileManager.default.removeItem(at:storage.directory)}
        let store = WorkbenchStore(storage:storage,service:AccountService(clientID:""),preview:true)
        func check(_ condition:Bool,_ description:String) throws {
            if !condition {throw WorkbenchError("Language check failed · "+description)}
        }
        try check(NativeText.language(nil,preferred:["en-GB"]) == "en" &&
                  NativeText.language(nil,preferred:["zh-Hant"]) == "zh-Hans","system locale fallback")
        store.settings.language = "en"
        try check(NativeText.active == "en" && NativeText.localized("语言") == "Language" &&
                  NativeText.localized("欢迎使用 PCL-LF！") == "Welcome to PCL-LF!","English dictionary")
        try check(NativeText.format("已将 {0} 移到废纸篓","下载 {0}") == "Moved 下载 {0} to the Trash" &&
                  NativeText.message("已选择 3 个还原点") == "3 restore points selected","single-pass substitution")
        let status = "来源  files.example\n保存到  设置\n仅下载可信内容，不会覆盖已有文件。"
        let unknown = "📔\n设置\n下载"
        try check(NativeText.message(status) == "Source  files.example\nSave to  设置\nOnly download trusted files. Existing files will be kept." &&
                  NativeText.message(unknown) == unknown &&
                  NativeText.message("已将 📔下载 {0} 移到废纸篓") == "Moved 📔下载 {0} to the Trash" &&
                  NativeText.keyBinding("小键盘 1 + 鼠标 2") == "Keypad 1 + Mouse 2",
                  "match whole messages, preserve multi-line data and translate keyboard labels")
        let value = Project(id:"id",title:"设置",author:"下载",summary:"启动",kind:"mod",downloads:0)
        let named = Instance(id:"账号管理",version:"1.21.1",loader:"原版",java:21,ready:true,needsJava:false,reason:"")
        try check(Page.project(value).localizedTitle == "设置" && named.title == "账号管理" &&
                  named.loader == "原版" && named.localizedSubtitle.contains("Vanilla"),
                  "preserve project, instance and loader identities")
        var names = SectionID.allCases.map(\.rawValue)
        names += SettingsPane.allCases.map(\.rawValue)
        names += Tool.allCases.map(\.rawValue)
        names += InstancePane.allCases.map(\.rawValue)
        names += ContentType.allCases.map(\.rawValue)
        names += WallpaperPosition.allCases.map(\.title)
        names += WallpaperFit.allCases.map(\.rawValue)
        names += WallpaperEffects.Tint.Source.allCases.map(\.title)
        names += GameLogKind.allCases.map(\.rawValue)
        for label in names {
            try check(!NativeText.localized(label).unicodeScalars.contains(where:{(0x3400...0x9fff).contains($0.value)}),
                      "interface label "+label)
        }
        try storage.save(store.settings)
        try check(try storage.load().language == "en","saved language")
        let help = storage.directory.appendingPathComponent("Help")
        try FileManager.default.createDirectory(at:help,withIntermediateDirectories:true)
        try Data(#"{"Title":"下载","Description":"设置"}"#.utf8).write(to:help.appendingPathComponent("user.json"))
        try Data("<TextBlock Text=\"下载\"/>".utf8).write(to:help.appendingPathComponent("user.xaml"))
        let cards:GuideSearchResult = try await Core.call(.helpCatalog,["root":storage.directory.path,"language":"en"])
        try check(cards.entries.contains{$0.local && $0.title == "下载" && $0.summary == "设置"} &&
                  cards.entries.contains{$0.id == "builtin-3" && $0.title == "Choose the right Java runtime" && $0.route == "java"},
                  "translate built-in help without changing user content or links")
        let found:GuideSearchResult = try await Core.call(.helpCatalog,["root":storage.directory.path,"query":"Java runtime","language":"en"])
        try check(found.entries.first?.id == "builtin-3","English help search")
        store.settings.language = "zh-Hans"
        try check(NativeText.localized("语言") == "语言" && Page.settings(.language).localizedTitle == "语言",
                  "switch back without restart")
        store.settings.effects = false
        store.settings.material = false
        store.settings.expanded = true
        store.settings.showRecent = false
        store.sample([Instance(id:"Skyline",version:"1.21.1",loader:"Fabric 0.16.14",java:21,ready:true,needsJava:false,reason:"")])
        let window = WorkbenchWindow(frame:NSRect(x:0,y:0,width:1080,height:660))
        let view = NSHostingView(rootView:WorkbenchView().environmentObject(store))
        window.contentView = view
        defer {window.contentView = nil}
        let previews = out.appendingPathComponent("Previews")
        try FileManager.default.createDirectory(at:previews,withIntermediateDirectories:true)
        store.settings.language = "en"
        let pages:[(Page,String)] = [
            (.home,"home"),(.library,"library"),(.instance("Skyline",.overview),"instance"),
            (.settings(.launch),"launch"),(.settings(.java),"java"),(.settings(.language),"language"),
            (.settings(.appearance),"appearance"),(.tools(.toolbox),"toolbox")
        ]
        func capture(_ source:NSView,_ file:String,width:CGFloat) async throws {
            window.layoutIfNeeded()
            try await Task.sleep(for:.milliseconds(350))
            source.layoutSubtreeIfNeeded()
            guard let bitmap = source.bitmapImageRepForCachingDisplay(in:source.bounds) else {
                throw WorkbenchError("Language bitmap unavailable")
            }
            source.cacheDisplay(in:source.bounds,to:bitmap)
            guard let png = bitmap.representation(using:.png,properties:[:]) else {
                throw WorkbenchError("Language PNG export failed")
            }
            try check(png.count > 12000 && source.bounds.width == width,"English page "+file)
            try png.write(to:previews.appendingPathComponent("en-"+file+".png"))
        }
        for (page,file) in pages {
            store.nav.visit(page)
            try await capture(view,file,width:1080)
        }
        store.settings.material = true
        store.settings.theme = .light
        store.nav.visit(.home)
        try check(WallpaperSettingsPanel.label(for:store.settings) == "No wallpaper selected","empty wallpaper")
        try await capture(view,"backdrop-light",width:1080)
        window.contentView = nil

        // Only the fixture paints a synthetic two-tone image. The empty
        // selection above must never create or choose a wallpaper.
        let poster = NSImage(size:NSSize(width:300,height:230),flipped:false) {area in
            NSColor(srgbRed:0.09,green:0.45,blue:0.54,alpha:1).setFill()
            area.fill()
            NSColor(srgbRed:0.98,green:0.77,blue:0.35,alpha:1).setFill()
            NSBezierPath(ovalIn:NSRect(x:106,y:54,width:248,height:248)).fill()
            return true
        }
        let file = storage.directory.appendingPathComponent("设置 · Skyline.png")
        guard let image = poster.tiffRepresentation.flatMap({NSBitmapImageRep(data:$0)}),
              let bytes = image.representation(using:.png,properties:[:]) else {throw WorkbenchError("No fixture wallpaper")}
        try bytes.write(to:file)
        store.settings.wallpaper = file.path
        store.settings.pictureFit = .positioned
        store.settings.wallpaperEffects = WallpaperEffects(position:.topTrailing)
        var movie = store.settings
        movie.videoWallpaper = storage.directory.appendingPathComponent("下载.mov").path
        try check(WallpaperSettingsPanel.label(for:store.settings) == file.lastPathComponent &&
                  WallpaperSettingsPanel.label(for:movie) == "下载.mov","preserve user picture and video names")
        let size = NSSize(width:744,height:824)
        let style = WorkbenchStyle(dark:false,glass:true,motion:false,strength:0.85)
        let scene = WallpaperScene.selected(store.settings,image:poster,size:size,style:style)
        let preview = NSHostingView(rootView:ZStack {
            WorkbenchBackdrop(style:style,scene:scene)
            VStack(spacing:20) {
                WallpaperSettingsPanel(paused:true)
                WallpaperColorControls(spectrum:false)
            }.padding(24)
        }.frame(width:size.width,height:size.height)
            .coordinateSpace(name:"WallpaperViewport").environmentObject(store)
            .foregroundStyle(style.ink).environment(\.workbench,style).environment(\.wallpaperScene,scene)
            .environment(\.locale,NativeText.locale("en")).environment(\.colorScheme,.light))
        window.contentView = preview
        window.setContentSize(size)
        try await capture(preview,"wallpaper",width:size.width)

        let lines = ["[PCL] Java 21 · 4096 MiB",
                     "[18:05:28] [main/INFO] [Loader]: Loading Minecraft 1.21.1",
                     "[18:05:29] [Render thread/DEBUG]: Reading resource packs",
                     "[18:05:31] [Worker-1/WARN]: Skipping optional resource",
                     "[18:05:32] [main/ERROR]: Test exception",
                     "    at test.Main.method(Main.java:25)",
                     "[18:05:33] [main/INFO]: World name · 设置"]
        let run = GameRunRecord(id:"Skyline",folder:storage.directory,version:"1.21.1",
                                started:Date().addingTimeInterval(-94),reachedWindow:true)
        store.previewLog(lines,run:run)
        let logs = NSHostingView(rootView:GameLogView().environmentObject(store))
        window.contentView = logs
        window.setContentSize(.init(width:980,height:620))
        try await capture(logs,"game-log-light",width:980)
        store.settings.theme = .dark
        store.settings.wallpaper = ""
        window.setContentSize(.init(width:720,height:400))
        try await capture(logs,"game-log-compact",width:720)
        func hasWindowBackdrop(_ view:NSView)->Bool {
            if let surface = view as? Vibrancy.Layer {
                return surface.material == .underWindowBackground && surface.blendingMode == .behindWindow
            }
            return view.subviews.contains(where:hasWindowBackdrop)
        }
        let transparent = !NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency &&
                          !NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast
        try check(hasWindowBackdrop(logs) == transparent,"restore the native log backdrop when clearing a wallpaper")
        try check(store.output == lines,"never translate raw game output")
        print("PASS local language switch, stored choice, navigation, user labels, wallpaper and game logs on \(pages.count+4) English pages")
    }
}
