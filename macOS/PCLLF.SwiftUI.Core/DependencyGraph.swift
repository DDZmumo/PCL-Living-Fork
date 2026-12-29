// SPDX-License-Identifier: MPL-2.0
import Foundation

struct DependencyGraph: Decodable {
    struct Mod: Identifiable, Decodable {
        let id, name, version, summary: String
        let icon: Data?
        let enabled: Bool
        let loaderIDs, requires, dependents, issues: [String]
        var duplicate:Bool?
        var translatedName:String?
    }
    let count: Int
    let errors, warnings: [String]
    let mods: [Mod]
    let indexHit, indexPersisted: Bool
    let archivesRead: Int
    var links:[ModNetwork.Link]?
    var truncated:Bool?
}
