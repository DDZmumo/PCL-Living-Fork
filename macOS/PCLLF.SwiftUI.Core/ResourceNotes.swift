// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct ResourceNotesButton: View {
    let project:Project
    let revision:String
    var compact=false
    @State private var showing=false

    var body:some View {
        Group {
            if compact {
                IconAction(symbol:"doc.text",help:"版本详情与更新日志",size:36){showing=true}
            } else {
                Action(title:"更新日志",symbol:"doc.text"){showing=true}
            }
        }.popover(isPresented:$showing) {
            ReleaseDetailsView(project:project,revision:revision)
                .id(project.id+"/"+revision)
        }
    }
}

extension Project {
    func releaseURL(_ revision:String)->URL? {
        guard let url=webURL,!revision.isEmpty,revision.count<=32,
              revision.allSatisfy({$0.isASCII && ($0.isNumber || (!isCurseForge && $0.isLetter))}) else {return nil}
        if isCurseForge && url.path.hasPrefix("/projects/") {return url}
        return url.appendingPathComponent(isCurseForge ? "files":"version").appendingPathComponent(revision)
    }
}

private struct ReleaseDetailsView: View {
    private struct Details:Decodable {
        let project,revision,title,file,digest,channel,date,notes:String
        let size,downloads:Int64
        let games:[String]
    }
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.dismiss) private var dismiss
    let project:Project
    let revision:String
    @State private var details:Details?
    @State private var error:String?
    @State private var retry=0
    @State private var copied=false

    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Text("版本详情").font(.system(size:17,weight:.semibold))
                Spacer()
                if let web=project.releaseURL(revision) {Link("转到 "+project.platformTitle,destination:web).disabled(store.preview)}
                IconAction(symbol:"xmark",help:"关闭",size:26){dismiss()}
            }
            if let details {
                VStack(alignment:.leading,spacing:5) {
                    Text(verbatim:details.title).font(.headline).lineLimit(2)
                    Text(verbatim:details.file).lineLimit(2).truncationMode(.middle).textSelection(.enabled)
                    Text([details.channel,String(details.date.prefix(10)),
                          ByteCountFormatter.string(fromByteCount:details.size,countStyle:.file),
                          details.downloads.formatted()+" 次下载"].joined(separator:" · ")).font(.caption).opacity(0.8)
                    Text("Minecraft "+details.games.joined(separator:"、")).lineLimit(2).font(.caption).opacity(0.8)
                        .help(details.games.joined(separator:"、"))
                }
                Divider()
                HStack {
                    Text("更新日志").font(.headline)
                    Spacer()
                    let algorithm=project.isCurseForge ? "SHA-1":"SHA-512"
                    Button(NativeText.localized(copied ? "已复制 ":"复制 ")+algorithm) {
                        copyText(details.digest)
                        copied=true
                    }.help(details.digest)
                }
                ScrollView {
                    Text(verbatim:details.notes.isEmpty ? NativeText.localized("这个版本没有提供更新日志。"):details.notes)
                        .font(.system(size:13)).lineSpacing(4).fixedSize(horizontal:false,vertical:true)
                        .textSelection(.enabled).frame(maxWidth:.infinity,alignment:.leading)
                }.frame(height:180)
            } else if store.preview {
                Text("预览模式不请求在线更新日志。").frame(maxWidth:.infinity)
            } else {
                DownloadStatus(message:"正在读取版本详情…",error:error){retry += 1}
            }
        }.padding(16).frame(width:410)
        .task(id:retry) {
            guard !store.preview else {return}
            error=nil
            do {
                let result:Details=try await Core.call(.resourceIndex,[
                    "action":"releaseDetails","kind":project.kind,"project":project.id,"revision":revision])
                try Task.checkCancellation()
                guard result.project==project.id,result.revision==revision else {throw WorkbenchError("版本详情已变化，请刷新后重试。")}
                details=result
            } catch where Task.isCancelled {return}
            catch {self.error=error.localizedDescription}
        }
    }
}
