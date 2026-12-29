// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

enum Screen:String,CaseIterable,Identifiable {
    case home = "启动", download = "下载", favorites = "收藏", link = "联机", settings = "设置", more = "更多"
    case library = "实例选择", instance = "实例设置", content = "模组", worlds = "存档", console = "启动日志", account = "账号与皮肤库", about = "关于与鸣谢"
    var id:String {rawValue}
    static let primary:[Screen] = [.home,.download,.favorites,.link,.settings,.more]
    static let byTag:[String:Screen] = ["0":.home,"1":.download,"10":.favorites,"2":.link,"3":.settings,"4":.more]
    var detail:Bool { !Self.primary.contains(self) }
}
struct Message:Identifiable {
    let id = UUID()
    let text:String
    var problem = false
}
struct Activity {
    var id = UUID()
    var title:String
    var progress:Double = 0
}
enum Dialog:Identifiable {
    case changes(ContentPlan), rename(Resource), pack(PackPreview)
    var id:String {
        switch self { case .changes(let plan):return plan.id.uuidString;case .rename(let item):return item.id;case .pack(let preview):return preview.id }
    }
}

@MainActor
final class Desk:ObservableObject {
    let layout:Layout
    let preview:Bool
    let music = LocalMusic()
    let lobby = LinkLobby()
    @Published var prefs:Preferences {
        didSet {
            if preview || oldValue == prefs { return }
            if oldValue.profile != prefs.profile || oldValue.loginType != prefs.loginType || oldValue.accounts != prefs.accounts {
                syncPortrait()
            }
            do { try prefs.save(layout) } catch { notify("无法保存设置 · " + localError(error),error:true) }
        }
    }
    @Published var portrait:CGImage?
    var portraitTask:Task<Void,Never>?
    var portraitID=""
    var portraitDate=Date.distantPast
    @Published var screen = Screen.home
    @Published var prior = Screen.home
    @Published var areaDownload = "ItemInstall"
    @Published var areaFavorites = "ItemMod"
    @Published var savedProjects:[ProjectHit] = []
    @Published var savingFavorites = false
    @Published var notes:[String:String] = [:]
    @Published var areaSettings = "ItemLaunch"
    @Published var areaOther = "ItemHelp"
    @Published var areaInstance = "ItemOverall"
    @Published var areaAccount = "Microsoft"
    @Published var optionsVisible = false
    @Published var recent:World?
    @Published var activeFolder = ""
    @Published var selectedDownload:Release?
    @Published var addingOffline = false
    @Published var loginMenu = false
    @Published var showLog = false
    @Published var logsAccountInfo = ""
    @Published var detected:[String:InstanceMetadata] = [:]
    @Published var coreFailure = ""
    @Published var skinKind = false
    @Published var skinBank:LFSkinBank?
    @Published var skinBusy = false
    @Published var loadingUser = false
    @Published var dependencyReport:DependencyResult?
    @Published var javaPicker = false
    @Published var extraPage = ""
    @Published var projectDetail:ProjectHit?
    @Published var renameTarget:Instance?
    @Published var renameCaption = ""
    @Published var worldDetails = ""
    @Published var identifyDialog = false
    @Published var offlineError = ""
    @Published var loadingGame = false
    @Published var library = [Instance]()
    @Published var scanning = true
    @Published var foldersReady = false
    @Published var closingAt:Date?
    @Published var previewStartup = false
    @Published var jvms = [JVM]()
    @Published var activity:Activity?
    @Published var notice:Message?
    @Published var dialog:Dialog?
    @Published var logs = [String]()
    @Published var consoleURL:URL?
    @Published var playing:String?
    @Published var ticket:DeviceTicket?
    @Published var catalog = [Release]()
    @Published var catalogState = ""
    @Published var refreshingCatalog = false
    @Published var online = false
    @Published var contentKind:ResourceKind = .mod
    @Published var resources:[Resource] = []
    @Published var resourceProblem = ""
    @Published var isLoadingResources = false
    @Published var updates:[String:ContentChange] = [:]
    @Published var worldList:[World] = []
    @Published var backups = false
    @Published var worldLoading = false
    private var refreshToken = UUID()
    private var contentToken = UUID()
    private var worldsToken = UUID()
    private var process:GameProcess?
    private var operation:Task<Void,Never>?
    private var timer:Task<Void,Never>?
    private var stopRequested = false
    private var runningInstance:Instance?
    private var launchDate = Date()
    private var firstScan = true

    init(layout:Layout = Layout(),preview:Bool = false) {
        self.layout = layout
        self.preview = preview
        self.prefs = preview ? Preferences() : Preferences.read(layout)
    }
    var current:Instance? { library.first{$0.id == prefs.selected} ?? library.first }
    var account:Identity? { Product.hasClient && prefs.loginType == 5 ? prefs.accounts.first{$0.id == prefs.profile} : nil }
    var busy:Bool { activity != nil }
    var inGame:Bool { playing != nil }
    var canChange:Bool { !busy && !inGame }
    var isLight:Bool { prefs.light }
    var disconnected:Bool { current?.origin == .external && !prefs.shareExternal.contains(current?.id ?? "") }
    var accountLabel:String { prefs.loginType == 5 ? account?.name ?? "未登录" : prefs.loginType == 0 ? prefs.loginLegacyName.first ?? "未登录" : "未登录" }
    var accountHint:String { prefs.loginType == 5 ? (account == nil ? "正版账号 · 未登录":"正版账号 · Microsoft") : prefs.loginType == 0 ? "离线账号":"外置登录账号" }
    var launchState:String {scanning ? "0":(current == nil ? "2":current!.usable ? "3":"1")}
    var actionLabel:String {classic.buttons[launchState]?[0] ?? "启动游戏"}
    var launchDetail:String {launchState == "3" ? current?.name ?? "" : classic.buttons[launchState]?[1] ?? ""}
    func chooseMethod(_ i:Int) {
        guard canChange else {return}

        prefs.loginType = i
    }
    func useOffline(_ value:String) {
        let name = value.trimmed
        guard !name.isEmpty, name.utf16.count <= 16, !name.unicodeScalars.contains(where:CharacterSet.controlCharacters.contains) else {notify("请输入 1 至 16 个字符的游戏用户名。",error:true);return}
        prefs.loginLegacyName = [name] + prefs.loginLegacyName.filter{$0.caseInsensitiveCompare(name) != .orderedSame}
        prefs.loginType = 0
        refreshFace()
        if name.range(of:"^[A-Za-z0-9_]+$",options:.regularExpression) == nil {
            notify("玩家名如果包含英文、数字、下划线以外的内容，可能会无法进入 Minecraft 1.18 以后的世界！",error:true)
        }
    }
    func loadRecent() {
        recent = nil
        guard !preview,prefs.showRecentWorlds,let entry = current else {return}
        let l = layout
        Task {
            let mostRecent = await Task.detached(priority:.utility) { World.list(entry,layout:l,backup:false).first }.value
            guard self.current?.id == entry.id else {return}
            recent = mostRecent
        }
    }
    func back() {
        let dest = prior.detail ? Screen.home:prior
        change(dest)
    }
    func start() {
        guard !preview,firstScan else { return }
        firstScan = false
        reloadProjects()
        automaticUpdateCheck()
        do { try layout.prepare() } catch { notify(localError(error),error:true) }
        foldersReady = true
        syncPortrait(force:true)
        music.refresh(layout,prefs)
        if prefs.musicOnStart {music.play()}
        rescan()
    }
    func rescan(prefer:String? = nil) {
        guard !preview else { return }
        let p = prefs,l = layout,stamp = UUID()
        scanning = true
        refreshToken = stamp
        Task {
            let (items,java) = await Task.detached(priority:.userInitiated) {
                let list = Library.scan(l,prefs:p)
                let java = JVM.detect(l,extra:p.customJava.isEmpty ? [] : [URL(fileURLWithPath:p.customJava)])
                return (list,java)
            }.value
            guard stamp == refreshToken else { return }
            do {
                let meta = try await CoreBridge.identify(items)
                guard stamp == refreshToken else {return}
                detected = meta
                library = items.map{$0.enriched(meta[$0.id])}
                coreFailure = ""
            } catch {
                guard stamp == refreshToken else {return}
                library = items
                coreFailure = localError(error)
                notify(coreFailure,error:true)
            }
            prefs.rememberFolders(items)
            jvms = java;scanning = false
            if let selected = prefer,items.contains(where:{$0.id == selected}) { prefs.selected = selected }
            else if !items.contains(where: {$0.id == prefs.selected}) { prefs.selected = items.first?.id ?? "" }
            loadRecent()
            if screen == .content { refreshContent() }
            if screen == .worlds { refreshWorlds() }
        }
    }
    func change(_ page:Screen) {
        if page.detail && !screen.detail {prior = screen}
        screen = page
        if page == .home {loadRecent()}
        if page == .instance {areaInstance = "ItemOverall"}
        if page == .content { refreshContent() }
        if page == .worlds { refreshWorlds() }
        if page == .download && areaDownload == "ItemInstall" && !preview && catalog.isEmpty { refreshCatalog() }
    }
    func select(_ entry:Instance,go:Screen = .home) {
        guard !busy else { return }
        if prefs.selected != entry.id { updates.removeAll();resources.removeAll();worldList.removeAll() }
        prefs.selected = entry.id
        prefs.selectedRoot = entry.root.path
        activeFolder = entry.root.path
        change(go)
    }
    func notify(_ text:String,error:Bool = false) {
        let message = Message(text:text,problem:error)
        notice = message
        timer?.cancel()
        timer = Task {
            try? await Task.sleep(nanoseconds:error ? 11_000_000_000 : 4_000_000_000)
            if !Task.isCancelled && notice?.id == message.id { notice = nil }
        }
    }
    func orReport(_ body:() throws -> Void) {
        do { try body() } catch { notify(localError(error),error:true) }
    }
    @discardableResult
    func confirm(_ title:String,_ message:String,ok:String = "继续") -> Bool {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = message
        alert.addButton(withTitle:ok)
        alert.addButton(withTitle:"取消")
        alert.alertStyle = .informational
        return alert.runModal() == .alertFirstButtonReturn
    }
    func perform(_ title:String,_ work:@escaping @MainActor (@escaping Report) async throws -> String?) {
        guard !busy else { notify("正在执行另一项任务，请稍候。");return }
        notice = nil
        let state = Activity(title:title)
        activity = state
        let report:Report = { [weak self] label,percent in
            Task { @MainActor [weak self] in
                guard let self = self,self.activity?.id == state.id else { return }
                self.activity = Activity(id:state.id,title:label,progress:min(1,max(0,percent)))
            }
        }
        operation = Task {
            defer { activity = nil;operation = nil;ticket = nil }
            do {
                let policy=TransferPolicy(layout,prefs)
                let result=try await TransferPolicy.$current.withValue(policy) {try await work(report)}
                if let success=result {notify(success)}
            } catch {
                let msg = Task.isCancelled ? "已取消" : localError(error)
                notify(msg,error:msg != "已取消")
            }
        }
    }
    func cancel() {
        activity?.title = "正在取消…"
        operation?.cancel()
    }
    func openLink(_ string:String) {
        guard let url = URL(string:string),url.scheme == "https" else { return }
        if !NSWorkspace.shared.open(url) { notify("无法打开浏览器。",error:true) }
    }
    func openFolder(_ folder:URL,create:Bool = true) {
        orReport {
            if create && !folder.exists { try folder.makeDir() }
            guard folder.folder,NSWorkspace.shared.open(folder) else { throw Issue("未找到目录 \(folder.shortPath)。") }
        }
    }
    func reveal(_ file:URL) { NSWorkspace.shared.activateFileViewerSelecting([file]) }
    func chooseFolder(_ title:String) -> URL? {
        let picker = NSOpenPanel()
        picker.title = title;picker.canChooseDirectories = true;picker.canChooseFiles = false;picker.canCreateDirectories = false
        return picker.runModal() == .OK ? picker.url : nil
    }
    func addRoot() {
        guard let folder = chooseFolder("选择包含 versions、libraries、assets 的游戏目录") else { return }
        let dir = folder.resolvingSymlinksInPath()
        guard dir.plus("versions").folder else { notify("这个目录里没有 versions 文件夹。",error:true);return }
        if dir.path == Product.standardGame.path { prefs.showInstalled = true }
        else if dir.path != layout.game.path && !prefs.otherRoots.contains(dir.path) { prefs.otherRoots.append(dir.path) }
        chooseFolderRow(dir)
        rescan()
        change(.library)
    }
    func chooseJava(for instance:String? = nil) {
        let panel = NSOpenPanel()
        panel.title = "选择 Java 的 Home 目录、JDK 或 bin/java"
        panel.canChooseDirectories = true;panel.canChooseFiles = true
        panel.treatsFilePackagesAsDirectories = true;panel.showsHiddenFiles = true
        panel.directoryURL = URL(fileURLWithPath:"/Library/Java/JavaVirtualMachines")
        if panel.runModal() == .OK,let choice = panel.url {
            guard let j = JVM.inspect(choice) else { notify("请选择包含 arm64 Java 的目录或可执行文件。",error:true);return }
            if !jvms.contains(j) { jvms.append(j) }
            if let instance {prefs.instanceJava[instance] = j.id} else {prefs.customJava = j.id}
        }
    }
    func chooseImage() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png,.jpeg,.heic]
        if panel.runModal() == .OK,let url = panel.url {
            guard url.bytes < 32*1024*1024,NSImage(contentsOf:url) != nil else { notify("请使用小于 32 MB 的图片。",error:true);return }
            prefs.wallpaper = url.path
        }
    }
    func toggleExternal(_ entry:Instance) {
        if prefs.shareExternal.contains(entry.id) { prefs.shareExternal.remove(entry.id) }
        else {
            guard confirm("使用原游戏目录？","此后将直接使用 \(entry.root.shortPath) 的模组、配置和存档。建议备份并确认模组版本一致。现有文件不会搬移。",ok:"使用原目录") else { return }
            prefs.shareExternal.insert(entry.id)
        }
        rescan()
    }
    func setIsolated(_ value:Bool,for entry:Instance) {
        guard entry.origin == .owned,canChange,!scanning else {return}
        orReport {
            let file = try entry.versionFolder.confined(entry.name+".json")
            if !value,try file.json().flag("pcllfPack") {throw Issue("该整合包需要启用版本隔离。")}
            let target = value ? entry.versionFolder:entry.root
            guard entry.game.path != target.path else {return}
            guard confirm("版本隔离","此后将使用以下目录中的存档、模组和游戏设置。已有文件保留在原处，不会自动搬移。\n"+target.shortPath,ok:"确定") else {return}
            prefs.instanceIsolation[entry.id] = value
            rescan(prefer:entry.id)
        }
    }
    func refreshCatalog() {
        let l = layout
        guard !preview,!refreshingCatalog else {return}
        refreshingCatalog=true
        Task {
            defer {refreshingCatalog=false}
            if catalog.isEmpty,let local=try? await Installer.catalogue(l,cachedOnly:true),!local.isEmpty {
                catalog=local;catalogState="本地缓存"
            }
            do {catalog=try await Installer.catalogue(l);catalogState="来自 Mojang"}
            catch {
                if !catalog.isEmpty {catalogState="离线缓存"}
                else {catalogState="连接失败";if screen == .download {notify(localError(error),error:true)}}
            }
        }
    }
    func install(_ release:Release,loader:Loader,fabric:String = "",forge:String = "",name:String = "",api:Bool = false) {
        let l = installLayout,p = prefs
        let separate = p.isolated(loader:loader,type:release.type)
        if api && !separate {notify("安装 Fabric API 需要开启版本隔离。",error:true);return}
        guard loader == .vanilla || separate || confirm("版本隔离提示","你尚未开启版本隔离，多个 MC 版本会共用同一个 Mod 文件夹。\n因此，游戏可能会因为读取到与当前版本不符的 Mod 而崩溃。",ok:"继续") else {return}
        let source = loader.forgelike ? "，并使用 \(loader.rawValue) \(forge) 官方安装器的客户端处理工具":(loader == .fabric ? "，并从 Fabric 下载加载器" : "")
        let mirror = prefs.downloadSource == 2 ? "" : "可通过 BMCLAPI 镜像加速。"
        guard confirm("安装 \(release.id) · \(loader.rawValue)？","将按 Mojang 清单下载客户端、依赖和资源" + source + "。已有文件会校验后复用。" + mirror + "请确认你同意 Minecraft 最终用户许可协议。\n\n目标文件夹\n\(l.game.shortPath)" + (api ? "\n安装 Fabric API（来自 Modrinth）":""),ok:"下载并安装") else { return }
        perform("准备安装") { [self] report in
            let id = try await Installer.install(release,loader:loader,fabric:fabric,forge:forge,name:name,api:api,layout:l,preferences:p,report:report)
            prefs.installedInstances.insert(id)
            prefs.instanceIsolation[id] = separate
            selectedDownload = nil
            rescan(prefer:id)
            change(.home)
            return "已安装 \(release.id) · \(loader.rawValue)"
        }
    }
    func repair(_ item:Instance) {
        let l = Layout(layout.home,game:item.root),p = prefs
        if item.origin == .owned && item.loader.forgelike && !confirm("补全文件","若加载器文件损坏，将使用 \(item.loader.rawValue) 官方处理工具重新生成。被替换的加载器文件会先备份。",ok:"继续") {return}
        perform("检查文件") { report in
            try await Installer.repair(item,layout:l,preferences:p,report:report)
            return item.origin == .owned ? "文件校验与修复完成" : "本地文件校验通过"
        }
    }
    func addAccount() {
        guard Product.hasClient else { notify("当前构建尚未配置 Microsoft 应用 ID，暂时无法登录正版账号。");return }
        perform("等待微软登录") { [self] _ in
            let device = try await Microsoft.begin()
            ticket = device
            let result = try await Microsoft.signIn(device)
            prefs.accounts.removeAll{ $0.id == result.player.id }
            prefs.accounts.append(result.player)
            prefs.profile = result.player.id
            prefs.loginType = 5
            syncPortrait(from:result.skin,force:true)
            return "已登录 \(result.player.name)"
        }
    }
    func forget(_ person:Identity) {
        guard confirm("移除 \(person.name)？","将同时删除本机钥匙串中的PCLLF登录凭据。",ok:"移除") else { return }
        orReport {
            try CredentialVault.remove(person.id)
            ProfileSkin.clear(layout,person.id)
            prefs.accounts.removeAll{$0.id == person.id}
            if prefs.profile == person.id { prefs.profile = "" }
        }
    }
    func launch(world:String? = nil) {
        guard !busy && !scanning else {return}
        if inGame { change(.console);return }
        guard let item = current else { downloads();return }
        guard item.usable else { change(.library);return }
        if item.origin == .prism { openPrism(instance:item.name);return }
        if prefs.loginType == 5 && account == nil { addAccount();return }
        if prefs.loginType == 3 {goToAccount("External");return}
        if prefs.loginType == 0 && prefs.loginLegacyName.isEmpty { addingOffline = true;return }
        if !checkEntitlement() { return }
        if item.origin == .external || item.loader != .vanilla {
            guard confirm("启动 \(item.title)？","游戏会运行该实例的本地代码和启用的模组。只启动你信任的版本。\n游戏目录\n\(item.game.shortPath)",ok:account == nil ? "启动试玩" : "启动游戏") else { return }
        }
        let l = layout,p = prefs.forInstance(item.id),profile = account
        logs = [];consoleURL = nil
        loadingGame = true
        optionsVisible = false
        perform("准备 \(item.base)") { [self] report in
            defer { loadingGame = false }
            if !coreFailure.isEmpty {throw Issue(coreFailure)}
            if p.launchModDependencyCheck && item.loader != .vanilla {
                try await checkModsBeforeLaunch(item,report:report)
            }
            try Task.checkCancellation()
            let session:Session
            if let person = profile {
                report("验证微软账号",0)
                session = try await Microsoft.refresh(person)
                if let slot=prefs.accounts.firstIndex(where:{$0.id==person.id}),prefs.accounts[slot] != session.player {prefs.accounts[slot]=session.player}
                syncPortrait(from:session.skin,force:true)
            } else { session = .demo(name:p.loginLegacyName.first ?? "Player") }
            if p.autoHistory && item.origin == .owned {
                report("正在创建还原点",0)
                _ = try await EnvironmentList.request(item,layout:l,action:"auto",limit:p.historyLimit)
            }
            try Task.checkCancellation()
            let spec = try await Launch.prepare(item,layout:l,prefs:p,session:session,world:world,report:report)
            var started = false
            defer {if !started {try? fs.removeItem(at:spec.scratch)}}
            try Task.checkCancellation()
            let client = try GameProcess(spec)
            try client.run(line:{ [weak self] str in
                Task { @MainActor [weak self] in
                    guard let self = self else { return }
                    self.logs.append(str)
                    if self.logs.count > 600 { self.logs.removeFirst(100) }
                }
            },ended:{ [weak self] result in
                Task { @MainActor [weak self] in self?.finished(result) }
            })
            started = true
            stopRequested = false
            runningInstance = item;launchDate = Date()
            process = client;consoleURL = spec.log;playing = item.title;prefs.lastPlayed[item.id] = Date()
            music.game(true,mode:p.musicMode)
            prefs.launchCount += 1
            showLog = p.launchShowLog
            if p.closeOnLaunch { NSApp.keyWindow?.miniaturize(nil) }
            return "已运行 \(item.title) · Java \(item.java)"
        }
    }
    func finished(_ result:ExitReport) {
        music.game(false,mode:prefs.musicMode)
        playing = nil;process = nil; loadRecent()
        let abnormal = result.code != 0 && !stopRequested
        let message = stopRequested ? "已停止游戏" : result.diagnosis
        logs.append(message)
        if abnormal { change(.console) }
        if prefs.forInstance(current?.id).closeOnLaunch || abnormal { NSApp.windows.first(where:{$0.canBecomeMain})?.deminiaturize(nil) }
        notify(message,error:abnormal)
        if let runningInstance,result.code == 0,!stopRequested {backupWorldsAfterExit(runningInstance,started:launchDate)}
        runningInstance = nil
    }
    func stop() {
        guard inGame,confirm("结束游戏进程？","可能会丢失未保存的进度。建议先从游戏菜单正常退出。",ok:"结束游戏") else { return }
        stopRequested = true;process?.stop()
    }
    func openPrism(instance:String? = nil,archive:URL? = nil) {
        guard let app = NSWorkspace.shared.urlForApplication(withBundleIdentifier:"org.prismlauncher.PrismLauncher") else {
            if confirm("未找到 Prism Launcher","Prism 是可选的外部启动器。打开其官网了解安装方式？",ok:"打开官网") { openLink("https://prismlauncher.org/download/mac/") }
            return
        }
        let options = NSWorkspace.OpenConfiguration()
        if let instance = instance { options.arguments = ["--launch",instance];options.createsNewApplicationInstance = true }
        if let archive = archive { options.arguments = ["--import",archive.path];options.createsNewApplicationInstance = true }
        NSWorkspace.shared.openApplication(at:app,configuration:options) { [weak self] _,error in
            Task { @MainActor in if let e = error { self?.notify(localError(e),error:true) } }
        }
    }
}


extension Desk {
    func refreshContent(clear:Bool = true) {
        guard !preview else { return }
        let stamp = UUID()
        contentToken = stamp
        resourceProblem = ""
        if clear { updates.removeAll() }
        guard let item = current else { resources = [];isLoadingResources = false;return }
        let kind = contentKind
        if resources.first?.kind != kind { resources.removeAll() }
        isLoadingResources = true
        Task {
            do {
                let rows = try await Task.detached(priority:.userInitiated) {
                    try Resources.check(Resources.scan(item.game,kind:kind),loader:item.loader)
                }.value
                guard stamp == contentToken,current?.id == item.id,kind == contentKind else { return }
                resources = rows;isLoadingResources = false
            } catch {
                guard stamp == contentToken else { return }
                resources = [];isLoadingResources = false;resourceProblem = localError(error)
            }
        }
    }
    func lock(_ items:[Resource],enabled:Bool) {
        guard canChange,let target = current else { return }
        orReport {
            try Resources.lock(items,game:target.game,enabled:enabled)
            notify(enabled ? "已锁定所选资源，更新将跳过它们" : "已解锁所选资源")
            refreshContent(clear:false)
        }
    }
    func toggle(_ item:Resource) {
        guard canChange,let target = current else { return }
        orReport {
            try Resources.toggle(item,game:target.game)
            refreshContent(clear:false)
        }
    }
    func rename(_ item:Resource,name:String) {
        guard canChange,let target = current else { return }
        orReport {
            try Resources.rename(item,game:target.game,name:name)
            refreshContent()
        }
    }
    func importFiles() {
        guard canChange,let item = current else { return }
        let kind = contentKind
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.title = "添加\(kind.rawValue)到 \(item.name)"
        if let type = UTType(filenameExtension:kind.ext) { panel.allowedContentTypes = [type] }
        if panel.runModal() == .OK {
            let files = panel.urls
            perform("检查本地资源") { [self] _ in
                try await Task.detached { try Resources.importFiles(files,game:item.game,kind:kind) }.value
                refreshContent()
                return "已导入 \(files.count) 个文件"
            }
        }
    }
    func checkUpdates() {
        guard canChange,let item = current else { return }
        guard confirm("检查兼容更新？","将向 Modrinth 发送未锁定且已启用文件的 SHA-512 指纹、游戏版本和加载器类型。文件内容和路径留在本机。",ok:"检查更新") else { return }
        let list = resources,kind = contentKind
        perform("检查更新") { [self] report in
            let changes = try await Modrinth.updates(list,entry:item,kind:kind,report:report)
            if current?.id == item.id && kind == contentKind { updates = changes }
            return changes.isEmpty ? "未发现可用的兼容更新" : "发现 \(changes.count) 项更新"
        }
    }
    func updatePlan(_ items:[Resource]) {
        guard let item = current else { return }
        let changes = items.filter{!$0.locked && !$0.disabled}.compactMap{updates[$0.id]}
        if changes.isEmpty { notify("所选资源暂无可用更新");return }
        let warning = changes.contains{!$0.package.dependencies.isEmpty} ? ["部分项目声明了前置。更新已有文件后请检查模组依赖。"] : []
        dialog = .changes(ContentPlan(target:item,kind:contentKind,changes:changes,warnings:warning))
    }
    func requestInstall(_ hit:ProjectHit) {
        guard canChange,let item = current else { return }
        perform("匹配兼容版本") { [self] report in
            let plan = try await Modrinth.plan(hit,entry:item,report:report)
            dialog = .changes(plan)
            return nil
        }
    }
    func applyPlan(_ plan:ContentPlan) {
        guard canChange,current?.id == plan.target.id else { return }
        perform("准备安装") { [self] report in
            try await plan.apply(layout:layout,report:report)
            contentKind = plan.kind
            online = false
            openInstance(plan.kind == .mod ? "ItemMod":plan.kind == .pack ? "ItemResourcePacks":"ItemShaderPacks")
            return "已安装 \(plan.changes.count) 项资源"
        }
    }
    func refreshWorlds() {
        guard !preview else { return }
        let stamp = UUID()
        worldsToken = stamp
        guard let target = current else { worldList = [];worldLoading = false;return }
        worldLoading = true
        let backup = backups, l = layout
        Task {
            let list = await Task.detached { World.list(target,layout:l,backup:backup) }.value
            guard stamp == worldsToken, current?.id == target.id else { return }
            worldList = list;worldLoading = false
        }
    }
    func copyWorld(_ world:World) {
        guard canChange,let target = current else { return }
        let l = layout,title = world.backup ? "恢复为新存档" : "备份存档"
        let message = world.backup ? "会在当前实例的 saves 里新建一个带时间戳的副本，保留原世界。" : "请先退出该世界。备份将保存在PCLLF的备份目录中。"
        guard confirm("\(title) · \(world.name)",message,ok:title) else { return }
        perform(title) { [self] report in
            let task = Task.detached(priority:.userInitiated) { try world.copy(target,layout:l,report:report) }
            let path = try await withTaskCancellationHandler(operation:{try await task.value},onCancel:{task.cancel()})
            backups = !world.backup
            refreshWorlds()
            return "已保存副本 · \(path.leaf)"
        }
    }
}


extension Desk {
    func choosePack() {
        guard canChange else { return }
        let dialog = NSOpenPanel()
        dialog.title = "选择 Modrinth 整合包"
        if let type = UTType(filenameExtension:"mrpack") {dialog.allowedContentTypes = [type]}
        if dialog.runModal() == .OK,let url = dialog.url { loadPack(url) }
    }
    func loadPack(_ url:URL) {
        guard url.isFileURL,url.pathExtension.lowercased() == "mrpack",!preview,canChange else { return }
        guard prefs.isolation else {notify("请先在设置的目录页开启版本隔离。",error:true);return}
        perform("检查整合包") { [self] _ in
            let pack = try await Task.detached {try PackPreview.inspect(url)}.value
            try Task.checkCancellation()
            dialog = .pack(pack)
            return nil
        }
    }
    func installPack(_ pack:PackPreview) {
        let p = prefs,l = installLayout
        perform("安装整合包") { [self] report in
            let id = try await pack.install(l,prefs:p,report:report)
            prefs.installedInstances.insert(id)
            prefs.instanceIsolation[id] = true
            rescan(prefer:id);change(.home)
            return "已安装整合包 \(pack.name)"
        }
    }
    func export(_ entry:Instance) {
        let alert = NSAlert()
        alert.messageText = "导出 \(entry.name) 到 Prism"
        alert.informativeText = "创建可导入的本地实例 ZIP。默认只含版本与加载器信息。可选附带主目录中已启用的模组 JAR、资源包 ZIP 和光影包 ZIP，请自行确认资源的使用许可。不会包含游戏本体、存档、账号、服务器或配置。"
        let check = NSButton(checkboxWithTitle:"附带本机资源，仅供个人迁移",target:nil,action:nil)
        alert.accessoryView = check
        alert.addButton(withTitle:"导出")
        alert.addButton(withTitle:"取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let assets = check.state == .on
        let l = layout
        perform("导出 Prism 实例") { [self] report in
            let task = Task.detached(priority:.userInitiated){try PrismExport.write(entry,layout:l,resources:assets,report:report)}
            let result = try await withTaskCancellationHandler(operation:{try await task.value},onCancel:{task.cancel()})
            if NSWorkspace.shared.urlForApplication(withBundleIdentifier:"org.prismlauncher.PrismLauncher") != nil && confirm("实例已导出","现在用本机的 Prism Launcher 打开导入界面？取消后将在 Finder 中显示文件。",ok:"打开 Prism") {
                openPrism(archive:result)
            } else { reveal(result) }
            return "已导出到PCLLF的 exports 目录"
        }
    }
}


extension Desk {
    func trashInstance(_ entry:Instance) {
        guard canChange,entry.origin == .owned,entry.root.standardizedFileURL.path == layout.game.standardizedFileURL.path else {return}
        let isolated = entry.versionFolder.standardizedFileURL.path == entry.game.standardizedFileURL.path
        let consequence = isolated ? "独立的模组、配置和世界存档也在该文件夹中，请先备份重要文件。" : "此前使用版本隔离时保存在版本文件夹里的内容也会移入废纸篓。共用游戏目录将保留。"
        let alert = NSAlert()
        alert.messageText = "将 \(entry.name) 移到废纸篓？"
        alert.informativeText = consequence + "\n" + entry.versionFolder.shortPath
        alert.alertStyle = .warning
        alert.addButton(withTitle:"取消")
        alert.addButton(withTitle:"移到废纸篓")
        guard alert.runModal() == .alertSecondButtonReturn else {return}
        orReport {
            guard safeName(entry.name),!entry.name.hasPrefix(".") else {throw Issue("实例名称无效。")}
            let target = try layout.game.confined("versions/" + entry.name)
            guard target.folder,target.path == entry.versionFolder.path,target.inside(layout.game.plus("versions")) else {throw Issue("实例目录已变更。")}
            try fs.trashItem(at:target,resultingItemURL:nil)
            prefs.instanceIsolation[entry.id] = nil
            prefs.installedInstances.remove(entry.id)
            prefs.favorites.remove(entry.id)
            prefs.lastPlayed.removeValue(forKey:entry.id)
            rescan()
            change(.library)
            notify("实例已移至废纸篓")
        }
    }
    func trashResource(_ resource:Resource) {
        guard canChange,let entry = current else { return }
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "将 \(resource.file.leaf) 移到废纸篓？"
        alert.informativeText = "此操作只影响当前文件或资源文件夹。更新锁不会阻止手动移除。\n" + resource.file.shortPath
        alert.addButton(withTitle:"取消")
        alert.addButton(withTitle:"移到废纸篓")
        guard alert.runModal() == .alertSecondButtonReturn else {return}
        orReport {
            try resource.validate(entry.game)
            var locks = try LockStore(entry.game)
            try fs.trashItem(at:resource.file,resultingItemURL:nil)
            defer {refreshContent()}
            if locks.contains(resource.lockKey) {try locks.set([resource.lockKey],false)}
            notify("已移至废纸篓")
        }
    }
}

