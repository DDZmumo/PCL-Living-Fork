// SPDX-License-Identifier: MPL-2.0
import Foundation
import Security

protocol AccountCredentials: Sendable {
    func accounts() throws -> [GameAccount]
    func refreshToken(id: String) throws -> String
    mutating func save(_ account: GameAccount, refreshToken: String) throws
    mutating func remove(id: String) throws
}

struct AccountKeychain: AccountCredentials {
    let clientID: String

    private func query(id: String? = nil) -> [String: Any] {
        var result: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: "org.pcllf.workbench.macos.microsoft.\(clientID.lowercased())"
        ]
        if let id { result[kSecAttrAccount as String] = id }
        return result
    }

    func accounts() throws -> [GameAccount] {
        var search = query()
        search[kSecReturnAttributes as String] = true
        search[kSecMatchLimit as String] = kSecMatchLimitAll
        var result: CFTypeRef?
        let status = SecItemCopyMatching(search as CFDictionary, &result)
        if status == errSecItemNotFound { return [] }
        guard status == errSecSuccess, let rows = result as? [[String: Any]] else {
            throw AccountError.keychain
        }
        return rows.compactMap { row in
            guard let id = row[kSecAttrAccount as String] as? String,
                  let name = row[kSecAttrLabel as String] as? String else { return nil }
            guard id.utf8.count == 32, id.allSatisfy({ $0.isASCII && $0.isHexDigit }),
                  id != GameAccount.demo.id, !name.isEmpty else { return nil }
            return GameAccount(id: id, name: name, isDemo: false)
        }
    }

    func refreshToken(id: String) throws -> String {
        var search = query(id: id)
        search[kSecReturnData as String] = true
        search[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(search as CFDictionary, &result)
        if status == errSecItemNotFound { throw AccountError.signInAgain }
        guard status == errSecSuccess, let bytes = result as? Data,
              let token = String(data: bytes, encoding: .utf8), !token.isEmpty else {
            throw AccountError.keychain
        }
        return token
    }

    func save(_ account: GameAccount, refreshToken: String) throws {
        var item = query(id: account.id)
        let changes: [String: Any] = [
            kSecAttrLabel as String: account.name,
            kSecValueData as String: Data(refreshToken.utf8)
        ]
        var status = SecItemUpdate(item as CFDictionary, changes as CFDictionary)
        if status == errSecItemNotFound {
            item.merge(changes) { _, value in value }
            item[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            status = SecItemAdd(item as CFDictionary, nil)
        }
        guard status == errSecSuccess else { throw AccountError.keychain }
    }

    func remove(id: String) throws {
        let status = SecItemDelete(query(id: id) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else { throw AccountError.keychain }
    }
}
