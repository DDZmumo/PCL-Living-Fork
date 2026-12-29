// SPDX-License-Identifier: MPL-2.0
import Foundation

enum SectionID: String, CaseIterable, Identifiable {
    case play = "启动", download = "下载", saved = "收藏", online = "联机", preferences = "设置", tools = "更多"
    var id:Self {self}
    var symbol:String {
        switch self {
        case .play: return "play"
        case .download: return "arrow.down.to.line"
        case .saved: return "heart"
        case .online: return "link"
        case .preferences: return "gearshape"
        case .tools: return "ellipsis"
        }
    }
    var landing:Page {
        switch self {
        case .play: return .home
        case .download: return .download(.game)
        case .saved: return .favorites
        case .online: return .servers
        case .preferences: return .settings(.launch)
        case .tools: return .tools(.tasks)
        }
    }
}

protocol SideItem: CaseIterable, Identifiable, Hashable, RawRepresentable where RawValue == String {
    var icon:String {get}
    var groupTitle:String? {get}
}
extension SideItem {var id:Self {self}; var groupTitle:String? {nil}}
enum ContentType: String, SideItem, Hashable {
    case game = "自动安装", modpack = "整合包", mod = "模组", pack = "资源包", shader = "光影包"
    var groupTitle:String? {self == .game ? "游戏" : self == .mod ? "游戏资源" : nil}
    var icon:String {
        switch self {case .game: return "arrow.down.to.line";case .modpack:return "shippingbox";case .mod: return "puzzlepiece.extension";case .pack: return "square.stack.3d.up";case .shader: return "sun.max"}
    }
    var key:String {
        switch self {case .game:return "game";case .modpack:return "modpack";case .mod:return "mod";case .pack:return "resourcepack";case .shader:return "shader"}
    }
}
enum InstancePane: String, SideItem {
    case overview = "实例概览", keys = "按键管理", clone = "克隆", worlds = "存档",
         screenshots = "截图", mods = "模组", packs = "资源包", shaders = "光影包", schematics = "投影/原理图"
    var groupTitle:String? {self == .overview ? "实例设置" : self == .clone ? "工具" : self == .worlds ? "游戏资源" : nil}
    var icon:String {
        switch self {
        case .overview:return "cube";case .mods:return "puzzlepiece.extension";case .worlds:return "globe.asia.australia"
        case .keys:return "keyboard";case .clone:return "doc.on.doc";case .screenshots:return "photo"
        case .packs:return "square.stack.3d.up";case .shaders:return "sun.max";case .schematics:return "cube.transparent"
        }
    }
}
enum SettingsPane: String, SideItem {
    case launch = "启动选项", java = "Java", sync = "游戏设置同步", storage = "游戏目录", resources = "下载与资源", backup = "备份与还原", appearance = "个性化", general = "通用"
    var groupTitle:String? {self == .launch ? "游戏" : self == .storage ? "资源与存档" : self == .appearance ? "启动器" : nil}
    var icon:String {
        switch self {case .launch:return "play";case .java:return "cup.and.saucer";case .storage:return "folder";case .appearance:return "tshirt"
        case .sync:return "slider.horizontal.3";case .resources:return "arrow.down.to.line";case .backup:return "externaldrive";case .general:return "square.grid.2x2"}
    }
}
enum Tool: String, SideItem {
    case tasks = "任务中心", console = "启动日志", help = "使用帮助", about = "关于"
    var icon:String {
        switch self {case .tasks:return "tray.full";case .console:return "terminal";case .help:return "questionmark.circle";case .about:return "info.circle"}
    }
}
enum Page: Hashable {
    case home, library, instance(String,InstancePane), download(ContentType), favorites, servers
    case settings(SettingsPane), tools(Tool)
    var section: SectionID {
        switch self {
        case .home,.library,.instance:return .play
        case .download:return .download
        case .favorites:return .saved
        case .servers:return .online
        case .settings:return .preferences
        case .tools:return .tools
        }
    }
    var title:String {
        switch self {
        case .home:return "启动"
        case .library:return "实例选择"
        case .instance(_,let pane):return pane.rawValue
        case .download(let type):return type.rawValue
        case .favorites:return "我的收藏"
        case .servers:return "多人游戏"
        case .settings(let pane):return pane.rawValue
        case .tools(let tool):return tool.rawValue
        }
    }
}

// A top-level destination owns its sidebar. Detail navigation records the real
// origin, including a favorite opened outside the Launch section.
struct Navigation {
    private(set) var page:Page = .home
    private var backStack:[Page] = []
    var canGoBack:Bool {!backStack.isEmpty}
    var active:SectionID {backStack.first?.section ?? page.section}
    mutating func visit(_ destination:Page) {backStack.removeAll();page = destination}
    mutating func push(_ destination:Page) {
        guard destination != page else {return}
        backStack.append(page);page = destination
    }
    mutating func replace(_ destination:Page) {page = destination}
    mutating func back() {if let last = backStack.popLast() {page = last}}
}

enum Panel: Identifiable {
    case accounts, install(GameRelease), project(Project), server
    var id:String {
        switch self {
        case .accounts:return "accounts"
        case .install(let game):return "install."+game.id
        case .project(let project):return "project."+project.id
        case .server:return "server"
        }
    }
}
