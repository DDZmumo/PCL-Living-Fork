// SPDX-License-Identifier: MPL-2.0
import Foundation
import Security

// Preferences contain only public character information and an opaque vault
// identifier. Names, UUIDs and server paths are never used as Keychain keys.
struct ExternalProfile:Codable,Identifiable,Equatable,Sendable {
    let accountID,site,server,uuid,name:String
    var licenseID:String?
    var id:String {"external:"+accountID+":"+uuid}
    var player:GameAccount {.init(id:id,name:name,isDemo:licenseID == nil)}
}

struct ExternalDiscovery:Decodable,Equatable,Sendable {
    let server,name:String
    let register:String?
}

struct ExternalRole:Codable,Equatable,Sendable {
    let id,name:String
}

struct SiteSession:Codable,Sendable,CustomStringConvertible,CustomReflectable {
    let server:String
    var clientToken,accessToken:String
    var selectedID:String?
    let profiles:[ExternalRole]
    var description:String {"SiteSession([已隐藏])"}
    var customMirror:Mirror {Mirror(self,children:[:])}
}

struct BoundSiteSession:Decodable,Sendable,CustomStringConvertible,CustomReflectable {
    let server,clientToken,accessToken,selectedID:String
    let metadata:String?
    var description:String {"BoundSiteSession([已隐藏])"}
    var customMirror:Mirror {Mirror(self,children:[:])}
}

protocol SiteSessionVault:Sendable {
    func read(_ id:String) throws -> SiteSession?
    func save(_ session:SiteSession,id:String) throws
    func remove(_ id:String) throws
}

private struct SiteKeychain:SiteSessionVault {
    private func query(_ id:String) throws -> [String:Any] {
        guard UUID(uuidString:id) != nil else {throw AccountError.invalidProfile}
        return [kSecClass as String:kSecClassGenericPassword,
                kSecAttrService as String:"org.pcllf.workbench.macos.yggdrasil",
                kSecAttrAccount as String:id]
    }
    func read(_ id:String) throws -> SiteSession? {
        var q = try query(id)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var result:CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary,&result)
        guard status != errSecItemNotFound else {return nil}
        guard status == errSecSuccess,let data = result as? Data,
              let session = try? JSONDecoder().decode(SiteSession.self,from:data) else {throw AccountError.keychain}
        return session
    }
    func save(_ session:SiteSession,id:String) throws {
        var item = try query(id)
        let changes:[String:Any] = [kSecValueData as String:try JSONEncoder().encode(session)]
        var status = SecItemUpdate(item as CFDictionary,changes as CFDictionary)
        if status == errSecItemNotFound {
            item.merge(changes){_,new in new}
            item[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            status = SecItemAdd(item as CFDictionary,nil)
        }
        guard status == errSecSuccess else {throw AccountError.keychain}
    }
    func remove(_ id:String) throws {
        let status = SecItemDelete(try query(id) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {throw AccountError.keychain}
    }
}

protocol ExternalAccountBackend:Sendable {
    func discover(_ address:String) async throws -> ExternalDiscovery
    func signIn(server:String,username:String,password:String) async throws -> SiteSession
    func select(_ role:ExternalRole,session:SiteSession,launch:Bool) async throws -> BoundSiteSession
    func invalidate(_ session:SiteSession) async throws
}

struct ExternalAccountCore:ExternalAccountBackend {
    func discover(_ address:String) async throws -> ExternalDiscovery {
        try await Core.call(.account,["provider":"external","step":"discover","server":address])
    }
    func signIn(server:String,username:String,password:String) async throws -> SiteSession {
        try await Core.call(.account,["provider":"external","step":"authenticate","server":server,
            "approvedServer":server,"username":username,"password":password])
    }
    private func fields(_ step:String,_ session:SiteSession)->Parameters {
        ["provider":"external","step":step,"server":session.server,"approvedServer":session.server,
         "accessToken":session.accessToken,"clientToken":session.clientToken]
    }
    func select(_ role:ExternalRole,session:SiteSession,launch:Bool) async throws -> BoundSiteSession {
        var input = fields("select",session)
        input["id"] = role.id
        input["name"] = role.name
        input["selectedID"] = session.selectedID
        input["launch"] = launch
        return try await Core.call(.account,input)
    }
    func invalidate(_ session:SiteSession) async throws {
        struct Reply:Decodable {let removed:Bool}
        let _:Reply = try await Core.call(.account,fields("invalidate",session))
    }
}

actor ExternalAccountService {
    private let vault:any SiteSessionVault
    private let backend:any ExternalAccountBackend
    private var transient:[String:SiteSession] = [:]
    private var busy = false
    init(vault:(any SiteSessionVault)? = nil,backend:any ExternalAccountBackend = ExternalAccountCore()) {
        self.vault = vault ?? SiteKeychain()
        self.backend = backend
    }
    func discover(_ address:String) async throws -> ExternalDiscovery {
        try await backend.discover(address)
    }
    private func begin() throws {
        try Task.checkCancellation()
        guard !busy else {throw AccountError.busy}
        busy = true
    }
    // Only a successful fresh login at the exact same receiver may replace
    // the vault entry. Preserve instance pins when an existing role is renewed.
    func signIn(site:LoginSite,approved:ExternalDiscovery,username:String,password:String,
                remember:Bool,previous:[ExternalProfile],licenseID:String?) async throws -> [ExternalProfile] {
        try begin()
        defer {busy = false}
        let session = try await backend.signIn(server:approved.server,username:username,password:password)
        try Task.checkCancellation()
        guard session.server == approved.server,!session.profiles.isEmpty else {throw AccountError.invalidProfile}
        let roles = Set(session.profiles.map(\.id))
        let old = previous.filter{$0.site == site.id && $0.server == approved.server && roles.contains($0.uuid)}
        guard Set(old.map(\.accountID)).count <= 1 else {throw AccountError.invalidProfile}
        let id = old.first?.accountID ?? UUID().uuidString
        if remember {
            try vault.save(session,id:id)
            transient[id] = nil
        } else {
            if !old.isEmpty && transient[id] == nil {try vault.remove(id)}
            transient[id] = session
        }
        return session.profiles.map {role in
            let owner = licenseID ?? old.first(where:{$0.uuid == role.id})?.licenseID
            return ExternalProfile(accountID:id,site:site.id,server:session.server,uuid:role.id,name:role.name,licenseID:owner)
        }
    }

    private func read(_ profile:ExternalProfile) throws -> SiteSession {
        guard let session = try transient[profile.accountID] ?? vault.read(profile.accountID) else {
            throw WorkbenchError("外置登录会话已结束，请在站点重新登录。")
        }
        // Never send a stored credential to an address from mutable preferences.
        guard session.server == profile.server,session.profiles.contains(.init(id:profile.uuid,name:profile.name)) else {
            throw WorkbenchError("站点地址或角色已变化，请重新确认接收方并登录。")
        }
        return session
    }

    func approvedEndpoint(for profile:ExternalProfile) throws -> String {try read(profile).server}

    func select(_ profile:ExternalProfile,launch:Bool = false) async throws -> BoundSiteSession {
        try begin()
        defer {busy = false}
        var session = try read(profile)
        let validated = try await backend.select(.init(id:profile.uuid,name:profile.name),session:session,launch:launch)
        guard validated.server == session.server,validated.clientToken == session.clientToken,
              validated.selectedID == profile.uuid,!validated.accessToken.isEmpty else {throw AccountError.invalidProfile}
        if session.selectedID != validated.selectedID || session.accessToken != validated.accessToken {
            // A completed refresh may already have invalidated the old token.
            // Persist rotation even if the UI was dismissed while it returned.
            session.selectedID = validated.selectedID
            session.accessToken = validated.accessToken
            if transient[profile.accountID] != nil {transient[profile.accountID] = session}
            else {try vault.save(session,id:profile.accountID)}
        }
        try Task.checkCancellation()
        return validated
    }

    func remove(_ profile:ExternalProfile,revoke:Bool) async throws {
        try begin()
        defer {busy = false}
        if revoke {try await backend.invalidate(read(profile))}
        if transient.removeValue(forKey:profile.accountID) == nil {try vault.remove(profile.accountID)}
    }
}

extension WorkbenchStore {
    var externalProfiles:[ExternalProfile] {settings.externalProfiles ?? []}
    func externalPlayer(_ id:String)->GameAccount? {
        guard let profile = externalProfiles.first(where:{$0.id == id}),
              settings.verificationSites?.contains(where:{$0.id == profile.site}) == true else {return nil}
        return profile.player
    }

    func prepareLaunchAccount(_ account:GameAccount) async throws -> AccountSession {
        guard account.mode == .external else {
            var session = try await accounts.refresh(account)
            if account.mode == .offline {
                session.launchSupport = try await OfflineSkinWorker.prepare(account,root:storage.directory)
            }
            return session
        }
        guard let profile = externalProfiles.first(where:{$0.id == account.id}),profile.player == account,
              externalPlayer(account.id) != nil else {throw AccountError.invalidProfile}
        var multiplayer = false,chat = false
        if let licenseID = profile.licenseID {
            guard let owner = players.first(where:{$0.id == licenseID && $0.mode == .microsoft}) else {
                throw WorkbenchError("请先登录用于验证游戏使用权的微软账号，或将外置角色改为试玩。")
            }
            // The Microsoft session remains private. Forward only the checked
            // game privileges. The site and the game receive no Xbox credentials.
            let verified = try await accounts.refresh(owner)
            guard verified.account.id == licenseID,!verified.account.isDemo else {throw AccountError.invalidProfile}
            multiplayer = verified.multiplayer
            chat = verified.chat
        }
        let result = try await externalAccounts.select(profile,launch:true)
        guard let metadata = result.metadata,externalProfiles.contains(profile),externalPlayer(account.id) == account else {
            throw AccountError.invalidProfile
        }
        var session = AccountSession(account:account,accessToken:result.accessToken,xuid:"0",clientID:"0",multiplayer:multiplayer,chat:chat)
        session.launchSupport = .init(endpoint:result.server,metadata:metadata,uuid:profile.uuid)
        return session
    }

    func saveExternal(_ profiles:[ExternalProfile]) {
        guard let first = profiles.first else {return}
        var next = settings
        let previous = externalProfiles.filter{$0.accountID == first.accountID}
        var kept = externalProfiles.filter{$0.accountID != first.accountID}
        kept.append(contentsOf:profiles)
        next.externalProfiles = kept
        for stale in previous where !profiles.contains(where:{$0.id == stale.id}) {next.cardImages?[stale.id] = nil}
        settings = next
    }

    func forgetExternal(accountID:String) {
        let removed = externalProfiles.filter{$0.accountID == accountID}
        var next = settings
        next.externalProfiles?.removeAll{$0.accountID == accountID}
        for role in removed {
            next.cardImages?[role.id] = nil
            if next.playerID == role.id {next.playerID = GameAccount.demo.id}
        }
        // Keep instance-specific pins unresolved. Never silently start another
        // account against a server after removing the selected external user.
        settings = next
    }
}
