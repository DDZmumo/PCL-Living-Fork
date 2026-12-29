// SPDX-License-Identifier: MPL-2.0
import Foundation

struct CombinedSearchBatch:Decodable {
    let projects:[Project]
    let cursor:[String:Int]
    let more:Bool
    let warning:String?
}

struct CombinedSearchFeed {
    private(set) var projects:[Project] = []
    private var ids:[String:Int] = [:]
    private(set) var cursor = [String:Int]()
    private(set) var more = true
    private(set) var warning:String?

    mutating func append(_ batch:CombinedSearchBatch) {
        if let note = batch.warning {warning = note}
        for item in batch.projects {
            // LF collapses similar records within a provider batch. Remember
            // both IDs for cross-page collisions, including reversed priority.
            let known = ids[item.id] ?? item.alternateID.flatMap{ids[$0]}
            if let known {
                if let other = item.alternateID,projects[known].alternateID == nil {
                    let alias = projects[known].id == item.id ? other:item.id
                    projects[known].alternateID = alias
                    ids[alias] = known
                }
                continue
            }
            ids[item.id] = projects.count
            if let alias = item.alternateID {ids[alias] = projects.count}
            projects.append(item)
        }
        more = batch.more && batch.cursor != cursor
        cursor = batch.cursor
    }

    func page(offset:Int,limit:Int)->SearchResults {
        let values = Array(projects.dropFirst(offset).prefix(limit))
        return SearchResults(projects:values,total:projects.count+(more ? 1:0),returned:values.count)
    }
}

enum ProjectCompatibility {
    case matches,unverified,mismatch
}

extension Project {
    func compatibility(game:String,loader:String,files:[String:[String]]? = nil,partial:Bool=false)->ProjectCompatibility {
        let key = loader.lowercased()
        let pairs = files ?? verifiedPairs
        let matchesGame = game.isEmpty || gameVersions?.contains(game) == true || pairs?[game] != nil
        let matchesLoader = key.isEmpty || loaders?.contains(key) == true || pairs?.values.contains(where:{$0.contains(key)}) == true
        guard matchesGame,matchesLoader else {return partial ? .unverified:.mismatch}
        guard !game.isEmpty,!key.isEmpty else {return .matches}
        if pairs?[game]?.contains(key) == true {return .matches}
        // A complete file list obtained from the detail page can rule out a
        // combination. Project tags and partial indexes cannot do so alone.
        return files == nil || partial ? .unverified:.mismatch
    }
    static func versionPairs(_ versions:[ResourceRelease])->[String:[String]] {
        var pairs = [String:Set<String>]()
        for file in versions {
            for game in file.games where !game.isEmpty {pairs[game,default:[]].formUnion(file.loaders)}
        }
        return pairs.mapValues{$0.sorted()}
    }
}

extension WorkbenchStore {
    func recordCompatibility(_ versions:[ResourceRelease],for project:Project,partial:Bool=false) {
        guard project.category == .mod,!versions.isEmpty else {return}
        var pairs = Project.versionPairs(versions)
        if partial {
            let existing=downloadHistory.filePairs[project.id] ?? project.verifiedPairs ?? [:]
            pairs.merge(existing){Array(Set($0+$1)).sorted()}
            downloadHistory.partialPairs.insert(project.id)
        } else {
            downloadHistory.partialPairs.remove(project.id)
        }
        downloadHistory.filePairs[project.id] = pairs
        guard var stored = settings.projects.first(where:{$0.id == project.id && $0.kind == project.kind}),
              let index = settings.projects.firstIndex(of:stored) else {return}
        stored.verifiedPairs = pairs
        settings.projects[index] = stored
    }
}
