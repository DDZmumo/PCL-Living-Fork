// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct BackupLocation:Decodable {
    let path:String
    let external:Bool
    struct Review:Decodable,Identifiable {
        let path,destination,proof:String
        let bytes:Int64
        let count:Int
        var id:String {proof}
    }
    struct Result:Decodable {
        let path:String
        let count:Int
        let bytes:Int64
        let clean:Bool
    }
}

struct BackupLocationRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var location:BackupLocation?
    @State private var message:String?
    @State private var pending:Proposal?
    @State private var scanning=false
    @State private var retry=0
    private struct Proposal:Identifiable {
        let review:BackupLocation.Review
        let arguments:Parameters
        var id:String {review.proof}
    }
    private var input:Parameters {["root":store.root.path,"gameVolume":store.settings.gameVolume ?? ""]}
    private var scope:String {store.settings.directoryKey(store.root)}
    var body:some View {
        SettingsRow(title:"存储位置",note:"世界备份和环境还原点实际存放的文件夹。") {
            Action(title:"打开文件夹",symbol:"folder"){open()}.disabled(location==nil || store.preview)
        }
        HStack(spacing:8) {
            Text(verbatim:location?.path ?? NativeText.localized(message == nil ? "正在读取…" : "无法读取存储位置"))
                .font(.system(size:13)).lineLimit(1).truncationMode(.middle).textSelection(.enabled)
                .padding(.horizontal,10).frame(maxWidth:.infinity,alignment:.leading).frame(height:34)
                .background(style.paper.opacity(0.45),in:RoundedRectangle(cornerRadius:9))
                .overlay(RoundedRectangle(cornerRadius:9).strokeBorder(style.border))
                .help(location?.path ?? "")
            if scanning {ProgressView().controlSize(.small)}
            if message != nil {
                IconAction(symbol:"arrow.clockwise",help:"重新读取存储位置"){retry+=1}
            }
            if location?.external==true {
                IconAction(symbol:"arrow.uturn.backward",help:"迁回游戏磁盘"){preview(nil)}
            }
            Action(title:"更改"){choose()}.disabled(location==nil)
        }.padding(.bottom,14).disabled(scanning || store.preview || store.scanning)
        if let message {
            Text(NativeText.message(message)).font(.caption).textSelection(.enabled)
                .fixedSize(horizontal:false,vertical:true).padding(.bottom,12)
        }
        Color.clear.frame(height:0)
            .task(id:scope+"#"+String(retry)+"#"+String(store.revision)) {
                let target=scope
                message=nil;location=nil
                if store.preview {
                    location=BackupLocation(path:"~/Library/Application Support/PCL Living Fork Mac/Minecraft/.workbench",external:false)
                    return
                }
                do {
                    let loaded:BackupLocation=try await Core.call(.backupStorage,input)
                    if !Task.isCancelled && target==scope {location=loaded}
                } catch where !Task.isCancelled {message=error.localizedDescription} catch {}
            }
            .alert(item:$pending) {item in
                let plan=item.review
                let size=ByteCountFormatter.string(fromByteCount:plan.bytes,countStyle:.file)
                return Alert(title:Text("更改备份存储位置"),
                    message:Text("将 \(plan.count) 个文件（\(size)）从\n\(plan.path)\n迁移到\n\(plan.destination)\n\n复制并校验成功后才切换位置并清理旧文件。"),
                    primaryButton:.default(Text("迁移")){commit(item)},secondaryButton:.cancel(Text("取消")))
            }
    }
    private func choose() {
        let picker=NSOpenPanel()
        picker.canChooseDirectories=true;picker.canChooseFiles=false;picker.canCreateDirectories=true
        picker.message=NativeText.localized("选择备份与还原点存储位置（空文件夹）")
        guard picker.runModal() == .OK,let folder=picker.url else {return}
        preview(folder)
    }
    private func open() {
        Task {
            do {
                let result:BackupLocation=try await Core.call(.backupStorage,input)
                guard location?.path==result.path,NSWorkspace.shared.open(URL(fileURLWithPath:result.path)) else {
                    throw WorkbenchError("无法打开备份文件夹，请刷新后重试。")
                }
            } catch {message=error.localizedDescription}
        }
    }
    private func preview(_ folder:URL?) {
        guard !store.locked,!store.scanning,!scanning,!store.preview else {return}
        let target=scope
        scanning=true;message=nil
        Task {
            defer {scanning=false}
            do {
                var request=input
                request["action"]="preview"
                if let folder {request["destination"]=try ResourceExport.destination(folder)}
                else {request["local"]=true}
                let review:BackupLocation.Review=try await Core.call(.backupStorage,request)
                guard scope==target,review.path==location?.path else {throw WorkbenchError("备份位置已改变，请刷新后重试。")}
                pending=Proposal(review:review,arguments:request)
            } catch {message=error.localizedDescription}
        }
    }
    private func commit(_ item:Proposal) {
        guard !store.preview,!store.scanning,item.arguments["root"] as? String==store.root.path else {return}
        var request=item.arguments
        request["action"]="move";request["proof"]=item.review.proof;request["approved"]=true
        store.perform("更改备份与还原点存储位置"){progress in
            let result:BackupLocation.Result=try await Core.call(.backupStorage,request,report:progress)
            store.resourcesChanged()
            return result.clean ? "备份与还原点已迁移，新位置已生效。":"新位置已生效，部分旧文件未清理，请检查 "+item.review.path
        }
    }
}
