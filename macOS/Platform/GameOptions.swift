// SPDX-License-Identifier: MPL-2.0
import Foundation

struct GameOptions:Decodable,Sendable {
    struct Definition:Decodable,Identifiable,Sendable {
        let key:String,title:String,category:String
        var id:String {key}
    }
    struct Bound:Decodable,Identifiable,Sendable {
        let key:String,name:String,owners:String
        let saved:Bool,sharedCount:Int
        let value:String?,normalized:String?
        var id:String {key}
    }
    let entries:[String:String],hash:String,exists:Bool,definitions:[Definition],bindings:[Bound]
    static func request(_ entry:Instance,_ action:String,expected:String? = nil) throws -> Object {
        _ = try entry.game.confined("options.txt")
        var result:Object = ["operation":action,"version":entry.base,"folder":entry.game.path]
        if let expected {result["expected"] = expected}
        return result
    }
    static func read(_ entry:Instance) async throws -> GameOptions {
        let response = try await CoreBridge.response(.options,request(entry,"read"))
        return try JSONDecoder().decode(Self.self,from:response)
    }
    static func write(_ entry:Instance,values:[String:String],expected:String? = nil) async throws {
        var payload = try request(entry,"write",expected:expected)
        payload["values"] = values
        _ = try await CoreBridge.call(.options,payload)
    }
    func assign(_ entry:Instance,item:Bound,key:String) async throws {
        var payload = try Self.request(entry,"bind",expected:hash)
        payload["key"] = item.key
        if item.saved {payload["previous"] = item.value}
        payload["value"] = key
        _ = try await CoreBridge.call(.options,payload)
    }
    static func prepare(_ entry:Instance,preferences:Preferences) async throws {
        if preferences.syncPersonal && !preferences.dontSync.contains(entry.id) && !preferences.globalOptions.isEmpty {
            try await write(entry,values:preferences.globalOptions)
        }
        if preferences.useChinese {
            _ = try await CoreBridge.call(.options,request(entry,"language"))
        }
    }
}
