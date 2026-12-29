// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct HomeConfiguration:Codable,Hashable {
    enum Source:String,Codable,CaseIterable {
        case empty,preset,local,online
        var title:String {
            switch self {case .empty:return "空白";case .preset:return "预设";case .local:return "本地文件";case .online:return "联网更新"}
        }
    }
    struct Preset:Decodable,Identifiable {
        let id,name,url:String
    }
    static let presets:[Preset] = {
        let file=Package.resources.appendingPathComponent("HomePresets.json")
        guard let data=try? Data(contentsOf:file),let entries=try? JSONDecoder().decode([Preset].self,from:data) else {return []}
        return entries
    }()
    var source=Source.empty
    var preset="0"
    var url=""
    var path=""
    var presetValue:Preset? {Self.presets.first{$0.id==preset}}
    var endpoint:String {source == .preset ? presetValue?.url ?? "":url}
}

struct HomeSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var draft=""
    @State private var pending:HomeConfiguration?
    private var value:HomeConfiguration {store.settings.homeContent ?? HomeConfiguration()}
    private func change(_ action:(inout HomeConfiguration)->Void) {
        var updated=value
        action(&updated)
        if updated.source == .online && !updated.url.isEmpty || updated.source == .preset && !updated.endpoint.isEmpty {
            pending=updated
        } else {store.settings.homeContent=updated}
    }
    var body:some View {
        let approval=pending
        SettingsGroup(title:"主页") {
            SettingsRow(title:"主页内容",note:"启动页右侧显示的内容。") {
                ViewThatFits(in:.horizontal) {
                    WorkbenchSegments(title:"主页内容",selection:Binding(get:{value.source},set:{mode in change{$0.source=mode}}),
                        entries:HomeConfiguration.Source.allCases.map{($0,$0.title)}).frame(width:330)
                    GlassChoice(title:"主页内容",selection:Binding(get:{value.source},set:{mode in change{$0.source=mode}}),
                        values:HomeConfiguration.Source.allCases,name:{$0.title})
                }
            }
            if value.source != .empty {
                Divider()
                if value.source == .preset {
                    SettingsRow(title:"主页预设",note:"选择内置提示或社区发布的主页。") {
                        DownloadChoice(label:"主页预设",value:Binding(get:{value.preset},set:{next in change{$0.preset=next}}),
                            options:HomeConfiguration.presets.map(\.id),title:{id in
                                HomeConfiguration.presets.first{$0.id==id}?.name ?? "选择预设"
                            }).frame(width:224)
                    }
                } else if value.source == .online {
                    HStack {
                        TextField("HTTPS 主页地址",text:$draft).glassInput()
                        Action(title:"应用",prominent:true){
                            change{$0.url=draft.trimmingCharacters(in:.whitespacesAndNewlines)}
                        }.disabled(!valid || draft==value.url)
                    }.padding(.vertical,12).onAppear {draft=value.url}
                } else {
                    SettingsRow(title:"本地文件",note:value.path.isEmpty ? "Home/Custom.xaml":NSString(string:value.path).abbreviatingWithTildeInPath) {
                        Action(title:"选择文件…",symbol:"doc"){choose()}
                    }
                }
                Text("请核对来源。主页按静态内容显示，链接需要手动打开，输入和操作不会自动回传。")
                    .font(.callout).opacity(0.88).fixedSize(horizontal:false,vertical:true)
                ViewThatFits(in:.horizontal) {
                    HStack {controls}.fixedSize()
                    VStack(alignment:.leading,spacing:6) {controls}
                }.padding(.vertical,12)
            }
        }.alert("允许联网更新此主页？",isPresented:Binding(get:{pending != nil},set:{if !$0 {pending=nil}})) {
            Button("取消",role:.cancel){}
            Button("允许"){
                if let approval {store.settings.homeContent=approval;store.homeRefresh+=1}
            }
        } message:{Text(NativeText.localized("打开主页时将访问此地址并缓存静态内容。\n")+(approval?.endpoint ?? ""))}
    }
    private var valid:Bool {
        guard let url=URL(string:draft.trimmingCharacters(in:.whitespacesAndNewlines)) else {return false}
        return url.scheme=="https" && url.host != nil && url.user==nil && url.password==nil && url.fragment==nil
    }
    @ViewBuilder private var controls:some View {
        Action(title:"刷新主页",symbol:"arrow.clockwise",prominent:true){store.homeRefresh+=1;store.nav.visit(.home)}
        if value.source == .local {
            Action(title:"生成教学文件"){open("example")}
            Action(title:"打开主页文件夹"){open("folder")}
        }
        Action(title:"查看教程"){store.openGuide("自定义主页")}
    }
    private func choose() {
        let panel=NSOpenPanel()
        panel.allowedContentTypes=[.xml]+[UTType(filenameExtension:"xaml")].compactMap{$0}
        guard !store.preview,panel.runModal() == .OK,let url=panel.url else {return}
        change{$0.path=url.resolvingSymlinksInPath().path}
    }
    private func open(_ action:String) {
        guard !store.preview else {return}
        Task {
            do {
                let result:LocalPath=try await Core.call(.homepage,["root":store.storage.directory.path,"action":action])
                if action=="example" {
                    change{$0.path=result.path}
                    NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath:result.path)])
                } else {NSWorkspace.shared.open(URL(fileURLWithPath:result.path))}
            } catch {store.failure=Message(text:error.localizedDescription)}
        }
    }
}

struct PageContent:Decodable {
    struct Part:Decodable,Identifiable {
        var id=UUID()
        let kind,text,title,detail:String
        let argument,action,source:String?
        let collapsed,toggle,warning,horizontal,bold:Bool
        let size:Double?
        let children:[Part]
        enum CodingKeys:String,CodingKey {
            case kind,text,title,detail,argument,action,source,collapsed,toggle,warning,horizontal,bold,size,children
        }
    }
    let parts:[Part]
    let omitted:Int
}

struct HomeContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var page:PageContent?
    @State private var message:String?
    @State private var loading=false
    @State private var seen:Int?
    private struct Revision:Hashable {let settings:HomeConfiguration;let counter:Int}
    private var config:HomeConfiguration {store.settings.homeContent ?? HomeConfiguration()}
    var body:some View {
        WorkbenchScroll {
            VStack(alignment:.leading,spacing:15) {
                if config.source == .preset && config.preset=="0" {
                    tips
                } else if config.source != .empty {
                    if loading {ProgressView("正在加载主页…").padding(14).frosted()}
                    if let message {
                        VStack(alignment:.leading,spacing:8) {
                            Text(message).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                            HStack {
                                Action(title:"刷新主页",symbol:"arrow.clockwise"){store.homeRefresh+=1}
                                Action(title:"主页设置"){store.nav.push(.settings(.appearance))}
                            }
                        }.padding(16).frosted()
                    }
                    if let page {DocumentView(page:page,refresh:{store.homeRefresh+=1})}
                }
                if store.settings.debugMode==true {
                    Surface(title:"启动日志") {
                        ScrollView {
                            Text(verbatim:store.output.suffix(200).joined(separator:"\n"))
                                .font(.system(size:12,design:.monospaced)).textSelection(.enabled)
                                .frame(maxWidth:.infinity,alignment:.leading)
                        }.frame(height:188)
                        Action(title:"打开游戏日志"){store.openGameLog()}
                    }
                }
            }.padding(.top,42).padding(.trailing,32).padding(.bottom,30).frame(maxWidth:920,alignment:.leading)
        }
        .task(id:Revision(settings:config,counter:store.homeRefresh)) {await refresh()}
    }
    private var tips:some View {
        Surface(title:"你知道吗？") {
            Label("按 ⌘O 可以快速切换实例。",systemImage:"square.grid.2x2")
            Text("更新整合包前可以留一个手动还原点。它不会随着自动还原点一起清理。")
                .fixedSize(horizontal:false,vertical:true)
            HStack {
                Action(title:"选择实例",symbol:"square.grid.2x2"){store.nav.push(.library)}
                Action(title:"了解备份"){store.openGuide("还原点")}
            }
        }
    }
    private func refresh() async {
        let source=config
        page=nil;message=nil;loading=false
        guard !store.preview,source.source != .empty else {return}
        let online=source.source != .local
        if online && source.endpoint.isEmpty {
            if source.source == .online {message="请在「设置 → 个性化」应用一个 HTTPS 主页地址。"}
            return
        }
        let revision=store.homeRefresh
        var args:Parameters=["root":store.storage.directory.path,"action":online ? "online":"local",
            "path":source.path,"approved":online,"url":source.endpoint,"force":revision>0 && revision != seen]
        if online {
            do {args["root"]=try store.cacheRoot().path}
            catch {message=error.localizedDescription;return}
        }
        seen=revision
        loading=true
        if online {
            args["cached"]=true
            let old:PageContent?=try? await Core.call(.homepage,args)
            if Task.isCancelled {return}
            page=old
            args.removeValue(forKey:"cached")
        }
        do {
            let content:PageContent=try await Core.call(.homepage,args)
            guard !Task.isCancelled else {return}
            page=content
        } catch {
            guard !Task.isCancelled else {return}
            message=(page==nil ? "无法加载主页。":"更新失败，正在显示上次缓存。")+error.localizedDescription
        }
        loading=false
    }
}
