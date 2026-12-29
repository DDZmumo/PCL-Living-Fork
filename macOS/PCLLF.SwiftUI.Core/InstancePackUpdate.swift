// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct InstancePackUpdateView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Instance
    let scope:InstanceRevision
    @State private var info:PackageStatus?
    @State private var error:String?
    @State private var attempt = 0
    @State private var original:URL?
    @State private var online = false
    @State private var backups = false
    @State private var session:PackageSession?
    @State private var preview:PackageReview?
    @State private var job:UUID?
    @State private var hovering = false

    private var writable:Bool {scope.canWrite(store) && !scope.shared}
    private var ready:Bool {writable && info != nil && (info?.needsOriginal == false || original != nil)}

    var body:some View {
        Group {
            if let info {
                header(info)
                if let job,let work = store.job(job) {ArchiveProgress(job:work)}
                else if let session,let preview {
                    PackageReviewView(scope:scope,status:info,session:session,preview:preview,
                                      dismiss:{withAnimation(style.spring){self.preview = nil;self.session = nil}})
                        .id(session.id)
                        .transition(style.motion ? .opacity.combined(with:.offset(y:10)):.identity)
                } else {
                    if backups {PackageUpdateBackups(scope:scope,hasFolder:info.backups)}
                    if online {
                        PackageUpdateOnline(status:info,ready:ready,select:download)
                    } else if !backups && !scope.shared {
                        VStack(alignment:.leading,spacing:8) {
                            Label("预览后再更新",systemImage:"doc.text.magnifyingglass").font(.headline)
                            Text("选择新版整合包，逐项核对增删、个人改动和配置冲突。更新前会创建还原点。")
                            if info.project == nil {
                                Text("本地导入的整合包可以通过「检查更新」搜索并选择平台项目。完成更新后将记住核实过的来源。")
                            }
                        }.fixedSize(horizontal:false,vertical:true).padding(16).frosted()
                    }
                }
            } else {DownloadStatus(message:"正在读取整合包记录",error:error){attempt += 1}.frosted()}
        }
        .task(id:attempt) {
            error = nil
            if store.preview {
                info = PackageStatus(name:item.title,version:"",minecraft:item.version,loader:item.loader,
                                     format:nil,project:nil,revision:nil,needsOriginal:true,backups:false)
                return
            }
            do {
                var request = scope.input
                request["action"] = "status"
                let response:PackageStatus = try await Core.call(.packUpdate,request)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                info = response
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
        .animation(style.spring,value:session?.id)
    }

    private func header(_ status:PackageStatus)->some View {
        Surface(title:"") {
            HStack(spacing:20) {
                BlockIcon(asset:item.icon,size:64)
                VStack(alignment:.leading,spacing:4) {
                    Text(status.name).font(.system(size:16,weight:.semibold)).lineLimit(2)
                    Text(status.version.isEmpty ? "未记录版本" : status.version)
                        .font(.system(size:24,weight:.semibold)).lineLimit(2)
                    Text(["Minecraft " + status.minecraft,status.loader,status.format].compactMap{$0}.joined(separator:"  ·  "))
                    if let project = status.project {
                        Text(NativeText.localized("来源项目 · ")+project).font(.caption).opacity(0.76).textSelection(.enabled)
                    }
                }.frame(maxWidth:.infinity,alignment:.leading)
                IconAction(symbol:"arrow.clockwise",help:"重新读取整合包记录") {
                    info = nil;session = nil;preview = nil;original = nil;attempt += 1
                }.disabled(!scope.canWrite(store))
            }
            if scope.shared {
                Setting(title:"当前使用共享目录",note:"请开启版本隔离，以免整包更新影响其他实例。") {
                    Action(title:"版本设置"){store.nav.push(.instance(item.id,.setup))}
                }
            } else if status.needsOriginal {
                Divider()
                Setting(title:"补全原始整合包记录",note:original?.lastPathComponent ?? "选择当前版本的原始包，区分作者文件与个人修改。") {
                    Action(title:original == nil ? "选择原始包":"重新选择",symbol:"folder"){choose(old:true)}
                        .disabled(!writable || session != nil)
                }
            }
            if session == nil {
                ViewThatFits(in:.horizontal) {
                    HStack(spacing:10){actions}.fixedSize()
                    VStack(alignment:.leading,spacing:8){actions}
                }
            }
        }
        .overlay {
            if hovering && ready {
                Label("松开以预览新版整合包",systemImage:"shippingbox")
                    .frame(maxWidth:.infinity,maxHeight:.infinity).frosted().allowsHitTesting(false)
            }
        }
        .dropDestination(for:URL.self) {items,_ in
            guard ready,session == nil,items.count == 1,let url=items.first,url.isFileURL,
                  ["mrpack","zip"].contains(url.pathExtension.lowercased()) else {return false}
            load(PackageSource(archive:url.standardizedFileURL))
            return true
        } isTargeted:{hovering = $0}
    }

    @ViewBuilder private var actions:some View {
        Action(title:online ? "收起版本列表":"检查更新",symbol:"arrow.clockwise",prominent:true) {
            withAnimation(style.spring){online.toggle();backups = false}
        }.disabled(!writable)
        Action(title:"从文件更新",symbol:"folder",tone:.caution){choose(old:false)}.disabled(!ready)
        Action(title:"更新备份",symbol:"clock.arrow.circlepath") {
            withAnimation(style.spring){backups.toggle();online = false}
        }.disabled(store.preview)
    }

    private func choose(old:Bool) {
        let panel = NSOpenPanel()
        panel.title = NativeText.localized(old ? "选择当前版本的原始整合包":"选择新版整合包")
        panel.resolvesAliases = false
        panel.allowedContentTypes = [UTType(filenameExtension:"mrpack"),.zip].compactMap{$0}
        guard panel.runModal() == .OK,let url = panel.url,writable else {return}
        if old {original = url.standardizedFileURL}
        else {load(PackageSource(archive:url.standardizedFileURL))}
    }

    private func load(_ source:PackageSource) {
        guard ready else {return}
        job = store.perform("预览整合包更新") {report in
            try await prepare(source,report:report)
            return "已生成更新预览，请核对文件差异"
        }
    }
    private func download(_ project:String,_ release:PackageUpdateRelease) {
        guard ready else {return}
        job = store.perform("下载并检查整合包 · "+release.number) {report in
            let archive = try await release.download(project:project,report:report)
            try Task.checkCancellation()
            try await prepare(archive,report:report)
            return "已校验整合包并生成更新预览"
        }
    }
    private func prepare(_ source:PackageSource,report:@escaping ProgressUpdate) async throws {
        let lease = try PackageSession(source,original:original)
        let result:PackageReview = try await Core.call(.packUpdate,lease.request(scope,action:"preview"),report:report)
        try Task.checkCancellation()
        guard scope.current(in:store) else {throw WorkbenchError("实例已变化，请重新选择整合包。")}
        session = lease
        preview = result
        backups = false
    }
}

private struct PackageUpdateBackups:View {
    @EnvironmentObject private var store:WorkbenchStore
    let scope:InstanceRevision
    let hasFolder:Bool
    @State private var points:[HistoryList.Point]?
    @State private var selected:HistoryList.Point?
    @State private var error:String?

    var body:some View {
        Surface(title:"更新备份") {
            HStack {
                Action(title:"全部还原点",symbol:"clock.arrow.circlepath"){store.nav.push(.instance(scope.id,.history))}
                if hasFolder {Action(title:"在访达中查看事务备份",symbol:"folder"){openBackups()}}
            }
            if let error {Text(error).textSelection(.enabled)}
            else if let points {
                if points.isEmpty {Text("还没有整包更新前的环境备份。").opacity(0.75)}
                ForEach(points) {point in
                    Setting(title:point.label,note:point.created+" · "+point.version,verbatimTitle:true) {
                        Action(title:"查看并还原"){selected = point}
                            .disabled(!point.compatible || !scope.canWrite(store))
                    }
                }
            } else {ProgressView()}
        }.task {
            do {
                var args = scope.input
                args["action"] = "list"
                let list:HistoryList = try await Core.call(.history,args)
                guard !Task.isCancelled else {return}
                points = list.points.filter{$0.label == "整合包更新前"}
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }.sheet(item:$selected) {point in
            HistoryCompareView(point:point,scope:scope) {change in
                selected = nil
                guard scope.canWrite(store) else {return}
                var args = store.withProtection(scope.input,for:scope.id)
                args["action"] = "restore"
                args["point"] = change.id
                args["proof"] = change.proof
                args["approved"] = true
                store.perform("回退整合包更新") {report in
                    let file:PublishedFile = try await Core.call(.history,args,report:report)
                    store.refresh()
                    return file.warning ?? "已还原更新前的实例环境"
                }
            }.environmentObject(store)
        }
    }

    private func openBackups() {
        Task {
            var args = scope.input
            args["action"] = "backups"
            do {
                let file:LocalPath = try await Core.call(.packUpdate,args)
                NSWorkspace.shared.open(URL(fileURLWithPath:file.path,isDirectory:true))
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
}
