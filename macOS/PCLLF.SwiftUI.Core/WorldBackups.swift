// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct WorldPointDetails:Decodable {
    let world,archive,signature:String
    let description:String?
    let bytes:Int64
    let files:Int
}

struct WorldBackups:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Instance
    let scope:LocalScope
    let details:Details
    let selectingFiles:Bool
    @State private var selected = Set<String>()
    @State private var review:Details.Point?
    @State private var deleting:[String] = []
    @State private var filter = ""
    @State private var limit = 20
    private var writable:Bool {scope.writable(store)}
    private var request:Parameters {store.withProtection(scope.input,for:item.id)}
    private var visible:[Details.Point] {
        details.backups.filter {filter.isEmpty || $0.world == filter}
    }
    private var selectedPoints:[Details.Point] {visible.filter{selected.contains($0.id)}}

    private func execute(_ title:String,_ action:String,_ fields:Parameters = [:]) {
        guard writable else {return}
        var input = request.merging(fields){_,new in new}
        input["action"]=action
        store.perform(title) {update in
            defer {store.resourcesChanged()}
            let result:PublishedFile = try await Core.call(.worldBackup,input,report:update)
            return result.id
        }
    }

    private var toolbar:some View {
        let all = !visible.isEmpty && selected.count==visible.count
        return HStack(spacing:5) {
            Action(title:"备份所有存档",symbol:"tray.and.arrow.down",prominent:true) {
                execute("备份所有存档","all")
            }.disabled(!writable || details.worlds.isEmpty)
            IconAction(symbol:"folder",help:"打开备份文件夹") {
                store.openBackupLocation(request,history:false)
            }.disabled(store.preview)
            Action(title:all ? "取消全选":"全选"){
                withAnimation(style.spring){selected = all ? []:Set(visible.map(\.id))}
            }.disabled(selectingFiles || visible.isEmpty)
            Spacer(minLength:3)
            let names = Array(Set(details.backups.compactMap(\.world))).sorted()
            if names.count>1 {
                DownloadChoice(label:"所属世界",value:$filter,options:[""]+names,title:{$0.isEmpty ? "全部世界":$0})
                    .frame(width:145)
            }
        }
    }
    private func row(_ point:Details.Point)->some View {
        let chosen=selected.contains(point.id)
        return InstanceFileRow(selected:chosen) {
            Button {
                withAnimation(style.spring) {
                    if !selected.insert(point.id).inserted {selected.remove(point.id)}
                }
            } label:{
                Image(systemName:chosen ? "checkmark.square.fill":"square")
                    .font(.system(size:16)).frame(width:20,height:30)
            }.buttonStyle(Feedback()).accessibilityLabel("选择 \(point.name) 备份").disabled(selectingFiles)
            Button {review=point} label:{
                VStack(alignment:.leading,spacing:4) {
                    HStack {
                        Text(point.name).fontWeight(.medium).lineLimit(1)
                        if let reason=point.reason {InstanceChip(title:reason)}
                    }
                    Text(point.created+" · "+ByteCountFormatter.string(fromByteCount:point.size,countStyle:.file))
                        .font(.system(size:12)).opacity(0.8)
                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
            }.buttonStyle(Feedback()).help("查看备份详情").disabled(store.preview)
            IconAction(symbol:"folder",help:"在访达中显示"){store.openBackupLocation(request,history:false,point:point.id)}
                .disabled(store.preview)
            IconAction(symbol:"clock.arrow.circlepath",help:"恢复存档"){review=point}.disabled(!writable)
            IconAction(symbol:"trash",help:"删除备份"){deleting=[point.id]}.disabled(!writable)
        }
    }

    var body:some View {
        let chosen=selectedPoints
        let removed=deleting
        VStack(alignment:.leading,spacing:14) {
            BackupPolicyControls(id:item.id,worlds:true)
            Surface(title:"存档备份（\(details.backups.count)）") {
                toolbar
                if details.backups.isEmpty {
                    Text("备份世界后，可在这里校验、原位还原或恢复为新世界。").opacity(0.75)
                } else {
                    LazyVStack(spacing:4) {ForEach(visible.prefix(limit)){row($0)}}
                    if limit<visible.count {Action(title:"显示更多"){limit+=20}}
                }
            }
            if !chosen.isEmpty && !selectingFiles {
                Color.clear.frame(height:0).preference(key:ResourceDock.self,value:AnyView(
                    SelectionDock(status:"已选择 \(chosen.count) 份存档备份",count:chosen.count,actions:[
                        DockAction("恢复","clock.arrow.circlepath",enabled:writable && chosen.count==1){review=chosen.first},
                        DockAction("删除","trash",enabled:writable,danger:true){deleting=chosen.map(\.id)}
                    ],dismiss:{selected.removeAll()})
                ))
            }
        }
        .onChange(of:filter){_ in selected.removeAll();limit=20}
        .onChange(of:selectingFiles){active in if active {selected.removeAll()}}
        .alert("永久删除 \(deleting.count) 份存档备份？",isPresented:Binding(get:{!deleting.isEmpty},set:{if !$0 {deleting=[]}})) {
            Button("取消",role:.cancel){}
            Button("删除",role:.destructive){execute("删除存档备份","delete",["points":removed,"approved":true])}
        } message:{Text("现有游戏存档不会被删除。备份删除后无法撤销。")}
        .sheet(item:$review) {point in
            WorldPointReview(point:point,scope:scope) {action,signature in
                review=nil
                guard writable else {return}
                if action=="copy" {store.manage(.restore,item:item,extra:["point":point.id]);return}
                execute(action=="verify" ? "校验存档备份":"还原存档",action,
                        ["point":point.id,"signature":signature,"approved":true])
            }.environmentObject(store)
        }
    }
}

private struct WorldPointReview:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.dismiss) private var dismiss
    let point:Details.Point
    let scope:LocalScope
    let submit:(String,String)->Void
    @State private var data:WorldPointDetails?
    @State private var error:String?
    @State private var replace=false
    var body:some View {
        VStack(alignment:.leading,spacing:14) {
            HStack {
                Text(point.name).font(.title2.weight(.semibold)).lineLimit(2)
                Spacer()
                IconAction(symbol:"xmark",help:"关闭"){dismiss()}.keyboardShortcut(.cancelAction)
            }
            Text(point.created+" · "+NativeText.localized(point.reason ?? "备份")).foregroundStyle(.secondary)
            if let data {
                Text(NativeText.format("{0} 个文件 · ",data.files)+ByteCountFormatter.string(fromByteCount:data.bytes,countStyle:.file))
                Text(verbatim:data.archive).lineLimit(4).truncationMode(.middle).textSelection(.enabled).font(.callout)
                Divider()
                Text("恢复为新世界会保留当前世界。原位还原将先备份当前世界，再替换存档。")
                    .fixedSize(horizontal:false,vertical:true)
                HStack {
                    Button("校验备份"){submit("verify",data.signature)}
                    Spacer()
                    Button("原位还原…"){replace=true}
                    Button("恢复为新世界"){submit("copy",data.signature)}.buttonStyle(.borderedProminent)
                }.disabled(!scope.writable(store))
            } else if let error {Text(error).textSelection(.enabled)}
            else {ProgressView("正在读取备份…")}
        }.padding(22).frame(width:466)
            .task {
                var request=scope.input
                request["action"]="details";request["point"]=point.id
                do {data=try await Core.call(.worldBackup,request)}
                catch where !Task.isCancelled {self.error=error.localizedDescription} catch {}
            }
            .alert("将 \(data?.world ?? point.name) 恢复到 \(point.created)？",isPresented:$replace) {
                Button("取消",role:.cancel){}
                Button("原位还原",role:.destructive){if let data {submit("restore",data.signature)}}
            } message:{Text((scope.shared ? NativeText.localized("这个世界位于共享游戏目录。\n"):"")+NativeText.localized("存档被占用或备份未通过校验时会停止。"))}
    }
}
