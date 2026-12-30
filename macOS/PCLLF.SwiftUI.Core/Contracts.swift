// SPDX-License-Identifier: MPL-2.0
import Foundation

enum Package {
    static var resources: URL {
        #if WORKBENCH_CHECKS
        return URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
        #else
        return Bundle.main.resourceURL!
        #endif
    }
    static let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "开发版"
}

struct WorkbenchError: LocalizedError {
    var errorDescription: String?
    init(_ text: String) { errorDescription = text }
}

struct Instance: Identifiable, Decodable, Hashable {
    let id, version, loader: String
    let java: Int
    let ready: Bool
    let needsJava: Bool
    let reason: String
    var cloneOf:String? = nil
    var needsOptiFine:Bool? = nil
    var title: String { id == version ? "Minecraft \(id)" : id }
    var icon: String {
        if loader.contains("Fabric") { return "Fabric" }
        if loader.contains("NeoForge") { return "NeoForge" }
        if loader.contains("Forge") { return "Anvil" }
        return version.contains("w") || version.contains("snapshot") ? "CommandBlock" : "Grass"
    }
    var subtitle: String {
        [id == version ? "" : version, loader, java > 0 ? "Java \(java)" : ""].filter{!$0.isEmpty}.joined(separator:" · ")
    }
    var installerRequired:Bool { needsOptiFine == true || loader.hasPrefix("NeoForge") || loader.hasPrefix("Forge") || loader.contains("OptiFine") }
}
struct Runtime: Decodable, Identifiable {
    let path, version: String
    let major: Int
    var vendor: String?
    var architecture,packageType,stamp:String?
    var id: String { path }
}
struct Scan: Decodable {
    var instances: [Instance] = []
    var runtimes: [Runtime] = []
}
struct GameRelease: Identifiable, Decodable, Hashable {
    let id, type, date: String
    var published:String?
    var lore:String?
    var forgeAvailable:Bool?
    var canInstall:Bool?
    var wikiSlug:String?
}
struct Catalog: Decodable { let versions: [GameRelease] }
struct SavedServer: Identifiable, Codable, Hashable {
    var id = UUID()
    var name, address: String
}
struct Project: Identifiable, Codable, Hashable {
    let id, title, author, summary, kind: String
    let downloads: Int64
    var icon:String?
    var gameVersions, loaders, tags:[String]?
    var updated:String?
    var website:String?
    var slug:String?
    var wikiID:Int?
    var translatedName:String?
    var kinds:[String]?
    var alternateID:String?
    var verifiedPairs:[String:[String]]?
}
struct SearchResults: Decodable { let projects: [Project]; let total,returned:Int }
struct ProjectVersions:Decodable {
    struct Version:Decodable,Identifiable {
        let id,channel:String
        let number:String?
        let required:Int
        var title:String {(number ?? id) + (channel == "release" ? "": " · " + channel)}
    }
    let versions:[Version]
}
struct Details: Decodable {
    struct World: Decodable, Identifiable {
        struct Metadata: Decodable {
            var dataVersion, packs: Int?
            var day, ticks: Int64?
            var snapshot, hardcore, commands, modded: Bool?
            var mode, difficulty, spawn, spawnDimension, player, playerDimension: String?
        }
        let id, name, seed, played, version: String
        var folder: String?
        var metadata: Metadata?
    }
    struct Point: Decodable, Identifiable {
        let id, name, created:String
        let size:Int64
        var world,reason:String?
        var files:Int?
    }
    struct Mod: Decodable, Identifiable { let id, stamp: String; let size: Int64; let enabled: Bool }
    let worlds: [World]
    let backups: [Point]
    let mods: [Mod]
}
struct LaunchPlan: Decodable {
    let java, workingDirectory, scratch: String
    let arguments: [String]
    var legacyJava8:Bool? = nil
}
struct PublishedFile: Decodable { let id: String; let warning: String? }
struct JavaLocation: Decodable { let path: String }
struct MemoryBudget: Decodable { let memory: Int }
struct Dependents:Decodable {let count:Int;let errors:[String];let warnings:[String]}
struct ServerAddress: Decodable { let address: String }

enum Operation: String {
    case worldPreview,worldSearch
    case terracotta
    case agent
    case gameCleanup
    case launcherUpdate, fileDownload
    case personalOptions
    case checkInstanceRemoval
    case saveComponent, relocateInstance, renameResource, homepage, helpCatalog
    case history, worldBackup, backupStorage, components, packUpdate, packExport, launchOptions
    case resourceExport
    case schematicPreview
    case completeDependencies, cursePack, updates, updateLocal, setEnabled, setResourceLock
    case runReport, saveVersion, resourceIndex, saveResource
    case instanceStats, identity, skins, worldResource, luck
    case loaders, modpack, packSearch, packFile, syncOptions, localResources, localImport, localFolder, bindings, bindKey, recentWorld, clone, projectVersions
    case scan, catalog, install, repair, launch, inspect, backup, restore, toggle, memory, server, search, resource, runtime, account, dependencies
}
typealias Parameters = [String:Any]
typealias ProgressUpdate = @Sendable (String,Double) -> Void
