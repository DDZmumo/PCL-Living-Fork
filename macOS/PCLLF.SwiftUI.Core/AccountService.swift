// SPDX-License-Identifier: MPL-2.0
import Foundation

struct GameAccount: Identifiable, Hashable, Codable, Sendable {
    let id: String
    let name: String
    let isDemo: Bool

    static let demo = GameAccount(id: String(repeating: "0", count: 32), name: "Player", isDemo: true)
    var mode:AccountMode {id.hasPrefix("external:") ? .external : isDemo ? .offline:.microsoft}
    var gameUUID:String {mode == .external ? String(id.suffix(32)):id}
    var methodTitle:String {
        switch mode {
        case .offline:return "离线账号 · 试玩"
        case .microsoft:return "正版账号 · Microsoft"
        case .external:return isDemo ? "外置登录 · 试玩":"外置登录"
        }
    }
}

struct AccountDeviceCode: Sendable {
    let userCode: String
    let verificationURL: URL
    let expiresAt: Date
}

// Only the public GameAccount is encodable. Credentials travel via Core's private
// pipes, never as process arguments, preference values or diagnostic text.
struct AccountSession: Decodable, Sendable, CustomStringConvertible, CustomReflectable {
    let account: GameAccount
    let accessToken: String
    let xuid: String
    let clientID: String
    let multiplayer: Bool
    let chat: Bool
    // Only native code can attach a verified site or a local texture worker.
    var launchSupport:AccountLaunchSupport?
    enum CodingKeys:String,CodingKey {case account,accessToken,xuid,clientID,multiplayer,chat}

    var description: String { "AccountSession(\(account.name))" }
    var customMirror: Mirror { Mirror(self, children: ["account": account]) }

    static let demo = AccountSession(account: .demo, accessToken: "0", xuid: "0", clientID: "0",
                                     multiplayer: false, chat: false)
}

enum AccountError: LocalizedError, Equatable {
    case unconfigured, busy, keychain, signInAgain, invalidProfile

    var errorDescription: String? {
        switch self {
        case .unconfigured: return "此版本未配置微软登录，可使用试玩模式。"
        case .busy: return "账号操作正在进行中，请稍后再试。"
        case .keychain: return "无法访问钥匙串，请检查登录钥匙串是否已解锁。"
        case .signInAgain: return "微软授权已失效，请重新登录。"
        case .invalidProfile: return "所选账号与登录结果不一致，请重新登录。"
        }
    }
}

struct AccountGrant: Decodable, Sendable {
    let userCode: String
    let verificationURL: URL
    let expiresAt: TimeInterval
    let interval: Int
    let deviceCode: String
}

enum AccountCredential: Sendable {
    case device(AccountGrant)
    case refresh(id: String, token: String)
}

struct AccountResult: Decodable, Sendable {
    let session: AccountSession
    let refreshToken: String
}

protocol AccountBackend: Sendable {
    func begin(_ clientID: String) async throws -> AccountGrant
    func complete(_ clientID: String, _ credential: AccountCredential) async throws -> AccountResult
}

struct AccountCore: AccountBackend {
    func begin(_ clientID: String) async throws -> AccountGrant {
        try await Core.call(.account, ["step": "device", "clientID": clientID])
    }

    func complete(_ clientID: String, _ credential: AccountCredential) async throws -> AccountResult {
        var input: Parameters = ["clientID": clientID]
        switch credential {
        case .device(let grant):
            input["step"] = "poll"
            input["deviceCode"] = grant.deviceCode
            input["expiresAt"] = grant.expiresAt
            input["interval"] = grant.interval
        case let .refresh(id, token):
            input["step"] = "refresh"
            input["expectedID"] = id
            input["refreshToken"] = token
        }
        return try await Core.call(.account, input)
    }
}

actor AccountService {
    static var supportsCustomClient:Bool {
        (Bundle.main.infoDictionary?["MicrosoftClientID"] as? String ?? "").isEmpty
    }
    nonisolated let isConfigured: Bool
    private let clientID: String
    private let core: any AccountBackend
    private var credentials: any AccountCredentials
    // Actor methods can interleave across awaits. Serialize credential changes
    // through commit so a pending refresh cannot restore a removed account.
    private var busy = false

    init(clientID: String? = Bundle.main.infoDictionary?["MicrosoftClientID"] as? String,
         credentials: (any AccountCredentials)? = nil, core: any AccountBackend = AccountCore()) {
        let id = clientID?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        self.clientID = id
        isConfigured = !id.isEmpty && !id.hasPrefix("$(")
        self.credentials = credentials ?? AccountKeychain(clientID: id)
        self.core = core
    }

    func accounts() throws -> [GameAccount] {
        guard isConfigured else { return [] }
        return try credentials.accounts().sorted {
            $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending
        }
    }

    func signIn(_ present: @MainActor @Sendable (AccountDeviceCode) -> Void) async throws -> GameAccount {
        try begin()
        defer { busy = false }
        let grant = try await core.begin(clientID)
        try Task.checkCancellation()
        await present(AccountDeviceCode(userCode: grant.userCode, verificationURL: grant.verificationURL,
                                         expiresAt: Date(timeIntervalSince1970: grant.expiresAt)))
        return try await commit(.device(grant)).account
    }

    func refresh(_ account: GameAccount) async throws -> AccountSession {
        try Task.checkCancellation()
        guard account.mode != .external else {throw AccountError.invalidProfile}
        if account.isDemo {
            return AccountSession(account:account,accessToken:"0",xuid:"0",clientID:"0",multiplayer:false,chat:false)
        }
        try begin()
        defer { busy = false }
        let token = try credentials.refreshToken(id: account.id)
        return try await commit(.refresh(id: account.id, token: token))
    }

    func remove(_ account: GameAccount) throws {
        guard account.mode == .microsoft else { return }
        try begin()
        defer { busy = false }
        try credentials.remove(id: account.id)
    }

    private func begin() throws {
        try Task.checkCancellation()
        guard isConfigured else { throw AccountError.unconfigured }
        guard !busy else { throw AccountError.busy }
        busy = true
    }

    private func commit(_ credential: AccountCredential) async throws -> AccountSession {
        try Task.checkCancellation()
        let result = try await core.complete(clientID, credential)
        try Task.checkCancellation()
        let account = result.session.account
        if case .refresh(let id, _) = credential, id != account.id { throw AccountError.invalidProfile }
        guard !account.isDemo, !result.refreshToken.isEmpty else { throw AccountError.signInAgain }
        try credentials.save(account, refreshToken: result.refreshToken)
        return result.session
    }
}
