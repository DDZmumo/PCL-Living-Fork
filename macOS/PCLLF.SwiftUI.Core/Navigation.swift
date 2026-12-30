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
        case .tools: return .tools(.help)
        }
    }
}

protocol SideItem: CaseIterable, Identifiable, Hashable, RawRepresentable where RawValue == String {
    var icon:String {get}
    var groupTitle:String? {get}
}
extension SideItem {var id:Self {self}; var groupTitle:String? {nil}}
enum ContentType: String, SideItem, Hashable {
    case game = "原版游戏", mod = "Mod", modpack = "整合包", map = "地图", datapack = "数据包", pack = "资源包", shader = "光影包"
    var groupTitle:String? {self == .mod ? "社区资源" : nil}
    var icon:String {
        switch self {
        case .game:return "cube"
        case .mod:return "puzzlepiece.extension"
        case .modpack:return "shippingbox"
        case .map:return "globe"
        case .datapack:return "square.grid.2x2"
        case .pack:return "photo"
        case .shader:return "sun.max"
        }
    }
    var key:String {
        switch self {
        case .game:return "game"
        case .mod:return "mod"
        case .modpack:return "modpack"
        case .map:return "map"
        case .datapack:return "datapack"
        case .pack:return "resourcepack"
        case .shader:return "shader"
        }
    }
}
enum InstancePane: String, SideItem {
    // Per-instance tools follow the modern desktop workspace. Resource panes
    // stay in the last group so their scroll position is independent.
    case overview = "概览", setup = "设置", login = "登录方式", java = "Java", components = "修改组件",
         keys = "按键管理", sync = "基础设置同步", packUpdate = "整合包更新", packExport = "导出",
         history = "还原点", clone = "克隆", worlds = "存档",
         screenshots = "截图", mods = "模组", packs = "资源包", shaders = "光影包", schematics = "投影/原理图"
    var groupTitle:String? {self == .setup ? "版本配置" : self == .packUpdate ? "版本工具" : self == .worlds ? "游戏资源" : nil}
    var icon:String {
        switch self {
        case .overview:return "cube";case .mods:return "puzzlepiece.extension";case .worlds:return "globe.asia.australia"
        case .components:return "square.stack.3d.up";case .packUpdate:return "arrow.triangle.2.circlepath"
        case .packExport:return "square.and.arrow.up";case .history:return "clock.arrow.circlepath"
        case .login:return "person";case .setup:return "gearshape";case .java:return "cup.and.saucer";case .sync:return "slider.horizontal.3"
        case .keys:return "keyboard";case .clone:return "doc.on.doc";case .screenshots:return "photo"
        case .packs:return "square.stack.3d.up";case .shaders:return "sun.max";case .schematics:return "cube.transparent"
        }
    }
}
enum SettingsPane: String, SideItem {
    case launch = "启动选项", java = "Java", sync = "游戏设置同步", storage = "游戏目录", resources = "下载与资源", backup = "备份与还原", appearance = "个性化", general = "通用"
    case language = "语言", experiments = "实验功能", update = "更新"
    var groupTitle:String? {self == .launch ? "游戏" : self == .storage ? "资源与存档" : self == .appearance ? "启动器" : nil}
    var icon:String {
        switch self {case .launch:return "play";case .java:return "cup.and.saucer";case .storage:return "folder";case .appearance:return "tshirt"
        case .sync:return "slider.horizontal.3";case .resources:return "arrow.down.to.line";case .backup:return "externaldrive";case .general:return "square.grid.2x2"
        case .language:return "globe";case .experiments:return "flask";case .update:return "arrow.clockwise"}
    }
}
enum Tool: String, SideItem {
    case assistant = "LivingAgent"
    case schematics = "投影管理", explorer = "种子探索器", toolbox = "工具百宝箱", tasks = "任务管理", help = "帮助", console = "日志", links = "友情链接", about = "关于与鸣谢"
    var groupTitle:String? {self == .assistant ? "工具" : self == .help ? "帮助与信息":nil}
    var icon:String {
        switch self {case .assistant:return "sparkles";case .schematics:return "cube.transparent";case .explorer:return "globe.asia.australia";case .toolbox:return "shippingbox";case .tasks:return "tray.full";case .console:return "terminal";case .help:return "questionmark.circle";case .links:return "link";case .about:return "info.circle"}
    }
}
enum Page: Hashable {
    case home, library, instance(String,InstancePane), download(ContentType), favorites, servers
    case settings(SettingsPane), tools(Tool), install(GameRelease), project(Project,filter:PackFilter = .init())
    var section: SectionID {
        switch self {
        case .home,.library,.instance:return .play
        case .download,.install,.project:return .download
        case .favorites:return .saved
        case .servers:return .online
        case .settings:return .preferences
        case .tools:return .tools
        }
    }
    var title:String {
        switch self {
        case .home:return "启动"
        case .library:return "选择实例"
        case .instance(_,let pane):return pane.rawValue
        case .download(let type):return type.rawValue
        case .favorites:return "收藏"
        case .install:return ContentType.game.rawValue
        case .project(let project,_):return project.title
        case .servers:return "联机"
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
    var accountTarget:String?
    var accountsVisible = false {didSet {if !accountsVisible {accountTarget = nil}}}
    private var remembered:[SectionID:Page] = [:]
    var source:Page? {backStack.last}
    var showBackButton:Bool {
        if case .install = page {return false}
        return canGoBack
    }
    var canGoBack:Bool {!backStack.isEmpty}
    var active:SectionID {backStack.first?.section ?? page.section}
    private mutating func remember(_ destination:Page) {
        switch destination {
        case .download,.settings,.tools:remembered[destination.section] = destination
        default:break
        }
    }
    mutating func navigate(_ section:SectionID) {visit(remembered[section] ?? section.landing)}
    mutating func visit(_ destination:Page) {
        accountsVisible = false
        backStack.removeAll()
        remember(destination)
        page = destination
    }
    mutating func push(_ destination:Page) {
        accountsVisible = false
        guard destination != page else {return}
        backStack.append(page);page = destination
    }
    mutating func replace(_ destination:Page) {
        accountsVisible = false
        if backStack.isEmpty {remember(destination)}
        page = destination
    }
    mutating func back() {
        if accountsVisible {accountsVisible = false;return}
        if let last = backStack.popLast() {page = last}
    }
}

enum Panel:Identifiable {
    case server
    var id:Self {self}
}
