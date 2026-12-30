// SPDX-License-Identifier: MPL-2.0
import Foundation

enum VisualPreset:Int, Codable, CaseIterable {
    case quality, balanced, performance
    var title:String {switch self {case .quality:return "极致视觉";case .balanced:return "均衡模式";case .performance:return "性能模式"}}
    var icon:String {switch self {case .quality:return "sparkles";case .balanced:return "slider.horizontal.3";case .performance:return "bolt"}}
}
enum WallpaperFit:String, Codable, CaseIterable {
    case automatic = "自动", center = "居中填充", right = "靠右填充", fit = "完整显示", stretch = "拉伸"
    case positioned = "定位填充", original = "原始大小", tile = "平铺"
}
enum Theme: String, Codable, CaseIterable {
    case dark = "深色", light = "浅色", system = "跟随系统"
}

struct InstanceSettings: Codable, Equatable {
    var java:String?
    var memory:Int?
    var icon:String?
    var category:String?
    var note:String?
    var playerID:String?
    var shared:Bool?
    var independentOptions:Bool?
    var historyPolicy,worldPolicy:PointPolicy?
}
struct Preferences: Codable, Equatable {
    var updates:UpdateSettings?
    var language:String?
    var assistant:AssistantOptions?
    var guide:GuideProgress?
    var homeContent:HomeConfiguration?
    var debugMode:Bool?
    var debugDelay:Bool?
    var motionRate:Double?
    var cache:CacheLocation?
    var noticeLevel:AnnouncementLevel?
    var resourceNaming,modTitleStyle:Int?
    var showModBanner,firstChinese:Bool?
    var launchTiming,fastLaunch:Bool?
    var surfaceRenderer:SurfaceRenderer?
    var downloadModDependencies,downloadModCompatibility:Bool?
    var installVerifiedDependencies:Bool?
    var communitySource:CommunitySource?
    var downloadReleasePolicy:String?
    var personalSync:Bool?
    var personalWriteBack:Bool?
    var personalKeys:Set<String>?
    var historyPolicy,worldPolicy:PointPolicy?
    var defaultIsolation:DefaultIsolation?
    var javaPriority:[String]?
    var javaHidden:Set<String>?
    var javaImports:[String]?
    var theme = Theme.dark
    var material = true
    var liquidGlass:Bool?
    var effects = true
    var expanded = false
    var hiddenNavigation:Set<String>?
    var wallpaper = ""
    var wallpaperEffects:WallpaperEffects?
    var music:MusicPreferences?
    var videoWallpaper:String?
    var videoPaused:Bool?
    var transparency = 0.85
    // Optional values keep preferences from the first macOS build decodable.
    var libraryFolders:[LibraryFolder]?
    var resourcePageSize:Int?
    var matchLocalUpdates:Bool?
    var resourceNotes:[String:String]?
    var resourceFolders:[String:Set<String>]?
    var gameWindowSize:String?
    var launcherVisibility:String?
    var skipWindowMotion:Bool?
    var offlineProfiles:[LocalPlayer]?
    var verificationSites:[LoginSite]?
    var externalProfiles:[ExternalProfile]?
    var cardImages:[String:String]?
    var visualPreset:VisualPreset?
    var selectionTone:SelectionTone?
    var pictureFit:WallpaperFit?
    var pictureOpacity:Double?
    var pictureBlur:Double?
    var showRecent:Bool?
    var openLog:Bool?
    var checkDependencies:Bool?
    var fillDependencies:Bool?
    var parallelTransfers:Int?
    var transfers:TransferPreferences?
    var autoSelect:Bool?
    var snapshots:Bool?
    var microsoftClientID:String?
    var gameRoot = ""
    var gameVolume:String?
    var playerID = GameAccount.demo.id
    var defaultJava = ""
    var memory = 0
    var width = 1280
    var height = 720
    var selected:[String:String] = [:]
    var overrides:[String:InstanceSettings] = [:]
    var favorites = Set<String>()
    var projects:[Project] = []
    var servers:[SavedServer] = []
    static var memoryLimit:Int {
        max(2048,min(32768,Int(ProcessInfo.processInfo.physicalMemory/2097152)))
    }
    func directoryKey(_ directory:URL) -> String {
        // Two removable volumes can be mounted at exactly the same path.
        (gameVolume ?? "") + directory.path
    }
    func instanceKey(_ id:String, in directory:URL) -> String {
        directoryKey(directory) + "/" + id
    }
    func executable(_ id:String, in directory:URL) -> String {
        overrides[instanceKey(id,in:directory)]?.java ?? defaultJava
    }
}
struct ProfileStorage {
    let directory:URL
    init(directory:URL = FileManager.default.urls(for:.applicationSupportDirectory,in:.userDomainMask)[0]
        .appendingPathComponent("PCL Living Fork Mac",isDirectory:true)) {
        self.directory = directory
    }
    var file:URL {directory.appendingPathComponent("workbench-v1.json")}
    var defaultRoot:URL {directory.appendingPathComponent("Minecraft",isDirectory:true)}
    var runtime:URL {directory.appendingPathComponent("runtime",isDirectory:true)}
    static func validateGameDirectory(_ url:URL) throws {
        guard url.path != "/", !url.path.contains(":"), !url.path.contains(where:\.isNewline) else {
            throw WorkbenchError("请选择正常的文件夹，路径中不能有冒号或换行。")
        }
        let children = try FileManager.default.contentsOfDirectory(atPath:url.path)
        if children.allSatisfy({$0 == ".DS_Store"}) {return}
        let versions = url.appendingPathComponent("versions")
        let info = try? versions.resourceValues(forKeys:[.isDirectoryKey,.isSymbolicLinkKey])
        guard info?.isDirectory == true && info?.isSymbolicLink == false else {
            throw WorkbenchError("请选择空文件夹，或含有 versions 文件夹的 Minecraft 目录。")
        }
    }
    func load() throws -> Preferences {
        if !FileManager.default.fileExists(atPath:file.path) {return Preferences()}
        var prefs = try JSONDecoder().decode(Preferences.self,from:Data(contentsOf:file))
        guard prefs.gameRoot.isEmpty || (prefs.gameRoot.hasPrefix("/") && !prefs.gameRoot.utf8.contains(0)) else {
            throw WorkbenchError("保存的游戏目录不是 Mac 的绝对路径。")
        }
        prefs.music = prefs.music?.normalized
        if var effects = prefs.wallpaperEffects {
            effects.strength = min(1,max(0,effects.strength))
            prefs.wallpaperEffects = effects
        }
        if !(1024...Preferences.memoryLimit).contains(prefs.memory) {prefs.memory = 0}
        prefs.transparency = min(1,max(0,prefs.transparency))
        prefs.pictureOpacity = prefs.pictureOpacity.map { min(1,max(0,$0)) }
        prefs.pictureBlur = prefs.pictureBlur.map { min(40,max(0,$0)) }
        return prefs
    }
    func save(_ prefs:Preferences) throws {
        try FileManager.default.createDirectory(at:directory,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
        try JSONEncoder().encode(prefs).write(to:file,options:.atomic)
    }
}

struct Message: Identifiable {
    let id = UUID()
    let text:String
}
enum HomeAction: Equatable {
    case scan, install, choose, play, java, manage, progress, launching, running, account, storage
    var title:String {
        switch self {
        case .scan:return "扫描实例中"
        case .install:return "下载游戏"
        case .choose:return "选择实例"
        case .play:return "启动游戏"
        case .java:return "配置 Java"
        case .manage:return "检查实例"
        case .progress:return "查看任务"
        case .launching:return "取消启动"
        case .running:return "游戏日志"
        case .account:return "选择账号"
        case .storage:return "检查游戏目录"
        }
    }
}
