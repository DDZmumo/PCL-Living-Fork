// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import Darwin

@MainActor final class WorkbenchStore: ObservableObject {
    let storage:ProfileStorage
    @Published private(set) var accounts = AccountService()
    let preview:Bool
    @Published var nav = Navigation()
    @Published var lobbyPage:LobbySection = .create
    let downloadHistory = DownloadHistory()
    @Published var favoriteCategory:ContentType = .mod
    @Published var favoriteFolder = ""
    @Published var lastRun:GameRunRecord?
    @Published var accountMode:AccountMode = .microsoft
    @Published var skinLibraryOpen = false
    @Published var appearanceRevision = 0
    @Published var panel:Panel?
    @Published var settings:Preferences {
        didSet {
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
    @Published private(set) var work:WorkItem?
    @Published private(set) var running:String?
    @Published private(set) var revision = 0
    @Published private(set) var taskHistory:[String] = []
    @Published private(set) var output:[String] = []
    @Published private(set) var notification:Message?
    @Published var failure:Message?
    private var currentTask:Task<Void,Never>?
    private var scanTask:Task<Void,Never>?
    private var noticeTask:Task<Void,Never>?
    private var writable = true
    private var started = false
    private let game = GameProcess()

    init(storage:ProfileStorage = ProfileStorage(),service:AccountService? = nil,preview:Bool = false) {
        self.storage = storage
        self.preview = preview
        do {settings = try storage.load()}
        catch {
            settings = Preferences()
            writable = false
            failure = Message(text:"工作台配置无法读取，已保留原文件。此会话使用临时设置。")
        }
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
        players.first(where:{$0.id == id}) ?? offlineChoices.first(where:{$0.id == id})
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
    var locked:Bool {work != nil || running != nil}
    var homeAction:HomeAction {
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
    }
    private func loadAccounts() {
        readingAccounts = true
        Task {
            defer {readingAccounts = false}
            do {
                players = try await accounts.accounts()
                if needsAccount {openAccounts(.microsoft)}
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
        let query:Parameters = ["root":path,"java":settings.defaultJava,"javaByInstance":custom,"gameVolume":settings.gameVolume ?? ""]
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
        case .account:openAccounts(.microsoft)
        case .storage:nav.visit(.settings(.storage))
        case .manage:if let item = current {nav.push(.instance(item.id,.overview))}
        case .play:launch()
        case .progress:nav.visit(.tools(.tasks))
        case .running:nav.visit(.tools(.console))
        }
    }

    // Only one mutation or game session may own the current installation.
    // A task can finish from any page without hijacking subsequent navigation.
    func resourcesChanged() {revision += 1}
    func perform(_ title:String,cancellable:Bool = true,
                         _ action:@escaping @MainActor (@escaping ProgressUpdate) async throws -> String) {
        guard !locked else {show("请等待当前任务或游戏结束。");return}
        let task = WorkItem(title:title,canCancel:cancellable)
        work = task
        let report:ProgressUpdate = { [weak self] name,value in
            Task { @MainActor in
                guard var current = self?.work, current.id == task.id,!current.stopping else {return}
                current.title = name
                current.fraction = min(1,max(0,value))
                self?.work = current
            }
        }
        currentTask = Task {
            defer {work = nil;currentTask = nil;loginCode = nil}
            do {
                let message = try await action(report)
                taskHistory.insert(message,at:0)
                show(message)
            } catch is CancellationError {
                taskHistory.insert(title+" · 已取消",at:0)
                show("已取消"+title)
            } catch {
                let text = error.localizedDescription
                taskHistory.insert(title+" · "+text,at:0)
                failure = Message(text:text)
            }
            if taskHistory.count>40 {taskHistory.removeLast()}
        }
    }
    func cancel() {
        guard work?.canCancel == true,work?.stopping == false else {return}
        work?.stopping = true
        currentTask?.cancel()
    }
    func signIn() {
        guard !locked else {return}
        authorizing = true
        perform("登录 Microsoft") { [self] _ in
            defer {authorizing = false}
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
    func install(_ release:GameRelease, loader:Loader, version:String, name:String, acceptInstaller:Bool) {
        var input:Parameters = ["root":root.path,"id":release.id,"loader":loader.key,"name":name,"gameVolume":settings.gameVolume ?? "",
                                "java":settings.defaultJava,"acceptInstaller":loader.requiresInstaller && acceptInstaller]
        if !version.isEmpty {input["loaderVersion"] = version}
        let params = input
        if case .install = nav.page {nav.back()}
        perform("安装 "+release.id) { [self] update in
            let result:PublishedFile = try await Core.call(.install,params,report:update)
            settings.overrides[key(result.id)] = nil
            let select = settings.autoSelect != false || current == nil
            refresh(select:select ? result.id:nil)
            return (select ? "安装完成，已选中 ":"安装完成 · ")+result.id
        }
    }
    func downloadJava(_ major:Int) {
        let path = storage.runtime.path
        perform("下载 Java \(major)") { [self] update in
            let _:JavaLocation = try await Core.call(.runtime,["root":path,"major":major],report:update)
            refresh()
            return "Java \(major) 已安装"
        }
    }
    func installProject(_ project:Project,for item:Instance,revision fileID:String) {
        let input:Parameters = ["root":root.path,"gameVolume":settings.gameVolume ?? "","id":item.id,"project":project.id,"kind":project.kind,
                                "loader":item.loader,"version":item.version,"revision":fileID]
        if case .project = nav.page {nav.back()}
        perform("下载 "+project.title) { [self] update in
            let file:PublishedFile = try await Core.call(.resource,input,report:update)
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
        perform(title,cancellable:operation != .toggle) { [self] update in
            let _:PublishedFile = try await Core.call(operation,input,report:update)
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
        guard let item = current, item.ready,!scanning else {return}
        guard !needsAccount else {openAccounts(.microsoft);return}
        let account = player
        if (server != nil || world != nil) && account.isDemo {openAccounts(.microsoft);return}
        let selection = settings
        let location = root
        perform("准备启动 "+item.id) { [self] update in
            if selection.checkDependencies == true && item.loader != "原版" {
                update("检查模组依赖",0.04)
                let report:Dependents = try await Core.call(.dependencies,[
                    "root":location.path,"gameVolume":selection.gameVolume ?? "","id":item.id])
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
            let session = try await accounts.refresh(account)
            if let index = players.firstIndex(where:{$0.id == session.account.id}) {players[index] = session.account}
            let ram = try await memory(item)
            var params:Parameters = [
                "root":location.path,"gameVolume":selection.gameVolume ?? "","id":item.id,"scratch":scratch.path,"java":selection.executable(item.id,in:location),
                "memory":ram,"width":selection.launchWidth,"height":selection.launchHeight,"demo":session.account.isDemo,
                "player":session.account.name,"uuid":session.account.id,"multiplayer":session.multiplayer,
                "chat":session.chat,"clientId":session.clientID,"xuid":session.xuid
            ]
            if let server {params["server"] = server}
            if let world {params["world"] = world}
            let plan:LaunchPlan = try await Core.call(.launch,params,report:update)
            try Task.checkCancellation()
            guard plan.scratch == scratch.path else {throw WorkbenchError("本次启动的临时目录不匹配。")}
            output = ["\(item.id) · Java \(item.java) · \(ram) MiB"]
            try game.start(plan:plan,session:session,onLine:{ [weak self] batch in
                self?.output.append(batch)
                if (self?.output.count ?? 0) > 150 {self?.output.removeFirst(20)}
            },onExit:{ [weak self] code in
                try? FileManager.default.removeItem(at:scratch)
                self?.running = nil
                self?.lastRun?.finish(code)
                selection.gameWindowChanged(running:false)
                self?.revision += 1
                self?.output.append("游戏退出，代码 \(code)")
                self?.show(code == 0 ? "游戏已退出":"游戏退出，代码 \(code)。可在「更多」查看启动日志。")
            })
            handedOff = true
            running = item.id
            lastRun = GameRunRecord(id:item.id,folder:folder(item.id),version:item.version)
            selection.gameWindowChanged(running:true)
            if selection.openLog == true {nav.visit(.tools(.console))}
            return "已启动 "+item.id
        }
    }
    func stopGame() {game.stop()}
    #if WORKBENCH_CHECKS
    func sample(_ items:[Instance]) {
        scan = Scan(instances:items)
        settings.selected[settings.directoryKey(root)] = items.first?.id
    }
    #endif
}
