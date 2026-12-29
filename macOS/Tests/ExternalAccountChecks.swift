// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

@MainActor enum ExternalAccountChecks {
    private static func check(_ value:Bool,_ message:String) throws {
        if !value {throw WorkbenchError("站点账号检查失败 · "+message)}
    }

    private final class MemoryVault:SiteSessionVault,@unchecked Sendable {
        private let lock = NSLock()
        private var sessions:[String:SiteSession] = [:]
        func read(_ id:String) -> SiteSession? {lock.withLock {sessions[id]}}
        func save(_ session:SiteSession,id:String) {lock.withLock {sessions[id] = session}}
        func remove(_ id:String) {lock.withLock {sessions[id] = nil}}
    }
    private actor Station:ExternalAccountBackend {
        let first = ExternalRole(id:"ab123456789012345678901234567890",name:"Alpha")
        let second = ExternalRole(id:String(repeating:"b",count:32),name:"Beta")
        let endpoint = "https://login.example.invalid/api/yggdrasil"
        private(set) var requests = 0
        private(set) var revoked = false
        func discover(_ address:String) -> ExternalDiscovery {.init(server:endpoint,name:"Test",register:nil)}
        func signIn(server:String,username:String,password:String) throws -> SiteSession {
            guard username == "test-user",password == "example-password",server == endpoint else {throw AccountError.invalidProfile}
            return .init(server:endpoint,clientToken:"private-client",accessToken:"private-token",selectedID:first.id,profiles:[first,second])
        }
        func select(_ role:ExternalRole,session:SiteSession,launch:Bool) throws -> BoundSiteSession {
            requests += 1
            guard session.server == endpoint,session.profiles.contains(role),session.clientToken == "private-client",
                  session.accessToken.hasPrefix("private-") else {throw AccountError.invalidProfile}
            return .init(server:endpoint,clientToken:session.clientToken,accessToken:"private-rotation-"+String(requests),
                         selectedID:role.id,metadata:launch ? #"{"meta":{"serverName":"Example"}}"#:nil)
        }
        func invalidate(_ session:SiteSession) {revoked = true}
    }

    static func run(_ microsoft:AccountService) async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("ExternalAccount-"+UUID().uuidString)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
        defer {try? FileManager.default.removeItem(at:folder)}
        let vault = MemoryVault(),station = Station()
        let auth = ExternalAccountService(vault:vault,backend:station)
        let store = WorkbenchStore(storage:.init(directory:folder),service:microsoft,externalAccounts:auth)
        let site = LoginSite(name:"Fixture",address:"https://portal.example.invalid")
        let approved = try await auth.discover(site.address)
        store.settings.verificationSites = [site]
        store.openAccounts(.external,for:"Sample")
        var switched:String?
        let job=store.loginExternal(site:site,approved:approved,username:"test-user",password:"example-password",
                                    remember:true){switched=$0}
        for _ in 0..<300 where store.locked {try await Task.sleep(for:.milliseconds(10))}
        let profiles = store.externalProfiles
        try check(job != nil && profiles.count == 2 && switched == profiles.first?.accountID &&
                  store.settings.playerID == GameAccount.demo.id && store.nav.accountTarget == "Sample",
                  "站点登录后只展示本账号的角色，等候明确绑定")
        let first = profiles[0],second = profiles[1]
        try check(profiles.count == 2 && first.id != first.uuid && first.player.gameUUID == first.uuid,"外置角色标识隔离")
        var selected = false
        store.selectExternal(second){selected=true}
        for _ in 0..<300 where store.locked {try await Task.sleep(for:.milliseconds(10))}
        try check(selected && store.accountID(for:"Sample") == second.id && store.settings.playerID == GameAccount.demo.id &&
                  store.resolvePlayer(second.id)?.mode == .external,"实例选择与全局选择隔离")
        try check(vault.read(second.accountID)?.selectedID == second.uuid,"绑定后轮换令牌")
        let restored = ExternalAccountService(vault:vault,backend:station)
        let changed = ExternalProfile(accountID:second.accountID,site:site.id,server:"https://other.example.invalid",uuid:second.uuid,name:second.name)
        do {
            _ = try await restored.select(changed)
            throw WorkbenchError("错误地将会话发给其他站点")
        } catch let error as WorkbenchError where error.localizedDescription.contains("接收方") {}
        try check(await station.requests == 1,"拒绝变更后的接收方")
        let trial = try await store.prepareLaunchAccount(first.player)
        try check(trial.account.isDemo && !trial.multiplayer && !trial.chat && trial.accessToken == "private-rotation-2","外置保留试玩限制")
        try check(!String(reflecting:trial).contains("private-"),"调试输出泄露凭据")
        let prefs = String(decoding:try Data(contentsOf:store.storage.file),as:UTF8.self)
        for secret in ["private-","example-password","test-user","accessToken","clientToken"] {
            try check(!prefs.contains(secret),"偏好中保存了凭据")
        }
        let test = try LaunchFixture(folder:folder)
        try await test.checkLaunch(trial)
        store.signIn()
        for _ in 0..<300 where store.locked {try await Task.sleep(for:.milliseconds(10))}
        try check(store.players.first?.id == first.uuid && store.resolvePlayer(first.id)?.mode == .external,"跨站点 UUID 冲突")
        var official = first
        official.licenseID = first.uuid
        store.saveExternal([official,second])
        let allowed = try await store.prepareLaunchAccount(official.player)
        try check(!allowed.account.isDemo && allowed.multiplayer && !allowed.chat &&
                  allowed.accessToken != "game-example" && allowed.xuid == "0" && allowed.clientID == "0","正版权限与站点凭据隔离")
        try await test.checkLaunch(allowed)
        try await auth.remove(first,revoke:true)
        try check(await station.revoked && vault.read(first.accountID) == nil,"注销站点会话")
        let transient = try await auth.signIn(site:site,approved:approved,username:"test-user",password:"example-password",
                                            remember:false,previous:profiles,licenseID:nil)
        try check(transient[0].id == first.id && vault.read(first.accountID) == nil,"本次会话与重新登录")
        try await test.checkOffline(store)
        print("PASS separate site identities and vault, entitlement gates, approved receiver, JVM plan, process redaction and local textures")
    }

    @MainActor private struct LaunchFixture {
        let folder:URL
        let java:URL
        let fm = FileManager.default
        init(folder:URL) throws {
            self.folder = folder
            java = folder.appendingPathComponent("JDK/bin/java")
            for child in ["versions/1.21.1","libraries/org/lwjgl/lwjgl/3.3","assets/indexes","JDK/bin"] {
                try fm.createDirectory(at:folder.appendingPathComponent(child),withIntermediateDirectories:true)
            }
            let arguments = ["--username","${auth_player_name}","--version","${version_name}","--gameDir","${game_directory}",
                             "--assetsDir","${assets_root}","--assetIndex","${assets_index_name}","--uuid","${auth_uuid}",
                             "--accessToken","${auth_access_token}","--clientId","${clientid}","--xuid","${auth_xuid}","--userType","${user_type}"]
            let document:Parameters = ["id":"1.21.1","mainClass":"net.minecraft.client.main.Main","assetIndex":["id":"17"],
                "libraries":[["name":"org.lwjgl:lwjgl:3.3:natives-macos-arm64"]],
                "arguments":["game":arguments,"jvm":["-cp","${classpath}"]]]
            try JSONSerialization.data(withJSONObject:document).write(to:folder.appendingPathComponent("versions/1.21.1/1.21.1.json"))
            for file in ["versions/1.21.1/1.21.1.jar","libraries/org/lwjgl/lwjgl/3.3/lwjgl-3.3-natives-macos-arm64.jar","assets/indexes/17.json"] {
                try Data("{}".utf8).write(to:folder.appendingPathComponent(file))
            }
            // Preflight examines the Mach-O header and release file. The
            // placeholder, game JAR and bundled agent are never executed.
            var header = Data(repeating:0,count:32)
            header.replaceSubrange(0..<8,with:[0xcf,0xfa,0xed,0xfe,0x0c,0,0,1])
            header[12] = 2
            try header.write(to:java)
            try fm.setAttributes([.posixPermissions:0o700],ofItemAtPath:java.path)
            try Data("JAVA_VERSION=\"21.0.7\"\nOS_ARCH=\"aarch64\"\n".utf8).write(to:folder.appendingPathComponent("JDK/release"))
        }

        func checkLaunch(_ session:AccountSession) async throws {
            let scratch = folder.appendingPathComponent("scratch-"+UUID().uuidString)
            try fm.createDirectory(at:scratch,withIntermediateDirectories:false)
            defer {try? fm.removeItem(at:scratch)}
            var fields:Parameters = ["root":folder.path,"id":"1.21.1","java":java.path,"scratch":scratch.path,
                "demo":session.account.isDemo,"player":session.account.name,"uuid":session.account.gameUUID,
                "multiplayer":session.multiplayer,"chat":session.chat,"xuid":session.xuid,"clientId":session.clientID]
            session.applyAccountFields(to:&fields)
            if session.account.isDemo {
                var rejected = fields
                rejected["server"] = "localhost"
                do {
                    let _:LaunchPlan = try await Core.call(.launch,rejected)
                    throw WorkbenchError("没有拦截试玩加入服务器")
                } catch let error as WorkbenchError where error.localizedDescription.contains("权限不允许") {}
            }
            let plan:LaunchPlan = try await Core.call(.launch,fields)
            let args = plan.arguments
            try check(args.contains("--demo") == session.account.isDemo &&
                      args.contains("--disableMultiplayer") == !session.multiplayer && args.contains("--disableChat") == !session.chat,"试玩或隐私参数")
            try check(args.contains(session.account.gameUUID) && args.contains("-Dauthlibinjector.noLogFile=true") &&
                args.filter({$0.hasPrefix("-javaagent:")}).count == 1 && args.contains("${auth_access_token}") &&
                !args.joined().contains("private-") && !args.joined().contains("game-example"),"启动参数泄露或缺少验证组件")
            let agent = scratch.appendingPathComponent("authlib-injector-lf.jar")
            try check(fm.fileExists(atPath:agent.path),"未从内置资源写入验证组件")
            if session.account.mode == .external {
                let helper = folder.appendingPathComponent("capture-stdin")
                let code = #"""
                #!/bin/sh
                [ "$#" = 1 ] && [ "$1" = "@/dev/stdin" ] || exit 1
                while IFS= read -r line; do
                    case "$line" in
                        '"--accessToken"') IFS= read -r token; printf '%s\n' "$token";;
                    esac
                done
                """#
                try Data(code.utf8).write(to:helper)
                try fm.setAttributes([.posixPermissions:0o700],ofItemAtPath:helper.path)
                let controller = GameProcess()
                var output = "",status:Int32?
                try controller.start(plan:.init(java:helper.path,workingDirectory:plan.workingDirectory,scratch:plan.scratch,arguments:args),
                    session:session,onLine:{output += $0},onExit:{status = $0})
                for _ in 0..<300 where status == nil {try await Task.sleep(for:.milliseconds(10))}
                try check(status == 0 && output.contains("已隐藏") && !output.contains("private-"),"试玩与正版外置令牌脱敏")
            }
        }

        func checkOffline(_ store:WorkbenchStore) async throws {
            let offline = GameAccount(id:String(repeating:"d",count:32),name:"Local_Test",isDemo:true)
            let file = Package.resources.appendingPathComponent("Steve.png")
            for cape in [false,true] {
                var args:Parameters = ["action":"import","root":folder.path,"player":offline.name,"cape":cape,"files":[file.path]]
                let result:Wardrobe = try await Core.call(.skins,args)
                guard let id = result.picked else {throw WorkbenchError("无法导入测试纹理")}
                args["id"] = id
                args["action"] = "apply"
                let _:Wardrobe = try await Core.call(.skins,args)
            }
            let session = try await store.prepareLaunchAccount(offline)
            guard let support = session.launchSupport,let url = URL(string:support.endpoint),url.host == "127.0.0.1" else {
                throw WorkbenchError("未创建本地皮肤服务")
            }
            try await checkLaunch(session)
            let config = URLSessionConfiguration.ephemeral
            config.connectionProxyDictionary = [:]
            let loopback = URLSession(configuration:config)
            defer {loopback.invalidateAndCancel()}
            let profile = url.appendingPathComponent("sessionserver/session/minecraft/profile/"+offline.id)
            let (data,_) = try await loopback.data(from:profile.appending(queryItems:[.init(name:"unsigned",value:"false")]))
            guard let json = try JSONSerialization.jsonObject(with:data) as? Parameters,
                  let properties = json["properties"] as? [[String:String]],properties.first?["signature"] != nil,
                  let value = properties.first?["value"],let decoded = Data(base64Encoded:value),
                  let record = try JSONSerialization.jsonObject(with:decoded) as? Parameters,
                  let textures = record["textures"] as? [String:Parameters] else {throw WorkbenchError("本地角色签名或纹理无效")}
            let original = try Data(contentsOf:file)
            for key in ["SKIN","CAPE"] {
                guard let location = textures[key]?["url"] as? String,location.hasPrefix(support.endpoint),
                      let address = URL(string:location) else {throw WorkbenchError("纹理不在本次服务内")}
                let (texture,_) = try await loopback.data(from:address)
                try check(texture == original,"传输的纹理与原件不一致")
            }
            let child = Process()
            child.executableURL = URL(fileURLWithPath:"/bin/sleep")
            child.arguments = ["0.4"]
            try child.run()
            session.attachSkinService(to:child.processIdentifier)
            try await Task.sleep(for:.milliseconds(100))
            _ = try await loopback.data(from:url)
            child.waitUntilExit()
            var stopped = false
            for _ in 0..<50 {
                do {_ = try await loopback.data(from:url)}
                catch {stopped = true;break}
                try await Task.sleep(for:.milliseconds(100))
            }
            try check(stopped,"游戏退出后本地服务仍然存在")
        }
    }
}
