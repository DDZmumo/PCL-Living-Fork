// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct DownloadContent: View {
    let kind: ContentType
    var body: some View {
        if kind == .game { ReleaseBrowser() }
        else if kind == .modpack { ModpackContent() }
        else { ProjectBrowser(kind: kind).id(kind) }
    }
}

private struct DownloadBar<Filter: View>: View {
    @Environment(\.workbench) private var style
    @Binding var text: String
    let prompt: String
    let reload: () -> Void
    @ViewBuilder let filter: Filter

    var body: some View {
        HStack(spacing: 12) {
            HStack(spacing: 7) {
                Image(systemName: "magnifyingglass").opacity(0.7)
                TextField(prompt, text: $text)
                    .textFieldStyle(.plain).accessibilityLabel(prompt)
                if !text.isEmpty {
                    IconAction(symbol: "xmark.circle.fill", help: "清除搜索", size: 22) { text = "" }
                }
            }
            .padding(.horizontal, 10).frame(height: 32)
            .background(style.ink.opacity(0.075), in: RoundedRectangle(cornerRadius: 9))
            filter
            IconAction(symbol: "arrow.clockwise", help: "刷新列表", action: reload)
        }
        .padding(10).frosted().padding(.leading, 24).padding(.trailing, 28).padding(.top, 4)
    }
}

private struct DownloadStatus: View {
    let message: String
    let error: String?
    let retry: () -> Void

    var body: some View {
        if let error {
            Surface(title: "") {
                Setting(title: "暂时无法加载", note: error) {
                    Action(title: "重试", symbol: "arrow.clockwise", run: retry)
                }
            }
        } else {
            HStack(spacing: 10) {
                ProgressView().controlSize(.small)
                Text(message)
            }.frame(maxWidth: .infinity).padding(24).frosted()
        }
    }
}

private struct ReleaseBrowser: View {
    @EnvironmentObject private var store: WorkbenchStore
    @State private var query = ""
    @State private var channel = "release"
    @State private var generation = 0
    @State private var catalog: [GameRelease]?
    @State private var matches: [GameRelease] = []
    @State private var error: String?

    var body: some View {
        VStack(spacing: 12) {
            DownloadBar(text: $query, prompt: "搜索版本号", reload: reload) {
                Picker("版本类型", selection: $channel) {
                    Text("正式版").tag("release")
                    Text("快照").tag("snapshot")
                    Text("全部").tag("")
                }.labelsHidden().pickerStyle(.segmented).frame(width: 172)
            }
            StackPage {
                if catalog == nil {
                    DownloadStatus(message: "正在获取游戏版本…", error: error, retry: reload)
                } else if matches.isEmpty {
                    EmptyViewHint(symbol: "magnifyingglass", title: "没有匹配的版本",
                                  note: "请更换版本号或筛选条件。")
                } else {
                    LazyVStack(spacing: 2) {
                        ForEach(matches) { release in
                            Button { store.panel = .install(release) } label: {
                                HoverRow {
                                    BlockIcon(asset: release.type == "release" ? "Grass" : "CommandBlock", size: 34)
                                    VStack(alignment: .leading, spacing: 4) {
                                        Text(release.id).font(.system(size: 15, weight: .semibold))
                                        Text([release.type == "release" ? "正式版" : "快照", release.date]
                                            .filter { !$0.isEmpty }.joined(separator: "  ·  "))
                                            .font(.system(size: 12)).opacity(0.72)
                                    }
                                    Spacer()
                                    Label("安装", systemImage: "arrow.down.to.line")
                                        .font(.system(size: 13, weight: .medium)).opacity(0.85)
                                }
                            }.buttonStyle(Feedback()).help("选择游戏组件并安装到新实例")
                        }
                    }.padding(6).frosted()
                }
            }.id(channel + "/" + query)
        }
        .onAppear { if store.settings.snapshots == true { channel = "" } }
        .task(id: generation) { await load() }
        .onChange(of: query) { _ in filter() }
        .onChange(of: channel) { _ in filter() }
    }

    private func reload() { generation += 1 }

    // Filtering runs only on a new manifest or a filter change, not each time
    // the global task progress, log or notification publishes an update.
    private func filter() {
        let term = query.trimmingCharacters(in: .whitespacesAndNewlines)
        matches = (catalog ?? []).filter {
            (channel.isEmpty || $0.type == channel) && (term.isEmpty || $0.id.localizedCaseInsensitiveContains(term))
        }
    }

    private func load() async {
        error = nil
        catalog = nil
        do {
            if store.preview {
                let versions = Set(store.scan.instances.map(\.version).filter { !$0.isEmpty })
                catalog = versions.sorted(by: >).map { id in
                    GameRelease(id: id, type: id.contains("w") || id.contains("snapshot") ? "snapshot" : "release", date: "")
                }
            } else {
                let result: Catalog = try await Core.call(.catalog)
                try Task.checkCancellation()
                catalog = result.versions
            }
            filter()
        } catch where Task.isCancelled { return }
        catch { self.error = error.localizedDescription }
    }
}

private struct ProjectSearch: Hashable {
    let kind: ContentType
    let query: String
    let version: String
    let generation: Int
    let loader:String
    let offset:Int
}

private struct ProjectBrowser: View {
    @EnvironmentObject private var store: WorkbenchStore
    let kind: ContentType
    @State private var query = ""
    @State private var generation = 0
    @State private var completed: ProjectSearch?
    @State private var results: [Project] = []
    @State private var filter = "自动"
    @State private var page = 0
    @State private var total = 0
    @State private var returned = 0
    private var activeLoader:String {
        guard kind == .mod else {return ""}
        if filter != "自动" {return filter}
        return store.current?.loader.components(separatedBy:" ").first ?? ""
    }
    @State private var error: String?

    var body: some View {
        let request = ProjectSearch(kind: kind, query: query.trimmingCharacters(in: .whitespacesAndNewlines),
                                    version: store.current?.version ?? "", generation: generation,loader:activeLoader,offset:page*40)
        VStack(spacing: 12) {
            DownloadBar(text: $query, prompt: "在 Modrinth 搜索" + kind.rawValue, reload: reload) {
                if kind == .mod {
                    Picker("加载器",selection:$filter) {
                        ForEach(["自动","全部","Fabric","Forge","NeoForge"],id:\.self) {value in
                            Text(value).tag(value)
                        }
                    }.labelsHidden().frame(width:104)
                }
                Label(request.version.isEmpty ? "全部版本" : request.version, systemImage: "cube")
                    .lineLimit(1).frame(maxWidth: 135).help(store.current.map { "当前实例 · " + $0.id } ?? "尚未选择实例")
            }
            StackPage {
                if completed != request || error != nil {
                    DownloadStatus(message: "正在搜索 Modrinth…", error: completed == request ? error : nil, retry: reload)
                } else if results.isEmpty {
                    EmptyViewHint(symbol: "magnifyingglass", title: "没有找到匹配的" + kind.rawValue,
                                  note: request.version.isEmpty ? "请尝试其他关键词。" : "搜索已按 Minecraft \(request.version) 筛选，请尝试其他关键词。")
                } else {
                    ProjectRows(projects: results)
                }
            }.id(request)
            if completed == request && (page > 0 || total > returned) {
                HStack(spacing:14) {
                    Action(title:"上一页",symbol:"chevron.left"){page -= 1}.disabled(page == 0)
                    Text("第 \(page+1) 页 · 共 \(total) 个结果").monospacedDigit()
                    Action(title:"下一页",symbol:"chevron.right"){page += 1}
                        .disabled(returned == 0 || request.offset + returned >= total || page >= 250)
                }.padding(.bottom,16)
            }
        }
        .onChange(of:query) {_ in page = 0}
        .onChange(of:filter) {_ in page = 0}
        .onChange(of:store.current?.id) {_ in page = 0}
        .task(id: request) { await search(request) }
    }

    private func reload() { generation += 1 }

    private func search(_ request: ProjectSearch) async {
        guard completed != request else { return }
        do {
            let projects: [Project]
            if store.preview {
                projects = store.settings.projects.filter {
                    $0.kind == request.kind.key && (request.query.isEmpty || $0.title.localizedCaseInsensitiveContains(request.query))
                }
            } else {
                if !request.query.isEmpty { try await Task.sleep(for: .milliseconds(300)) }
                let result: SearchResults = try await Core.call(.search, [
                    "kind": request.kind.key, "query": request.query, "version": request.version,
                    "loader":request.loader,"offset":request.offset
                ])
                try Task.checkCancellation()
                total = result.total
                returned = result.returned
                projects = result.projects
            }
            try Task.checkCancellation()
            results = projects
            error = nil
        } catch where Task.isCancelled { return }
        catch { self.error = error.localizedDescription }
        completed = request
    }
}

private extension Project {
    var category: ContentType? { ContentType.allCases.first { $0 != .game && $0.key == kind } }
    var attribution: String {
        [author, downloads.formatted() + " 次下载"].filter { !$0.isEmpty }.joined(separator: "  ·  ")
    }
    var webURL: URL? {
        guard category != nil, !id.isEmpty, id.allSatisfy({ $0.isASCII && ($0.isLetter || $0.isNumber) }) else { return nil }
        return URL(string: "https://modrinth.com/" + kind + "/" + id)
    }
}

struct ProjectMark: View {
    @Environment(\.workbench) private var style
    let project: Project

    var body: some View {
        ZStack {
            if let text = project.icon,let url = URL(string:text),url.scheme == "https",
               url.host == "cdn.modrinth.com",url.user == nil,url.port == nil {
                AsyncImage(url:url) { phase in
                    if let image = phase.image {image.resizable().scaledToFit()}
                    else {Image(systemName:project.category?.icon ?? "shippingbox")}
                }
            } else {Image(systemName:project.category?.icon ?? "shippingbox")}
        }.font(.system(size: 19, weight: .medium)).frame(width:38,height:38).clipShape(RoundedRectangle(cornerRadius:8))
            .background(style.selection, in: RoundedRectangle(cornerRadius: 10))
            .accessibilityLabel(project.category?.rawValue ?? "资源")
    }
}

private struct ProjectHeart: View {
    @EnvironmentObject private var store: WorkbenchStore
    let project: Project
    var body: some View {
        let saved = store.settings.projects.contains { $0.id == project.id }
        IconAction(symbol: saved ? "heart.fill" : "heart", help: saved ? "取消收藏" : "收藏项目") {
            store.toggleProject(project)
        }
    }
}

private struct ProjectRows: View {
    @EnvironmentObject private var store: WorkbenchStore
    let projects: [Project]
    var title = ""

    var body: some View {
        if title.isEmpty { rows.padding(6).frosted() }
        else { Surface(title: title) { rows } }
    }

    private var rows: some View {
        LazyVStack(spacing: 2) {
            ForEach(projects) { project in
                HoverRow {
                    Button { store.panel = .project(project) } label: {
                        HStack(spacing: 12) {
                            ProjectMark(project: project)
                            VStack(alignment: .leading, spacing: 4) {
                                Text(project.title).font(.system(size: 15, weight: .semibold)).lineLimit(1)
                                Text(project.attribution).font(.system(size: 12)).opacity(0.72).lineLimit(1)
                                if !project.summary.isEmpty {
                                    Text(project.summary).font(.system(size: 12)).opacity(0.86).lineLimit(1)
                                }
                            }.frame(maxWidth: .infinity, alignment: .leading)
                        }.padding(.vertical, 11)
                    }.buttonStyle(Feedback()).help("查看项目与安装选项")
                    ProjectHeart(project: project)
                    IconAction(symbol: "arrow.down.to.line", help: "选择安装位置") {
                        store.panel = .project(project)
                    }
                }
            }
        }
    }
}

struct FavoritesContent: View {
    @EnvironmentObject private var store: WorkbenchStore
    var body: some View {
        let instances = store.scan.instances.filter(store.isFavorite)
        StackPage {
            if instances.isEmpty && store.settings.projects.isEmpty {
                EmptyViewHint(symbol: "heart", title: "还没有收藏", note: "点按实例或资源旁的心形按钮，即可在这里找到它们。")
                HStack {
                    Action(title: "查看实例", symbol: "cube") { store.nav.push(.library) }
                    Action(title: "浏览模组", symbol: "puzzlepiece.extension") { store.nav.visit(.download(.mod)) }
                }.frame(maxWidth: .infinity)
            }
            if !instances.isEmpty {
                Surface(title: "当前目录的实例") {
                    LazyVStack(spacing: 2) {
                        ForEach(instances) { item in
                            HoverRow {
                                Button { store.nav.push(.instance(item.id, .overview)) } label: {
                                    HStack(spacing: 12) {
                                        BlockIcon(asset: item.icon, size: 34)
                                        VStack(alignment: .leading, spacing: 4) {
                                            Text(item.title).font(.system(size: 15, weight: .semibold)).lineLimit(1)
                                            Text(item.subtitle).font(.system(size: 12)).opacity(0.75).lineLimit(1)
                                        }.frame(maxWidth: .infinity, alignment: .leading)
                                    }
                                }.buttonStyle(Feedback()).help("管理实例")
                                if store.current?.id == item.id {
                                    Label("当前", systemImage: "checkmark.circle").font(.system(size: 12))
                                } else {
                                    Action(title: "选用") { store.choose(item) }.disabled(store.locked || store.scanning)
                                }
                                IconAction(symbol: "slider.horizontal.3", help: "管理实例") { store.nav.push(.instance(item.id, .overview)) }
                                IconAction(symbol: "heart.fill", help: "取消收藏") { store.toggleFavorite(item) }
                            }
                        }
                    }
                }
            }
            if !store.settings.projects.isEmpty {
                ProjectRows(projects: store.settings.projects, title: "Modrinth 资源")
            }
        }
    }
}

private struct InstallLocation: View {
    let url: URL

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 7) {
            Image(systemName: "folder").accessibilityHidden(true)
            Text((url.path as NSString).abbreviatingWithTildeInPath)
                .textSelection(.enabled).lineLimit(2).truncationMode(.middle)
                .fixedSize(horizontal: false, vertical: true)
        }.font(.system(size: 12)).opacity(0.8).help(url.path)
    }
}

enum Loader:String, CaseIterable {
    case vanilla = "原版", fabric = "Fabric", forge = "Forge", neoforge = "NeoForge"
    var key:String { self == .vanilla ? "vanilla" : rawValue.lowercased() }
    var suffix:String { self == .vanilla ? "" : "-" + rawValue }
    var requiresInstaller:Bool { self == .forge || self == .neoforge }
    var asset:String { switch self {
    case .fabric:return "Fabric";case .forge:return "Anvil";case .neoforge:return "NeoForge";case .vanilla:return "Grass"
    } }
}
struct LoaderList:Decodable {
    struct Entry:Decodable {let version:String;let recommended:Bool}
    let versions:[Entry]
}

struct InstallForm: View {
    @EnvironmentObject private var store: WorkbenchStore
    let release: GameRelease
    @State private var loader = Loader.vanilla
    @State private var loaded:Loader?
    @State private var versions = [LoaderList.Entry]()
    @State private var version = ""
    @State private var loaderError:String?
    @State private var trustInstaller = false
    @State private var attempt = 0
    @State private var name: String
    @State private var accepted = false
    @State private var checked: URL?
    @State private var occupied = false

    init(release: GameRelease) {
        self.release = release
        _name = State(initialValue: release.id)
    }

    private var issue: String? {
        guard !name.isEmpty else { return "请填写新实例的名称。" }
        guard name == name.trimmingCharacters(in: .whitespacesAndNewlines),
              !name.hasPrefix("."), !name.hasSuffix("."),
              name.rangeOfCharacter(from: .controlCharacters.union(.init(charactersIn: "/\\:"))) == nil
        else { return "请去掉路径分隔符、冒号、首尾空格和首尾的点。" }
        guard name.utf16.count <= 120, name.utf8.count <= 200 else { return "名称过长，请缩短实例名。" }
        if store.scan.instances.contains(where: { $0.id == name }) {
            return "已有同名实例，请更换名称。"
        }
        return nil
    }

    var body: some View {
        let error = issue
        let path = error == nil ? store.folder(name) : nil
        let duplicate = path != nil && path == checked && occupied
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 12) {
                BlockIcon(asset: release.type == "release" ? "Grass":"CommandBlock",size:40)
                VStack(alignment:.leading,spacing:4) {
                    Text("Minecraft " + release.id).font(.system(size:17,weight:.semibold))
                    Text(loader == .vanilla ? "原版游戏" : loader.rawValue + " " + version)
                        .font(.system(size:12)).opacity(0.8)
                }
            }
            HStack(spacing:8) {
                ForEach(Loader.allCases,id:\.self) {kind in
                    Button {
                        if name == release.id + loader.suffix {name = release.id + kind.suffix}
                        trustInstaller = false
                        loader = kind
                    } label:{
                        HStack(spacing:6) {
                            BlockIcon(asset:kind.asset,size:20)
                            Text(kind.rawValue).font(.system(size:13,weight:.medium))
                        }.frame(maxWidth:.infinity,minHeight:40)
                            .background(.primary.opacity(kind == loader ? 0.13:0.04),in:RoundedRectangle(cornerRadius:9))
                            .overlay(RoundedRectangle(cornerRadius:9).strokeBorder(.primary.opacity(kind == loader ? 0.84:0.12)))
                    }.buttonStyle(Feedback()).accessibilityAddTraits(kind == loader ? .isSelected:[])
                }
            }
            if loader != .vanilla {
                if loaded != loader {
                    ProgressView("查询兼容的 "+loader.rawValue+" 版本…").controlSize(.small)
                } else if let loaderError {
                    HStack {
                        Text(loaderError).font(.callout).fixedSize(horizontal:false,vertical:true)
                        Spacer()
                        Action(title:"重试"){attempt += 1}
                    }
                } else {
                    Picker("加载器版本",selection:$version) {
                        ForEach(versions,id:\.version) {entry in
                            Text(entry.version + (entry.version == versions.first?.version && entry.recommended ? "（推荐）":"")).tag(entry.version)
                        }
                    }.pickerStyle(.menu).onChange(of:version) {_ in trustInstaller = false}
                    if loader.requiresInstaller {
                        Toggle("允许下载、校验并运行 \(loader.rawValue) 官方 Java 安装器",isOn:$trustInstaller)
                            .toggleStyle(.checkbox)
                    }
                }
            }
            VStack(alignment: .leading, spacing: 8) {
                Text("新实例名称").fontWeight(.medium)
                TextField("实例名称", text: $name).textFieldStyle(.roundedBorder).controlSize(.large)
                if let error {
                    Label(error, systemImage: "exclamationmark.circle").font(.callout)
                } else if duplicate {
                    Label("目标位置已有同名文件或目录，请更换名称。", systemImage: "exclamationmark.circle").font(.callout)
                } else if let path {
                    InstallLocation(url: path)
                }
            }
            Divider()
            HStack(spacing: 4) {
                Toggle("我已阅读并同意", isOn: $accepted).toggleStyle(.checkbox)
                Link(destination: URL(string: "https://www.minecraft.net/zh-hans/eula")!) {
                    Text("《Minecraft 最终用户许可协议》").underline()
                }.disabled(store.preview)
            }
            HStack {
                Text(store.settings.autoSelect == false && store.current != nil ? "保留当前启动实例":"完成后自动选中新实例").font(.system(size: 12)).opacity(0.72)
                Spacer()
                Action(title: "开始安装", symbol: "arrow.down.to.line", prominent: true) {
                    store.install(release, loader:loader, version:loader == .vanilla ? "":version, name:name, acceptInstaller:trustInstaller)
                }.disabled(store.preview || store.locked || store.scanning || !accepted || path == nil || checked != path || occupied ||
                    (loader != .vanilla && (loaded != loader || version.isEmpty || loaderError != nil)) ||
                    (loader.requiresInstaller && !trustInstaller))
            }
        }
        .task(id:loader.key + String(attempt)) {
            let kind = loader
            version = ""
            loaded = nil
            loaderError = nil
            versions = []
            guard kind != .vanilla, !store.preview else {return}
            do {
                let list:LoaderList = try await Core.call(.loaders,["id":release.id,"loader":kind.key])
                guard !Task.isCancelled,loader == kind else {return}
                versions = list.versions
                version = versions.first?.version ?? ""
                if versions.isEmpty {loaderError = "没有适用于此 Minecraft 版本的 "+kind.rawValue+"。"}
            } catch {
                guard !Task.isCancelled,loader == kind else {return}
                loaderError = error.localizedDescription
            }
            loaded = kind
        }
        .task(id: path) {
            guard let path, !store.preview else { return }
            // A directory with no version JSON will not appear in the scan.
            // The core rechecks the path at commit and never overwrites a target.
            let exists = await Task.detached(priority: .userInitiated) {
                FileManager.default.fileExists(atPath: path.path)
            }.value
            guard !Task.isCancelled else { return }
            occupied = exists
            checked = path
        }
    }
}

struct ResourceForm: View {
    @EnvironmentObject private var store: WorkbenchStore
    let project: Project
    @State private var target = ""
    @State private var trusted = false
    @State private var options:[ProjectVersions.Version] = []
    @State private var revision = ""
    @State private var resolved:String?
    @State private var error:String?

    private var folder: String {
        switch project.category {
        case .mod: return "mods"
        case .shader: return "shaderpacks"
        default: return "resourcepacks"
        }
    }

    private var requirements: String {
        switch project.category {
        case .mod: return "模组会在游戏中运行第三方代码。请核对项目来源，并另行安装所需依赖。"
        case .shader: return "请确认该实例已安装兼容的光影模组。"
        default: return "请先核对社区作者及资源包的使用说明。"
        }
    }

    private func accepts(_ item: Instance) -> Bool {
        guard item.ready || item.needsJava, !item.version.isEmpty, project.category != nil else { return false }
        return item.installerRequired || item.loader.hasPrefix("Fabric ") || (project.category == .pack && item.loader == "原版")
    }

    var body: some View {
        let choices = store.scan.instances.filter(accepts)
        let item = choices.first { $0.id == target }
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 12) {
                ProjectMark(project: project)
                VStack(alignment: .leading, spacing: 4) {
                    Text(project.title).font(.system(size: 17, weight: .semibold)).lineLimit(2)
                    Text(project.attribution).font(.system(size: 12)).opacity(0.76).lineLimit(1)
                }
                Spacer()
                ProjectHeart(project: project)
            }
            if !project.summary.isEmpty {
                Text(project.summary).lineLimit(4).fixedSize(horizontal: false, vertical: true)
                    .textSelection(.enabled).help(project.summary)
            }
            if let link = project.webURL {
                Link(destination: link) { Label("在 Modrinth 查看项目与依赖", systemImage: "arrow.up.right.square") }
                    .disabled(store.preview)
            }
            Divider()
            if choices.isEmpty {
                Setting(title: "没有可用的目标实例", note: requirements) {
                    Action(title: "下载游戏") {
                        store.panel = nil
                        store.nav.visit(.download(.game))
                    }
                }
            } else {
                VStack(alignment: .leading, spacing: 8) {
                    Picker("安装到", selection: $target) {
                        Text("请选择目标实例").tag("")
                        ForEach(choices) { choice in
                            Text(choice.title + "  ·  " + choice.subtitle).tag(choice.id)
                        }
                    }.pickerStyle(.menu).frame(maxWidth: .infinity)
                    if let item {
                        InstallLocation(url: store.folder(item.id).appendingPathComponent(folder))
                        if resolved != target {
                            ProgressView("查询兼容版本…").controlSize(.small)
                        } else if let error {Text(error).foregroundStyle(.orange).font(.callout)}
                        else {
                            Picker("资源版本",selection:$revision) {
                                ForEach(options) { option in Text(option.title).tag(option.id) }
                            }.pickerStyle(.menu)
                            if let option = options.first(where:{$0.id == revision}),option.required > 0 {
                                Text("此版本声明了 \(option.required) 项必需依赖。").font(.callout)
                            }
                        }
                    }
                }
                Text(requirements).font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
                HStack {
                    Toggle("我信任此项目的来源", isOn: $trusted).toggleStyle(.checkbox)
                    Spacer()
                    Action(title: "安装" + (project.category?.rawValue ?? "资源"), symbol: "arrow.down.to.line", prominent: true) {
                        if let item { store.installProject(project, for: item,revision:revision) }
                    }.disabled(store.preview || store.locked || store.scanning || !trusted || resolved != target || revision.isEmpty || item == nil || project.webURL == nil)
                }
            }
        }
        .onAppear {
            if let current = store.current, accepts(current) { target = current.id }
        }
        .task(id:target) {
            trusted = false
            revision = ""
            resolved = nil
            options = []
            error = nil
            guard let item,!store.preview else {return}
            do {
                let list:ProjectVersions = try await Core.call(.projectVersions,[
                    "root":store.root.path,"gameVolume":store.settings.gameVolume ?? "","id":item.id,
                    "project":project.id,"kind":project.kind,"loader":item.loader,"version":item.version])
                guard !Task.isCancelled,target == item.id else {return}
                options = list.versions
                revision = options.first?.id ?? ""
                if options.isEmpty {error = "没有兼容此实例的版本。"}
            } catch {
                guard !Task.isCancelled,target == item.id else {return}
                self.error = error.localizedDescription
            }
            resolved = item.id
        }
        .onChange(of:revision) {_ in trusted = false}
        .onChange(of: choices.map(\.id)) { available in
            if !available.contains(target) { target = "" }
        }
    }
}
