// SPDX-License-Identifier: MPL-2.0
import Foundation
import CryptoKit
import Darwin

typealias Object = [String: Any]
typealias Report = @Sendable (String, Double) -> Void
let fs = FileManager.default

struct Issue: LocalizedError, Equatable {
    let reason: String
    init(_ reason: String) { self.reason = reason }
    var errorDescription: String? { reason }
}

enum Product {
    static let version = "1.8.3"
    static let agent = "PCLLF/\(version) (macOS; arm64)"
    static let upstream = "https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/v1.8.3"
    static let website = "https://www.minecraft.net/zh-hans/store/minecraft-java-bedrock-edition-pc"
    static let microsoftID = Bundle.main.object(forInfoDictionaryKey: "MicrosoftClientID") as? String ?? ""
    static var hasClient:Bool {
        #if PCLLF_OFFLINE_TESTS
        return UUID(uuidString:AccountFixture.clientID) != nil
        #else
        return UUID(uuidString:microsoftID) != nil
        #endif
    }
    static let support = fs.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
    static let standardGame = support.plus("minecraft")
    static let prism = support.plus("PrismLauncher")
}

struct Layout: Sendable {
    let home: URL
    private let folder:URL?
    init(_ url: URL = Product.support.plus("PCL Living Fork"),game:URL? = nil) {
        home = url.standardizedFileURL
        folder = game?.standardizedFileURL
    }
    var game: URL { folder ?? home.plus(".minecraft") }
    var runtime: URL { home.plus("runtime") }
    var logs: URL { home.plus("logs") }
    var backup: URL { home.plus("backups") }
    var cache: URL { home.plus("cache") }
    var config: URL { home.plus("preferences.json") }
    func prepare() throws {
        for dir in [home, game, cache, logs, runtime, backup] { try dir.makeDir() }
    }
}

extension URL {
    func plus(_ relative: String) -> URL { appendingPathComponent(relative) }
    var up: URL { deletingLastPathComponent() }
    var leaf: String { lastPathComponent }
    var exists: Bool { fs.fileExists(atPath: path) }
    var folder: Bool {
        var isDir = ObjCBool(false)
        return fs.fileExists(atPath: path, isDirectory: &isDir) && isDir.boolValue
    }
    // lstat does not follow the final symlink or materialize cloud-only files.
    var fileInfo: stat? {
        var info = stat()
        return path.withCString { Darwin.lstat($0,&info) } == 0 ? info : nil
    }
    var isLink: Bool { guard let info = fileInfo else {return false};return info.st_mode & S_IFMT == S_IFLNK }
    var residentSize: Int64? {
        guard let info = fileInfo,info.st_mode & S_IFMT == S_IFREG,info.st_flags & 0x40000000 == 0 else {return nil}
        return info.st_size
    }
    var bytes: Int64 { (try? resourceValues(forKeys: [.fileSizeKey]).fileSize).map(Int64.init) ?? -1 }
    var modified: Date { (try? resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast }
    var shortPath: String { (path as NSString).abbreviatingWithTildeInPath }
    func children(hidden: Bool = false) -> [URL] {
        (try? fs.contentsOfDirectory(at: self, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey], options: hidden ? [] : [.skipsHiddenFiles])) ?? []
    }
    func makeDir() throws {
        try fs.createDirectory(at: self, withIntermediateDirectories: true,
                               attributes: [.posixPermissions: 0o700])
    }
    func json(_ limit: Int64 = 16_777_216) throws -> Object {
        guard bytes >= 0, bytes <= limit else { throw Issue("找不到或无法读取 \(leaf)") }
        return try parseObject(Data(contentsOf: self))
    }
    func confined(_ relative: String) throws -> URL {
        let parts = relative.components(separatedBy: "/")
        guard !parts.isEmpty, parts.allSatisfy(safeName) else { throw Issue("已阻止无效相对路径") }
        var destination = self
        if isLink { throw Issue("目录是符号链接，已停止写入。") }
        for component in parts {
            destination = destination.plus(component)
            if destination.isLink { throw Issue("路径包含符号链接，已停止写入。") }
        }
        return destination
    }
    // Moving a dot-prefixed download out of an iCloud-synced staging directory
    // may preserve UF_HIDDEN. Make only our own freshly committed items visible.
    func commit(to final: URL) throws {
        guard !isLink, !final.exists, !final.isLink else { throw Issue("目标目录已存在或无法安全写入。") }
        try fs.moveItem(at:self,to:final)
        var destination = final
        var values = URLResourceValues()
        values.isHidden = false
        try? destination.setResourceValues(values)
    }
    func writeJSON(_ object: Any) throws {
        try up.makeDir()
        try JSONSerialization.data(withJSONObject: object, options: [.sortedKeys, .prettyPrinted, .withoutEscapingSlashes])
            .write(to: self, options: .atomic)
    }
    func inside(_ parent: URL) -> Bool {
        let p = parent.standardizedFileURL.resolvingSymlinksInPath().path
        return standardizedFileURL.resolvingSymlinksInPath().path.hasPrefix(p + "/")
    }
}

func safeName(_ name: String) -> Bool {
    !name.isEmpty && name != "." && name != ".." &&
    name.utf8.count <= 255 && name.rangeOfCharacter(from: CharacterSet(charactersIn: "/\\:").union(.controlCharacters)) == nil
}
func identifier(_ value: String) -> Bool {
    !value.isEmpty && value != "." && value != ".." && value.utf8.count <= 160 &&
    value.range(of: #"^[0-9A-Za-z_+.-]+$"#, options: .regularExpression) != nil
}
func parseObject(_ data: Data) throws -> Object {
    guard let dict = try JSONSerialization.jsonObject(with: data) as? Object else { throw Issue("收到的清单格式不正确。") }
    return dict
}
extension Dictionary where Key == String, Value == Any {
    func str(_ key: String) -> String { self[key] as? String ?? "" }
    func num(_ key: String) -> Int { self[key] as? Int ?? 0 }
    func obj(_ key: String) -> Object { self[key] as? Object ?? [:] }
    func list(_ key: String) -> [Object] { self[key] as? [Object] ?? [] }
    func values(_ key: String) -> [Any] { self[key] as? [Any] ?? [] }
    func strings(_ key: String) -> [String] { self[key] as? [String] ?? [] }
    func flag(_ key: String) -> Bool { self[key] as? Bool == true }
}
extension String {
    var trimmed: String { trimmingCharacters(in: .whitespacesAndNewlines) }
    var word: String? { isEmpty ? nil : self }
    func has(_ term: String) -> Bool { term.isEmpty || localizedCaseInsensitiveContains(term) }
    var isHex: Bool { !isEmpty && utf8.allSatisfy { (48...57).contains($0) || (97...102).contains($0) || (65...70).contains($0) } }
    var stableID: String { String(Digest.hex(SHA256.hash(data: Data(utf8))).prefix(20)) }
}
enum Digest {
    private static let digits = Array("0123456789abcdef".utf8)
    static func hex<S: Sequence>(_ bytes: S) -> String where S.Element == UInt8 {
        var result = [UInt8]()
        result.reserveCapacity(2*bytes.underestimatedCount)
        for byte in bytes {
            result.append(digits[Int(byte >> 4)])
            result.append(digits[Int(byte & 15)])
        }
        return String(decoding:result,as:UTF8.self)
    }
    static func calculate(_ data: Data, count: Int = 40) throws -> String {
        switch count {
        case 40: return hex(Insecure.SHA1.hash(data: data))
        case 64: return hex(SHA256.hash(data: data))
        case 128: return hex(SHA512.hash(data: data))
        default: throw Issue("无法识别文件校验值。")
        }
    }
    static func file(_ url: URL, count: Int = 40) throws -> String {
        try calculate(Data(contentsOf: url, options: .mappedIfSafe), count: count)
    }
    static func check(_ data: Data, _ expected: String, _ size: Int = 0) throws {
        if size > 0 && data.count != size { throw Issue("文件大小不符，请重试。") }
        if !expected.isEmpty {
            guard expected.isHex, try calculate(data, count: expected.count) == expected.lowercased() else {
                throw Issue("文件校验失败，已停止安装。")
            }
        }
    }
}
func formatBytes(_ number: Int64) -> String { ByteCountFormatter.string(fromByteCount: max(0,number), countStyle: .file) }
func timestamp() -> String {
    let formatter = DateFormatter()
    formatter.locale = Locale(identifier: "en_US_POSIX")
    formatter.dateFormat = "yyyyMMdd-HHmmss-SSS"
    return formatter.string(from: Date())
}
func localError(_ error: Error) -> String {
    if error is CancellationError || (error as? URLError)?.code == .cancelled { return "已取消" }
    if let network = error as? URLError {
        switch network.code {
        case .notConnectedToInternet, .cannotFindHost, .networkConnectionLost, .cannotConnectToHost, .timedOut:
            return "网络未连接或请求超时。请检查网络并重试，已完成的下载会保留。"
        default: return "网络请求失败（\(network.code.rawValue)）。请检查连接后重试。"
        }
    }
    return error.localizedDescription.replacingOccurrences(of: fs.homeDirectoryForCurrentUser.path, with: "~")
}

struct Preferences: Codable, Equatable, Sendable {
    var modern = true
    var downloadSource = 1
    var downloadThreads = 24
    var selected = ""
    var otherRoots: [String] = []
    var shareExternal: Set<String> = []
    var customJava = ""
    var ram = 4096
    var width = 854
    var height = 480
    var isolation = true
    var isolationMode = 4
    var instanceIsolation = [String:Bool]()
    var garbageCollector = 4
    var perInstance = [String:InstanceOptions]()
    var instanceJava = [String:String]()
    var showRecentWorlds = true
    var globalOptions = [String:String]()
    var globalSource = ""
    var syncPersonal = false
    var dontSync = Set<String>()
    var hiddenTabs = Set<String>()
    var windowOpacity = 1000.0
    var musicVolume = 0.5
    var randomMusic = false
    var musicOnStart = false
    var musicMode = 0
    var lastWallpaperChange = 0
    var backgroundFit = 0
    var reduceClosing = false
    var checkForUpdates = false
    var updatePrerelease = false
    var autoWorldBackup = false
    var autoHistory = false
    var historyLimit = 10
    var worldLimit = 5
    var useChinese = false
    var light = false
    var loginType = 0
    var offlineHeadFile = ""
    var installationID = UUID().uuidString
    var loginLegacyName:[String] = []
    var launchCount = 0
    var launchShowLog = false
    var launchModDependencyCheck = true
    var launchModDependencyAutoFill = true
    var launchAutoRam = true
    var uiBackgroundMode = 0
    var uiBackgroundOpacity = 748.0
    var workbenchBackgroundOpacity = 1000.0
    var uiBackgroundBlur = 0.0
    var uiPanelOpacity = 850.0
    var nativeGlass = true
    var uiLogoType = 1
    var uiLogoText = ""
    var uiCustomLogo = ""
    var uiAnimation = true
    var folderNames:[String:String] = [:]
    var descriptions:[String:String] = [:]
    var instanceCategories:[String:String] = [:]
    var instanceLogos:[String:String] = [:]
    var selectedRoot = ""
    var installedInstances:Set<String> = []
    var skinFiles:[String:String] = [:]
    var javaPriority = 0
    var customJVMArguments = ""
    var fullScreen = false
    var showInstalled = true
    var wallpaper = ""
    var profile = ""
    var favorites: Set<String> = []
    var lastPlayed: [String: Date] = [:]
    var usePrism = false
    var closeOnLaunch = false
    var autoJava = true
    var autoRepair = true
    var accounts:[Identity] = []
    static func read(_ layout: Layout) -> Preferences {
        guard let actual = try? layout.config.json(8*1024*1024),
              let encoded = try? JSONEncoder().encode(Self()),
              var defaults = try? parseObject(encoded) else {return Self()}
        defaults.merge(actual){_,saved in saved}
        guard let data = try? JSONSerialization.data(withJSONObject:defaults),
              var pref = try? JSONDecoder().decode(Self.self,from:data) else {return Self()}
        pref.ram = max(1024, min(Self.maxRAM, pref.ram))
        pref.width = max(640, min(7680,pref.width))
        if actual["workbenchBackgroundOpacity"]==nil && (!pref.wallpaper.isEmpty || pref.uiBackgroundOpacity != Self().uiBackgroundOpacity) {pref.workbenchBackgroundOpacity=pref.uiBackgroundOpacity}
        pref.downloadSource = (0...2).contains(pref.downloadSource) ? pref.downloadSource : 1
        pref.downloadThreads = min(48,max(4,pref.downloadThreads))
        pref.height = max(480, min(4320,pref.height))
        return pref
    }
    static var maxRAM: Int { max(2048, min(32768, Int(ProcessInfo.processInfo.physicalMemory / 1024 / 1024 / 512) * 256)) }
    func save(_ layout: Layout) throws {
        try layout.home.makeDir()
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted,.sortedKeys,.withoutEscapingSlashes]
        try encoder.encode(self).write(to: layout.config, options: .atomic)
    }
}

