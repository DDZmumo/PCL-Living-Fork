// SPDX-License-Identifier: MPL-2.0
import Foundation

// Edges always point from a file to its prerequisite. Conflict and optional
// associations are non-directional, and never count as required for install.
struct ModNetwork:Decodable {
    struct Node:Identifiable,Decodable,Hashable {
        let id,name,detail:String
        var project,icon:String?
        var localIcon:Data?
    }
    struct Link:Decodable,Hashable {
        let owner,provider,kind:String
        let uncertain:Bool
        let source:String
        var conflict:Bool {["duplicate","conflict","incompatible"].contains(kind)}
        var directed:Bool {kind != "optional" && kind != "duplicate" && kind != "conflict"}
        var label:String {
            switch kind {
            case "duplicate":return "重复 ID"
            case "conflict":return "冲突"
            case "incompatible":return "版本不匹配"
            case "missing":return "缺失"
            case "optional":return "可选关联"
            case "alternative":return "替代前置"
            default:return uncertain ? "待确认":"需要"
            }
        }
    }
    let origin:String
    var nodes:[Node]
    var links:[Link]
    var total:Int
    var next:Int
    var incomplete:Bool

    func merging(_ batch:ModNetwork)->ModNetwork {
        guard origin == batch.origin else {return batch}
        var result = self
        var indices = Dictionary(uniqueKeysWithValues:nodes.indices.map{(nodes[$0].id,$0)})
        for node in batch.nodes {
            if let index = indices[node.id] {
                if node.project != nil {result.nodes[index] = node}
            } else {
                indices[node.id] = result.nodes.count
                result.nodes.append(node)
            }
        }
        var seen = Set(links)
        for link in batch.links where seen.insert(link).inserted {result.links.append(link)}
        result.next = batch.next
        result.incomplete = batch.incomplete
        result.total = max(batch.total,result.nodes.count)
        return result
    }

    // The selected file is already available even if neighboring requests fail.
    static func declared(project:Project,release:ResourceRelease)->Self {
        var nodes = [Node(id:project.id,name:project.title,detail:release.file,project:project.id,icon:project.icon)]
        var links = [Link]()
        var ids:Set<String> = [project.id]
        for requirement in release.required {
            guard let id = requirement.project ?? requirement.revision.map({"version:"+$0}),ids.insert(id).inserted else {continue}
            nodes.append(.init(id:id,name:requirement.project ?? requirement.revision ?? id,
                               detail:requirement.revision ?? "",project:requirement.project))
            links.append(.init(owner:project.id,provider:id,kind:"required",uncertain:false,source:"所选文件 · "+release.file))
        }
        return .init(origin:project.id,nodes:nodes,links:links,total:nodes.count,next:-1,incomplete:false)
    }

    static func installed(_ graph:DependencyGraph,origin:String)->Self {
        let edges = graph.links ?? []
        var nodes = graph.mods.map {item in
            Node(id:item.id,name:item.name,detail:[item.version,item.id,item.enabled ? "":"未启用"]
                .filter{!$0.isEmpty}.joined(separator:" · "),localIcon:item.icon)
        }
        var ids = Set(nodes.map(\.id))
        for link in edges where link.kind == "missing" && ids.insert(link.provider).inserted {
            nodes.append(.init(id:link.provider,name:String(link.provider.dropFirst("requirement:".count)),detail:"缺少前置 · "+link.source))
        }
        return .init(origin:origin,nodes:nodes,links:edges,total:nodes.count,next:-1,incomplete:graph.truncated == true)
    }
}

struct StarLayout {
    enum Role:String {
        case selected = "当前",required = "前置",dependent = "被依赖",shared = "共用前置",optional = "可选",
             problem = "冲突或缺失",alternative = "替代前置"
    }
    static let card = CGSize(width:138,height:44)
    let center:ModNetwork.Node
    let nodes:[ModNetwork.Node]
    let links:[ModNetwork.Link]
    let total:Int
    let roles:[String:Role]
    let points:[String:CGPoint]
    let extent:CGSize

    // Breadth-first selection reserves the drawing budget for immediate
    // neighbors. The elliptical rings use LF's 164×78 spacing and push
    // colliding cards outward along their individual spokes.
    init?(_ graph:ModNetwork,focus:String?,limit:Int,includeOptional:Bool = true) {
        let byID = Dictionary(graph.nodes.map{($0.id,$0)},uniquingKeysWith:{a,_ in a})
        guard let current = byID[focus ?? graph.origin] ?? byID[graph.origin] ?? graph.nodes.first else {return nil}
        center = current
        var adjacent = [String:[ModNetwork.Link]]()
        for edge in graph.links where (includeOptional || edge.kind != "optional") && byID[edge.owner] != nil && byID[edge.provider] != nil {
            adjacent[edge.owner,default:[]].append(edge)
            adjacent[edge.provider,default:[]].append(edge)
        }
        var ordered = [current.id]
        var seen:Set<String> = [current.id]
        var offset = 0
        while offset < ordered.count {
            let id = ordered[offset]
            offset += 1
            for link in adjacent[id] ?? [] {
                let neighbor = id == link.owner ? link.provider:link.owner
                if seen.insert(neighbor).inserted {ordered.append(neighbor)}
            }
        }
        total = ordered.count
        ordered = Array(ordered.prefix(min(100,max(1,limit))))
        let visible = Set(ordered)
        nodes = ordered.compactMap{byID[$0]}
        links = graph.links.filter{visible.contains($0.owner) && visible.contains($0.provider) && (includeOptional || $0.kind != "optional")}
        let direct = Set((adjacent[current.id] ?? []).filter{$0.owner == current.id && $0.kind == "required"}.map(\.provider))
        var role:[String:Role] = [current.id:.selected]
        for id in ordered.dropFirst() {
            let connections = adjacent[id] ?? []
            if connections.contains(where:{$0.conflict || $0.kind == "missing"}) {role[id] = .problem}
            else if connections.contains(where:{$0.kind == "alternative"}) {role[id] = .alternative}
            else if direct.contains(id) {role[id] = .required}
            else if connections.contains(where:{$0.provider == current.id && $0.directed}) {role[id] = .dependent}
            else if connections.contains(where:{$0.owner == id && $0.directed && direct.contains($0.provider)}) {role[id] = .shared}
            else if connections.contains(where:{$0.directed && role[$0.owner] != nil}) {role[id] = .required}
            else if connections.contains(where:{$0.directed && role[$0.provider] != nil}) {role[id] = .dependent}
            else {role[id] = .optional}
        }
        roles = role
        var positions:[String:CGPoint] = [current.id:.zero]
        var ring = 1,start = 1
        var width = Self.card.width/2+12,height = Self.card.height/2+12
        while start < ordered.count {
            let remaining = ordered.count-start
            let count = remaining <= 8*ring+1 ? remaining:8*ring
            for i in 0..<count {
                let angle = Double.pi*(Double(2*i)+(count>3 && !ring.isMultiple(of:2) ? 1:0))/Double(count)
                var radius = Double(ring)
                var point:CGPoint
                repeat {
                    point = .init(x:radius*164*cos(angle),y:radius*78*sin(angle))
                    radius += 0.1
                } while positions.values.contains{abs(point.x-$0.x)<Self.card.width+10 && abs(point.y-$0.y)<Self.card.height+8}
                width = max(width,abs(point.x)+Self.card.width/2+10)
                height = max(height,abs(point.y)+Self.card.height/2+10)
                positions[ordered[start+i]] = point
            }
            start += count
            ring += 1
        }
        points = positions
        extent = CGSize(width:width*2,height:height*2)
    }
}
