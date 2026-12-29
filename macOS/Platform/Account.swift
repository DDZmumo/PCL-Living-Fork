// SPDX-License-Identifier: MPL-2.0
import Foundation
import Security

struct Identity: Codable, Identifiable, Hashable, Sendable {
    let id: String
    let name: String
}

struct Session: Sendable {
    let player: Identity
    let token: String
    let xuid: String
    let clientID: String
    let demo: Bool
    var multiplayer = false
    var chat = false
    var skin:URL?
    static var trial: Session {demo(name:"Player")}
    static func demo(name:String) -> Session {
        Session(player:Identity(id:"00000000000000000000000000000000",name:name),
                token:"0",xuid:"0",clientID:"0",demo:true)
    }
}

struct DeviceTicket: Sendable {
    let code: String
    let link: URL
    let device: String
    let expires: Date
    let interval: Int
    init(_ data:Object,now:Date = Date()) throws {
        guard let value = data.str("user_code").word,value.count<=32,
              !value.unicodeScalars.contains(where:CharacterSet.controlCharacters.contains),
              let secret = data.str("device_code").word,secret.count<=8192,
              let url = URL(string:data.str("verification_uri")),
              OriginPolicy.valid(url,hosts:["www.microsoft.com","microsoft.com","login.microsoftonline.com","aka.ms"]),
              data.num("expires_in") > 0 else { throw Issue("无法生成登录验证码。") }
        code=value;link=url;device=secret
        expires=now.addingTimeInterval(Double(min(1800,data.num("expires_in"))))
        interval=min(60,max(5,data.num("interval")))
    }
}

enum CredentialVault {
    static func query(_ id: String) -> [String:Any] {
        [kSecClass as String:kSecClassGenericPassword,
         kSecAttrService as String:"\(Bundle.main.bundleIdentifier ?? "org.pcllf.macos.classic").ms.\(Product.microsoftID)",
         kSecAttrAccount as String:id, kSecAttrSynchronizable as String:false]
    }
    static func put(_ value:String,id:String) throws {
        let key = query(id), data = Data(value.utf8)
        let status = SecItemUpdate(key as CFDictionary,[kSecValueData as String:data] as CFDictionary)
        if status == errSecItemNotFound {
            var record = key
            record[kSecValueData as String] = data
            record[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            guard SecItemAdd(record as CFDictionary,nil) == errSecSuccess else { throw Issue("无法保存到系统钥匙串。") }
        } else if status != errSecSuccess { throw Issue("无法更新系统钥匙串。") }
    }
    static func get(_ id:String) throws -> String {
        var query = query(id)
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        query[kSecReturnData as String] = true
        var result: CFTypeRef?
        guard SecItemCopyMatching(query as CFDictionary,&result) == errSecSuccess, let data = result as? Data,
              let token = String(data:data,encoding:.utf8),!token.isEmpty else { throw Issue("无法读取登录凭据，请重新登录。") }
        return token
    }
    static func remove(_ id:String) throws {
        let status = SecItemDelete(query(id) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else { throw Issue("无法从钥匙串移除此账号。") }
    }
}

enum Microsoft {
    #if PCLLF_OFFLINE_TESTS
    typealias Service = AccountFixture
    #else
    private enum Service {
        static let clientID = Product.microsoftID
        typealias Vault = CredentialVault
        static func wait(_ seconds:Int) async throws {
            try await Task.sleep(nanoseconds:UInt64(seconds)*1_000_000_000)
        }
        static func send(_ request:URLRequest) async throws -> (Data,Int) {
            let (data,response) = try await HTTP.session.data(for:request)
            return (data,(response as? HTTPURLResponse)?.statusCode ?? 0)
        }
    }
    #endif
    static let base = "https://login.microsoftonline.com/consumers/oauth2/v2.0/"
    static let xbox = "https://user.auth.xboxlive.com/user/authenticate"
    static let xsts = "https://xsts.auth.xboxlive.com/xsts/authorize"
    static let mc = "https://api.minecraftservices.com/"
    static let scope = "XboxLive.signin offline_access"
    static func encode(_ fields:[String:String]) -> Data {
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn:"-._~"))
        let text = fields.sorted{$0.key<$1.key}.map { k,v in
            k + "=" + (v.addingPercentEncoding(withAllowedCharacters:allowed) ?? "")
        }.joined(separator:"&")
        return Data(text.utf8)
    }
    static func request(_ address:String, form:[String:String]? = nil, body:Object? = nil, token:String? = nil) async throws -> Object {
        try Task.checkCancellation()
        guard UUID(uuidString:Service.clientID) != nil, let url = URL(string:address),OriginPolicy.valid(url,hosts:OriginPolicy.accounts) else {
            throw Issue("此构建未配置微软登录。")
        }
        var r = URLRequest(url:url)
        r.setValue("application/json",forHTTPHeaderField:"Accept")
        if let form = form {
            r.httpMethod = "POST"
            r.httpBody = encode(form)
            r.setValue("application/x-www-form-urlencoded",forHTTPHeaderField:"Content-Type")
        }
        if let body = body {
            r.httpMethod = "POST"
            r.httpBody = try JSONSerialization.data(withJSONObject:body,options:.withoutEscapingSlashes)
            r.setValue("application/json",forHTTPHeaderField:"Content-Type")
        }
        if let token = token {
            guard url.host=="api.minecraftservices.com",!token.isEmpty,token.utf8.count<=65536,
                  !token.unicodeScalars.contains(where:CharacterSet.whitespacesAndNewlines.union(.controlCharacters).contains) else {
                throw Issue("Minecraft 登录令牌无效。")
            }
            r.setValue("Bearer " + token,forHTTPHeaderField:"Authorization")
        }
        let (data,status) = try await Service.send(r)
        try Task.checkCancellation()
        guard data.count<=4*1024*1024 else {throw Issue("登录服务响应过大。")}
        let json = (try? parseObject(data)) ?? [:]
        if (200...299).contains(status) {
            guard !json.isEmpty else {throw Issue("登录服务响应无效。")}
            return json
        }
        if status == 429 {throw Issue("登录请求过于频繁，请稍后重试。")}
        if (500...599).contains(status) {throw Issue("登录服务暂时不可用，请稍后重试。")}
        if address.hasPrefix(base),["invalid_client","unauthorized_client"].contains(json.str("error")) {
            throw Issue("Microsoft 未允许此应用使用设备登录，请联系发行者。")
        }
        if address == base+"token" {
            switch json.str("error") {
            case "authorization_pending","slow_down": return json
            case "authorization_declined","access_denied": throw Issue("已拒绝本次授权。")
            case "expired_token","bad_verification_code":throw Issue("验证码已过期，请重新登录。")
            default: throw Issue("微软登录已过期或被拒绝，请重新授权。")
            }
        }
        if address == xsts && json.num("XErr") == 2148916238 { throw Issue("此账户需要家庭组织者在 Microsoft 家庭中完成设置。") }
        if address == xsts && json.num("XErr") == 2148916233 { throw Issue("请先在 Xbox 官网创建玩家档案。") }
        if address.hasSuffix("/minecraft/profile") && status == 404 { throw Issue("没有找到 Java 版角色，请先在 Minecraft 官网完成角色设置。") }
        if status == 403 { throw Issue("服务拒绝授权。请检查账号权限及此发行版的 Minecraft API 审核状态。") }
        throw Issue("登录服务 \(url.host ?? "") 返回 HTTP \(status)。")
    }
    static func begin() async throws -> DeviceTicket {
        let data = try await request(base+"devicecode?mkt=zh-CN",form:["client_id":Service.clientID,"scope":scope])
        return try DeviceTicket(data)
    }
    static func signIn(_ ticket:DeviceTicket) async throws -> Session {
        var wait = ticket.interval
        while Date() < ticket.expires {
            try await Service.wait(wait)
            guard Date()<ticket.expires else {break}
            let result = try await request(base+"token",form:["grant_type":"urn:ietf:params:oauth:grant-type:device_code",
                                              "client_id":Service.clientID,"device_code":ticket.device])
            if result.str("error") == "authorization_pending" { continue }
            if result.str("error") == "slow_down" { wait += 5;continue }
            guard !result.str("refresh_token").isEmpty else { throw Issue("未获长期登录授权，请重新登录。") }
            let session = try await exchange(result.str("access_token"))
            try Task.checkCancellation()
            try Service.Vault.put(result.str("refresh_token"),id:session.player.id)
            return session
        }
        throw Issue("验证码已过期，请重新登录。")
    }
    static func refresh(_ profile:Identity) async throws -> Session {
        try Task.checkCancellation()
        let refresh = try Service.Vault.get(profile.id)
        let result = try await request(base+"token",form:["grant_type":"refresh_token","client_id":Service.clientID,
                                                         "scope":scope,"refresh_token":refresh])
        let session = try await exchange(result.str("access_token"))
        guard session.player.id == profile.id else { throw Issue("当前角色与已保存账号不一致，请重新登录。") }
        try Task.checkCancellation()
        if let changed = result.str("refresh_token").word { try Service.Vault.put(changed,id:profile.id) }
        return session
    }
    static func exchange(_ msa:String) async throws -> Session {
        guard !msa.isEmpty else { throw Issue("授权响应无效。") }
        let user = try await request(xbox,body:[
            "Properties":["AuthMethod":"RPS","SiteName":"user.auth.xboxlive.com","RpsTicket":"d="+msa],
            "RelyingParty":"http://auth.xboxlive.com","TokenType":"JWT"
        ])
        guard let xbl = user.str("Token").word else { throw Issue("未获取到 Xbox 用户信息。") }
        let permit = try await request(xsts,body:[
            "Properties":["SandboxId":"RETAIL","UserTokens":[xbl]] as Object,
            "RelyingParty":"rp://api.minecraftservices.com/","TokenType":"JWT"
        ])
        guard let claims = permit.obj("DisplayClaims").list("xui").first,let hash = claims.str("uhs").word,
              let proof = permit.str("Token").word else { throw Issue("Xbox 未授予游戏访问权限。") }
        let auth = try await request(mc+"authentication/login_with_xbox",body:["identityToken":"XBL3.0 x=\(hash);\(proof)"])
        guard let access = auth.str("access_token").word else { throw Issue("Minecraft 登录令牌无效。") }
        let entitlement = try await request(mc+"entitlements/mcstore",token:access)
        guard !entitlement.list("items").isEmpty else { throw Issue("该账号没有返回 Java 版游戏权益。请核对正版授权，或选择试玩。") }
        let profile = try await request(mc+"minecraft/profile",token:access)
        guard profile.str("id").count == 32, profile.str("id").isHex, let name = profile.str("name").word else { throw Issue("无法确认 Java 版角色。") }
        let attributes = try await request(mc+"player/attributes",token:access)
        let allowed = attributes.obj("privileges")
        let blocked = attributes.obj("banStatus").obj("bannedScopes")
        let multiplayer = allowed.obj("multiplayerServer").flag("enabled") && blocked.isEmpty
        let chat = multiplayer && allowed.obj("onlineChat").flag("enabled")
        return Session(player:Identity(id:profile.str("id"),name:name),token:access,xuid:claims.str("xid").word ?? "0",
                       clientID:Service.clientID,demo:false,multiplayer:multiplayer,chat:chat,skin:ProfileSkin.active(profile))
    }
}

