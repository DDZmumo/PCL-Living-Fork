// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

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
                .onSubmit(search).accessibilityLabel(NativeText.localized(placeholder))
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
    var isCurseForge:Bool {id.hasPrefix("cf:")}
    var platformTitle:String {isCurseForge ? "CurseForge":"Modrinth"}
    var category:ContentType? {ContentType.allCases.first{$0 != .game && $0.key == kind}}
    var webURL:URL? {
        if isCurseForge {
            guard id.count>3,id.dropFirst(3).allSatisfy({$0.isASCII && $0.isNumber}) else {return nil}
            if let website, let url = URL(string:website), url.scheme == "https",
               ["www.curseforge.com","curseforge.com"].contains(url.host ?? ""), url.port == nil,
               url.user == nil, url.password == nil {return url}
            return URL(string:"https://www.curseforge.com/projects/"+id.dropFirst(3))
        }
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
               ["cdn.modrinth.com","media.forgecdn.net","mediafilez.forgecdn.net","mediafiles.forgecdn.net"].contains(url.host ?? ""),
               url.user == nil,url.password == nil,url.port == nil {
                AsyncImage(url:url) {phase in
                    if let image = phase.image {image.resizable().scaledToFit()}
                    else {LauncherGlyph(symbol:project.category?.icon ?? "shippingbox",size:19)}
                }
            } else {LauncherGlyph(symbol:project.category?.icon ?? "shippingbox",size:19)}
        }.frame(width:32,height:32).clipShape(RoundedRectangle(cornerRadius:7))
            .background(style.selection,in:RoundedRectangle(cornerRadius:7))
            .accessibilityLabel(NativeText.localized(project.category?.rawValue ?? "资源"))
    }
}

struct DownloadFilter:Hashable {
    var version = ""
    var tag = ""
    var source = ""
    var loader = ""

    // Capture the submitted search with the route, independently of future edits.
    func detail(for item:Project) -> Page {
        guard item.category == .modpack else {return .project(item)}
        return .project(item,filter:PackFilter(version:version,loader:loader))
    }
}

private struct SearchPage:Hashable {
    var query = ""
    var filter = DownloadFilter()
    var offset = 0
    var limit = 15
}

// Retain the latest query, committed provider cursors and surplus rows by type.
// The explicit search action always starts a new session.
@MainActor final class DownloadHistory {
    fileprivate var browse:[ContentType:SearchPage] = [:]
    fileprivate var context:[ContentType:String] = [:]
    fileprivate var saved:[ContentType:SearchPage] = [:]
    fileprivate var merged:[ContentType:(SearchPage,CombinedSearchFeed)] = [:]
    var filePairs:[String:[String:[String]]] = [:]
    var partialPairs=Set<String>()
    var previewVersions:[String:[ResourceRelease]] = [:]
    var pageSize = 15
    var pendingCurse:[String:CurseLease] = [:]
    var pendingPacks:[String:PackLease] = [:]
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

// The filter changes only the popover rows. In particular, "" is a valid
// option (all versions, no target, …), distinct from no matching row.
struct DownloadChoiceCursor {
    static func filtered(_ options:[String],query:String,title:(String)->String)->[String] {
        let text = query.trimmingCharacters(in:.whitespacesAndNewlines)
        if text.isEmpty {return options}
        return options.filter {$0.localizedCaseInsensitiveContains(text) || title($0).localizedCaseInsensitiveContains(text)}
    }
    static func move(_ current:String?,by delta:Int,in options:[String])->String? {
        guard let current,let index = options.firstIndex(of:current) else {return options.first}
        return options[min(options.count-1,max(0,index+delta))]
    }
}

// The field editor keeps text selection and IME composition. Only plain
// vertical navigation, confirm and cancel are routed to the open list.
private struct ChoiceField:NSViewRepresentable {
    let label:String
    @Binding var query:String
    let move:(Int)->Void
    let confirm:()->Void
    let cancel:()->Void
    final class Coordinator:NSObject,NSTextFieldDelegate {
        var field:ChoiceField
        init(_ field:ChoiceField){self.field=field}
        func controlTextDidChange(_ notification:Notification) {
            if let editor=notification.object as? NSTextField {field.query=editor.stringValue}
        }
        func control(_ control:NSControl,textView:NSTextView,doCommandBy command:Selector)->Bool {
            guard !textView.hasMarkedText() else {return false}
            switch command {
            case #selector(NSResponder.moveUp(_:)):field.move(-1)
            case #selector(NSResponder.moveDown(_:)):field.move(1)
            case #selector(NSResponder.insertNewline(_:)):field.confirm()
            case #selector(NSResponder.cancelOperation(_:)):field.cancel()
            default:return false
            }
            return true
        }
    }
    func makeCoordinator()->Coordinator {Coordinator(self)}
    func makeNSView(context:Context)->NSTextField {
        let editor=NSTextField()
        editor.placeholderString="筛选"+label
        editor.setAccessibilityLabel("筛选"+label)
        editor.setAccessibilityHelp("上下键移动，回车确认，Esc 取消")
        editor.delegate=context.coordinator
        editor.isBezeled=false
        editor.drawsBackground=false
        editor.lineBreakMode = .byTruncatingTail
        editor.cell?.isScrollable=true
        DispatchQueue.main.async { [weak editor] in
            if let editor {editor.window?.makeFirstResponder(editor)}
        }
        return editor
    }
    func updateNSView(_ editor:NSTextField,context:Context) {
        context.coordinator.field=self
        if editor.stringValue != query {editor.stringValue=query}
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
    @State private var query = ""
    @State private var cursor:String?
    @FocusState private var focused:Bool

    private func present() {
        query=""
        cursor=DownloadChoiceCursor.move(value,by:0,in:options)
        open=true
    }
    private func choose(_ key:String?) {
        guard let key,options.contains(key) else {return}
        value=key
        open=false
    }

    var body:some View {
        Button(action:present) {
            HStack(spacing:8) {
                if let icon {LauncherGlyph(symbol:icon,size:16)}
                Text(title(value)).font(.system(size:14)).lineLimit(1).truncationMode(.middle)
                Spacer(minLength:0)
                Image(systemName:"chevron.down").font(.system(size:11))
                    .rotationEffect(.degrees(open ? 180:0)).animation(style.fade,value:open)
            }.padding(.horizontal,12).frame(height:34).frame(maxWidth:.infinity)
                .background(style.paper.opacity(0.46),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(focused || open ? style.ink.opacity(0.65):style.border))
        }.buttonStyle(Feedback()).focused($focused).accessibilityLabel(NativeText.localized(label)).accessibilityValue(title(value))
            .accessibilityHint("打开选项列表").disabled(options.isEmpty)
            .onMoveCommand {direction in if !open && (direction == .down || direction == .up) {present()}}
            .popover(isPresented:$open) {menu}
    }

    private var menu:some View {
        let search = options.count > 8
        let rows = DownloadChoiceCursor.filtered(options,query:query,title:title)
        let active = DownloadChoiceCursor.move(cursor,by:0,in:rows)
        func move(_ by:Int) {cursor=DownloadChoiceCursor.move(active,by:by,in:rows)}
        return VStack(spacing:4) {
            if search {
                HStack(spacing:6) {
                    Image(systemName:"magnifyingglass").accessibilityHidden(true)
                    ChoiceField(label:label,query:$query,move:move,confirm:{choose(active)},cancel:{open=false})
                    if !query.isEmpty {IconAction(symbol:"xmark.circle.fill",help:"清空筛选",size:24){query=""}}
                }.padding(.horizontal,8).frame(height:32)
                    .background(style.selection,in:RoundedRectangle(cornerRadius:7))
            }
            ScrollViewReader {proxy in
                ScrollView {
                    LazyVStack(spacing:0) {
                        if rows.isEmpty {Text("没有匹配项").opacity(0.75).padding(10)}
                        ForEach(rows,id:\.self) {key in
                            Button {choose(key)} label:{
                                HStack {
                                    Text(title(key)).lineLimit(1).truncationMode(.middle)
                                    Spacer()
                                    if value == key {Image(systemName:"checkmark").accessibilityHidden(true)}
                                }.padding(.horizontal,10).frame(height:32).contentShape(Rectangle())
                                    .background(value == key ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:7))
                                    .overlay(RoundedRectangle(cornerRadius:7).strokeBorder(active == key ? style.ink.opacity(0.5):.clear))
                            }.buttonStyle(Feedback()).help(title(key)).id(key)
                                .accessibilityAddTraits(value == key ? .isSelected:[])
                        }
                    }
                }.frame(height:CGFloat(min(options.count,8)*32))
                    .onAppear {if let active {proxy.scrollTo(active,anchor:.center)}}
                    .onChange(of:active) {if let key=$0 {proxy.scrollTo(key)}}
                    .onChange(of:rows) {list in
                        cursor=DownloadChoiceCursor.move(cursor,by:0,in:list)
                        if let cursor {proxy.scrollTo(cursor)}
                    }
            }
        }.frame(width:search ? 266:212).padding(6)
            .background {
                if !search {
                    Button("确认选择"){choose(active)}.keyboardShortcut(.defaultAction)
                        .frame(width:0,height:0).clipped().accessibilityHidden(true)
                }
            }
            .onMoveCommand {direction in
                if direction == .down {move(1)}
                if direction == .up {move(-1)}
            }
            .onExitCommand {open=false}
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
    @State private var searchWarning:String?
    @State private var restored = false
    @State private var marked = Set<String>()
    @State private var removing = false
    @State private var adding = false
    @State private var newFolder = ""
    @State private var batchReview = false
    private var filterSpring:Animation? {style.motion ? .spring(response:0.28,dampingFraction:1):nil}

    private var search:SearchRequest {SearchRequest(kind:kind,page:page,generation:generation)}
    private var source:String {kind == .map ? "curseforge":page.filter.source}
    private var sourceTags:[(String,String)] {
        if draft.source == "curseforge" {return kind.curseTags}
        if !draft.source.isEmpty {return kind.tags}
        let known = Set(kind.tags.map(\.1))
        return kind.tags + kind.curseTags.filter{!known.contains($0.1)}
    }
    private func confidence(_ item:Project)->ProjectCompatibility {
        let actual = store.downloadHistory.filePairs[item.id]
        let state = item.compatibility(game:page.filter.version,loader:page.filter.loader,files:actual,
                                       partial:store.downloadHistory.partialPairs.contains(item.id))
        if !favorites && actual == nil && state == .mismatch {return .unverified}
        return state
    }
    private var folders:[String:Set<String>] {store.settings.resourceFolders ?? [:]}
    private var projects:[Project] {
        guard favorites || store.preview else {return results?.projects ?? []}
        let category = (kind.curseTags+kind.tags).first{$0.0 == page.filter.tag}?.1
        let filtered = store.settings.projects.filter {project in
            let note = store.settings.resourceNotes?[project.id] ?? ""
            guard project.kind == kind.key,
                source.isEmpty || project.isCurseForge == (source == "curseforge"),
                !favorites || store.favoriteFolder.isEmpty || folders[store.favoriteFolder]?.contains(project.id) == true,
                page.query.isEmpty || [project.title,project.author,note].contains(where:{$0.localizedCaseInsensitiveContains(page.query)}),
                confidence(project) != .mismatch,
                page.filter.tag.isEmpty || project.tags?.contains(page.filter.tag) == true || project.tags?.contains(category ?? "") == true
            else {return false}
            return true
        }
        return filtered.filter{confidence($0) == .matches}+filtered.filter{confidence($0) == .unverified}
    }

    private func perform(apply:Bool = false) {
        marked.removeAll()
        if !favorites {store.downloadHistory.merged[kind] = nil}
        if apply && kind == .map {draft.source = "curseforge"}
        page = SearchPage(query:query.trimmingCharacters(in:.whitespacesAndNewlines),
                          filter:apply ? draft:page.filter,limit:page.limit)
        generation += 1
        if apply {withAnimation(filterSpring){filterOpen = false}}
    }

    var body:some View {
        let request = search
        let context = store.current.map {store.key($0.id)+"/"+$0.subtitle} ?? ""
        let all = projects
        let local = favorites || store.preview
        let hits = local ? Array(all.dropFirst(page.offset).prefix(page.limit)):all
        let total = local ? all.count:results?.total ?? 0
        let returned = local ? hits.count:results?.returned ?? 0
        VStack(alignment:.leading,spacing:18) {
            HStack(spacing:12) {
                DownloadSearch(text:$query) {perform()}
                Button {
                    if !filterOpen {draft = page.filter}
                    withAnimation(filterSpring) {filterOpen.toggle()}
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
                filters.transition(style.motion ? .opacity.combined(with:.scale(scale:0.98,anchor:.top)):.identity)
            }
            if !favorites,let searchWarning,completed == request {
                HStack(spacing:8) {
                    Image(systemName:"info.circle")
                    Text(searchWarning).font(.system(size:12.5)).fixedSize(horizontal:false,vertical:true)
                    Spacer(minLength:0)
                    if searchWarning.contains("API Key") {
                        Action(title:"配置",symbol:"gearshape"){store.nav.push(.settings(.resources))}
                    } else {Action(title:"重试"){perform()}}
                }.padding(.horizontal,10).padding(.vertical,6).frosted(radius:10)
            }
            if !page.filter.version.isEmpty && !page.filter.loader.isEmpty && hits.contains(where:{confidence($0) == .unverified}) {
                Text("部分项目只提供了版本和加载器标签。打开详情获取文件列表后，可核实具体组合。")
                    .font(.system(size:12)).opacity(0.84).fixedSize(horizontal:false,vertical:true)
            }
            ZStack {
                RoundedRectangle(cornerRadius:18).fill(style.paper.opacity(style.glass ? 0.54:1))
                    .background {SceneFrost().clipShape(RoundedRectangle(cornerRadius:18))}
                    .padding(4).blur(radius:style.glass ? 10:0).allowsHitTesting(false)
                if !favorites && !store.preview && (completed != request || error != nil) {
                    VStack(spacing:10) {
                        DownloadStatus(message:"正在加载…",error:completed == request ? error:nil) {generation += 1}
                        if source == "curseforge" && error != nil {
                            Action(title:"配置 CurseForge",symbol:"gearshape"){store.nav.push(.settings(.resources))}
                        }
                    }
                } else if hits.isEmpty {
                    VStack(spacing:12) {
                        Image(systemName:favorites ? "heart":"magnifyingglass").font(.system(size:40,weight:.light))
                        Text(favorites ? "没有符合条件的收藏":"没有找到符合条件的资源")
                        if favorites {Action(title:"浏览"+kind.rawValue){store.nav.visit(.download(kind))}}
                        if page.offset>0 {Action(title:"返回上一页"){page.offset=max(0,page.offset-page.limit)}}
                        if let chooseArchive {Action(title:"安装已有整合包",run:chooseArchive).disabled(store.preview || store.exclusiveBusy)}
                    }
                } else {
                    ScrollView {
                        LazyVStack(spacing:0) {
                            ForEach(hits) {item in
                                HStack(spacing:0) {
                                    if favorites {
                                        Button {toggle(item.id)} label:{
                                            Image(systemName:marked.contains(item.id) ? "checkmark.square.fill":"square")
                                                .frame(width:30,height:48).contentShape(Rectangle())
                                        }.buttonStyle(Feedback())
                                            .accessibilityLabel(NativeText.localized(marked.contains(item.id) ? "取消选择":"选择")+" "+item.title)
                                            .accessibilityAddTraits(marked.contains(item.id) ? .isSelected:[])
                                    }
                                    ProjectRow(item:item,filter:page.filter,showNotes:favorites ? showNotes:nil,confidence:confidence(item),
                                               selecting:!marked.isEmpty,selected:marked.contains(item.id)) {
                                        toggle(item.id)
                                    }
                                }
                            }
                            pager(total:total,returned:returned)
                            if favorites && !marked.isEmpty {Color.clear.frame(height:68).accessibilityHidden(true)}
                        }
                    }.padding(.vertical,4).padding(.leading,6).padding(.trailing,2).id(request)
                        .transition(style.motion ? .opacity.combined(with:.scale(scale:0.97,anchor:.top)).combined(with:.offset(y:8)):.identity)
                }
            }.frame(maxWidth:.infinity,maxHeight:.infinity).clipped()
                .overlay(alignment:.bottom) {
                    if favorites && !marked.isEmpty {selectionBar(hits).padding(.bottom,18)}
                }
                .animation(style.motion ? SelectionDock.spring:nil,value:marked.isEmpty)
                .animation(style.motion ? .spring(response:0.35,dampingFraction:0.88):nil,value:completed)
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
            var value = initial ?? SearchPage()
            if value.limit != store.downloadHistory.pageSize {value.limit = store.downloadHistory.pageSize;value.offset = 0}
            if kind == .map {value.filter.source = "curseforge"}
            page = value
            query = page.query
            restored = true
        }
        .onChange(of:store.favoriteFolder){_ in
            if favorites {page.offset = 0;marked.removeAll()}
        }
        .sheet(isPresented:$batchReview) {
            InstallReviewSheet(projects:all.filter{marked.contains($0.id)},kind:kind,installed:{marked.removeAll()})
        }
        .onChange(of:favorites ? all.map(\.id):[]) {ids in
            if !marked.isEmpty {marked.formIntersection(ids)}
        }
        .onChange(of:all.count){count in
            if local && page.offset >= count && page.offset > 0 {page.offset = max(0,count-1)/page.limit*page.limit}
        }
        .confirmationDialog("从全部收藏移除所选的 \(marked.count) 个项目？",isPresented:$removing) {
            Button("取消收藏",role:.destructive) {
                var settings = store.settings
                settings.projects.removeAll{marked.contains($0.id)}
                settings.resourceFolders = settings.resourceFolders?.mapValues{$0.subtracting(marked)}
                store.settings = settings
                marked.removeAll()
            }
        }
        .onChange(of:page) {value in
            store.downloadHistory.pageSize = value.limit
            if favorites {store.downloadHistory.saved[kind] = value}
            else {store.downloadHistory.browse[kind] = value}
        }
        .task(id:restored ? request:nil) {
            guard restored,!store.preview,!favorites else {return}
            searchWarning = nil
            do {
                let result:SearchResults
                if source.isEmpty {result = try await combined(request)}
                else {
                    result = try await Core.call(kind == .modpack ? .packSearch:.search,[
                        "kind":request.kind.key,"source":source,"query":request.page.query,"version":request.page.filter.version,
                        "loader":request.page.filter.loader,"offset":request.page.offset,"limit":request.page.limit,"tag":request.page.filter.tag])
                }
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

    private func combined(_ request:SearchRequest) async throws -> SearchResults {
        let target = request.page
        var key = target
        key.offset = 0
        let history = store.downloadHistory
        var feed = history.merged[kind].flatMap{$0.0 == key ? $0.1:nil} ?? CombinedSearchFeed()
        let tag = target.filter.tag
        let modrinth = kind.tags.first{$0.0 == tag}
        let curse = kind.curseTags.first{$0.0 == tag || $0.1 == modrinth?.1}
        while feed.more && feed.projects.count < target.offset+target.limit {
            try Task.checkCancellation()
            let value:CombinedSearchBatch = try await Core.call(.search,[
                "kind":kind.key,"source":"all","useCurseForge":true,"query":target.query,"version":target.filter.version,
                "loader":target.filter.loader,"limit":target.limit,"tag":modrinth?.0 ?? "","curseTag":curse?.0 ?? "","cursor":feed.cursor])
            guard !Task.isCancelled,request == search else {throw CancellationError()}
            feed.append(value)
            history.merged[kind] = (key,feed)
        }
        searchWarning = feed.warning
        return feed.page(offset:target.offset,limit:target.limit)
    }

    private func toggle(_ id:String) {
        if !marked.insert(id).inserted {marked.remove(id)}
    }

    private func selectionBar(_ hits:[Project])->some View {
        let pageIDs = Set(hits.map(\.id))
        var actions = [
            DockAction("全选本页","checkmark.square",enabled:!pageIDs.isSubset(of:marked)) {marked.formUnion(pageIDs)},
            DockAction("添加到收藏夹","folder.badge.plus") {newFolder="";adding=true}
        ]
        if kind != .modpack && kind != .game {
            actions.insert(DockAction("批量下载","arrow.down.to.line",enabled:!store.preview && !store.exclusiveBusy){batchReview = true},at:1)
        }
        if !store.favoriteFolder.isEmpty {
            actions.append(DockAction("移出收藏夹","folder.badge.minus") {
                changeFolder(store.favoriteFolder,remove:true)
            })
        }
        actions.append(DockAction("导出所选","square.and.arrow.up") {exportSelection()})
        actions.append(DockAction("取消收藏","trash",danger:true) {removing=true})
        return SelectionDock(status:"已选 \(marked.count) 项",count:marked.count,actions:actions,dismiss:{marked.removeAll()})
            .popover(isPresented:$adding) {folderPicker}
            .transition(style.motion ? SelectionDock.transition:.identity)
    }

    private var proposedFolder:String {newFolder.trimmingCharacters(in:.whitespacesAndNewlines)}
    private var canCreate:Bool {
        let name = proposedFolder
        let reserved = ["全部收藏","默认收藏夹","All favorites","Default folder"]
        return folders.count < 200 && !name.isEmpty && name.count <= 40 &&
            name.rangeOfCharacter(from:.controlCharacters) == nil &&
            !(Array(folders.keys)+reserved).contains{$0.caseInsensitiveCompare(name) == .orderedSame}
    }
    private var folderPicker:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("添加到收藏夹").font(.headline)
            if !folders.isEmpty {
                ScrollView {
                    LazyVStack(spacing:0) {
                        ForEach(folders.keys.sorted(),id:\.self) {name in
                            let present = marked.isSubset(of:folders[name] ?? [])
                            Button {changeFolder(name)} label:{
                                HStack {
                                    Image(systemName:"folder")
                                    Text(name).lineLimit(1)
                                    Spacer()
                                    if present {Image(systemName:"checkmark")}
                                }.frame(height:32).contentShape(Rectangle())
                            }.buttonStyle(Feedback()).disabled(present).help(present ? "所选项目已全部加入":name)
                        }
                    }
                }.frame(height:CGFloat(min(6,folders.count)*32))
            }
            TextField("新建收藏夹名称",text:$newFolder).textFieldStyle(.roundedBorder)
                .onSubmit {if canCreate {changeFolder(proposedFolder,create:true)}}
            if !newFolder.isEmpty && !canCreate {
                Text("请输入未使用的名称，最多 40 个字符。").font(.caption).foregroundStyle(.secondary)
            }
            HStack {
                Action(title:"取消"){adding=false}
                Spacer()
                Action(title:"新建并加入",prominent:true){changeFolder(proposedFolder,create:true)}.disabled(!canCreate)
            }
        }.frame(width:260).padding(14)
    }

    private func changeFolder(_ name:String,remove:Bool=false,create:Bool=false) {
        guard !marked.isEmpty,create ? canCreate:folders[name] != nil else {return}
        var updated = folders
        if remove {updated[name]?.subtract(marked)}
        else {updated[name,default:[]].formUnion(marked)}
        store.settings.resourceFolders = updated
        adding=false
        marked.removeAll()
        store.show(remove ? "已移出「\(name)」，仍保留在全部收藏中。":"已加入「\(name)」。")
    }

    private func exportSelection() {
        do {
            let code = try FavoriteShareCode.encode(marked)
            let board = NSPasteboard.general
            board.clearContents()
            guard board.setString(code,forType:.string) else {throw WorkbenchError("无法写入剪贴板。")}
            store.show("已复制 \(marked.count) 个项目的分享码，可在 PCL-CE 中导入。")
        } catch {store.failure = Message(text:error.localizedDescription)}
    }

    private func pager(total:Int,returned:Int)->some View {
        HStack(spacing:8) {
            DownloadChoice(label:"每页条数",value:Binding(get:{String(page.limit)},set:{
                page.limit = Int($0) ?? 15
                page.offset = 0
            }),options:["15","30","40","60","80"],title:{$0+" 条/页"}).frame(width:128)
            if page.offset > 0 || page.offset+returned < total {
                IconAction(symbol:"chevron.left.2",help:"第一页",size:36){page.offset = 0}.disabled(page.offset <= page.limit)
                IconAction(symbol:"chevron.left",help:"上一页",size:36){page.offset = max(0,page.offset-page.limit)}.disabled(page.offset == 0)
                Text(String(page.offset/page.limit+1)).monospacedDigit().frame(minWidth:34)
                IconAction(symbol:"chevron.right",help:"下一页",size:36){page.offset += page.limit}
                    .disabled(returned == 0 || page.offset+returned >= total || (!favorites && page.offset+page.limit > 10000))
            }
            Spacer(minLength:0)
        }.padding(.top,13).padding(.bottom,marked.isEmpty ? 8:68).padding(.leading,8)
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
                    DownloadChoice(label:"来源",value:Binding(get:{draft.source},set:{draft.source = $0;draft.tag = ""}),
                        options:kind == .map ? ["curseforge"] : ["","modrinth","curseforge"],
                        title:{$0 == "curseforge" ? "CurseForge" : $0.isEmpty ? "全部平台":"Modrinth"})
                }
            }
            HStack(spacing:16) {
                field("类型") {
                    DownloadChoice(label:"类型",value:$draft.tag,options:[""] + sourceTags.map(\.0),
                                   title:{key in sourceTags.first{$0.0 == key}?.1 ?? "全部"})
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
                    Action(title:"安装已有整合包",run:chooseArchive).disabled(store.preview || store.exclusiveBusy)
                }
                Action(title:"重置条件"){draft = DownloadFilter();if favorites {perform(apply:true)}}
                Action(title:"应用筛选",prominent:true){perform(apply:true)}
            }
        }.padding(.horizontal,14).padding(.vertical,12).frosted()
    }
}

private struct ProjectRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Project
    let filter:DownloadFilter
    let showNotes:Bool?
    let confidence:ProjectCompatibility
    let selecting:Bool
    let selected:Bool
    let mark:()->Void
    @State private var localNote = false
    private var age:String {
        guard let stamp = item.updated,let date = ISO8601DateFormatter().date(from:stamp) else {return ""}
        let format = RelativeDateTimeFormatter()
        format.locale = NativeText.locale(NativeText.active)
        format.unitsStyle = .abbreviated
        return " · "+format.localizedString(for:date,relativeTo:Date())
    }
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            HStack(spacing:0) {
                DownloadBand(selected:selected,select:{
                    if selecting {mark();return}
                    store.nav.push(filter.detail(for:item))
                }) {
                    ProjectMark(project:item)
                    VStack(alignment:.leading,spacing:2) {
                        HStack(spacing:6) {
                            Text(item.title).font(.system(size:15,weight:.semibold)).layoutPriority(1)
                            if let tags = item.tags,!tags.isEmpty {
                                ViewThatFits(in:.horizontal) {
                                    tagsView(tags,count:3)
                                    tagsView(tags,count:1)
                                    Text("+\(tags.count)").font(.caption)
                                }.help(tags.map(item.tagName).joined(separator:" · "))
                            }
                        }
                        let details = [item.loaderLabel,item.rangeLabel,item.alternateID == nil ? item.platformTitle:NativeText.localized("双平台")].filter{!$0.isEmpty}
                        HStack(spacing:6) {
                            if confidence != .matches {
                                Text(confidence == .unverified ? "兼容性待确认":"组合不匹配").foregroundStyle(.orange)
                                    .help("项目标签不保证存在匹配的文件，安装前还会校验实际文件。")
                            }
                            Text(details.joined(separator:" · ")).opacity(0.78)
                        }.font(.system(size:12))
                    }.lineLimit(1).frame(maxWidth:.infinity,alignment:.leading)
                    if item.downloads > 0 {
                        VStack(alignment:.trailing,spacing:2) {
                            Text(item.countLabel).font(.system(size:14,weight:.semibold))
                            Text(NativeText.localized("下载")+age).font(.system(size:11)).opacity(0.78).lineLimit(1)
                        }.frame(minWidth:64,alignment:.trailing)
                    }
                }.help(item.title+"\n"+item.summary)
                ProjectHeart(project:item).disabled(selecting)
            }
            if let showNotes,let note = store.settings.resourceNotes?[item.id] {
                Text(note).font(.system(size:12.5)).lineLimit(showNotes || localNote ? nil:1)
                    .fixedSize(horizontal:false,vertical:true).onTapGesture{withAnimation(style.spring){localNote.toggle()}}
                    .onChange(of:showNotes){_ in localNote = false}
                    .padding(.horizontal,12).padding(.vertical,8)
                    .frame(maxWidth:.infinity,alignment:.leading).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                    .padding(.leading,52).padding(.trailing,10).padding(.vertical,5)
            }
        }
    }

    private func tagsView(_ tags:[String],count:Int)->some View {
        HStack(spacing:4) {
            ForEach(tags.prefix(count),id:\.self) {tag in
                Text(item.tagName(tag)).font(.system(size:11)).padding(.horizontal,6).padding(.vertical,2)
                    .background(style.selection,in:Capsule())
            }
            if tags.count > count {Text("+\(tags.count-count)").font(.caption)}
        }.fixedSize()
    }
}

// FavoriteShare.Encode in LF exports only raw IDs. PCL-CE identifies CurseForge
// by Int32.TryParse, so refuse any key that would reimport as another platform.
enum FavoriteShareCode {
    static func encode(_ keys:Set<String>) throws -> String {
        guard (1...2000).contains(keys.count) else {throw WorkbenchError("每次可导出 1 至 2000 个收藏。")}
        let ids = try keys.sorted().map {key -> String in
            let curse = key.hasPrefix("cf:")
            let raw = curse ? String(key.dropFirst(3)):key
            guard !raw.isEmpty,raw.utf8.count <= 64,
                  raw.allSatisfy({$0.isASCII && ($0.isLetter || $0.isNumber)}),
                  curse == (Int32(raw) != nil),!curse || raw.first != "0" else {
                throw WorkbenchError("所选项目包含 PCL-CE 无法区分的平台 ID，请取消勾选后重试。")
            }
            return raw
        }
        return String(decoding:try JSONEncoder().encode(ids),as:UTF8.self)
    }
}
