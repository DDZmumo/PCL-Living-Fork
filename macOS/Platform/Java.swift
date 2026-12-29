// SPDX-License-Identifier: MPL-2.0
import Foundation

struct JVM: Identifiable, Hashable, Sendable {
    let bin: URL
    let major: Int
    let version: String
    let vendor: String
    var id: String { bin.path }
    var label: String { "Java \(version) · \(vendor)" }
    static let runtimeIndex = "https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json"

    // Only inspect local binaries here. Scanning folders must never execute them.
    static func supportsArm(_ bin: URL) -> Bool {
        guard let h = try? FileHandle(forReadingFrom:bin) else { return false }
        defer { try? h.close() }
        guard let bytes = try? h.read(upToCount:4096), bytes.count >= 8 else { return false }
        func word(_ offset: Int) -> UInt32 {
            guard offset >= 0, offset+4 <= bytes.count else { return 0 }
            return bytes[offset..<offset+4].reduce(0) { ($0 << 8) | UInt32($1) }
        }
        switch word(0) {
        case 0xcffaedfe: return word(4).byteSwapped == 0x0100000c
        case 0xfeedfacf: return word(4) == 0x0100000c
        case 0xcafebabe,0xcafebabf:
            let stride = word(0) == 0xcafebabe ? 20 : 32
            return (0..<min(Int(word(4)),64)).contains { word(8+stride*$0) == 0x0100000c }
        default: return false
        }
    }
    static func inspect(_ candidate: URL) -> JVM? {
        var path = candidate
        if candidate.folder {
            path = candidate.plus("bin/java")
            if !path.exists { path = candidate.plus("Contents/Home/bin/java") }
        }
        let bin = path.resolvingSymlinksInPath()
        guard bin.leaf == "java", fs.isExecutableFile(atPath:bin.path), supportsArm(bin) else { return nil }
        let release = bin.up.up.plus("release")
        guard (1...262144).contains(release.bytes), let text = try? String(contentsOf:release, encoding:.utf8) else { return nil }
        func read(_ field:String) -> String {
            let key = field + "="
            return text.split(separator:"\n").first(where: { $0.hasPrefix(key) })
                .map { String($0.dropFirst(key.count)).trimmingCharacters(in:CharacterSet(charactersIn:"\" \r")) } ?? ""
        }
        let version = read("JAVA_VERSION"), fields = version.split(separator:".")
        guard !fields.isEmpty, let major = Int((fields[0] == "1" && fields.count > 1 ? fields[1] : fields[0]).prefix(while:{$0.isNumber})), major >= 8 else { return nil }
        return JVM(bin: bin, major: major, version: version, vendor: read("IMPLEMENTOR").word ?? "OpenJDK")
    }
    static func detect(_ layout: Layout, extra: [URL] = [], system: Bool = true) -> [JVM] {
        var bins = extra
        for component in layout.runtime.children(hidden:true) where !component.isLink && !component.leaf.hasPrefix(".") {
            bins.append(component.plus("jre.bundle/Contents/Home"))
        }
        if system {
            for path in [URL(fileURLWithPath:"/Library/Java/JavaVirtualMachines"),fs.homeDirectoryForCurrentUser.plus("Library/Java/JavaVirtualMachines")] {
                bins += path.children()
            }
            for comp in Product.standardGame.plus("runtime").children() {
                bins.append(comp.plus("mac-os-arm64/\(comp.leaf)/jre.bundle/Contents/Home"))
            }
            for jdk in Product.prism.plus("java").children() { bins.append(jdk) }
            for id in ["openjdk","openjdk@17","openjdk@21","openjdk@25"] {
                bins.append(URL(fileURLWithPath:"/opt/homebrew/opt/\(id)/libexec/openjdk.jdk/Contents/Home"))
            }
        }
        var seen = Set<String>()
        return bins.compactMap(inspect).filter{ seen.insert($0.id).inserted }.sorted { a,b in
            a.version.localizedStandardCompare(b.version) == .orderedDescending
        }
    }
    static func select(_ v: VersionInfo, layout: Layout, prefs: Preferences, report: @escaping Report) async throws -> JVM {
        if !prefs.customJava.isEmpty {
            guard let picked = inspect(URL(fileURLWithPath:prefs.customJava)) else { throw Issue("所选 Java 不是可用的 arm64 运行时，请在设置里重选。") }
            guard picked.major == v.java else { throw Issue("当前实例需要 Java \(v.java)。请切换为自动选择。") }
            return picked
        }
        if let found = detect(layout).first(where:{$0.major == v.java}) { return found }
        guard prefs.autoJava else { throw Issue("未找到 arm64 Java \(v.java)。请在设置中选择对应 Java，或开启自动下载。") }
        return try await install(v.component,version:v.java,layout:layout,report:report)
    }
    static func install(_ component:String,version:Int,layout:Layout,report:@escaping Report) async throws -> JVM {
        guard identifier(component), component.hasPrefix("java-runtime-") else { throw Issue("无法确认该实例的 Java 版本。") }
        report("查找 Java \(version) · arm64",0)
        let index = try await HTTP.json(runtimeIndex)
        guard let manifest = index.obj("mac-os-arm64").list(component).first?.obj("manifest"),
              manifest.str("sha1").isHex,manifest.str("sha1").count == 40 else { throw Issue("官方暂未提供适配的 Java \(version) arm64 包。") }
        let data=try await RemoteFile.download(HTTP.url(manifest.str("url")),manifest.str("sha1"),size:manifest.num("size"),maximum:16*1024*1024)
        let entries = try parseObject(data).obj("files")
        let folder = try layout.runtime.confined(component + "-" + String(manifest.str("sha1").prefix(12)))
        if let existing = inspect(folder.plus("jre.bundle/Contents/Home")),existing.major == version { return existing }
        let stage = try layout.runtime.confined(".stage-\(component)-" + String(manifest.str("sha1").prefix(12)))
        try stage.makeDir()
        var files = [RemoteFile](), links = [(URL,String)]()
        for (name,data) in entries {
            guard let info = data as? Object, name == "jre.bundle" || name.hasPrefix("jre.bundle/") else { throw Issue("Java 清单包含未知项目。") }
            if info.str("type") == "link" {
                let relative = info.str("target")
                guard !relative.isEmpty, !relative.hasPrefix("/"), !relative.contains("\\"), !relative.contains("\0"),
                      name.hasPrefix("jre.bundle/Contents/Home/legal/") else { throw Issue("Java 清单包含无效链接。") }
                let dest = stage.plus(name)
                guard dest.up.plus(relative).inside(stage) else { throw Issue("Java 链接指向安装目录外部。") }
                links.append((dest,relative))
                continue
            }
            let local = try stage.confined(name)
            switch info.str("type") {
            case "directory": try local.makeDir()
            case "file":
                let raw = info.obj("downloads").obj("raw")
                let job = RemoteFile(raw.str("url"),local,raw.str("sha1"),raw.num("size"),executable:info.flag("executable"))
                guard job.fixed else { throw Issue("Java 文件缺少校验值。") }
                files.append(job)
            default: throw Issue("Java 安装清单不完整。")
            }
        }
        try await Batch.transfer(files,title:"安装 Java \(version) · arm64",full:true,network:true,report:report)
        for (dest,relative) in links {
            guard dest.up.inside(stage), !dest.up.isLink, dest.up.plus(relative).inside(stage), dest.up.plus(relative).exists else { throw Issue("Java 链接目标缺失。") }
            if dest.isLink && (try? fs.destinationOfSymbolicLink(atPath:dest.path)) == relative { continue }
            try fs.createSymbolicLink(atPath:dest.path,withDestinationPath:relative)
        }
        try Task.checkCancellation()
        guard let java = inspect(stage.plus("jre.bundle/Contents/Home")),java.major == version else { throw Issue("下载的 Java 与要求的版本不符。") }
        guard !folder.exists else { throw Issue("运行时目录已有损坏的副本，请检查设置中的 Java 目录。") }
        try stage.commit(to:folder)
        guard let jvm = inspect(folder.plus("jre.bundle/Contents/Home")) else { throw Issue("Java 运行时安装未完成。") }
        return jvm
    }
}

