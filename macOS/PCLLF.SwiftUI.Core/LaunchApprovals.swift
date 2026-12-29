// SPDX-License-Identifier: MPL-2.0
import Foundation
import Security
import CryptoKit
import Darwin

enum GameCollector:String,CaseIterable,Codable {
    case zgc, generational, g1, tunedG1, system
    var title:String {
        switch self {
        case .zgc:return "尽量使用 ZGC"
        case .generational:return "尽量使用分代 ZGC"
        case .g1:return "标准 G1GC"
        case .tunedG1:return "调优 G1GC"
        case .system:return "不指定（可自定义）"
        }
    }
}

struct LaunchFields:Codable,Equatable {
    var title = ""
    var information = ""
    var server = ""
    var jvm = ""
    var game = ""
    var collector:GameCollector?
    var command:LaunchCommand?

    func inheriting(_ global:LaunchFields)->LaunchFields {
        var result = self
        if title.isEmpty {result.title = global.title}
        if information.isEmpty {result.information = global.information}
        if jvm.isEmpty {result.jvm = global.jvm}
        if game.isEmpty {result.game = global.game}
        if collector == nil {result.collector = global.collector}
        return result
    }

    func validated() throws -> LaunchFields {
        var result = self
        let clean: (String) -> String = {$0.trimmingCharacters(in:.whitespacesAndNewlines)}
        result.title = clean(title)
        result.information = clean(information)
        result.jvm = clean(jvm)
        result.game = clean(game)
        result.server = clean(server).replacingOccurrences(of:"：",with:":").replacingOccurrences(of:"。",with:".")
        guard result.title.count <= 100,result.information.count <= 120,
              result.jvm.count <= 4000,result.game.count <= 4000,result.server.count <= 280 else {
            throw WorkbenchError("标题、自定义信息或启动参数过长。请缩短内容后重试。")
        }
        for value in [result.title,result.information,result.server] {
            try LaunchText.check(value)
            guard value.rangeOfCharacter(from:.controlCharacters) == nil else {
                throw WorkbenchError("标题、信息与服务器地址不能包含控制字符。")
            }
        }
        _ = try LaunchText.arguments(result.jvm)
        _ = try LaunchText.arguments(result.game)
        return result
    }
}

enum LaunchText {
    static func check(_ text:String) throws {
        let privateText = #"(?i)(?:access[_-]?token|auth[_-]?(?:session|token)|refresh[_-]?token|password|passwd|secret|authorization|bearer\s|api[_-]?key|client[_-]?secret|eyJ[\w-]{12,}\.)"#
        guard !text.utf8.contains(0),text.range(of:privateText,options:.regularExpression) == nil else {
            throw WorkbenchError("请移除账号凭据、登录令牌或控制字符。")
        }
    }

    // Parse, then substitute. A space or a quote in a user's directory name
    // stays within the original argv entry. No shell evaluation is involved.
    static func arguments(_ text:String) throws -> [String] {
        try check(text)
        guard text.count <= 4000 else {throw WorkbenchError("请将每组参数限制在 4000 个字符内。")}
        var quote:Character?
        var escape = false
        var active = false
        var list:[String] = []
        var token = ""
        for c in text {
            if escape {token.append(c);escape = false}
            else if c == "\\" && quote != "'" {escape = true;active = true}
            else if let open = quote {
                if c == open {quote = nil} else {token.append(c)}
            } else if c == "\"" || c == "'" {quote = c;active = true}
            else if c.isWhitespace {
                if active {list.append(token);token = "";active = false}
            } else {token.append(c);active = true}
        }
        guard !escape,quote == nil else {throw WorkbenchError("请检查参数中的引号和反斜线是否完整。")}
        if active {list.append(token)}
        guard list.count <= 128 else {throw WorkbenchError("每组最多可填写 128 个参数。")}
        for entry in list {
            try check(entry)
            guard !entry.hasPrefix("@"),entry.rangeOfCharacter(from:.controlCharacters) == nil else {
                throw WorkbenchError("不能引用参数文件、使用控制字符或在单个参数内换行。")
            }
        }
        return list
    }

    static func substitute(_ text:String,with values:[String:String]) throws -> String {
        let matches = try NSRegularExpression(pattern:#"\$?\{[^{}]*\}"#)
        let range = NSRange(text.startIndex...,in:text)
        let result = NSMutableString(string:text)
        for match in matches.matches(in:text,range:range).reversed() {
            let key = (text as NSString).substring(with:match.range)
            guard let value = values[key] else {throw WorkbenchError("无法识别启动设置中的替换标记。请检查可用标记列表。")}
            result.replaceCharacters(in:match.range,with:value)
        }
        return result as String
    }
}

// This store is not part of preferences, pack metadata, clones or backup
// imports. Bind an instance's approval to its physical version directory:
// renaming it preserves consent, replacing a folder with the same name does not.
struct LaunchApprovalStore:Equatable {
    let key:String
    init(storage:ProfileStorage,root:URL,instance:String?) throws {
        var identity = storage.directory.standardizedFileURL.path + "\n"
        if let instance {
            guard !instance.isEmpty,!instance.contains("/"),!instance.hasPrefix(".") else {
                throw WorkbenchError("无法确认版本目录。")
            }
            let folder = root.appendingPathComponent("versions").appendingPathComponent(instance)
            let fd = open(LaunchCommand.absolutePath(folder),O_DIRECTORY | O_RDONLY | O_CLOEXEC | O_NOFOLLOW_ANY)
            guard fd >= 0 else {throw WorkbenchError("版本文件夹已移动或包含链接。请刷新后重试。")}
            defer {close(fd)}
            var item = stat()
            guard fstat(fd,&item) == 0 else {throw WorkbenchError("无法读取版本文件夹。")}
            let volume = (try? root.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString) ?? String(item.st_dev)
            identity += "instance/\(volume)/\(item.st_ino)/\(item.st_birthtimespec.tv_sec)/\(item.st_birthtimespec.tv_nsec)"
        } else {identity += "global"}
        key = Data(SHA256.hash(data:Data(identity.utf8))).base64EncodedString()
    }

    #if WORKBENCH_CHECKS
    @MainActor private static var fixture:[String:Data] = [:]
    #else
    private var query:[String:Any] {
        [kSecClass as String:kSecClassGenericPassword,
         kSecAttrService as String:"org.pcllf.workbench.macos.launch-settings.v1",kSecAttrAccount as String:key]
    }
    #endif

    @MainActor func read() throws -> LaunchFields {
        #if WORKBENCH_CHECKS
        guard let data = Self.fixture[key] else {return LaunchFields()}
        #else
        var request = query
        request[kSecReturnData as String] = true
        request[kSecMatchLimit as String] = kSecMatchLimitOne
        var result:CFTypeRef?
        let status = SecItemCopyMatching(request as CFDictionary,&result)
        if status == errSecItemNotFound {return LaunchFields()}
        guard status == errSecSuccess,let data = result as? Data else {
            throw WorkbenchError("无法从本机钥匙串读取高级启动设置，请先解锁钥匙串。")
        }
        #endif
        do {return try JSONDecoder().decode(LaunchFields.self,from:data).validated()}
        catch {throw WorkbenchError("已保存的高级启动设置无效，请在启动选项中重置。")}
    }

    @MainActor func saveConfirmed(_ fields:LaunchFields) throws {
        let settings = try fields.validated()
        let bytes = try JSONEncoder().encode(settings)
        #if WORKBENCH_CHECKS
        Self.fixture[key] = settings == LaunchFields() ? nil:bytes
        #else
        let request = query as CFDictionary
        if settings == LaunchFields() {
            let status = SecItemDelete(request)
            guard status == errSecSuccess || status == errSecItemNotFound else {
                throw WorkbenchError("无法从本机钥匙串清除高级启动设置。")
            }
            return
        }
        let update = [kSecValueData as String:bytes]
        var status = SecItemUpdate(request,update as CFDictionary)
        if status == errSecItemNotFound {
            var value = query
            value[kSecValueData as String] = bytes
            value[kSecAttrLabel as String] = "PCL Living Fork · 已确认的启动设置"
            value[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            status = SecItemAdd(value as CFDictionary,nil)
        }
        guard status == errSecSuccess else {throw WorkbenchError("无法在本机钥匙串保存高级启动设置，请检查权限。")}
        #endif
    }
}
