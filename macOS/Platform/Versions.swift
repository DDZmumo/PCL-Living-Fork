// SPDX-License-Identifier: MPL-2.0
import Foundation

enum Loader: String, CaseIterable, Codable, Identifiable, Sendable {
    case vanilla = "原版", fabric = "Fabric", quilt = "Quilt", forge = "Forge", neo = "NeoForge"
    var id: String { rawValue }
    var slug: String { self == .vanilla ? "vanilla" : rawValue.lowercased() }
    var emblem: String {
        switch self { case .vanilla:return "cube"; case .fabric:return "square.3.layers.3d"; case .quilt:return "square.grid.3x3"; case .forge,.neo:return "hammer" }
    }
    static func parse(_ value: String) -> Self {
        allCases.first { $0.slug == value.lowercased() } ?? .vanilla
    }
}

struct Instance: Identifiable, Hashable, Sendable {
    let root: URL
    let name: String
    let game: URL
    let base: String
    let loader: Loader
    let loaderVersion: String
    let java: Int
    let kind: String
    let origin: Origin
    var problem = ""
    var id: String { root.path + "/" + name }
    var title: String { name == base ? "Minecraft \(name)" : name }
    var versionFolder: URL { origin == .prism ? root.plus(name) : root.plus("versions").plus(name) }
    var formattedLoader: String { loader.rawValue + (loaderVersion.isEmpty ? "" : " \(loaderVersion)") }
    var usable: Bool { problem.isEmpty }
    enum Origin: String, Sendable { case owned = "PCLLF", external = "本地", prism = "Prism" }
}

struct Release: Identifiable, Hashable, Sendable {
    let id: String
    let type: String
    let date: String
    let url: String
    let sha1: String
    var category:String = ""
    var lore:String = ""
    var pinned:Bool = false
    var group:String {category.word ?? (type == "release" ? "正式版":type == "snapshot" ? "预览版":"远古版")}
    var compatible: Bool {
        guard type == "release" || type == "snapshot" || type == "special" else { return false }
        if id.hasPrefix("1.") {
            return (Int(id.split(separator: ".").dropFirst().first?.prefix(while: { $0.isNumber }) ?? "0") ?? 0) >= 19
        }
        return date >= "2022-06-07"
    }
    static func parse(_ json: Object) throws -> [Release] {
        let values = json.list("versions").compactMap { row -> Release? in
            guard safeName(row.str("id")), row.str("sha1").isHex, row.str("sha1").count == 40 else { return nil }
            return Release(id: row.str("id"), type: row.str("type"), date: String(row.str("releaseTime").prefix(10)), url:row.str("url"), sha1:row.str("sha1"),category:row.str("category"),lore:row.str("lore"),pinned:row.flag("pinned"))
        }
        guard !values.isEmpty else { throw Issue("暂时读不到可安装的版本。") }
        return values
    }
}

enum MacRules {
    static func matches(_ rule: Object, features: [String: Bool]) -> Bool {
        let os = rule.obj("os")
        if let name = os["name"] as? String, !["osx","universal","macos"].contains(name) { return false }
        if let arch = os["arch"] as? String, !["arm64","aarch64","aarch_64"].contains(arch) { return false }
        if let version = os.str("version").word {
            let v = ProcessInfo.processInfo.operatingSystemVersion
            if "\(v.majorVersion).\(v.minorVersion).\(v.patchVersion)".range(of:version, options:.regularExpression) == nil { return false }
        }
        for (key, expected) in rule.obj("features") {
            if (features[key] ?? false) != (expected as? Bool ?? false) { return false }
        }
        return true
    }
    static func allow(_ obj: Object, _ features: [String: Bool] = [:]) -> Bool {
        guard let rules = obj["rules"] as? [Object] else { return true }
        var allowed = false
        for rule in rules where matches(rule,features:features) { allowed = rule.str("action") == "allow" }
        return allowed
    }
    static func arguments(_ items: [Any], _ features: [String: Bool]) -> [String] {
        items.flatMap { item -> [String] in
            if let text = item as? String { return [text] }
            if let rule = item as? Object, allow(rule, features) {
                if let value = rule["value"] as? String { return [value] }
                return rule.strings("value")
            }
            return []
        }
    }
    static func appleLibraries(_ all: [Object]) -> [Object] {
        var seen = Set<String>()
        let names = Set(all.map { $0.str("name") })
        return all.filter { lib in
            let n = lib.str("name"), parts = n.components(separatedBy: ":")
            guard parts.count >= 3, allow(lib) else { return false }
            let qualifier = parts.count > 3 ? parts[3] : ""
            if qualifier.hasPrefix("natives-") {
                if !qualifier.hasPrefix("natives-macos") && !qualifier.hasPrefix("natives-osx") { return false }
                if qualifier == "natives-macos" && names.contains(n + "-arm64") { return false }
                if qualifier == "natives-macos-patch" && names.contains(n.replacingOccurrences(of: "-patch",with: "-arm64")) { return false }
                if qualifier.contains("x86") { return false }
            }
            if qualifier.contains("linux") || qualifier.contains("windows") || qualifier == "osx-x86_64" { return false }
            if lib["natives"] != nil && lib.obj("downloads").obj("artifact").isEmpty { return false }
            return seen.insert(parts[0] + ":" + parts[1] + ":" + qualifier).inserted
        }
    }
}

struct VersionInfo {
    let json: Object
    let jarName: String
    let base: String
    var libraries: [Object] { MacRules.appleLibraries(json.list("libraries")) }
    var java: Int { json.obj("javaVersion").num("majorVersion") > 0 ? json.obj("javaVersion").num("majorVersion") : 8 }
    var component: String { json.obj("javaVersion").str("component") }
    var mainClass: String { json.str("mainClass") }
    var assetID: String { json.obj("assetIndex").str("id").word ?? json.str("assets") }
    var loader: (Loader,String) {
        let installed = Loader.parse(json.str("pcllfLoader"))
        if installed.forgelike,identifier(json.str("pcllfLoaderVersion")) {return (installed,json.str("pcllfLoaderVersion"))}
        let params = json.obj("arguments").values("game").compactMap{$0 as? String}
        for (key,kind) in [("--fml.neoForgeVersion",Loader.neo),("--fml.forgeVersion",.forge)] {
            if let i = params.firstIndex(of:key),i+1<params.count,identifier(params[i+1]) {return (kind,params[i+1])}
        }
        let names = json.list("libraries").map { $0.str("name") }
        for (prefix, kind) in [("net.fabricmc:fabric-loader:",Loader.fabric), ("org.quiltmc:quilt-loader:",.quilt), ("net.neoforged:neoforge:",.neo), ("net.minecraftforge:forge:",.forge)] {
            if let lib = names.first(where: { $0.hasPrefix(prefix) }) {
                return (kind, String(lib.dropFirst(prefix.count).prefix(while: { $0 != ":" })))
            }
        }
        if mainClass.lowercased().contains("fabric") { return (.fabric, "") }
        if mainClass.hasPrefix("net.neoforged.") {return (.neo,"")}
        if mainClass.lowercased().contains("modlauncher") || mainClass.hasPrefix("net.minecraftforge.") ||
           mainClass=="cpw.mods.bootstraplauncher.BootstrapLauncher" { return (.forge, "") }
        return (.vanilla, "")
    }
    var unsupported: String {
        if mainClass.isEmpty || !safeName(jarName) || !safeName(assetID) { return "版本信息不完整" }
        let names = json.list("libraries").map { $0.str("name") }
        if java < 17 || !names.contains(where: { $0.hasPrefix("org.lwjgl:") && $0.hasSuffix("natives-macos-arm64") }) {
            return "此版本缺少原生 Apple 芯片组件，建议选择 1.19 或更新版本。"
        }
        if json.obj("arguments").values("game").isEmpty { return "暂不支持旧式启动参数" }
        return ""
    }
    static func merge(_ parent: Object, _ child: Object) -> Object {
        var result = parent.merging(child, uniquingKeysWith: { _,new in new })
        result["libraries"] = child.list("libraries") + parent.list("libraries")
        var arguments = parent.obj("arguments")
        for name in ["game","jvm"] { arguments[name] = arguments.values(name) + child.obj("arguments").values(name) }
        result["arguments"] = arguments
        result.removeValue(forKey: "inheritsFrom")
        return result
    }
    static func read(root: URL, name: String, parents: Set<String> = []) throws -> VersionInfo {
        guard safeName(name), !parents.contains(name), parents.count < 12 else { throw Issue("版本继承存在循环或无效名称。") }
        let file = try root.confined("versions/\(name)/\(name).json")
        let dict = try file.json()
        if let parent = dict.str("inheritsFrom").word {
            let p = try read(root: root, name: parent, parents: parents.union([name]))
            return VersionInfo(json: merge(p.json,dict), jarName: dict.str("jar").word ?? p.jarName, base:p.base)
        }
        return info(dict, name:name)
    }
    static func info(_ doc: Object, name: String) -> VersionInfo {
        let patches = doc.list("patches")
        let patched = patches.first { $0.str("id") == "game" }?.str("version").word ??
             patches.first { $0.str("id").hasPrefix("resolved.") }.map {String($0.str("id").dropFirst(9))}
        let inferred = name.range(of: #"^(1\.\d+(?:\.\d+)?|2[6-9]\.\d+(?:\.\d+)?)"#, options:.regularExpression).map {String(name[$0])}
        let base = doc.str("pcllfBase").word ?? patched ?? (doc.str("type") == "snapshot" ? name : (inferred ?? name))
        return VersionInfo(json:doc, jarName:doc.str("jar").word ?? name, base:base)
    }
}

enum Library {
    static func scan(_ layout: Layout, prefs: Preferences, allowSystem: Bool = true) -> [Instance] {
        var roots = [layout.game]
        if allowSystem && prefs.showInstalled { roots.append(Product.standardGame) }
        roots += prefs.otherRoots.map { URL(fileURLWithPath:$0).standardizedFileURL }
        var result: [Instance] = [], visited = Set<String>()
        for root in roots where visited.insert(root.resolvingSymlinksInPath().path).inserted {
            let ownedRoot = root.path == layout.game.path
            for folder in root.plus("versions").children(hidden:ownedRoot) where folder.folder && !folder.isLink && !folder.leaf.hasPrefix(".") {
                let name = folder.leaf
                let owned = ownedRoot || prefs.installedInstances.contains(root.path+"/"+name)
                guard let version = try? VersionInfo.read(root:root,name:name), safeName(version.jarName) else { continue }
                let jar = root.plus("versions/\(version.jarName)/\(version.jarName).jar")
                if !owned && !jar.exists { continue } // Official launcher also caches uninstalled metadata.
                let ident = root.path + "/" + name
                let game: URL
                if owned {
                    let isolated = prefs.instanceIsolation[ident] ?? prefs.isolated(loader:version.loader.0,type:version.json.str("type"))
                    // FileManager can return /private/var/... for a folder enumerated
                    // through /var/... . Preserve the exact root spelling used in the ID.
                    game = (isolated || version.json.flag("pcllfPack")) ? root.plus("versions").plus(name):root
                }
                else if prefs.shareExternal.contains(ident) { game = root }
                else { game = layout.home.plus("instances/\(ident.stableID)") }
                let (loader,ver) = version.loader
                result.append(Instance(root: root, name:name, game:game, base:version.base, loader:loader,
                                       loaderVersion:ver, java:version.java, kind:version.json.str("type"),
                                       origin:owned ? .owned : .external, problem:version.unsupported))
            }
        }
        if allowSystem && prefs.usePrism { result += prismInstances(Product.prism.plus("instances")) }
        return result.sorted { a,b in
            if a.usable != b.usable { return a.usable }
            let x = prefs.lastPlayed[a.id] ?? .distantPast, y = prefs.lastPlayed[b.id] ?? .distantPast
            if x != y { return x > y }
            if a.origin != b.origin { return a.origin == .owned || b.origin == .prism }
            if a.kind != b.kind { return a.kind == "release" }
            if a.base != b.base { return a.base.localizedStandardCompare(b.base) == .orderedDescending }
            if a.loader != b.loader { return a.loader == .vanilla }
            return a.name.localizedStandardCompare(b.name) == .orderedAscending
        }
    }
    static func prismInstances(_ root: URL) -> [Instance] {
        root.children().compactMap { folder in
            guard folder.folder, !folder.isLink, safeName(folder.leaf), !folder.leaf.hasPrefix("-"),
                  let json = try? folder.plus("mmc-pack.json").json() else { return nil }
            let list = json.list("components")
            guard let mc = list.first(where: {$0.str("uid") == "net.minecraft"})?.str("version").word else { return nil }
            var loader:Loader = .vanilla, version = ""
            for (uid,k) in [("net.fabricmc.fabric-loader",Loader.fabric),("org.quiltmc.quilt-loader",.quilt),("net.minecraftforge",.forge),("net.neoforged",.neo)] {
                if let match = list.first(where: { $0.str("uid") == uid }) { loader = k; version = match.str("version");break }
            }
            let game = folder.plus(".minecraft").folder ? folder.plus(".minecraft") : folder.plus("minecraft")
            return Instance(root:root, name:folder.leaf, game:game, base:mc, loader:loader, loaderVersion:version, java:0, kind:"release", origin:.prism)
        }
    }
}

