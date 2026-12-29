// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import Darwin

@MainActor final class WorkbenchStore: ObservableObject {
    let storage:ProfileStorage
    let musicPlayer = BackgroundMusicPlayer()
    let externalAccounts:ExternalAccountService
    @Published private(set) var accounts = AccountService()
    let preview:Bool
    @Published var nav = Navigation()
    @Published var showHiddenNavigation = false
    @Published var guidePaused = false
    @Published var helpQuery:String?
    @Published var homeRefresh = 0
    @Published var lobbyPage:LobbySection = .create
    let lobby = LobbyController()
    let updateCenter = UpdateCenter()
    let assistant:DesktopAssistant
    @Published var updatingApplication = false
    let downloadHistory = DownloadHistory()
    @Published var favoriteCategory:ContentType = .mod
    @Published var favoriteFolder = ""
    @Published var lastRun:GameRunRecord?
    @Published var exportingLog = false
    @Published private(set) var failedTasks:[WorkItem] = []
    @Published private(set) var gamePID:Int32?
    @Published private(set) var gameReady = false
    @Published private(set) var stopRequested = false
    @Published private(set) var launchFailed = false
    @Published private(set) var launchAccount:GameAccount?
    weak var launcherWindow:NSWindow?
    private lazy var logWindow = GameLogWindow()
    private var outputSize = 0
    private var observation = LaunchObservation()
    private var returnAfterTasks = false
    var launching:Bool {work?.kind == .launch}
    var taskManagerActive:Bool {nav.page == .tools(.tasks)}
    var hasTaskButton:Bool {work != nil || !failedTasks.isEmpty}
    func showLauncher() {
        guard let launcherWindow else {return}
        if launcherWindow.isMiniaturized {launcherWindow.deminiaturize(nil)}
        launcherWindow.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps:true)
    }
    func openGameLog() {
        guard !preview else {return}
        if running == nil && !launching && output.isEmpty {nav.visit(.tools(.console));return}
        logWindow.show(store:self)
    }
    func closeGameLog() {logWindow.close()}
    func openTaskManager() {
        guard !taskManagerActive else {return}
        returnAfterTasks = hasTaskButton
        nav.push(.tools(.tasks))
    }
    func dismissFailedTask(_ id:UUID) {
        failedTasks.removeAll{$0.id == id}
        returnFromTasksIfFinished()
    }
    private func returnFromTasksIfFinished() {
        guard !hasTaskButton else {return}
        defer {returnAfterTasks = false}
        if returnAfterTasks && taskManagerActive && nav.canGoBack && !nav.accountsVisible {nav.back()}
    }
    @Published var accountMode:AccountMode = .microsoft
    @Published var skinLibraryOpen = false
    @Published var appearanceRevision = 0
    @Published var panel:Panel?
    @Published var settings:Preferences {
        didSet {
            if settings.language != oldValue.language {NativeText.use(settings.language)}
            if settings.communitySource != oldValue.communitySource {CommunitySource.use(settings.communitySource)}
            guard !preview, settings != oldValue, writable else {return}
            do {try storage.save(settings)}
            catch {failure = Message(text:"无法保存偏好设置。请检查应用数据目录的写入权限。")}
        }
    }
    @Published private(set) var scan = Scan()
    @Published private(set) var scanning = false
    @Published private(set) var rootError:String?
    @Published private(set) var readingAccounts = false
    @Published private(set) var players:[GameAccount] = []
    @Published private(set) var loginCode:AccountDeviceCode?
    @Published private(set) var authorizing = false
    @Published private(set) var jobs:[WorkItem] = []
    var work:WorkItem? {jobs.first(where:{!$0.queued}) ?? jobs.first}
    var totalFraction:Double {jobs.isEmpty ? 1 : jobs.reduce(0){$0+$1.fraction}/Double(jobs.count)}
    var exclusiveBusy:Bool {updatingApplication || running != nil || jobs.contains{$0.kind != .transfer}}
    var transferLimit:Int {min(6,max(1,settings.parallelTransfers ?? 3))}
    func isDownloading(_ key:String) -> Bool {jobs.contains{$0.key == key}}
    func job(_ id:UUID)->WorkItem? {jobs.first{$0.id == id}}
    var currentMetrics:TransferMetrics? {
        let live = jobs.filter{!$0.queued}
        let now = ProcessInfo.processInfo.systemUptime
        return live.isEmpty ? nil:.aggregate(live.map{$0.currentMetrics(at:now)})
    }
    @Published private(set) var running:String?
    @Published private(set) var revision = 0
    @Published private(set) var taskHistory:[String] = []
    @Published private(set) var output:[String] = []
    @Published private(set) var notification:Message?
    @Published var failure:Message?
    private var workers:[UUID:Task<Void,Never>] = [:]
    private typealias OperationBody = @MainActor (@escaping ProgressUpdate) async throws -> String
    private var pending:[UUID:OperationBody] = [:]
    private var scanTask:Task<Void,Never>?
    private var noticeTask:Task<Void,Never>?
    private(set) var writable = true
    @Published var settingsRevision = 0
    private var started = false
    private let game = GameProcess()
    private var protectedGame:ProtectedGame?
    private var launchClock:LaunchClock?

    init(storage:ProfileStorage = ProfileStorage(),service:AccountService? = nil,preview:Bool = false,externalAccounts:ExternalAccountService = ExternalAccountService()) {
        self.externalAccounts = externalAccounts
        self.storage = storage
        self.assistant = DesktopAssistant(storage:storage)
        self.preview = preview
        if !preview {lastRun = storage.previousRun()}
        do {settings = try storage.load()}
        catch {
            settings = Preferences()
            writable = false
            failure = Message(text:"工作台配置无法读取，已保留原文件。此会话使用临时设置。")
        }
        NativeText.use(settings.language)
        CommunitySource.use(settings.communitySource)
        if let service {accounts = service}
        else if AccountService.supportsCustomClient, let id = settings.microsoftClientID,UUID(uuidString:id) != nil {
            accounts = AccountService(clientID:id)
        }
    }
    func useClient(_ id:String) {
        guard AccountService.supportsCustomClient,!readingAccounts,!locked,!preview else {return}
        let text = id.trimmingCharacters(in:.whitespacesAndNewlines)
        guard text.isEmpty || UUID(uuidString:text) != nil else {
            failure = Message(text:"请输入有效的 Microsoft 公开应用 ID。");return
        }
        let value = text.isEmpty ? nil:text.lowercased()
        guard value != settings.microsoftClientID else {return}
        var updated = settings
        updated.microsoftClientID = value
        updated.playerID = GameAccount.demo.id
        settings = updated
        accounts = AccountService(clientID:value)
        players = []
        loadAccounts()
        show(value == nil ? "已清除应用 ID":"已更新 Microsoft 登录配置")
    }
    var root:URL {
        settings.gameRoot.isEmpty ? storage.defaultRoot : URL(fileURLWithPath:settings.gameRoot,isDirectory:true)
    }
    func accountID(for instance:String?) -> String {
        if let instance,let pinned = settings.overrides[key(instance)]?.playerID {return pinned}
        return settings.playerID
    }
    var currentPlayerID:String {accountID(for:current?.id)}
    var workspacePlayerID:String {accountID(for:nav.accountTarget ?? current?.id)}
    func resolvePlayer(_ id:String)->GameAccount? {
        players.first(where:{$0.id == id}) ?? offlineChoices.first(where:{$0.id == id}) ?? externalPlayer(id)
    }
    var player:GameAccount {resolvePlayer(currentPlayerID) ?? .demo}
    var needsAccount:Bool {player.id != currentPlayerID}
    func pinPlayer(_ id:String?,to instance:String) {
        let path = key(instance)
        var options = settings.overrides[path] ?? InstanceSettings()
        options.playerID = id
        settings.overrides[path] = options == InstanceSettings() ? nil:options
    }
    func usePlayer(_ id:String) {
        if let target = nav.accountTarget {
            pinPlayer(id,to:target)
            nav.accountsVisible = false
        } else if let current, settings.overrides[key(current.id)]?.playerID != nil {
            pinPlayer(id,to:current.id)
        } else {settings.playerID = id}
    }
    var current:Instance? {scan.instances.first{$0.id == settings.selected[settings.directoryKey(root)]}}
    var locked:Bool {updatingApplication || work != nil || running != nil}
    var homeAction:HomeAction {
        if launching {return .launching}
        if running != nil {return .running}
        if work != nil {return .progress}
        if scanning || (readingAccounts && needsAccount) {return .scan}
        if rootError != nil {return .storage}
        guard let current else {return scan.instances.isEmpty ? .install : .choose}
        if !current.ready {return current.needsJava ? .java : .manage}
        return needsAccount ? .account:.play
    }
    func key(_ id:String) -> String {settings.instanceKey(id,in:root)}
    func folder(_ id:String) -> URL {root.appendingPathComponent("versions").appendingPathComponent(id)}
    func isFavorite(_ item:Instance) -> Bool {settings.favorites.contains(key(item.id))}
    func toggleFavorite(_ item:Instance) {
        if isFavorite(item) {settings.favorites.remove(key(item.id))}
        else {settings.favorites.insert(key(item.id))}
    }
    func toggleProject(_ project:Project) {
        if settings.projects.contains(where:{$0.id == project.id}) {settings.projects.removeAll{$0.id == project.id}}
        else {settings.projects.append(project)}
    }
    func dismissNotice() {noticeTask?.cancel();notification = nil}
    func show(_ message:String) {
        noticeTask?.cancel()
        notification = Message(text:message)
        noticeTask = Task { [weak self] in
            try? await Task.sleep(for:.seconds(4))
            if !Task.isCancelled {self?.notification = nil}
        }
    }
    func start() {
        guard !started,!preview else {return}
        started = true
        do {
            for folder in [storage.defaultRoot,storage.runtime] {
                try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
            }
        }
        catch {failure = Message(text:error.localizedDescription)}
        refresh()
        loadAccounts()
        #if !WORKBENCH_CHECKS
        if settings.guide == nil && !FileManager.default.fileExists(atPath:storage.file.path) {
            goGuide(.offer)
        } else if let guide=settings.guide,guide.pending {
            goGuide(guide.step,index:guide.position)
        }
        if settings.updates?.automatic != false {updateCenter.check(self,automatic:true)}
        #endif
    }
    private func loadAccounts() {
        readingAccounts = true
        Task {
            defer {readingAccounts = false}
            do {
                players = try await accounts.accounts()
                if needsAccount {openAccounts(currentPlayerID.hasPrefix("external:") ? .external:.microsoft)}
            }
            catch {failure = Message(text:error.localizedDescription)}
        }
    }
    func refresh(select preferred:String? = nil) {
        guard !preview else {return}
        scanTask?.cancel()
        let path = root.path
        let selection = settings.directoryKey(root)
        let prefix = selection + "/"
        var custom:[String:String] = [:]
        for (key,value) in settings.overrides where key.hasPrefix(prefix) {
            if let java = value.java {custom[String(key.dropFirst(prefix.count))] = java}
        }
        var query:Parameters = ["root":path,"java":settings.defaultJava,"javaByInstance":custom,"gameVolume":settings.gameVolume ?? ""]
        settings.attachJava(to:&query)
        scanning = true
        scanTask = Task {
            do {
                let result:Scan = try await Core.call(.scan,query)
                guard !Task.isCancelled,selection == settings.directoryKey(root) else {return}
                scan = result
                rootError = nil
                let candidate = preferred ?? settings.selected[selection]
                if let candidate,result.instances.contains(where:{$0.id == candidate}) {settings.selected[selection] = candidate}
                else {settings.selected[selection] = result.instances.first(where:{$0.ready})?.id ?? result.instances.first?.id}
                revision += 1
            } catch {
                guard !Task.isCancelled else {return}
                scan = Scan()
                rootError = error.localizedDescription
                failure = Message(text:error.localizedDescription)
            }
            scanning = false
        }
    }
    func changeRoot(_ path:String) {
        guard !locked else {return}
        guard path.isEmpty || path.hasPrefix("/") else {
            failure = Message(text:"请选择 Mac 上的绝对路径。");return
        }
        var updated = settings
        updated.gameRoot = path
        updated.gameVolume = path.isEmpty ? nil:try? URL(fileURLWithPath:path).resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString
        if updated.gameRoot != settings.gameRoot || updated.gameVolume != settings.gameVolume {
            nav.visit(nav.page == .library ? .library:.settings(.storage))
        }
        settings = updated
        scan = Scan()
        refresh()
    }
    func choose(_ item:Instance) {
        guard !locked else {return}
        settings.selected[settings.directoryKey(root)] = item.id
        nav.visit(.home)
    }
    func startButton() {
        switch homeAction {
        case .scan:return
        case .install:nav.visit(.download(.game))
        case .choose:nav.push(.library)
        case .java:
            if let item = current,settings.overrides[key(item.id)]?.java?.isEmpty == false {
                nav.push(.instance(item.id,.java))
            } else {nav.push(.settings(.java))}
        case .account:openAccounts(currentPlayerID.hasPrefix("external:") ? .external:.microsoft)
        case .storage:nav.visit(.settings(.storage))
        case .manage:if let item = current {nav.push(.instance(item.id,.overview))}
        case .play:launch()
        case .launching:cancel()
        case .progress:openTaskManager()
        case .running:openGameLog()
        }
    }

    // A game, repair or local edit owns the workbench exclusively. Transfers
    // have separate child processes and can share a volume. A dependency group
    // must finish before another writer changes the same instance's mods.
    func resourcesChanged() {revision += 1}
    @discardableResult
    func perform(_ title:String,cancellable:Bool = true,kind:WorkItem.Kind = .operation,steps:[String] = [],
                 key:String? = nil,scope:String? = nil,writesGroup:Bool = false,
                 _ action:@escaping @MainActor (@escaping ProgressUpdate) async throws -> String) -> UUID? {
        guard kind == .transfer ? !exclusiveBusy : !locked else {show("请等待当前操作或游戏结束。");return nil}
        if let key,isDownloading(key) {show("该下载已在任务列表中。");return nil}
        var item = WorkItem(title:title,canCancel:cancellable,kind:kind,steps:steps)
        item.key = key
        item.scope = scope
        item.writesGroup = writesGroup
        item.queued = true
        pending[item.id] = action
        jobs.append(item)
        schedule()
        return item.id
    }
    func schedule() {
        for i in jobs.indices where workers.count < transferLimit && jobs[i].queued {
            let next = jobs[i]
            if let scope = next.scope, jobs[..<i].contains(where:{
                $0.scope == scope && (next.writesGroup || $0.writesGroup)
            }) {continue}
            guard let action = pending.removeValue(forKey:next.id) else {continue}
            jobs[i].queued = false
            startJob(jobs[i],action)
        }
    }
    private func startJob(_ item:WorkItem,_ action:@escaping OperationBody) {
        let id = item.id
        let report:ProgressUpdate = { [weak self] name,value in
            Task { @MainActor in self?.advance(name,value,job:id) }
        }
        let sample:@Sendable (TransferMetrics)->Void = { [weak self] metrics in
            Task { @MainActor in
                guard let self,let index = self.jobs.firstIndex(where:{$0.id == id && !$0.stopping}) else {return}
                self.jobs[index].apply(metrics)
            }
        }
        workers[id] = Task {
            defer {
                jobs.removeAll{$0.id == id}
                workers.removeValue(forKey:id)
                if item.kind != .transfer {loginCode = nil;authorizing = false}
                if item.kind == .launch {launchAccount = nil}
                schedule()
                returnFromTasksIfFinished()
            }
            do {
                try Task.checkCancellation()
                if settings.debugDelay==true && item.canCancel {
                    try await Task.sleep(for:.milliseconds(Int.random(in:200...650)))
                }
                let message = try await TaskSignals.$transfers.withValue(settings.transfers ?? TransferPreferences()) {
                    try await TaskSignals.$sample.withValue(sample) {try await action(report)}
                }
                recordTask(message)
                show(message)
            } catch is CancellationError {
                recordTask(item.title+" · 已取消")
                if item.kind == .launch {finishLaunchFailure("启动已取消。",cancelled:true)}
                show(item.kind == .launch ? "已取消启动！":"已取消"+item.title)
            } catch {
                let text = error.localizedDescription
                if item.kind == .launch {finishLaunchFailure("启动失败："+text,cancelled:false)}
                recordTask(item.title+" · "+text)
                if var failed = job(id) {
                    failed.fail(text)
                    failedTasks.insert(failed,at:0)
                    if failedTasks.count > 20 {failedTasks.removeLast()}
                }
                if !taskManagerActive {failure = Message(text:text)}
            }
        }
    }
    private func recordTask(_ text:String) {
        taskHistory.insert(text,at:0)
        if taskHistory.count > 40 {taskHistory.removeLast()}
    }
    private func advance(_ name:String,_ fraction:Double,detail:String = "",job id:UUID? = nil) {
        let target = id ?? work?.id
        guard let i = jobs.firstIndex(where:{$0.id == target && !$0.stopping}) else {return}
        var item = jobs[i]
        if item.kind == .launch && fraction < item.fraction {return}
        let prior = item.currentStage
        item.advance(name,fraction,detail:detail)
        jobs[i] = item
        if item.kind == .launch && prior != item.currentStage {
            if let detail=launchClock?.finish(item.currentStage) {appendOutput(detail)}
            appendOutput("[PCL] "+item.currentStage)
        }
    }
    func cancel(_ id:UUID? = nil) {
        let selected = id ?? work?.id
        guard let i = jobs.firstIndex(where:{$0.id == selected && $0.canCancel && !$0.stopping}) else {return}
        let item = jobs[i]
        if item.queued {
            pending.removeValue(forKey:item.id)
            jobs.remove(at:i)
            recordTask(item.title+" · 已取消")
            schedule()
            returnFromTasksIfFinished()
            return
        }
        jobs[i].stopping = true
        if item.kind == .launch && running != nil {stopGame()}
        workers[item.id]?.cancel()
    }
    func signIn() {
        guard !locked else {return}
        authorizing = true
        perform("登录 Microsoft") { [self] _ in
            let account = try await accounts.signIn { [weak self] in self?.loginCode = $0 }
            players.removeAll{$0.id == account.id}
            players.append(account)
            usePlayer(account.id)
            accountMode = .microsoft
            return "已登录 "+account.name
        }
    }
    func removePlayer(_ account:GameAccount) {
        perform("移除账号",cancellable:false) { [self] _ in
            try await accounts.remove(account)
            players.removeAll{$0.id == account.id}
            if settings.playerID == account.id {settings.playerID = GameAccount.demo.id}
            return "已移除 "+account.name
        }
    }
    func install(_ release:GameRelease, loader:Loader, version:String, name:String, acceptInstaller:Bool,fabricApi:String? = nil,optiFine:String? = nil,optiFabric:OptiFabricChoice? = nil) {
        var input:Parameters = ["root":root.path,"id":release.id,"loader":loader.key,"name":name,"gameVolume":settings.gameVolume ?? "",
                                "java":settings.defaultJava,"acceptInstaller":(loader.requiresInstaller || optiFine != nil) && acceptInstaller]
        input["acceptLegacy"] = LegacyVersion.java8(release.id) && acceptInstaller
        if let optiFine {input["optiFine"] = optiFine}
        optiFabric?.attach(to:&input)
        if !version.isEmpty {input["loaderVersion"] = version}
        if let fabricApi,!fabricApi.isEmpty {input["fabricApi"] = fabricApi}
        settings.attachJava(to:&input)
        let params = input
        if case .install = nav.page {nav.back()}
        perform("安装 "+name,kind:.transfer,key:"instance:"+name.lowercased()) { [self] update in
            let result:PublishedFile = try await Core.call(.install,params,report:update)
            settings.overrides[key(result.id)] = settings.initialOptions(loader:loader,snapshot:release.type != "release",
                installsMods:fabricApi?.isEmpty == false || (loader != .vanilla && optiFine?.isEmpty == false))
            let select = settings.autoSelect != false || current == nil
            refresh(select:select ? result.id:nil)
            return (select ? "安装完成，已选中 ":"安装完成 · ")+result.id
        }
    }
    func downloadJava(_ major:Int) {
        let path = storage.runtime.path
        perform("下载 Java \(major)",kind:.transfer,key:"java:"+String(major)) { [self] update in
            let location:JavaLocation = try await Core.call(.runtime,["root":path,"major":major],report:update)
            settings.javaHidden?.remove(location.path)
            refresh()
            return "Java \(major) 已安装"
        }
    }
    func installProject(_ project:Project,for item:Instance,revision fileID:String,fillDependencies:Bool = false) {
        let input:Parameters = ["root":root.path,"gameVolume":settings.gameVolume ?? "","id":item.id,"shared":isShared(item.id),"project":project.id,"kind":project.kind,
                                "loader":item.loader,"version":item.version,"revision":fileID,
                                "approved":fillDependencies,"useCurseForge":fillDependencies]
        let request = project.namingInput(input,settings:settings)
        perform("下载 "+project.title,kind:.transfer,key:"resource:"+resourceScope(item.id)+"/"+project.id,scope:resourceScope(item.id),writesGroup:fillDependencies) { [self] update in
            let file:PublishedFile = try await Core.call(fillDependencies ? .completeDependencies:.resource,request,report:update)
            revision += 1
            return "已安装到 \(item.id) · \(file.id)"+(file.warning.map{$0.isEmpty ? "":"\n"+$0} ?? "")
        }
    }
    func manage(_ operation:Operation, item:Instance, extra:Parameters = [:]) {
        let names:[Operation:String] = [.repair:"修复文件",.restore:"恢复为新世界",.backup:"备份世界",.toggle:"更新模组状态"]
        guard let title = names[operation] else {return}
        var input = extra
        input["root"] = root.path
        input["gameVolume"] = settings.gameVolume ?? ""
        input["id"] = item.id
        input["shared"] = isShared(item.id)
        settings.attachJava(to:&input)
        let request = withProtection(input,for:item.id)
        perform(title,cancellable:operation != .toggle,kind:.operation) { [self] update in
            let _:PublishedFile = try await Core.call(operation,request,report:update)
            if operation == .repair {refresh()} else {revision += 1}
            return title+"完成"
        }
    }
    func saveServer(_ name:String,_ address:String) async throws {
        let value:ServerAddress = try await Core.call(.server,["address":address])
        guard !settings.servers.contains(where:{$0.address == value.address}) else {throw WorkbenchError("此服务器已保存。")}
        settings.servers.append(SavedServer(name:name.isEmpty ? value.address : name,address:value.address))
        panel = nil
    }
    private func memory(_ item:Instance) async throws -> Int {
        let limit = Preferences.memoryLimit
        let configured = settings.overrides[key(item.id)]?.memory ?? settings.memory
        if configured > 0 {return max(1024,min(configured,limit))}
        let available = Preferences.availableGiB
        let budget:MemoryBudget = try await Core.call(.memory,["available":available,"max":limit])
        return budget.memory
    }
    func launch(server:String? = nil,world:String? = nil) {
        guard let item = current, item.ready,!scanning,!locked else {return}
        guard !needsAccount else {openAccounts(currentPlayerID.hasPrefix("external:") ? .external:.microsoft);return}
        let account = player
        if (server != nil || world != nil) && account.isDemo {openAccounts(.microsoft);return}
        let selection = settings
        let location = root
        let shared = isShared(item.id)
        let sessionInput = withProtection(["root":location.path,"gameVolume":selection.gameVolume ?? "","id":item.id],for:item.id)
        let check = selection.checkDependencies == true && item.loader != "原版"
        let fill = check && selection.fillDependencies == true
        let steps = ["预启动检查"] + (fill ? ["自动补全依赖"]:[]) + (check ? ["检查模组依赖"]:[]) +
            ["登录","分配内存","检查 Java 环境","校验客户端与支持库","获取启动参数","启动进程","等待游戏窗口出现","结束处理"]
        beginLaunch(item,account:account)
        perform("Minecraft 启动",kind:.launch,steps:steps) { [self] update in
            advance("预启动检查",0.025,detail:item.id)
            let advanced = try AdvancedLaunch.read(item:item,selection:selection,root:location,storage:storage)
            var protection = try await ProtectedGame.prepare(sessionInput)
            if protection.point != nil {appendOutput("[PCL] 已保存启动前的实例环境")}
            try Task.checkCancellation()
            if fill {
                advance("自动补全依赖",0.03)
                let result:PublishedFile = try await Core.call(.completeDependencies,["root":location.path,"id":item.id,"shared":shared,
                    "gameVolume":selection.gameVolume ?? "","approved":true,"useCurseForge":true]) {_,fraction in
                        update("自动补全依赖",0.03+min(1,max(0,fraction))*0.06)
                    }
                appendOutput("[PCL] "+result.id)
                revision += 1
            }
            if check {
                advance("检查模组依赖",0.10)
                let report:Dependents = try await Core.call(.dependencies,[
                    "root":location.path,"gameVolume":selection.gameVolume ?? "","id":item.id,"shared":shared])
                if !report.errors.isEmpty {
                    let details = report.errors.prefix(3).joined(separator:"\n")
                    throw WorkbenchError("发现 \(report.errors.count) 个依赖问题。请在「实例设置 → 模组」中检查。\n"+details)
                }
                try Task.checkCancellation()
            }
            let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("PCLLF."+UUID().uuidString)
            try FileManager.default.createDirectory(at:scratch,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
            var handedOff = false
            defer {if !handedOff {try? FileManager.default.removeItem(at:scratch)}}
            advance("登录",0.13,detail:account.methodTitle)
            let session:AccountSession
            let ram:Int
            if selection.fastLaunch==true {
                async let budget=memory(item)
                session=try await prepareLaunchAccount(account)
                advance("分配内存",0.23,detail:"并行准备")
                ram=try await budget
            } else {
                session=try await prepareLaunchAccount(account)
                try Task.checkCancellation()
                advance("分配内存",0.23)
                ram=try await memory(item)
            }
            if let index = players.firstIndex(where:{$0.id == session.account.id}) {players[index] = session.account}
            try Task.checkCancellation()
            advance("检查 Java 环境",0.29)
            let size = selection.launchSize(for:launcherWindow)
            var params:Parameters = [
                "root":location.path,"gameVolume":selection.gameVolume ?? "","id":item.id,"shared":shared,"scratch":scratch.path,"java":selection.executable(item.id,in:location),
                "memory":ram,"width":Int(size.width.rounded()),"height":Int(size.height.rounded()),"demo":session.account.isDemo,
                "player":session.account.name,"uuid":session.account.gameUUID,"multiplayer":session.multiplayer,
                "chat":session.chat,"clientId":session.clientID,"xuid":session.xuid
            ]
            selection.attachJava(to:&params)
            try advanced.attach(to:&params,server:server,world:world)
            if let server {params["server"] = server}
            if let world {params["world"] = world}
            session.applyAccountFields(to:&params)
            let validated:LaunchPlan = try await Core.call(.launch,params) {title,fraction in
                update(fraction == 1 ? "获取启动参数":title,0.29 + 0.40*fraction)
            }
            try Task.checkCancellation()
            guard validated.scratch == scratch.path else {throw WorkbenchError("本次启动的临时目录不匹配。")}
            let plan = try await advanced.prepare(validated)
            try Task.checkCancellation()
            protection.personal = try await PersonalSyncRun.prepare(item:item,selection:selection,root:location,storage:storage)
            try Task.checkCancellation()
            appendOutput("[PCL] \(item.id) · Java \(item.java) · \(ram) MiB")
            try startGame(plan:plan,session:session,item:item,selection:selection,scratch:scratch)
            handedOff = true
            protectedGame = protection
            if let pid = gamePID {
                do {
                    let identifier = try await protection.track(pid)
                    if gamePID == pid {protectedGame?.session = identifier}
                } catch where !Task.isCancelled {
                    appendOutput("[PCL] 游戏会话登记失败，退出后仍将按设置备份存档。")
                }
            }
            try await completeLaunch(selection,windowTitle:advanced.windowTitle)
            return item.id+" 启动成功！"
        }
        if selection.openLog == true {openGameLog()}
    }

    private func startGame(plan:LaunchPlan,session:AccountSession,item:Instance,selection:Preferences,scratch:URL) throws {
        advance("启动进程",0.72)
        try game.start(plan:plan,session:session,onLine:{ [weak self] batch in
            self?.appendOutput(batch)
        },onExit:{ [weak self] code in
            try? FileManager.default.removeItem(at:scratch)
            self?.gameExited(code,selection:selection)
        },onObservation:{ [weak self] observation in
            self?.observeGame(observation)
        })
        session.attachSkinService(to:game.pid)
        running = item.id
        gamePID = game.pid
        advance("等待游戏窗口出现",0.77)
    }
    private func completeLaunch(_ selection:Preferences,windowTitle:String? = nil) async throws {
        try await waitForGame(windowTitle:windowTitle)
        try Task.checkCancellation()
        advance("结束处理",0.99)
        lastRun?.reachedWindow = true
        gameReady = true
        if let i = jobs.firstIndex(where:{$0.kind == .launch}) {jobs[i].canCancel = false}
        advance("结束处理",1)
        if let detail=launchClock?.finish("就绪") {appendOutput(detail)}
        launchClock=nil
        appendOutput("Minecraft 启动成功。")
        saveLastRun()
        selection.gameWindowChanged(running:true,launcher:launcherWindow)
    }

    private func beginLaunch(_ item:Instance,account:GameAccount) {
        closeGameLog()
        launchAccount = account
        launchClock = settings.launchTiming==true ? LaunchClock():nil
        launchFailed = false
        gameReady = false
        stopRequested = false
        observation = LaunchObservation()
        output = []
        outputSize = 0
        lastRun = GameRunRecord(id:item.id,folder:folder(item.id),version:item.version,volume:settings.gameVolume)
        lastRun?.shared = isShared(item.id)
        appendOutput("正在启动 "+item.id+" …")
        saveLastRun()
    }
    private func saveLastRun() {
        guard !preview,let lastRun else {return}
        do {try storage.saveRun(lastRun)}
        catch {appendOutput("[PCL] 无法保存上一次游戏运行记录。")}
    }
    private func appendOutput(_ batch:String) {
        let incoming = batch.split(separator:"\n",omittingEmptySubsequences:true).map(String.init)
        guard !incoming.isEmpty else {return}
        var next = output
        next.append(contentsOf:incoming)
        outputSize += incoming.reduce(0){$0+$1.utf8.count}
        var remove = 0
        while remove < next.count && (next.count-remove > 5000 || outputSize > 2*1024*1024) {
            outputSize -= next[remove].utf8.count
            remove += 1
        }
        if remove > 0 {next.removeFirst(remove)}
        output = next
    }
    private func observeGame(_ state:LaunchObservation) {
        let previous = observation.level
        observation = state
        if state.crashed && !stopRequested {lastRun?.crashed = true}
        guard launching,previous < state.level else {return}
        advance("等待游戏窗口出现",0.77 + state.fraction*0.22,detail:state.caption)
        appendOutput("[PCL] 日志 \(state.level)/5 · "+state.caption)
    }
    private func waitForGame(windowTitle:String? = nil) async throws {
        // Keep the launch task cancellable until there is a real signal from
        // the same child. Neither spawn nor a timer proves a successful launch.
        while let pid = gamePID {
            try Task.checkCancellation()
            if observation.crashed {throw WorkbenchError("游戏在启动时报告错误，请查看游戏日志。")}
            if game.isRunning {
                if observation.ready {return}
                let visible = await Task.detached(priority:.utility){LaunchObservation.hasWindow(pid:pid,windowTitle:windowTitle)}.value
                try Task.checkCancellation()
                if visible && gamePID == pid && game.isRunning && !observation.crashed {return}
            }
            try await Task.sleep(for:.milliseconds(260))
        }
        if stopRequested || Task.isCancelled {throw CancellationError()}
        throw WorkbenchError("游戏在窗口出现前退出，退出码 \(lastRun?.code ?? -1)。请查看游戏日志。")
    }
    private func finishLaunchFailure(_ message:String,cancelled:Bool) {
        if let detail=launchClock?.finish("启动中止") {appendOutput(detail)}
        launchClock=nil
        launchFailed = !cancelled
        if cancelled {lastRun?.manuallyStopped = true}
        if gamePID == nil {
            if lastRun?.ended == nil {lastRun?.ended = Date()}
            saveLastRun()
        } else if cancelled && !stopRequested {stopGame()}
        appendOutput(message)
    }
    private func gameExited(_ code:Int32,selection:Preferences) {
        let started = gameReady
        running = nil
        gamePID = nil
        gameReady = false
        lastRun?.finish(code)
        if !stopRequested && !started {lastRun?.crashed = true}
        if stopRequested {lastRun?.manuallyStopped = true;lastRun?.crashed = false}
        let record = protectedGame
        protectedGame = nil
        let normal = started && !stopRequested && code == 0 && lastRun?.crashed != true
        if let record {
            if jobs.isEmpty {
                perform(normal ? "游戏结束 · 保存环境与世界":"游戏结束 · 关闭会话",cancellable:false) { [self] update in
                    defer {resourcesChanged()}
                    return try await record.finish(normal:normal,report:update)
                }
            } else {
                // A child that exits during the launch task has no successful
                // session to mark healthy. Release only its recorded journal.
                Task { _ = try? await record.finish(normal:false,report:{_,_ in}) }
            }
        }
        selection.gameWindowChanged(running:false,launcher:launcherWindow,store:self)
        revision += 1
        appendOutput("游戏退出，代码 \(code)")
        saveLastRun()
        if started {
            show(stopRequested || code == 0 ? "游戏已退出":"游戏退出，代码 \(code)。可在「更多 → 日志」中查看详情。")
        }
    }
    func stopGame() {
        guard gamePID != nil,!stopRequested else {return}
        stopRequested = true
        lastRun?.manuallyStopped = true
        if let i = jobs.firstIndex(where:{$0.kind == .launch}) {jobs[i].stopping = true;workers[jobs[i].id]?.cancel()}
        game.stop()
    }
    #if WORKBENCH_CHECKS
    var previewSelectionCount = 0
    func runTestChild(_ plan:LaunchPlan,item:Instance) {
        let selection = settings
        beginLaunch(item,account:.demo)
        perform("Minecraft 启动",kind:.launch) { [self] _ in
            try startGame(plan:plan,session:.demo,item:item,selection:selection,scratch:URL(fileURLWithPath:plan.scratch))
            try await completeLaunch(selection)
            return "已启动"
        }
    }
    func previewTask(_ task:WorkItem?,failed:[WorkItem] = []) {
        guard preview else {return}
        jobs = task.map{[$0]} ?? []
        failedTasks = failed
        launchAccount = task?.kind == .launch ? player:nil
    }
    func previewJobs(_ items:[WorkItem]) {
        guard preview else {return}
        jobs = items
    }
    func previewLog(_ lines:[String],run:GameRunRecord?) {
        guard preview else {return}
        output = lines
        lastRun = run
        running = run?.ended == nil ? run?.id:nil
        gameReady = running != nil
        gamePID = running == nil ? nil:0
    }
    func sample(_ items:[Instance]) {
        scan = Scan(instances:items)
        settings.selected[settings.directoryKey(root)] = items.first?.id
    }
    #endif
}
