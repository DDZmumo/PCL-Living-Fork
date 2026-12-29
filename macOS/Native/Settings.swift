// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct SettingsPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.accessibilityReduceMotion) var reduced
    @Environment(\.accessibilityReduceTransparency) var solid
    @Environment(\.colorSchemeContrast) var contrast
    @Environment(\.workbench) private var style
    let pane:SettingsPane
    var body:some View {
        GeometryReader {bounds in
            StackPage {
                switch pane {
                case .appearance:appearance
                case .launch:launch
                case .storage:storage
                case .java:java
                case .sync:LocalSyncContent()
                case .resources:resources
                case .backup:backup
                case .general:general
                }
            }.padding(.trailing,bounds.size.width > 630 ? 46:0)
        }
    }
    private func preference<T>(_ property:WritableKeyPath<Preferences,T?>, _ fallback:T)->Binding<T> {
        Binding(get:{store.settings[keyPath:property] ?? fallback},set:{store.settings[keyPath:property] = $0})
    }
    private var performance:Bool {store.settings.visualPreset == .performance}
    @ViewBuilder private var appearance:some View {
        let preset = preference(\.visualPreset, .balanced)
        Surface(title:"视觉效果") {
            HStack(spacing:10) {
                ForEach(VisualPreset.allCases,id:\.self) {mode in
                    let selected = preset.wrappedValue == mode
                    Button {preset.wrappedValue = mode} label:{
                        VStack(spacing:10) {
                            Image(systemName:mode.icon).font(.system(size:21,weight:.medium))
                            Text(mode.title).font(.system(size:14,weight:.medium))
                        }.frame(maxWidth:.infinity,minHeight:80)
                            .background(style.ink.opacity(selected ? 0.10:0.035),in:RoundedRectangle(cornerRadius:10))
                            .overlay(RoundedRectangle(cornerRadius:10).strokeBorder(selected ? style.ink:style.border,lineWidth:selected ? 1.6:1))
                    }.buttonStyle(Feedback()).accessibilityAddTraits(selected ? .isSelected:[])
                }
            }
            Text(performance ? "关闭面板磨砂与转场，降低图形开销。" : preset.wrappedValue == .quality ?
                 "使用高分辨率的背景磨砂，保留界面动效。" : "使用较低分辨率的背景磨砂，保持界面流畅。")
                .font(.system(size:12)).opacity(0.84)
        }
        Surface(title:"基础") {
            Setting(title:"外观主题",note:"启动器使用浅色或深色界面。") {
                GlassChoice(title:"外观主题",selection:$store.settings.theme,values:Theme.allCases,name:{$0.rawValue})
            }
            Divider()
            Setting(title:"面板磨砂",note:solid || contrast == .increased ? "系统辅助功能已暂停透明效果。":"取面板下方的壁纸，模糊后叠加主题色。") {
                Toggle("面板磨砂",isOn:$store.settings.material).labelsHidden().toggleStyle(GlassSwitch()).disabled(performance)
            }
            if style.glass {
                Divider()
                Setting(title:"面板不透明度",note:"降低不透明度可更清楚地看到磨砂背景。文字和图标仍保持清晰。") {
                    Slider(value:$store.settings.transparency,in:0...1).frame(maxWidth:174)
                    Text(store.settings.transparency,format:.percent.precision(.fractionLength(0))).monospacedDigit().frame(width:42)
                }
            }
            Divider()
            Setting(title:"界面动画",note:reduced || contrast == .increased ? "已跟随系统暂停动画。":"页面进出、侧栏切换和列表错峰入场。") {
                Toggle("界面动画",isOn:$store.settings.effects).labelsHidden().toggleStyle(GlassSwitch()).disabled(performance)
            }
            Divider()
            Setting(title:"展开导航栏",note:"在图标旁显示页面名称。") {
                Toggle("展开导航栏",isOn:$store.settings.expanded).labelsHidden().toggleStyle(GlassSwitch())
            }
        }
        Surface(title:"背景图片") {
            Setting(title:store.settings.wallpaper.isEmpty ? "默认昼夜壁纸":URL(fileURLWithPath:store.settings.wallpaper).lastPathComponent) {
                if !store.settings.wallpaper.isEmpty {Action(title:"恢复默认"){store.settings.wallpaper = ""}}
                Action(title:"选择图片",symbol:"photo"){pickWallpaper()}
            }
            Divider()
            Setting(title:"自适应方式") {
                GlassChoice(title:"背景布局",selection:preference(\.pictureFit,.automatic),values:WallpaperFit.allCases,name:{$0.rawValue})
            }
            Divider()
            Setting(title:"背景图片不透明度") {
                Slider(value:preference(\.pictureOpacity,1),in:0...1).frame(maxWidth:176)
                Text(store.settings.pictureOpacity ?? 1,format:.percent.precision(.fractionLength(0))).monospacedDigit()
            }
            Divider()
            Setting(title:"背景模糊") {
                Slider(value:preference(\.pictureBlur,0),in:0...40,step:1).frame(maxWidth:176)
                Text((store.settings.pictureBlur ?? 0)/40,format:.percent.precision(.fractionLength(0))).monospacedDigit()
            }
        }
    }

    @ViewBuilder private var resources:some View {
        Surface(title:"游戏下载") {
            Setting(title:"安装完成后选用新实例",note:"关闭后保留当前启动目标。") {
                Toggle("选用新实例",isOn:preference(\.autoSelect,true)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            Setting(title:"默认显示快照版",note:"打开自动安装页时同时列出快照与正式版。") {
                Toggle("包括快照版",isOn:preference(\.snapshots,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            Setting(title:"打开下载页面") {
                Action(title:"自动安装"){store.nav.visit(.download(.game))}
                Action(title:"导入整合包"){store.nav.visit(.download(.modpack))}
            }
        }
        Surface(title:"游戏资源") {
            ForEach([ContentType.mod,.pack,.shader]) {type in
                Setting(title:type.rawValue,note:store.current?.title ?? "全部版本") {
                    Action(title:"浏览",symbol:type.icon){store.nav.visit(.download(type))}
                }
            }
        }
    }
    @ViewBuilder private var backup:some View {
        Surface(title:"世界备份") {
            Text("选择实例管理存档。备份保存在实例所在的游戏磁盘，恢复时将生成新存档。").fixedSize(horizontal:false,vertical:true)
            if store.scan.instances.isEmpty {
                Action(title:"选择游戏目录",symbol:"folder"){store.nav.replace(.settings(.storage))}
            }
            ForEach(store.scan.instances) {item in
                Divider()
                Setting(title:item.title,note:item.subtitle) {
                    Action(title:"备份与还原",symbol:"clock.arrow.circlepath"){store.nav.push(.instance(item.id,.worlds))}
                }
            }
        }
    }
    @ViewBuilder private var general:some View {
        Surface(title:"启动器") {
            Setting(title:"启动前检查模组依赖",note:"发现必需依赖缺失或版本冲突时暂停启动。") {
                Toggle("检查模组依赖",isOn:preference(\.checkDependencies,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            Setting(title:"启动游戏后显示日志",note:"开始运行后自动打开启动日志。") {
                Toggle("显示日志",isOn:preference(\.openLog,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            Setting(title:"显示最近游玩的世界",note:"在启动按钮下方显示当前实例的最近存档。") {
                Toggle("最近存档",isOn:preference(\.showRecent,true)).labelsHidden().toggleStyle(GlassSwitch())
            }
        }
        Surface(title:"账号") {
            Setting(title:store.player.name,note:store.player.isDemo ? "试玩模式":"Microsoft 账号") {
                Action(title:"管理账号",symbol:"person.crop.circle"){store.panel = .accounts}
            }
            if AccountService.supportsCustomClient {
                Divider()
                ClientConfiguration()
            }
        }
    }

    @ViewBuilder private var launch:some View {
        Surface(title:"全局启动设置") {
            LaunchOptions()
            Divider()
            Setting(title:"Java 运行环境",note:store.settings.defaultJava.isEmpty ? "自动匹配游戏版本":"使用指定的 Java") {
                Action(title:"管理 Java",symbol:"cup.and.saucer") {store.nav.replace(.settings(.java))}
            }
        }
        if let item = store.current {
            Surface(title:"当前实例") {
                Setting(title:item.id,note:"实例单独设置的 Java 和内存优先于全局设置。") {
                    Action(title:"实例设置") {store.nav.push(.instance(item.id,.overview))}
                }
            }
        }
    }
    @ViewBuilder private var java:some View {
        Surface(title:"运行环境") {
            Setting(title:"默认 Java",note:"仅使用可运行的 Apple Silicon 版本。") {
                Action(title:"刷新",symbol:"arrow.clockwise"){store.refresh()}.disabled(store.locked || store.scanning)
                Action(title:"选择本机 JDK"){pickJava()}.disabled(store.locked)
            }
            RuntimeChoice(name:"自动选择",detail:"根据实例配置匹配",path:"")
            ForEach(store.scan.runtimes) {runtime in
                RuntimeChoice(name:"Java "+runtime.version,detail:runtime.path,path:runtime.path)
            }
            if !store.settings.defaultJava.isEmpty && !store.scan.runtimes.contains(where:{$0.path == store.settings.defaultJava}) {
                Text("指定的 Java 不可用。请选择有效的 ARM64 JDK，或切换为自动选择。").foregroundStyle(.orange)
            }
        }
        Surface(title:"从 Mojang 下载") {
            ForEach([25,21,17],id:\.self) { major in
                Setting(title:"Java \(major)",note:major == 25 ? "适用于 26.1 及更新版本":major == 21 ? "适用于 1.20.5 至 1.21.x":"适用于 1.19 至 1.20.4") {
                    if store.scan.runtimes.contains(where:{$0.major == major}) {
                        Label("已安装",systemImage:"checkmark.circle").opacity(0.75)
                    } else {
                        Action(title:"下载",symbol:"arrow.down.to.line"){store.downloadJava(major)}.disabled(store.locked)
                    }
                }
            }
        }
    }
    @ViewBuilder private var storage:some View {
        Surface(title:"游戏文件") {
            if let error = store.rootError {
                Text(error).foregroundStyle(.orange)
                Action(title:"重新连接",symbol:"arrow.clockwise") {store.refresh()}
            }
            Text(store.root.path).textSelection(.enabled).font(.system(.body,design:.monospaced))
            Text("每个实例有独立的模组、配置和存档。切换目录只改变工作台读取的位置，原文件保留在原处。")
                .opacity(0.8).fixedSize(horizontal:false,vertical:true)
            HStack {
                Action(title:"在访达打开",symbol:"folder"){NSWorkspace.shared.open(store.root)}.disabled(store.rootError != nil)
                Action(title:"切换目录…"){pickDirectory()}.disabled(store.locked)
                if !store.settings.gameRoot.isEmpty {Action(title:"默认目录"){store.changeRoot("")}.disabled(store.locked)}
            }
        }
        Surface(title:"工作台数据") {
            Setting(title:"配置与运行时",note:store.storage.directory.path) {
                Action(title:"打开"){NSWorkspace.shared.open(store.storage.directory)}
            }
        }
    }

    private func pickWallpaper() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png,.jpeg,.heic]
        guard panel.runModal() == .OK,let url = panel.url else {return}
        guard let bytes = try? url.resourceValues(forKeys:[.fileSizeKey]).fileSize,
              bytes < 32 * 1024 * 1024,NSImage(contentsOf:url) != nil else {
            store.failure = Message(text:"请选择小于 32 MB 的有效图片。");return
        }
        store.settings.wallpaper = url.path
    }
    private func pickDirectory() {
        let panel = NSOpenPanel()
        panel.title = "选择 Minecraft 目录或新建空文件夹"
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.canChooseFiles = false
        panel.showsHiddenFiles = true
        guard panel.runModal() == .OK,let url = panel.url?.resolvingSymlinksInPath() else {return}
        do {
            try ProfileStorage.validateGameDirectory(url)
            store.changeRoot(url.path)
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func pickJava() {
        let panel = NSOpenPanel()
        panel.title = "选择 JDK、Java Home 或 bin/java"
        panel.canChooseDirectories = true
        panel.treatsFilePackagesAsDirectories = true
        panel.showsHiddenFiles = true
        guard panel.runModal() == .OK,let url = panel.url,!store.locked else {return}
        var file = url.resolvingSymlinksInPath()
        if file.hasDirectoryPath {
            let jdk = file.appendingPathComponent("Contents/Home/bin/java")
            file = FileManager.default.fileExists(atPath:jdk.path) ? jdk:file.appendingPathComponent("bin/java")
        }
        guard file.lastPathComponent == "java",FileManager.default.isExecutableFile(atPath:file.path) else {
            store.failure = Message(text:"找不到 bin/java。");return
        }
        store.settings.defaultJava = file.resolvingSymlinksInPath().path
        store.refresh()
    }
}

private struct RuntimeChoice:View {
    @EnvironmentObject var store:WorkbenchStore
    let name:String
    let detail:String
    let path:String
    var body:some View {
        let current = store.settings.defaultJava == path
        Button {
            store.settings.defaultJava = path
            store.refresh()
        } label:{
            HoverRow(selected:current) {
                Image(systemName:current ? "checkmark.circle.fill":"circle")
                VStack(alignment:.leading,spacing:4) {
                    Text(name).fontWeight(.medium)
                    Text(detail).font(.caption).lineLimit(1).truncationMode(.middle).opacity(0.74)
                }
                Spacer()
            }
        }.buttonStyle(Feedback()).disabled(store.locked)
    }
}

struct LaunchOptions:View {
    @EnvironmentObject var store:WorkbenchStore
    var body:some View {
        Setting(title:"自动分配内存",note:"按系统可用内存计算游戏堆大小。") {
            Toggle("自动分配内存",isOn:Binding(get:{store.settings.memory == 0},set:{
                store.settings.memory = $0 ? 0:min(4096,Preferences.memoryLimit)
            })).labelsHidden().toggleStyle(GlassSwitch())
        }
        if store.settings.memory > 0 {
            HStack {
                Slider(value:Binding(get:{Double(store.settings.memory)},set:{store.settings.memory = Int($0)}),
                       in:1024...Double(Preferences.memoryLimit),step:256)
                Text("\(store.settings.memory) MiB").monospacedDigit().frame(width:96,alignment:.trailing)
            }
        }
        Divider()
        Setting(title:"游戏窗口",note:"初始宽度与高度（像素）") {
            TextField("宽",value:$store.settings.width,format:.number.grouping(.never)).frame(width:72)
            Text("×")
            TextField("高",value:$store.settings.height,format:.number.grouping(.never)).frame(width:72)
        }
    }
}
