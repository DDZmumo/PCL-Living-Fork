// SPDX-License-Identifier: MPL-2.0
// The offline test executable uses a fixed response queue. It can neither send
// an account request nor read/write a system Keychain item through this adapter.
import Foundation

enum AccountFixture {
    static let clientID = "00000000-0000-0000-0000-000000000000"
    static let profile = String(repeating:"a",count:32)
    static var replies:[(String,Int,Object)] = []
    static var requests:[URLRequest] = []
    static var waits:[Int] = []
    enum Vault {
        static var values:[String:String] = [:]
        static func put(_ value:String,id:String) throws {values[id]=value}
        static func get(_ id:String) throws -> String {
            guard let value = values[id] else {throw Issue("No test login")}
            return value
        }
    }
    static func wait(_ seconds:Int) async throws {
        try Task.checkCancellation()
        waits.append(seconds)
    }
    static func send(_ request:URLRequest) async throws -> (Data,Int) {
        guard !replies.isEmpty else {throw Issue("Unexpected account request")}
        let (expected,status,json) = replies.removeFirst()
        guard request.url?.absoluteString==expected else {throw Issue("Incorrect service order")}
        requests.append(request)
        return (try JSONSerialization.data(withJSONObject:json),status)
    }
    static func exchange(id:String = profile,permissions:Object = [:]) -> [(String,Int,Object)] {
        [(Microsoft.xbox,200,["Token":"test-user"]),
         (Microsoft.xsts,200,["DisplayClaims":["xui":[["uhs":"123","xid":"456"]]],"Token":"test-xsts"]),
         (Microsoft.mc+"authentication/login_with_xbox",200,["access_token":"test-mc"]),
         (Microsoft.mc+"entitlements/mcstore",200,["items":[["name":"game_minecraft"]]]),
         (Microsoft.mc+"minecraft/profile",200,["id":id,"name":"TestPlayer","skins":[["state":"INACTIVE","url":"https://untrusted.invalid"],["state":"ACTIVE","url":"http://textures.minecraft.net/texture/"+String(repeating:"b",count:64)]]]),
         (Microsoft.mc+"player/attributes",200,["privileges":permissions,"banStatus":["bannedScopes":Object()]])]
    }
    static func clear() {
        replies=[];requests=[];waits=[];Vault.values=[:]
    }
}

extension Tests {
    static func accountChecks() async throws {
        typealias F = AccountFixture
        F.clear()
        defer {F.clear()}
        let device = Microsoft.base+"devicecode?mkt=zh-CN", token = Microsoft.base+"token"
        let both:Object = ["multiplayerServer":["enabled":true],"onlineChat":["enabled":true]]
        let ticket:Object = ["user_code":"TEST","device_code":"test-code","verification_uri":"https://www.microsoft.com/link","interval":5,"expires_in":900]
        F.replies = [(device,200,ticket),(token,400,["error":"authorization_pending"]),(token,400,["error":"slow_down"]),
                     (token,200,["access_token":"test-ms","refresh_token":"test-first"])]
        F.replies += F.exchange(permissions:both)
        let challenge = try await Microsoft.begin()
        let account = try await Microsoft.signIn(challenge)
        try expect(F.waits == [5,5,10] && F.replies.isEmpty,"device code backoff and polling")
        try expect(account.skin?.absoluteString=="https://textures.minecraft.net/texture/"+String(repeating:"b",count:64),"active skin URL on authenticated profile")
        try expect(!account.demo && account.player.id==F.profile && account.player.name=="TestPlayer" && account.xuid=="456","Microsoft profile mapping")
        try expect(account.multiplayer && account.chat && account.clientID==F.clientID,"confirmed privileges")
        try expect(F.Vault.values == [F.profile:"test-first"],"only refresh material stored")
        func form(_ i:Int)->String {String(decoding:F.requests[i].httpBody ?? Data(),as:UTF8.self)}
        try expect(form(0).contains("client_id="+F.clientID) && form(0).contains("XboxLive.signin%20offline_access"),"device authorization form")
        try expect(form(1).contains("device_code=test-code") && !form(1).contains("client_secret"),"public client only")
        try expect(try parseObject(F.requests[4].httpBody ?? Data()).obj("Properties").str("RpsTicket")=="d=test-ms","Xbox ticket")
        try expect(try parseObject(F.requests[5].httpBody ?? Data()).obj("Properties").strings("UserTokens")==["test-user"],"XSTS token request")
        try expect(try parseObject(F.requests[6].httpBody ?? Data()).str("identityToken")=="XBL3.0 x=123;test-xsts","Minecraft exchange")
        try expect(F.requests.prefix(7).allSatisfy{$0.httpMethod=="POST" && $0.value(forHTTPHeaderField:"Authorization")==nil},"no bearer on token requests")
        try expect(F.requests.suffix(3).allSatisfy{$0.httpMethod=="GET" && $0.value(forHTTPHeaderField:"Authorization")=="Bearer test-mc"},"bearer restricted to Minecraft")
        F.replies = [(token,200,["access_token":"test-ms","refresh_token":"test-second"])]
        F.replies += F.exchange(permissions:["onlineChat":["enabled":true]])
        let refreshed = try await Microsoft.refresh(account.player)
        try expect(form(10).contains("refresh_token=test-first") && F.Vault.values[F.profile]=="test-second","rotate refresh token")
        try expect(!refreshed.chat && !refreshed.multiplayer,"missing multiplayer permission stays disabled")
        F.replies = F.exchange(permissions:both)
        F.replies[5].2["banStatus"] = ["bannedScopes":["MULTIPLAYER":Object()]]
        let restricted = try await Microsoft.exchange("test-ms")
        try expect(!restricted.multiplayer && !restricted.chat,"preserve service restrictions")
        F.replies = F.exchange(permissions:["multiplayerServer":["enabled":true]])
        let noChat = try await Microsoft.exchange("test-ms")
        try expect(noChat.multiplayer && !noChat.chat,"chat denied separately")
        F.replies = [(token,200,["access_token":"test-ms","refresh_token":"wrong-profile"])]
        F.replies += F.exchange(id:String(repeating:"b",count:32))
        var rejected = false
        do {_ = try await Microsoft.refresh(account.player)} catch {rejected=true}
        try expect(rejected && F.Vault.values==[F.profile:"test-second"],"profile mismatch cannot replace refresh material")
        F.replies = Array(F.exchange().prefix(4))
        F.replies[3].2 = ["items":[Object]()]
        rejected=false
        do {_ = try await Microsoft.exchange("test-ms")} catch let e as Issue {rejected=e.reason.contains("权益")}
        try expect(rejected && F.replies.isEmpty,"no entitlement cannot continue to profile")
        let cases:[(String,Int,Object,String)] = [
            (device,400,["error":"unauthorized_client"],"发行者"),(token,400,["error":"access_denied"],"拒绝"),
            (token,400,["error":"expired_token"],"过期"),(Microsoft.xsts,401,["XErr":2148916238],"家庭"),
            (Microsoft.xsts,401,["XErr":2148916233],"Xbox"),(Microsoft.mc+"minecraft/profile",404,[:],"角色"),
            (Microsoft.mc+"authentication/login_with_xbox",403,[:],"审核"),(device,429,[:],"频繁"),
            (token,503,[:],"稍后"),(token,200,[:],"无效")
        ]
        for (url,status,body,reason) in cases {
            F.replies = [(url,status,body)]
            rejected=false
            do {_ = try await Microsoft.request(url)} catch let e as Issue {rejected=e.reason.contains(reason)}
            try expect(rejected && F.replies.isEmpty,"service refusal "+reason)
        }
        let before = F.requests.count
        for (url,bearer) in [(Microsoft.xbox,"test-mc"),(Microsoft.mc+"minecraft/profile","test\nvalue"),("https://example.org","test-mc")] {
            F.replies = [(url,200,["ok":true])]
            rejected=false
            do {_ = try await Microsoft.request(url,token:bearer)} catch {rejected=true}
            try expect(rejected && F.requests.count==before,"blocked invalid bearer request")
        }
        F.replies = [(token,400,["error":"authorization_declined"])]
        rejected=false
        do {_ = try await Microsoft.signIn(challenge)} catch let e as Issue {rejected=e.reason.contains("拒绝")}
        try expect(rejected && F.Vault.values==[F.profile:"test-second"],"declined login has no effect on existing profile")
    }
}
