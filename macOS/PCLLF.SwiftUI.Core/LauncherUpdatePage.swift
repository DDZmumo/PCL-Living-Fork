// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct LauncherUpdatePage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @ObservedObject var center:UpdateCenter
    @State private var previewConsent=false
    @State private var confirm:LauncherCatalog.Entry?
    @State private var applying=false
    @State private var expanded:String?
    private var settings:Binding<UpdateSettings> {
        Binding(get:{store.settings.updates ?? UpdateSettings()},set:{store.settings.updates=$0})
    }
    private var stage:String {
        if center.checking {return "正在检查更新…"}
        if let ready=center.staged {return "已下载 "+ready.release.tag}
        if center.failed != nil {return "检查更新失败"}
        if let offer=center.catalog?.offer {return "发现新版本 "+offer.tag}
        if let list=center.catalog {
            return list.items.contains{$0.file != nil && $0.allowed} ? "当前已是最新版本":"当前没有可用的 Mac 发行包"
        }
        return "检查启动器更新"
    }
    private var disabled:Bool {center.checking || store.locked || store.preview}
    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            HStack(spacing:20) {
                UpdateEmblem(active:center.checking)
                VStack(alignment:.leading,spacing:7) {
                    Text(stage).font(.system(size:19,weight:.semibold)).fixedSize(horizontal:false,vertical:true)
                    Text(NativeText.localized("当前版本  ")+Package.version+" · macOS ARM64").opacity(0.83)
                    if let error=center.failed {
                        Text(error).font(.callout).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                    } else if let source=center.catalog?.source {
                        Text(NativeText.localized("来源 · ")+NativeText.localized(source.title)+(source==settings.wrappedValue.source ? "":NativeText.localized("（首选源不可用）"))).font(.callout).opacity(0.82)
                    }
                    HStack {
                        if let ready=center.staged {
                            Action(title:"重启并安装",prominent:true){applying=true}
                                .disabled(store.lobby.room != nil || store.locked)
                            Action(title:"放弃"){ready.discard();center.staged=nil}
                        } else {
                            if let latest=center.catalog?.offer {
                                Action(title:"下载更新",prominent:true){confirm=latest}.disabled(disabled)
                            }
                            Action(title:"检查更新",symbol:"arrow.clockwise",prominent:center.catalog?.offer==nil){
                                center.check(store)
                            }.disabled(disabled)
                        }
                    }.padding(.top,4)
                    if center.staged != nil && store.lobby.room != nil {Text("请先关闭陶瓦联机。").font(.caption)}
                }
                Spacer(minLength:0)
            }.padding(20).frosted(radius:16).animation(style.spring,value:stage)
            SettingsGroup(title:"更新设置") {
                SettingsRow(title:"自动检查更新",note:"启动时检查新版本，下载和安装前会再次确认。") {
                    Toggle("自动检查",isOn:settings.automatic).labelsHidden().toggleStyle(GlassSwitch())
                }
                Divider()
                SettingsRow(title:"更新通道") {
                    GlassChoice(title:"更新通道",selection:Binding(get:{settings.wrappedValue.preview},set:{on in
                        if on {previewConsent=true} else {settings.wrappedValue.preview=false}
                    }),values:[false,true],name:{$0 ? "正式版和预发布版":"仅正式版"})
                }
                Divider()
                SettingsRow(title:"更新源",note:"首选源不可用时尝试另一来源。") {
                    GlassChoice(title:"更新源",selection:settings.source,values:ReleaseSource.allCases,name:{$0.title})
                }
            }.disabled(center.staged != nil || center.applying)
            if let catalog=center.catalog {
                Surface(title:"版本记录") {
                    LazyVStack(spacing:6) {
                        ForEach(catalog.items) {entry in row(entry)}
                    }
                }
            }
        }
        .onChange(of:settings.wrappedValue.preview){_ in center.check(store)}
        .onChange(of:settings.wrappedValue.source){_ in center.check(store)}
        .alert("接收预发布版更新？",isPresented:$previewConsent) {
            Button("取消",role:.cancel){}
            Button("开启"){settings.wrappedValue.preview=true}
        } message:{Text("预发布版本可能包含尚未完成验证的改动。")}
        .alert(item:$confirm) {entry in
            Alert(title:Text(NativeText.format("下载 {0}？",entry.tag)),
                message:Text([entry.file,entry.size.map{ByteCountFormatter.string(fromByteCount:$0,countStyle:.file)},
                    entry.digest.map{"SHA-256  "+$0}].compactMap{$0}.joined(separator:"\n")),
                primaryButton:.default(Text("下载")){center.download(entry,store:store)},secondaryButton:.cancel(Text("取消")))
        }
        .alert("替换应用并重启？",isPresented:$applying) {
            Button("取消",role:.cancel){}
            Button("安装并重启"){center.apply(store)}
        } message:{
            Text(NativeText.message(center.staged?.warning ?? "")+NativeText.localized("\n旧版应用会保存在同一文件夹。游戏目录与账号不变，启动新版本失败时尝试恢复原应用。"))
        }
    }
    private func row(_ entry:LauncherCatalog.Entry)->some View {
        VStack(alignment:.leading,spacing:9) {
            Button {
                withAnimation(style.spring){expanded = expanded==entry.id ? nil:entry.id}
            } label:{
                HStack(spacing:9) {
                    Text(entry.tag).font(.system(size:14,weight:.semibold))
                    if entry.preview {InstanceChip(title:"预发布")}
                    if entry.installable {InstanceChip(title:"可更新")}
                    if entry.version==Package.version {InstanceChip(title:"已安装")}
                    Spacer()
                    Text(String(entry.date.prefix(10))).font(.caption)
                    Image(systemName:"chevron.down").rotationEffect(.degrees(expanded==entry.id ? 180:0))
                }.contentShape(Rectangle()).frame(minHeight:32)
            }.buttonStyle(Feedback())
            if expanded==entry.id {
                Text(verbatim:entry.title).fontWeight(.medium)
                Text(verbatim:entry.notes.isEmpty ? NativeText.localized("此版本没有发布说明。"):entry.notes)
                    .textSelection(.enabled).fixedSize(horizontal:false,vertical:true).font(.callout)
                HStack {
                    if entry.installable {
                        Action(title:"下载此版本"){confirm=entry}.disabled(disabled || center.staged != nil)
                    } else {Text(entry.file==nil ? "没有可验证的 Mac 附件。":!entry.allowed ? "当前通道不包含此版本。":"历史发行版本。").font(.caption)}
                    Spacer()
                    if let page=URL(string:"https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/"+entry.tag) {
                        Link("完整发行记录",destination:page)
                    }
                }
            }
            Divider()
        }
    }
}

private struct UpdateEmblem:View {
    @Environment(\.workbench) private var style
    let active:Bool
    var body:some View {
        TimelineView(.animation(minimumInterval:1.0/30,paused:!active || !style.motion)) {context in
            let seconds=active && style.motion ? context.date.timeIntervalSinceReferenceDate:0
            ZStack {
                Circle().fill(RadialGradient(colors:[style.ink.opacity(0.18),.clear],center:.center,startRadius:2,endRadius:58))
                    .scaleEffect(1+0.07*sin(seconds*4))
                Circle().stroke(style.ink.opacity(0.14),lineWidth:3).padding(8)
                if active {
                    Circle().trim(from:0,to:0.28).stroke(style.ink,style:.init(lineWidth:3,lineCap:.round))
                        .padding(8).rotationEffect(.degrees(seconds.truncatingRemainder(dividingBy:1.2)*300))
                }
                Image(nsImage:Artwork.logo).resizable().renderingMode(.template).scaledToFit().padding(28)
            }
        }.frame(width:106,height:106).accessibilityHidden(true)
    }
}
