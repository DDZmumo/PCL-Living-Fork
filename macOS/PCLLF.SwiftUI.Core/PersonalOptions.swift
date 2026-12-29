// SPDX-License-Identifier: MPL-2.0
import Foundation

struct PersonalOptionsPlan:Decodable {
    struct Conflict:Decodable {
        let game,profile,baseline:String?
    }
    struct Option:Decodable,Identifiable {
        let id,title,category,kind:String
        let maximum:Int
        let hasLocal,changed:Bool
        let local,saved,localLabel,savedLabel:String?
        let conflict:Conflict?
        var fallback:String {
            if kind == "key" {return "key.keyboard.unknown"}
            if kind == "toggle" {return id == "bobView" ? "true":"false"}
            return id == "fov" ? "70":id == "mouseSensitivity" ? "0.5":"1"
        }
        func slider(_ value:String)->Double {
            let number = Double(value) ?? 0
            return min(Double(maximum),max(0,(id == "fov" ? number-30:number*Double(maximum)).rounded()))
        }
        func value(_ slider:Double)->String {
            id == "fov" ? String(Int(slider.rounded())+30):String(slider.rounded()/Double(maximum))
        }
        func label(_ slider:Double)->String {
            id == "fov" ? "\(Int(slider)+30)°":"\(Int(slider))%"
        }
    }
    let stamp,message:String
    let source,updated:String?
    let hasFile:Bool
    let rows:[Option]
    var conflicts:[Option] {rows.filter{$0.conflict != nil}}
    var categories:[String] {
        rows.reduce(into:[]){values,item in if !values.contains(item.category) {values.append(item.category)}}
    }
    var allKeys:Set<String> {Set(rows.map(\.id))}
}

extension Preferences {
    func followsPersonal(_ id:String,in root:URL)->Bool {
        personalSync == true && overrides[instanceKey(id,in:root)]?.independentOptions != true && personalKeys?.isEmpty != true
    }
    func personalRequest(_ id:String?,root:URL,storage:ProfileStorage)->Parameters {
        var request:Parameters = ["profileRoot":storage.directory.path,"writeBack":personalWriteBack == true]
        if let id {
            request["root"] = root.path
            request["id"] = id
            request["shared"] = overrides[instanceKey(id,in:root)]?.shared == true
            request["enabled"] = followsPersonal(id,in:root)
            request["gameVolume"] = gameVolume ?? ""
        }
        if let personalKeys {request["keys"] = personalKeys.sorted()}
        return request
    }
}

// Keep a baseline only for the lifetime of the child. The native launcher
// is the authority for a clean exit; a stopped or crashed game never writes back.
struct PersonalSyncRun {
    struct Snapshot:Codable {
        let context:String
        let baseline:[String:String]
        let started:Int64
    }
    let input:Parameters
    let session:Snapshot

    static func prepare(item:Instance,selection:Preferences,root:URL,storage:ProfileStorage) async throws -> Self? {
        // A version explicitly excluded from launcher-managed options must
        // keep its file byte-for-byte, including when it omits the lang key.
        guard selection.overrides[selection.instanceKey(item.id,in:root)]?.independentOptions != true else {return nil}
        // First-run language also applies when template synchronization is off.
        struct Prepared:Decodable {let session:Snapshot?}
        var request = selection.personalRequest(item.id,root:root,storage:storage)
        request["action"] = "prepare"
        request["firstChinese"] = selection.firstChinese ?? true
        let result:Prepared = try await Core.call(.personalOptions,request)
        guard let session = result.session else {return nil}
        return Self(input:request,session:session)
    }

    func capture() async throws -> String {
        var request = input
        request["action"] = "capture"
        request["session"] = try JSONSerialization.jsonObject(with:JSONEncoder().encode(session))
        let result:PublishedFile = try await Core.call(.personalOptions,request)
        return result.id
    }
}
