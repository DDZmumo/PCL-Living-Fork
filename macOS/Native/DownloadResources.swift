// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct DownloadSearch:View {
    @Environment(\.workbench) private var style
    @Binding var text:String
    var placeholder = "搜索"
    var live = false
    let search:()->Void
    var body:some View {
        HStack(spacing:8) {
            LauncherGlyph(symbol:"magnifyingglass",size:15).opacity(0.8)
            TextField(placeholder,text:$text).textFieldStyle(.plain).font(.system(size:14))
                .onSubmit(search).accessibilityLabel(placeholder)
            if !text.isEmpty {
                IconAction(symbol:"xmark",help:"清空搜索",size:26){text = "";search()}
            }
            if !live {
                Button("搜索",action:search).buttonStyle(Feedback()).font(.system(size:13))
                    .frame(width:52,height:28).background(style.selection,in:RoundedRectangle(cornerRadius:7))
            }
        }.padding(.leading,10).padding(.trailing,2).frame(height:32).frosted(radius:8)
    }
}

extension Project {
    var category:ContentType? {ContentType.allCases.first{$0 != .game && $0.key == kind}}
    var webURL:URL? {
        guard category != nil,!id.isEmpty,id.allSatisfy({$0.isASCII && ($0.isLetter || $0.isNumber)}) else {return nil}
        return URL(string:"https://modrinth.com/" + kind + "/" + id)
    }
    var countLabel:String {
        if downloads > 100_000_000 {return (Double(downloads)/100_000_000).formatted(.number.precision(.fractionLength(0...2)))+" 亿"}
        if downloads > 100_000 {return String(downloads / 10_000)+" 万"}
        return String(downloads)
    }
    var rangeLabel:String {
        guard let first = gameVersions?.first,let last = gameVersions?.last else {return ""}
        return first == last ? first : first + " – " + last
    }
    func tagName(_ key:String) -> String {
        category?.tags.first{$0.0 == key}?.1 ?? key
    }
    var loaderLabel:String {
        (loaders ?? []).map { value in
            Loader.allCases.first{$0.key == value}?.rawValue ?? value.capitalized
        }.joined(separator:" / ")
    }
}

struct ProjectMark:View {
    @Environment(\.workbench) private var style
    let project:Project
    var body:some View {
        ZStack {
            if let text = project.icon,let url = URL(string:text),url.scheme == "https",
               url.host == "cdn.modrinth.com",url.user == nil,url.port == nil {
                AsyncImage(url:url) {phase in
                    if let image = phase.image {image.resizable().scaledToFit()}
                    else {LauncherGlyph(symbol:project.category?.icon ?? "shippingbox",size:19)}
                }
            } else {LauncherGlyph(symbol:project.category?.icon ?? "shippingbox",size:19)}
        }.frame(width:32,height:32).clipShape(RoundedRectangle(cornerRadius:7))
            .background(style.selection,in:RoundedRectangle(cornerRadius:7))
            .accessibilityLabel(project.category?.rawValue ?? "资源")
    }
}

private struct DownloadFilter:Hashable {
    var version = ""
    var tag = ""
    var loader = ""
}

private struct SearchPage:Hashable {
    var query = ""
    var filter = DownloadFilter()
    var offset = 0
}

// Detail pages replace the content view. Retain only the last user query for
// each category, with results fetched afresh on return.
@MainActor final class DownloadHistory {
    fileprivate var browse:[ContentType:SearchPage] = [:]
    fileprivate var context:[ContentType:String] = [:]
    fileprivate var saved:[ContentType:SearchPage] = [:]
    var catalog:[GameRelease] = []
    var catalogChannel:Set<String>?
    var catalogQuery = ""
}

private struct SearchRequest:Hashable {
    let kind:ContentType
    let page:SearchPage
    let generation:Int
}

private extension ContentType {
    var supportsLoader:Bool {self == .mod || self == .modpack}
    var tags:[(String,String)] {
        switch self {
        case .mod,.datapack:return [("worldgen","世界元素"),("technology","科技"),("food","食物与烹饪"),
            ("game-mechanics","游戏机制"),("transportation","运输"),("storage","仓储"),("magic","魔法"),
            ("adventure","冒险"),("library","前置"),("optimization","性能优化"),("utility","实用")]
        case .modpack:return [("optimization","性能优化"),("challenging","硬核"),("combat","战斗"),
            ("quests","任务"),("technology","科技"),("magic","魔法"),("adventure","冒险"),
            ("kitchen-sink","水槽包"),("lightweight","轻量整合")]
        case .pack:return [("vanilla-like","原版风"),("realistic","写实风"),("themed","主题化"),
            ("simplistic","简洁"),("decoration","装饰"),("combat","战斗"),("utility","实用"),("tweaks","改良"),("entities","含实体")]
        case .shader:return [("vanilla-like","原版风"),("fantasy","幻想风"),("realistic","写实风"),
            ("semi-realistic","半写实风"),("cartoon","卡通风"),("colored-lighting","彩色光照"),
            ("path-tracing","路径追踪"),("pbr","PBR"),("reflections","反射")]
        case .game,.map:return []
        }
    }
}

struct DownloadChoice:View {
    @Environment(\.workbench) private var style
    let label:String
    @Binding var value:String
    let options:[String]
    var title:(String)->String = {$0}
    var icon:String?
    @State private var open = false

    var body:some View {
        Button {open.toggle()} label:{
            HStack(spacing:8) {
                if let icon {LauncherGlyph(symbol:icon,size:16)}
                Text(title(value)).font(.system(size:13)).lineLimit(1).truncationMode(.middle)
                Spacer(minLength:0)
                Image(systemName:"chevron.down").font(.system(size:11))
            }.padding(.horizontal,10).frame(height:34).frame(maxWidth:.infinity)
                .background(style.paper.opacity(0.46),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
        }.buttonStyle(Feedback()).accessibilityLabel(label).accessibilityValue(title(value))
            .popover(isPresented:$open) {
                ScrollView {
                    LazyVStack(spacing:0) {
                        ForEach(options,id:\.self) {key in
                            Button {value = key;open = false} label:{
                                HStack {
                                    Text(title(key)).lineLimit(1)
                                    Spacer()
                                    if value == key {Image(systemName:"checkmark")}
                                }.padding(.horizontal,10).frame(height:32).contentShape(Rectangle())
                                    .background(value == key ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:7))
                            }.buttonStyle(Feedback())
                        }
                    }
                }.frame(width:212,height:CGFloat(min(options.count,8)*32)).padding(6)
            }
    }
}

struct ProjectBrowser:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let kind:ContentType
    var favorites = false
    var chooseArchive:(()->Void)?
    @State private var query = ""
    @State private var page = SearchPage()
    @State private var draft = DownloadFilter()
    @State private var filterOpen = false
    @State private var chooseVersion = false
    @State private var showNotes = true
    @State private var generation = 0
    @State private var completed:SearchRequest?
    @State private var results:SearchResults?
    @State private var error:String?

    private var search:SearchRequest {SearchRequest(kind:kind,page:page,generation:generation)}
    private var folders:[String:Set<String>] {store.settings.resourceFolders ?? [:]}
    private var projects:[Project] {
        guard favorites || store.preview else {return results?.projects ?? []}
        return store.settings.projects.filter {project in
            let note = store.settings.resourceNotes?[project.id] ?? ""
            guard project.kind == kind.key,
                !favorites || store.favoriteFolder.isEmpty || folders[store.favoriteFolder]?.contains(project.id) == true,
                page.query.isEmpty || [project.title,project.author,note].contains(where:{$0.localizedCaseInsensitiveContains(page.query)}),
                page.filter.loader.isEmpty || project.loaders?.contains(page.filter.loader.lowercased()) == true,
                page.filter.tag.isEmpty || project.tags?.contains(page.filter.tag) == true,
                page.filter.version.isEmpty || project.gameVersions?.contains(page.filter.version) == true else {return false}
            return true
        }
    }

    private func perform(apply:Bool = false) {
        page = SearchPage(query:query.trimmingCharacters(in:.whitespacesAndNewlines),
                          filter:apply ? draft:page.filter)
        generation += 1
        if apply {withAnimation(style.spring){filterOpen = false}}
    }

    var body:some View {
        let request = search
        let context = store.current.map {store.key($0.id)+"/"+$0.subtitle} ?? ""
        let hits = projects
        VStack(alignment:.leading,spacing:18) {
            HStack(spacing:12) {
                DownloadSearch(text:$query) {perform()}
                Button {
                    if !filterOpen {draft = page.filter}
                    withAnimation(style.spring) {filterOpen.toggle()}
                } label:{
                    Text("筛选设置").padding(.horizontal,14).frame(height:32)
                        .background(filterOpen || page.filter != DownloadFilter() ? style.selection:.clear)
                        .frosted(radius:8)
                }.buttonStyle(Feedback())
                if favorites && hits.contains(where:{store.settings.resourceNotes?[$0.id] != nil}) {
                    Button {showNotes.toggle()} label:{
                        Text(showNotes ? "收起备注":"展开备注").padding(.horizontal,14).frame(height:32).frosted(radius:8)
                    }.buttonStyle(Feedback())
                }
            }.font(.system(size:13.5))
            if filterOpen {
                filters.transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
            }
            ZStack {
                RoundedRectangle(cornerRadius:18).fill(style.paper.opacity(style.glass ? 0.54:1))
                    .background {SceneFrost().clipShape(RoundedRectangle(cornerRadius:18))}
                    .padding(4).blur(radius:style.glass ? 10:0).allowsHitTesting(false)
                if !favorites && !store.preview && (completed != request || error != nil) {
                    DownloadStatus(message:"正在加载…",error:completed == request ? error:nil) {generation += 1}
                } else if hits.isEmpty {
                    VStack(spacing:12) {
                        Image(systemName:favorites ? "heart":"magnifyingglass").font(.system(size:40,weight:.light))
                        Text(favorites ? "没有符合条件的收藏":"没有找到符合条件的资源")
                        if favorites {Action(title:"浏览"+kind.rawValue){store.nav.visit(.download(kind))}}
                        if let chooseArchive {Action(title:"安装已有整合包",run:chooseArchive).disabled(store.preview || store.locked)}
                    }
                } else {
                    ScrollView {
                        LazyVStack(spacing:0) {
                            ForEach(hits) {item in
                                ProjectRow(item:item,showNotes:favorites && showNotes)
                            }
                            if !favorites,let results,page.offset > 0 || page.offset + results.returned < results.total {
                                pager(results)
                            }
                        }
                    }.padding(.vertical,4).padding(.leading,6).padding(.trailing,2).id(request)
                }
            }.frame(maxWidth:.infinity,maxHeight:.infinity).clipped()
        }
        .padding(.horizontal,24).padding(.bottom,24)
        .onAppear {
            var initial = favorites ? store.downloadHistory.saved[kind]:store.downloadHistory.browse[kind]
            if !favorites && kind != .modpack && store.downloadHistory.context[kind] != context {
                initial = nil
                store.downloadHistory.browse[kind] = nil
                store.downloadHistory.context[kind] = context
            }
            if initial == nil && !favorites && kind != .modpack,let current = store.current {
                let loader = current.loader.components(separatedBy:" ").first ?? ""
                let matched = kind == .mod && ["Forge","Fabric","NeoForge"].contains(loader)
                initial = SearchPage(filter:DownloadFilter(version:current.version,loader:matched ? loader:""))
            }
            page = initial ?? SearchPage()
            query = page.query
        }
        .onChange(of:page) {value in
            if favorites {store.downloadHistory.saved[kind] = value}
            else {store.downloadHistory.browse[kind] = value}
        }
        .task(id:request) {
            guard !store.preview,!favorites else {return}
            do {
                let result:SearchResults = try await Core.call(kind == .modpack ? .packSearch:.search,[
                    "kind":request.kind.key,"query":request.page.query,"version":request.page.filter.version,
                    "loader":request.page.filter.loader,"offset":request.page.offset,"tag":request.page.filter.tag])
                guard !Task.isCancelled,request == search else {return}
                results = result
                error = nil
            } catch {
                guard !Task.isCancelled,request == search else {return}
                results = nil
                self.error = error.localizedDescription
            }
            completed = request
        }
    }

    private func pager(_ result:SearchResults)->some View {
        HStack(spacing:10) {
            IconAction(symbol:"backward.end",help:"首页"){page.offset = 0}.disabled(page.offset == 0)
            IconAction(symbol:"chevron.left",help:"上一页"){page.offset = max(0,page.offset-40)}.disabled(page.offset == 0)
            Text("第 \(page.offset/40+1) 页 · 共 \(result.total) 个结果").monospacedDigit()
            IconAction(symbol:"chevron.right",help:"下一页"){page.offset += 40}
                .disabled(result.returned == 0 || page.offset+result.returned >= result.total || page.offset >= 10000)
        }.padding(12)
    }

    private func field<Editor:View>(_ name:String,@ViewBuilder editor:()->Editor)->some View {
        VStack(alignment:.leading,spacing:5) {
            Text(name).font(.system(size:12)).opacity(0.78)
            editor()
        }.frame(maxWidth:.infinity,alignment:.leading)
    }

    private var versionMenu:some View {
        var values = [""]
        let instanceVersions = store.scan.instances.map(\.version)
        let releases = store.downloadHistory.catalog.filter{$0.type == "release"}.map(\.id)
        for value in instanceVersions + releases + ["26.2","26.1","1.21.11","1.21.8","1.21.4","1.21.1","1.20.1","1.19.2"] {
            if !values.contains(value) {values.append(value)}
        }
        return ScrollView {
            LazyVStack(spacing:0) {
                ForEach(values,id:\.self) {value in
                    Button {
                        draft.version = value
                        chooseVersion = false
                    } label:{
                        HStack {
                            Text(value.isEmpty ? "全部":value)
                            Spacer()
                            if draft.version == value {Image(systemName:"checkmark")}
                        }.frame(height:30).contentShape(Rectangle())
                    }.buttonStyle(Feedback())
                }
            }
        }.frame(width:180,height:240).padding(10)
    }

    private var filters:some View {
        VStack(spacing:10) {
            HStack(spacing:16) {
                field("版本") {
                    HStack(spacing:2) {
                        TextField("全部（可输入版本号）",text:$draft.version).textFieldStyle(.plain)
                            .onSubmit{perform(apply:true)}
                        IconAction(symbol:"chevron.down",help:"选择版本",size:24){chooseVersion = true}
                    }.padding(.horizontal,10).frame(height:34)
                        .background(style.paper.opacity(0.46),in:RoundedRectangle(cornerRadius:8))
                        .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
                        .popover(isPresented:$chooseVersion) {versionMenu}

                }
                field("来源") {
                    Text("Modrinth").padding(.horizontal,10).frame(maxWidth:.infinity,minHeight:34,alignment:.leading)
                        .background(style.paper.opacity(0.46),in:RoundedRectangle(cornerRadius:8))
                }
            }
            HStack(spacing:16) {
                field("类型") {
                    DownloadChoice(label:"类型",value:$draft.tag,options:[""] + kind.tags.map(\.0),
                                   title:{key in kind.tags.first{$0.0 == key}?.1 ?? "全部"})
                }
                if kind.supportsLoader {
                    field("加载器") {
                        DownloadChoice(label:"加载器",value:$draft.loader,
                                       options:["","Fabric","Forge","NeoForge"],title:{$0.isEmpty ? "全部":$0})
                    }
                } else {Color.clear.frame(maxWidth:.infinity,maxHeight:1)}
            }
            HStack(spacing:8) {
                Spacer(minLength:0)
                if let chooseArchive {
                    Action(title:"安装已有整合包",run:chooseArchive).disabled(store.preview || store.locked)
                }
                Action(title:"重置条件"){draft = DownloadFilter()}
                Action(title:"应用筛选",prominent:true){perform(apply:true)}
            }
        }.padding(.horizontal,14).padding(.vertical,12).frosted()
    }
}

private struct ProjectRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Project
    let showNotes:Bool
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            HStack(spacing:0) {
                DownloadBand(select:{store.nav.push(.project(item))}) {
                    ProjectMark(project:item)
                    VStack(alignment:.leading,spacing:2) {
                        HStack(spacing:6) {
                            Text(item.title).font(.system(size:15,weight:.semibold)).layoutPriority(1)
                            if let tag = item.tags?.first {
                                Text(item.tagName(tag)).font(.system(size:11)).padding(.horizontal,6).padding(.vertical,2)
                                    .background(style.selection,in:Capsule())
                            }
                        }
                        let details = [item.loaderLabel,item.rangeLabel,"Modrinth"].filter{!$0.isEmpty}
                        Text(details.joined(separator:" · ")).font(.system(size:12)).opacity(0.78)
                    }.lineLimit(1).frame(maxWidth:.infinity,alignment:.leading)
                    if item.downloads > 0 {
                        VStack(alignment:.trailing,spacing:2) {
                            Text(item.countLabel).font(.system(size:14,weight:.semibold))
                            Text("下载").font(.system(size:11)).opacity(0.78)
                        }.frame(minWidth:64,alignment:.trailing)
                    }
                }.help(item.title+"\n"+item.summary)
                ProjectHeart(project:item)
            }
            if showNotes,let note = store.settings.resourceNotes?[item.id] {
                Text(note).font(.system(size:12.5)).fixedSize(horizontal:false,vertical:true)
                    .padding(.horizontal,12).padding(.vertical,8)
                    .frame(maxWidth:.infinity,alignment:.leading).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                    .padding(.leading,52).padding(.trailing,10).padding(.vertical,5)
            }
        }
    }
}
