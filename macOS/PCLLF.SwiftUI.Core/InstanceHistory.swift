// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct HistoryList:Decodable {
    struct Point:Identifiable,Decodable {
        let id,label,created,version:String
        let manual,healthy,compatible:Bool
        let count:Int
    }
    let points:[Point]
}
struct HistoryReview:Decodable {
    let id,label,proof:String
    let bytes:Int64
    let count,changeCount:Int
    let changes:[String]
}

struct InstanceHistoryView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let scope:InstanceRevision
    @State private var points:[HistoryList.Point]?
    @State private var healthy = false
    @State private var selected:Set<String> = []
    @State private var draft = ""
    @State private var creating = false
    @State private var review:HistoryList.Point?
    @State private var deleting:[String] = []
    @State private var error:String?
    @State private var retry = 0
    private var writable:Bool {scope.canWrite(store)}
    private var request:Parameters {store.withProtection(scope.input,for:scope.id)}
    private var visible:[HistoryList.Point] {(points ?? []).filter{!healthy || $0.healthy}}
    private var selection:[HistoryList.Point] {visible.filter{selected.contains($0.id)}}

    private func run(_ action:String,_ title:String,_ extra:Parameters = [:]) {
        guard writable else {return}
        var args=request.merging(extra){_,new in new}
        args["action"] = action
        store.perform(title) {progress in
            let response:PublishedFile = try await Core.call(.history,args,report:progress)
            if action=="restore" {store.refresh()} else {store.resourcesChanged()}
            return response.warning ?? (action=="capture" ? "已创建还原点":response.id)
        }
    }
    private var toolbar:some View {
        let all = !visible.isEmpty && selected.count == visible.count
        return HStack(spacing:7) {
            Action(title:"打开文件夹",symbol:"folder",prominent:true) {
                store.openBackupLocation(request,history:true)
            }.disabled(store.preview)
            Action(title:"创建还原点") {draft = "";creating = true}.disabled(!writable)
            Action(title:all ? "取消全选":"全选"){
                withAnimation(style.spring){selected = all ? []:Set(visible.map(\.id))}
            }.disabled(visible.isEmpty)
            if let undo=points?.first(where:{$0.compatible && $0.label=="恢复前自动保存"}) {
                ViewThatFits(in:.horizontal) {
                    Action(title:"撤回上次还原",tone:.caution){review = undo}.fixedSize()
                    IconAction(symbol:"arrow.uturn.backward",help:"撤回上次还原"){review = undo}
                }.disabled(!writable)
            }
            Spacer(minLength:0)
        }.padding(14).frosted(radius:14)
    }
    private func row(_ point:HistoryList.Point)->some View {
        let chosen = selected.contains(point.id)
        return HoverRow(selected:chosen) {
            Button {
                withAnimation(style.motion ? SelectionDock.spring:nil) {
                    if !selected.insert(point.id).inserted {selected.remove(point.id)}
                }
            } label:{
                Image(systemName:chosen ? "checkmark.square.fill":"square").font(.system(size:16)).frame(width:22,height:34)
            }.buttonStyle(Feedback()).accessibilityLabel("选择 "+point.label)
            Button {review = point} label:{
                VStack(alignment:.leading,spacing:5) {
                    HStack(spacing:6) {
                        Text(point.label).font(.system(size:14,weight:.medium)).lineLimit(1)
                        if point.healthy {InstanceChip(title:"正常运行")}
                        if point.manual {InstanceChip(title:"手动")}
                    }
                    Text([point.created,point.version,"\(point.count) 个文件"].filter{!$0.isEmpty}.joined(separator:" · "))
                        .font(.system(size:12)).opacity(0.8).lineLimit(1).truncationMode(.middle)
                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
            }.buttonStyle(Feedback()).disabled(!point.compatible || store.preview)
                .help(point.compatible ? "查看差异":"此记录使用另一套版本隔离设置，切回原设置后可查看。")
            IconAction(symbol:"clock.arrow.circlepath",help:"查看并还原"){review = point}
                .disabled(!writable || !point.compatible)
            IconAction(symbol:"trash",help:"删除还原点"){deleting=[point.id]}.disabled(!writable)
        }.contextMenu {
            Button("在访达中显示"){store.openBackupLocation(request,history:true,point:point.id)}.disabled(!point.compatible)
            Button("删除",role:.destructive){deleting=[point.id]}.disabled(!writable)
        }
    }
    var body:some View {
        let chosen = selection
        let removal = deleting
        VStack(alignment:.leading,spacing:14) {
            toolbar
            BackupPolicyControls(id:scope.id,worlds:false)
            VStack(alignment:.leading,spacing:6) {
                HStack {
                    ResourceFilter(title:"全部",symbol:"list.bullet",selected:!healthy){healthy=false}
                    ResourceFilter(title:"正常运行",symbol:"checkmark.circle",selected:healthy){healthy=true}
                    Spacer()
                    IconAction(symbol:"arrow.clockwise",help:"刷新"){retry+=1}
                }
                if let error {Text(error).textSelection(.enabled)}
                else if points == nil {ProgressView().frame(maxWidth:.infinity)}
                else if visible.isEmpty {
                    Text(healthy ? "尚无正常运行的还原点。":"暂无还原点。").opacity(0.72).padding(8)
                } else {
                    LazyVStack(spacing:2){ForEach(visible){row($0)}}
                }
            }.padding(12).frosted()
            Text("还原点记录版本、模组、配置和资源文件。世界存档在「存档」页单独备份。")
                .font(.caption).fixedSize(horizontal:false,vertical:true)
                .frame(maxWidth:.infinity,alignment:.leading).padding(12).frosted(radius:12)
            if !chosen.isEmpty {
                Color.clear.frame(height:0).preference(key:ResourceDock.self,value:AnyView(
                    SelectionDock(status:"已选择 \(chosen.count) 个还原点",count:chosen.count,actions:[
                        DockAction("还原","clock.arrow.circlepath",enabled:writable && chosen.count==1 && chosen.first?.compatible==true){review=chosen.first},
                        DockAction("删除","trash",enabled:writable,danger:true){deleting=chosen.map(\.id)}
                    ],dismiss:{selected.removeAll()})
                ))
            }
        }
        .task(id:retry) {
            selected.removeAll();error=nil
            if store.preview {
                points = [.init(id:"1",label:"游戏启动前",created:"2026-05-16 21:18:00",version:"1.21.4 · Fabric",manual:false,healthy:true,compatible:true,count:85),
                          .init(id:"2",label:"手动 · 安装光影前",created:"2026-05-15 17:06:00",version:"1.21.4 · Fabric",manual:true,healthy:false,compatible:true,count:72)]
                return
            }
            do {
                var args=request
                args["action"]="list"
                let list:HistoryList = try await Core.call(.history,args)
                if !Task.isCancelled && scope.current(in:store){points=list.points}
            } catch where !Task.isCancelled {self.error=error.localizedDescription} catch {}
        }
        .onChange(of:healthy){_ in selected.removeAll()}
        .sheet(item:$review) {point in
            HistoryCompareView(point:point,scope:scope) {change in
                review=nil
                run("restore","还原实例环境",["point":change.id,"proof":change.proof,"approved":true])
            }.environmentObject(store)
        }
        .alert("创建还原点",isPresented:$creating) {
            TextField("名称（可选）",text:$draft)
            Button("取消",role:.cancel){}
            Button("创建"){run("capture","创建还原点",["label":draft])}.disabled(draft.count>100)
        } message:{Text("将保存当前实例的环境文件，不包含存档。")}
        .alert("永久删除 \(deleting.count) 个还原点？",isPresented:Binding(get:{!deleting.isEmpty},set:{if !$0 {deleting=[]}})) {
            Button("取消",role:.cancel) {}
            Button("删除",role:.destructive){run("delete","删除还原点",["points":removal,"approved":true])}
        } message:{Text("其他还原点仍在使用的文件会保留。此操作不能撤销。")}
    }
}

struct HistoryCompareView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.dismiss) private var dismiss
    let point:HistoryList.Point
    let scope:InstanceRevision
    let apply:(HistoryReview)->Void
    @State private var review:HistoryReview?
    @State private var error:String?
    @State private var confirm=false
    var body:some View {
        VStack(alignment:.leading,spacing:13) {
            Text(point.label).font(.title2.weight(.semibold)).lineLimit(2)
            Text(point.created+" · "+point.version).foregroundStyle(.secondary)
            if let result=review {
                Text("\(result.count) 个文件 · \(ByteCountFormatter.string(fromByteCount:result.bytes,countStyle:.file)) · \(result.changeCount) 项变更")
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:6) {
                        if result.changes.isEmpty {Text("已记录的环境与当前一致。")}
                        ForEach(Array(result.changes.enumerated()),id:\.offset) {_,entry in
                            Text(verbatim:entry).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                        }
                        if result.changeCount>result.changes.count {Text("另有 \(result.changeCount-result.changes.count) 项。")}
                    }.frame(maxWidth:.infinity,alignment:.leading)
                }.padding(10).background(.primary.opacity(0.06),in:RoundedRectangle(cornerRadius:9))
            } else if let error {Text(error).textSelection(.enabled);Spacer()}
            else {ProgressView("正在比较文件…").frame(maxWidth:.infinity,maxHeight:.infinity)}
            HStack {
                Button("在访达中显示"){store.openBackupLocation(scope.input,history:true,point:point.id)}
                Spacer()
                Button("关闭"){dismiss()}.keyboardShortcut(.cancelAction)
                Button("还原…"){confirm=true}.buttonStyle(.borderedProminent)
                    .disabled((review?.changeCount ?? 0)==0 || !scope.canWrite(store))
            }
        }.padding(22).frame(width:530,height:414)
        .task {
            var args=store.withProtection(scope.input,for:scope.id)
            args["action"]="details";args["point"]=point.id
            do {review = try await Core.call(.history,args)}
            catch where !Task.isCancelled {self.error=error.localizedDescription} catch {}
        }
        .alert("还原 \(scope.id) 的环境？",isPresented:$confirm) {
            Button("取消",role:.cancel){}
            Button("还原",role:.destructive){if let review {apply(review)}}
        } message:{Text((scope.shared ? NativeText.localized("共享目录中的变更也会影响使用它的其他实例。\n"):"")+NativeText.localized("将先记录当前环境，文件已变化时会停止还原。原有世界和截图不会更改。"))}
    }
}
