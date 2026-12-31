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
                case .launch:SettingsLaunch()
                case .storage:storage
                case .java:JavaSettings(importJava:pickJava)
                case .sync:LocalSyncContent()
                case .resources:resources
                case .backup:backup
                case .general:general
                case .update:LauncherUpdatePage(center:store.updateCenter)
                case .experiments:ExperimentalSettings()
                case .language:LanguageSettings()
                }
            }.padding(.trailing,bounds.size.width > 630 ? 46:0)
        }
    }
    private var performance:Bool {store.settings.visualPreset == .performance}
    private var paused:Bool {performance || reduced || contrast == .increased || !store.settings.effects}
    private var transparencyDisabled:Bool {solid || contrast == .increased || performance}
    @ViewBuilder private var appearance:some View {
        SettingsGroup(title:"视觉效果") {
            VisualProfileChooser(selected:store.optionalSetting(\.visualPreset,.balanced))
        }
        SettingsGroup(title:"基础") {
            SettingsRow(title:"外观主题",note:"启动器使用浅色或深色界面。") {
                GlassChoice(title:"外观主题",selection:$store.settings.theme,values:[.light,.dark,.system],name:{$0.rawValue})
            }
            Divider()
            SettingsRow(title:"跳过启动和关闭动画",note:paused ? "当前视觉或系统设置已暂停动画。":"打开启动器时直接显示工作台，退出时跳过关闭动画。") {
                Toggle("跳过启动和关闭动画",isOn:paused ? .constant(true):store.optionalSetting(\.skipWindowMotion,false))
                    .labelsHidden().toggleStyle(GlassSwitch()).disabled(paused)
            }
            Divider()
            SettingsRow(title:"面板不透明度",note:"降低不透明度可更清楚地看到磨砂背景。文字和图标仍保持清晰。") {
                SettingsSlider(title:"面板不透明度",value:$store.settings.transparency,display:store.settingPercent(store.settings.transparency))
                    .frame(width:250).disabled(!style.glass)
            }
            Divider()
            SettingsRow(title:"面板磨砂",note:transparencyDisabled ? "当前视觉或系统设置已暂停透明效果。":"让壁纸的色彩透过面板。") {
                Toggle("面板磨砂",isOn:transparencyDisabled ? .constant(false):$store.settings.material)
                    .labelsHidden().toggleStyle(GlassSwitch()).disabled(transparencyDisabled)
            }
            if WorkbenchStyle.supportsLiquidGlass {
                Divider()
                SettingsRow(title:"液态玻璃",note:transparencyDisabled ? "当前视觉或系统设置已暂停透明效果。" :
                    (store.settings.material ? "为侧栏、启动卡片、启动按钮和浮动工具栏使用 macOS 原生玻璃效果。":"请先开启面板磨砂。")) {
                    Toggle("液态玻璃",isOn:style.glass ? store.optionalSetting(\.liquidGlass,true):.constant(false))
                        .labelsHidden().toggleStyle(GlassSwitch()).disabled(!style.glass)
                }
            }
        }
        SettingsGroup(title:"选中颜色") {
            VisualColorPicker(selection:$store.settings.selectionTone).disabled(contrast == .increased)
        }
        WallpaperSettingsPanel(paused:paused)
        WallpaperColorControls(spectrum:false).disabled(contrast == .increased)
        BackgroundMusicSettings()
        SettingsGroup(title:"侧栏与动效") {
            SettingsRow(title:"展开导航栏",note:"在图标旁显示页面名称。") {
                Toggle("展开导航栏",isOn:$store.settings.expanded).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            let disabled = performance || reduced || contrast == .increased
            SettingsRow(title:"界面动画",note:disabled ? "当前视觉或系统设置已暂停动画。":"页面进出、侧栏切换和列表错峰入场。") {
                Toggle("界面动画",isOn:disabled ? .constant(false):$store.settings.effects)
                    .labelsHidden().toggleStyle(GlassSwitch()).disabled(disabled)
            }
        }
        HomeSettings()
        VisibilityChoices()
    }

    @ViewBuilder private var resources:some View {
        TransferSettingsView()
        CommunityNameSettings()
        CurseForgeSettings()
        SettingsGroup(title:"游戏下载") {
            SettingsRow(title:"并行下载任务数",note:"同时运行多个独立下载。超过上限的任务会排队。") {
                Stepper("\(store.transferLimit) 个",value:store.optionalSetting(\.parallelTransfers,3),in:1...6)
                    .onChange(of:store.transferLimit){_ in store.schedule()}
            }
            Divider()
            SettingsRow(title:"安装完成后选用新实例",note:"关闭后保留当前启动目标。") {
                Toggle("选用新实例",isOn:store.optionalSetting(\.autoSelect,true)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            SettingsRow(title:"默认显示快照版",note:NativeText.format("打开「{0}」时同时列出快照与正式版。",NativeText.localized(ContentType.game.rawValue))) {
                Toggle("包括快照版",isOn:store.optionalSetting(\.snapshots,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            SettingsRow(title:"打开下载页面") {
                Action(title:ContentType.game.rawValue){store.nav.visit(.download(.game))}
                Action(title:"导入整合包"){store.nav.visit(.download(.modpack))}
            }
        }
        SettingsGroup(title:"游戏资源") {
            SettingsRow(title:"自动检查资源更新",note:"进入资源管理时按资源来源设置，向 Modrinth、CurseForge 或 MCIM 发送文件指纹，以匹配项目和更新。") {
                Toggle("自动检查",isOn:store.optionalSetting(\.matchLocalUpdates,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            ForEach([ContentType.mod,.pack,.shader]) {type in
                if type != .mod { Divider() }
                SettingsRow(title:type.rawValue,note:store.current?.title ?? "全部版本",verbatimNote:store.current != nil) {
                    Action(title:"浏览",symbol:type.icon){store.nav.visit(.download(type))}
                }
            }
        }
    }
    @ViewBuilder private var backup:some View {
        BackupPolicyControls(id:nil,worlds:true)
        BackupPolicyControls(id:nil,worlds:false)
        SettingsGroup(title:"世界备份") {
            Text("选择实例管理存档。可以恢复为新世界，也可在确认并留档后原位还原。")
                .fixedSize(horizontal:false,vertical:true).padding(.vertical,14)
            if store.scan.instances.isEmpty {
                Action(title:"选择游戏目录",symbol:"folder"){store.nav.replace(.settings(.storage))}.padding(.bottom,14)
            }
            ForEach(store.scan.instances) {item in
                Divider()
                SettingsRow(title:item.title,note:item.localizedSubtitle,verbatimTitle:true,verbatimNote:true) {
                    Action(title:"备份与还原",symbol:"clock.arrow.circlepath"){store.nav.push(.instance(item.id,.worlds))}
                }
            }
        }
    }
    @ViewBuilder private var general:some View {
        SettingsGroup(title:"系统") {
            SettingsRow(title:"启动器公告",note:"保存显示偏好。当前版本尚未接入联网公告。") {
                GlassChoice(title:"启动器公告",selection:store.optionalSetting(\.noticeLevel,.all),
                            values:AnnouncementLevel.allCases,name:{$0.rawValue})
            }
            Divider()
            CacheSettings()
            Divider()
            SettingsFileRow()
        }
        SettingsGroup(title:"启动器") {
            SettingsRow(title:"启动前检查模组依赖",note:"发现必需依赖缺失或版本冲突时暂停启动。") {
                Toggle("检查模组依赖",isOn:store.optionalSetting(\.checkDependencies,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            if store.settings.checkDependencies == true {
                Divider()
                SettingsRow(title:"自动补全依赖",note:"启动前查找并安装缺失的必需模组，保留已禁用的项目。") {
                    DependencyAutoFill().labelsHidden().toggleStyle(GlassSwitch())
                }
            }
            Divider()
            SettingsRow(title:"显示最近游玩的世界",note:"在启动按钮下方显示当前实例的最近存档。") {
                Toggle("最近存档",isOn:store.optionalSetting(\.showRecent,true)).labelsHidden().toggleStyle(GlassSwitch())
            }
        }
        SettingsGroup(title:"账号") {
            SettingsRow(title:store.player.name,note:store.player.methodTitle,verbatimTitle:true) {
                Action(title:"管理账号",symbol:"person.crop.circle"){store.openAccounts()}
            }
            if AccountService.supportsCustomClient {
                Divider()
                ClientConfiguration().padding(.vertical,14)
            }
        }
        DisclosureCard(title:"调试选项") {
            SettingsRow(title:"调试模式",note:"在主页显示本次启动日志，不额外收集账号信息。") {
                Toggle("调试模式",isOn:store.optionalSetting(\.debugMode,false)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            let speed=store.optionalSetting(\.motionRate,1.0)
            SettingsRow(title:"动画速度",note:"系统减少动态效果和性能模式优先。") {
                SettingsSlider(title:"动画速度",value:speed,range:0.25...3,step:0.25,
                               display:String(format:"%.2g×",speed.wrappedValue)).frame(width:230)
            }
            Divider()
            SettingsRow(title:"添加延迟",note:"对可取消任务增加小幅随机延迟，仅用于测试加载状态。") {
                Toggle("添加延迟",isOn:store.optionalSetting(\.debugDelay,false)).labelsHidden().toggleStyle(GlassSwitch())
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
            Text("模组、配置和存档可按实例隔离或共享。切换目录只改变工作台读取的位置，原文件保留在原处。")
                .opacity(0.8).fixedSize(horizontal:false,vertical:true)
            HStack {
                Action(title:"在访达打开",symbol:"folder"){NSWorkspace.shared.open(store.root)}.disabled(store.rootError != nil)
                Action(title:"切换目录…"){pickDirectory()}.disabled(store.locked)
                if !store.settings.gameRoot.isEmpty {Action(title:"默认目录"){store.changeRoot("")}.disabled(store.locked)}
            }
        }
        SettingsGroup(title:"工作台数据") {
            SettingsRow(title:"配置与运行时",note:store.storage.directory.path) {
                Action(title:"打开"){NSWorkspace.shared.open(store.storage.directory)}
            }
        }
    }

    private func pickDirectory() {
        let panel = NSOpenPanel()
        panel.title = NativeText.localized("选择 Minecraft 目录或新建空文件夹")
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
        panel.title = NativeText.localized("选择 JDK、Java Home 或 bin/java")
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
        store.importJava(file)
    }
}

private extension WorkbenchStore {
    func optionalSetting<T>(_ property:WritableKeyPath<Preferences,T?>, _ fallback:T)->Binding<T> {
        Binding(get:{self.settings[keyPath:property] ?? fallback},set:{self.settings[keyPath:property] = $0})
    }
    func settingPercent(_ value:Double)->String {
        value.formatted(.percent.precision(.fractionLength(0...1)))
    }
}

struct WallpaperSettingsPanel:View {
    @EnvironmentObject private var store:WorkbenchStore
    let paused:Bool
    static func label(for settings:Preferences)->String {
        let path = settings.videoWallpaper ?? settings.wallpaper
        return path.isEmpty ? NativeText.localized("未设置，使用默认背景"):URL(fileURLWithPath:path).lastPathComponent
    }
    var body:some View {
        SettingsGroup(title:"背景图片与视频") {
            let path = store.settings.videoWallpaper ?? store.settings.wallpaper
            HStack(spacing:12) {
                VStack(alignment:.leading,spacing:3) {
                    Text("启动器壁纸").font(.system(size:14))
                    Text(verbatim:Self.label(for:store.settings))
                        .font(.system(size:12)).opacity(0.85).lineLimit(1).truncationMode(.middle)
                }
                Spacer(minLength:2)
                Action(title:"清除") {
                    var cleared = store.settings
                    cleared.wallpaper = ""
                    cleared.videoWallpaper = nil
                    cleared.videoPaused = nil
                    cleared.pictureFit = nil
                    cleared.pictureOpacity = nil
                    cleared.pictureBlur = nil
                    store.settings = cleared
                }.disabled(path.isEmpty)
                Action(title:"选择文件…"){pickWallpaper()}
            }.frame(minHeight:44).padding(.vertical,12)
            if store.settings.videoWallpaper != nil {
                Divider()
                SettingsRow(title:"视频壁纸",note:paused ? "当前设置仅显示首帧。":"静音循环播放，窗口隐藏或最小化时暂停。") {
                    Action(title:store.settings.videoPaused == true ? "继续播放":"暂停播放",
                           symbol:store.settings.videoPaused == true ? "play":"pause") {
                        store.settings.videoPaused = store.settings.videoPaused != true
                    }.disabled(paused)
                }
            }
            if !path.isEmpty {
                Divider()
                SettingsRow(title:"自适应方式",note:"壁纸如何填充窗口。") {
                    GlassChoice(title:"自适应方式",selection:store.optionalSetting(\.pictureFit,.automatic),values:WallpaperFit.allCases,name:{$0.rawValue})
                }
                Divider()
                if store.settings.pictureFit == .positioned || store.settings.pictureFit == .original {
                    WallpaperAnchorPicker()
                    Divider()
                }
                SettingsRow(title:"背景不透明度",note:"数值越低，壁纸越淡。") {
                    SettingsSlider(title:"背景不透明度",value:store.optionalSetting(\.pictureOpacity,WallpaperScene.defaultOpacity),display:store.settingPercent(store.settings.pictureOpacity ?? WallpaperScene.defaultOpacity))
                        .frame(width:250)
                }
                Divider()
                SettingsRow(title:"背景模糊",note:"模糊壁纸，让前景内容更易阅读。") {
                    SettingsSlider(title:"背景模糊",value:store.optionalSetting(\.pictureBlur,0),range:0...40,step:1,display:store.settingPercent((store.settings.pictureBlur ?? 0)/40))
                        .frame(width:250)
                }
            }
        }
    }
    private func pickWallpaper() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png,.jpeg,.heic,.mpeg4Movie,.quickTimeMovie] + [UTType(filenameExtension:"m4v")].compactMap{$0}
        panel.message = NativeText.localized("选择本地图片或 MP4、MOV、M4V 视频。视频只播放画面。")
        guard panel.runModal() == .OK,let url = panel.url?.resolvingSymlinksInPath() else {return}
        var settings = store.settings
        settings.videoPaused = nil
        if ["mp4","mov","m4v"].contains(url.pathExtension.lowercased()) {
            settings.videoWallpaper = url.path
            store.settings = settings
            return
        }
        guard let bytes = try? url.resourceValues(forKeys:[.fileSizeKey]).fileSize,
              bytes < 32 * 1024 * 1024,NSImage(contentsOf:url) != nil else {
            store.failure = Message(text:"请选择小于 32 MB 的有效图片。");return
        }
        settings.videoWallpaper = nil
        settings.wallpaper = url.path
        store.settings = settings
    }
}
