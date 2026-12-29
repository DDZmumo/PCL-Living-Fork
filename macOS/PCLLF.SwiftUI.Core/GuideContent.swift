// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct GuideSearchResult:Decodable {
    struct Entry:Decodable,Identifiable {
        let id,title,summary,keywords:String
        let groups:[String]
        let route,web,body:String?
        let legacy:String?
        let local:Bool
    }
    let groups:[String]
    let entries:[Entry]
    let skipped:Int
}

extension WorkbenchStore {
    func openHomeVersion(_ version:String) {
        guard !locked,!scanning else {show("请等待当前操作或游戏结束。");return}
        if let item=scan.instances.first(where:{$0.id==version}) {
            choose(item)
            if !preview {startButton()}
            return
        }
        // Keep the requested version in scope, even if this is the first
        // visit. Never launch another instance or choose an arbitrary modpack.
        downloadHistory.catalogQuery=version
        if downloadHistory.catalogChannel==nil {downloadHistory.catalogChannel=[]}
        nav.push(.download(.game))
    }
    func openGuide(_ query:String) {
        helpQuery=query
        nav.push(.tools(.help))
    }
    func contentRoute(_ name:String) {
        if let target=ContentType.allCases.first(where:{$0.key==name}) {
            nav.push(.download(target));return
        }
        switch name {
        case "launch":nav.push(.settings(.launch))
        case "storage":nav.push(.settings(.storage))
        case "backup":nav.push(.settings(.backup))
        case "general":nav.push(.settings(.general))
        case "appearance":nav.push(.settings(.appearance))
        case "sync":nav.push(.settings(.sync))
        case "java":nav.push(.settings(.java))
        case "logs":nav.push(.tools(.console))
        case "account":openAccounts()
        case "external":openAccounts(.external)
        case "servers":nav.push(.servers)
        case "schematics":nav.push(.tools(.schematics))
        case "helpFolder":openHelpFolder()
        default:
            let views:[String:InstancePane]=["components":.components,"mods":.mods,"worlds":.worlds,
                "packExport":.packExport,"packUpdate":.packUpdate,"login":.login]
            if let pane=views[name],let item=current {nav.push(.instance(item.id,pane))}
            else {nav.push(.library)}
        }
    }
    func openHelpFolder() {
        guard !preview else {return}
        Task {
            do {
                let result:LocalPath=try await Core.call(.helpCatalog,["root":storage.directory.path,"action":"folder"])
                NSWorkspace.shared.open(URL(fileURLWithPath:result.path))
            } catch {failure=Message(text:error.localizedDescription)}
        }
    }
    func markupPage(_ raw:String) {
        let parts=raw.split(separator:"|",maxSplits:1).map(String.init)
        let sub=parts.count==2 ? parts[1].lowercased():""
        switch parts.first?.lowercased() {
        case "launch","home","0":nav.visit(.home)
        case "download","1":
            let page=ContentType.allCases.first{!sub.isEmpty && ($0.key==sub || "download"+$0.key==sub)}
            nav.push(.download(page ?? .game))
        case "setup","settings","3":
            let pages=["setuplaunch":SettingsPane.launch,"setupjava":.java,"setupui":.appearance,"setupsystem":.general,
                       "setupdownload":.resources,"setupupdate":.update,"setupbackup":.backup]
            nav.push(.settings(pages[sub] ?? .launch))
        case "other","tools","4":nav.push(.tools(.help))
        case "favorites":nav.push(.favorites)
        case "link":nav.push(.servers)
        default:show("此页面暂时无法在 Mac 上打开。")
        }
    }
}

struct GuideBrowser:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var search=""
    @State private var group=""
    @State private var result:GuideSearchResult?
    @State private var open:String?
    @State private var error:String?
    @State private var reload=0
    @StateObject private var watcher=GuideWatcher()
    private struct Query:Hashable {let text,group,language:String;let revision:Int}
    private var query:Query {Query(text:search,group:group,language:NativeText.language(store.settings.language),revision:reload)}

    var body:some View {
        VStack(spacing:7) {
            HStack(spacing:8) {
                SettingsSearch(text:$search,prompt:"搜索帮助").frosted(radius:9)
                IconAction(symbol:"arrow.clockwise",help:"重新加载帮助"){reload+=1}
                IconAction(symbol:"folder",help:"打开帮助文件夹"){store.openHelpFolder()}.disabled(store.preview)
                Action(title:"新手引导"){store.goGuide(.intro)}.disabled(store.locked)
            }.padding(.top,12).padding(.leading,24).padding(.trailing,32)
            StackPage {
                if let result {
                    ScrollView(.horizontal,showsIndicators:false) {
                        HStack(spacing:5) {
                            ForEach([""]+result.groups,id:\.self){g in
                                ResourceFilter(title:g.isEmpty ? NativeText.localized("全部"):g,symbol:g.isEmpty ? "list.bullet":"tag",
                                               selected:group==g,verbatim:true){group=g}
                            }
                        }
                    }.padding(7).frosted(radius:11)
                    VStack(alignment:.leading,spacing:6) {
                        HStack {
                            Text(search.isEmpty ? (group.isEmpty ? NativeText.localized("帮助目录"):group):NativeText.localized("搜索结果")).font(.headline)
                            Spacer()
                            InstanceChip(title:String(result.entries.count))
                        }.frame(minHeight:35)
                        if result.entries.isEmpty {Text("无搜索结果").opacity(0.78).padding(12)}
                        ForEach(result.entries){entry in entryRow(entry)}
                        if result.skipped>0 {Text("有 \(result.skipped) 项本地帮助格式无效，已跳过。").font(.caption)}
                    }.padding(16).frosted(radius:14)
                } else if let error {Text(NativeText.message(error)).textSelection(.enabled).padding(14).frosted()}
                else {ProgressView("正在读取帮助…").padding().frosted()}
                AuthoredHelp()
                DisclosureCard(title:"键盘快捷键") {
                    Setting(title:"切换主导航"){Text("⌘ 1 – 6")}
                    Setting(title:"执行启动操作"){Text("⌘ Return")}
                    Setting(title:"选择实例"){Text("⌘ O")}
                    Setting(title:"切换深浅色"){Text("⌘ ⇧ D")}
                }
            }
        }
        .onAppear {
            if let text=store.helpQuery {search=text;store.helpQuery=nil}
            if !store.preview {
                let tick=$reload
                watcher.start(store.storage.directory.appendingPathComponent("Help")) {tick.wrappedValue+=1}
            }
        }
        .onDisappear {watcher.stop()}
        .onChange(of:store.helpQuery){text in
            if let text {search=text;group="";store.helpQuery=nil}
        }
        .task(id:query) {
            let key=query
            do {
                try await Task.sleep(for:.milliseconds(140))
                let entries:GuideSearchResult=try await Core.call(.helpCatalog,["root":store.storage.directory.path,
                    "query":key.text,"group":key.group,"language":key.language])
                guard !Task.isCancelled else {return}
                result=entries
                error=nil
                if !key.text.isEmpty,let match=entries.entries.first(where:{$0.legacy==key.text}) {open=match.id}
                else if !entries.entries.contains(where:{$0.id==open}) {open=nil}
                if !entries.groups.contains(group) && !group.isEmpty {group=""}
            } catch where !Task.isCancelled {result=nil;self.error=error.localizedDescription}
            catch {}
        }
    }

    @ViewBuilder private func entryRow(_ entry:GuideSearchResult.Entry)->some View {
        let active = open==entry.id
        Button {
            withAnimation(style.spring){open=active ? nil:entry.id}
        } label:{
            HStack(spacing:10) {
                Image(systemName:entry.local ? "doc.text":"questionmark.circle").frame(width:24)
                VStack(alignment:.leading,spacing:4) {
                    Text(verbatim:entry.title).font(.system(size:14,weight:.semibold))
                    if !entry.summary.isEmpty {
                        Text(verbatim:entry.summary).opacity(0.76).font(.system(size:12)).lineLimit(1)
                    }
                }
                Spacer()
                Image(systemName:"chevron.right").rotationEffect(.degrees(active ? 90:0))
            }.padding(.horizontal,10).frame(minHeight:49)
                .background(active ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:9)).contentShape(Rectangle())
        }.buttonStyle(Feedback()).accessibilityValue(active ? "已展开":"已折叠")
        if active {
            if entry.local {
                GuideFragment(name:String(entry.id.dropFirst(6)),online:false).id(entry.id+"#"+String(reload))
            } else {
                VStack(alignment:.leading,spacing:12) {
                    Text(verbatim:entry.body ?? "").textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                    if let route=entry.route {
                        Action(title:"打开相关页面",symbol:"arrow.right"){store.contentRoute(route)}
                    } else if let link=entry.web,let url=URL(string:link),url.scheme=="https" {
                        Link("打开 "+(url.host ?? "网页"),destination:url)
                    }
                }.padding(12).transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
            }
        }
    }
}

private struct GuideFragment:View {
    @EnvironmentObject private var store:WorkbenchStore
    let name:String
    let online:Bool
    @State private var document:PageContent?
    @State private var error:String?
    @State private var attempt=0
    var body:some View {
        Group {
            if let document {DocumentView(page:document,refresh:{attempt+=1})}
            else if let error {Text(NativeText.message(error)).textSelection(.enabled)}
            else {ProgressView("正在读取卡片…")}
        }.task(id:attempt) {
            do {
                let input:Parameters=["root":store.storage.directory.path,"action":online ? "webHelp":"help",
                                      "url":name,"name":name,"approved":online]
                document=try await Core.call(.homepage,input)
            } catch where !Task.isCancelled {self.error=error.localizedDescription} catch {}
        }
    }
}

struct DocumentView:View {
    let page:PageContent
    let refresh:()->Void
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            ForEach(page.parts){part in DocumentPart(part:part,refresh:refresh)}
            if page.omitted>0 {
                Text("已略过 \(page.omitted) 个无法在 Mac 上显示的样式或操作。").font(.caption).opacity(0.84)
                    .padding(9).frosted()
            }
        }
    }
}

private struct DocumentPart:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let part:PageContent.Part
    let refresh:()->Void
    @State private var folded=false
    @State private var text=""
    @State private var confirming=false
    @State private var article=false
    private var target:String {part.argument ?? ""}
    private var caption:String {part.title.isEmpty ? part.text:part.title}
    private var children:some View {
        ForEach(part.children){element in DocumentPart(part:element,refresh:refresh)}
    }
    @ViewBuilder private var display:some View {
        switch part.kind {
        case "stack":
            if part.horizontal {ScrollView(.horizontal){HStack {children}}}
            else {VStack(alignment:.leading,spacing:10){children}}
        case "card":
            VStack(alignment:.leading,spacing:11) {
                if part.toggle {
                    Button {withAnimation(style.spring){folded.toggle()}} label:{
                        HStack {
                            Text(verbatim:caption).font(.headline)
                            Spacer()
                            Image(systemName:"chevron.down").rotationEffect(.degrees(folded ? -90:0))
                        }.contentShape(Rectangle())
                    }.buttonStyle(Feedback())
                } else if !caption.isEmpty {Text(verbatim:caption).font(.headline)}
                if !part.toggle || !folded {children}
            }.frame(maxWidth:.infinity,alignment:.leading).padding(16).frosted(radius:14)
        case "separator":Divider()
        case "input":TextField(part.detail,text:$text).glassInput()
        case "hint":
            Label(part.text,systemImage:part.warning ? "exclamationmark.triangle":"info.circle")
                .font(.callout).fixedSize(horizontal:false,vertical:true).padding(11).background(style.selection,in:RoundedRectangle(cornerRadius:9))
        case "image":
            if let source=part.source,let url=URL(string:source),url.scheme=="https" {
                DocumentImage(url:url,caption:caption).id(source)
            }
        case "button","item":
            Button {invoke()} label:{
                HStack(spacing:9) {
                    Image(systemName:part.action=="link" ? "arrow.up.right.square":"arrow.right.circle")
                    VStack(alignment:.leading,spacing:3) {
                        Text(verbatim:caption.isEmpty ? NativeText.localized("查看"):caption).fontWeight(.medium)
                        if !part.detail.isEmpty {Text(verbatim:part.detail).font(.caption).opacity(0.78)}
                    }
                    if part.kind=="item" {Spacer()}
                }.padding(.horizontal,10).padding(.vertical,8).background(style.selection,in:RoundedRectangle(cornerRadius:9))
            }.buttonStyle(Feedback()).disabled(part.action==nil)
        default:
            if !part.text.isEmpty {
                Text(verbatim:part.text).font(.system(size:part.size ?? 13,weight:part.bold ? .semibold:.regular))
                    .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
            }
            if !part.children.isEmpty {children}
        }
    }
    var body:some View {
        display
            .onAppear {folded=part.collapsed;text=part.text}
            .alert(part.action=="link" ? "打开外部网页？":part.action=="help" ? "加载联网帮助？":"确认此操作？",isPresented:$confirming) {
                Button("取消",role:.cancel){}
                Button("继续"){confirmAction()}
            } message:{Text(verbatim:part.action=="launch" ? NativeText.localized("启动当前实例"):
                             part.action=="version" ? NativeText.format("打开 {0}，已安装时将启动该实例。",target):target)}
            .sheet(isPresented:$article) {
                VStack(alignment:.leading,spacing:10) {
                    Button("关闭"){article=false}
                    ScrollView{GuideFragment(name:target,online:true)}
                }.padding(16).frame(width:560,height:440)
            }
    }
    private func invoke() {
        switch part.action {
        case "page":store.markupPage(target)
        case "refresh":refresh()
        case "info":store.show(String(target.replacingOccurrences(of:"|",with:" ").prefix(360)))
        case "update":store.nav.push(.settings(.update))
        case "luck":store.nav.push(.tools(.toolbox))
        case "help":
            if target.hasPrefix("https://") {confirming=true}
            else {
                let name=target.replacingOccurrences(of:"\\",with:"/")
                store.openGuide((name as NSString).deletingPathExtension)
            }
        case "launch","version","link","copy":confirming=true
        default:break
        }
    }
    private func confirmAction() {
        switch part.action {
        case "link":
            if let url=URL(string:target),url.scheme=="https",url.host != nil,url.user==nil {NSWorkspace.shared.open(url)}
        case "copy":copyText(target);store.show("已复制")
        case "launch":
            guard !store.locked,!store.preview else {return}
            store.startButton()
        case "version":store.openHomeVersion(target)
        case "help":article=true
        default:break
        }
    }
}
