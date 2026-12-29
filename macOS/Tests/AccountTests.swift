// SPDX-License-Identifier: MPL-2.0
import Foundation

enum AccountTests {
    private struct Memory: AccountCredentials {
        var values: [String: (GameAccount, String)] = [:]
        func accounts() -> [GameAccount] { values.values.map { $0.0 } }
        func refreshToken(id: String) throws -> String {
            guard let token = values[id]?.1 else { throw AccountError.signInAgain }
            return token
        }
        mutating func save(_ account: GameAccount, refreshToken: String) {
            values[account.id] = (account, refreshToken)
        }
        mutating func remove(id: String) { values.removeValue(forKey: id) }
    }

    private struct Failure: Error, CustomStringConvertible {
        let description: String
        init(_ message: String) { description = "账号测试失败（\(message)）" }
    }

    private static func check(_ condition: Bool, _ message: String) throws {
        if !condition { throw Failure(message) }
    }

    private static func expect(_ expected: AccountError, _ action: () async throws -> Void) async throws {
        do {
            try await action()
            throw Failure("未拦截 \(expected)")
        } catch let error as AccountError {
            try check(error == expected, "预期 \(expected)，实际 \(error)")
        }
    }

    // C# tests own the fake HTTP handler and cover the device polling and Xbox
    // exchanges. This actor tests only the native prompt and Keychain boundary.
    private actor Script: AccountBackend {
        private(set) var calls = 0
        let cancelAtCommit: Bool
        init(cancelAtCommit: Bool = false) { self.cancelAtCommit = cancelAtCommit }

        func begin(_ clientID: String) async throws -> AccountGrant {
            calls += 1
            return AccountGrant(userCode: "AB-CD", verificationURL: URL(string: "https://www.microsoft.com/link")!,
                                expiresAt: Date().timeIntervalSince1970 + 900, interval: 5, deviceCode: "secret")
        }

        func complete(_ clientID: String, _ credential: AccountCredential) async throws -> AccountResult {
            calls += 1
            let expected = "ab123456789012345678901234567890"
            switch credential {
            case .device(let grant):
                try check(grant.deviceCode == "secret", "设备代码")
            case .refresh(let id, let token):
                try check(id == expected && token == (calls == 3 ? "first" : "replacement"), "令牌轮换和失败回滚")
            }
            let id = calls == 4 ? "ff123456789012345678901234567890" : expected
            let account = GameAccount(id: id, name: calls == 2 ? "Alex" : "Alex_2", isDemo: false)
            let session = AccountSession(account: account, accessToken: "game-example", xuid: "333",
                                         clientID: clientID, multiplayer: true, chat: false)
            if cancelAtCommit { withUnsafeCurrentTask { $0?.cancel() } }
            return AccountResult(session: session, refreshToken: calls == 3 ? "replacement" : "first")
        }
    }

    @MainActor static func run() async throws {
        let script = Script()
        let disabled = AccountService(clientID: "", credentials: Memory(), core: script)
        try check(!disabled.isConfigured, "未配置时不应启用登录")
        try await expect(.unconfigured) { _ = try await disabled.signIn { _ in } }
        let demo = try await disabled.refresh(.demo)
        try check(demo.account == .demo && !demo.multiplayer && !demo.chat, "试玩权限")
        try await disabled.remove(.demo)
        try check(try await disabled.accounts().isEmpty, "未配置时读取账号")
        try check(await script.calls == 0, "试玩模式调用了登录核心")

        let service = AccountService(clientID: "fixture", credentials: Memory(), core: script)
        var prompt: AccountDeviceCode?
        let account = try await service.signIn { prompt = $0 }
        try check(prompt?.userCode == "AB-CD" && prompt?.verificationURL.host == "www.microsoft.com", "验证码回调")
        try check(account.name == "Alex" && !account.isDemo, "角色名")
        try check(try await service.accounts() == [account], "保存角色")
        let session = try await service.refresh(account)
        try check(session.multiplayer && !session.chat && session.xuid == "333" && session.clientID == "fixture",
                  "账号权限和启动参数")
        try check(session.accessToken == "game-example" && !String(reflecting: session).contains("game-example"),
                  "访问令牌隔离")
        try check(try await service.accounts() == [session.account] && session.account.name == "Alex_2", "更新角色名")
        try await expect(.invalidProfile) { _ = try await service.refresh(account) }
        _ = try await service.refresh(account)
        try await service.remove(account)
        try check(try await service.accounts().isEmpty, "移除账号")
        try await expect(.signInAgain) { _ = try await service.refresh(account) }

        let cancelled = AccountService(clientID: "fixture", credentials: Memory(), core: Script(cancelAtCommit: true))
        let task = Task { try await cancelled.signIn { _ in } }
        do {
            _ = try await task.value
            throw Failure("取消未生效")
        } catch is CancellationError {}
        try check(try await cancelled.accounts().isEmpty, "取消后不应留下凭据")

        #if WORKBENCH_CHECKS
        try await ExternalAccountChecks.run(AccountService(clientID:"fixture",credentials:Memory(),core:Script()))
        // Invalid client ID is rejected locally before any network request.
        do {
            _ = try await AccountCore().begin("invalid")
            throw Failure("无效客户端未被拦截")
        } catch let error as WorkbenchError {
            try check(error.localizedDescription.contains("客户端 ID"), "账号进程通信")
        }
        #endif
    }
}
