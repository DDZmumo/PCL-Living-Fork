// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct ToolboxFileRequest:Identifiable {
    let id = UUID()
    let source:URL
    let destination:URL
    let fields:Parameters
    var taskKey:String {"file:"+LaunchCommand.absolutePath(destination)}
    static func source(_ text:String)->URL? {
        let trimmed = text.trimmingCharacters(in:.whitespacesAndNewlines)
        guard trimmed.utf8.count <= 8192,!trimmed.contains("\\"),trimmed.rangeOfCharacter(from:.controlCharacters) == nil,
              let components = URLComponents(string:trimmed),let url = components.url,
              components.scheme?.lowercased() == "https",components.user == nil,components.password == nil,
              components.fragment == nil,components.port == nil || components.port == 443,
              let host = components.host?.lowercased().trimmingCharacters(in:CharacterSet(charactersIn:".")),
              host.contains("."),!host.contains(":"),host.contains(where:{$0.isLetter}),
              ![".local",".localhost",".home.arpa",".internal",".lan",".localdomain",".onion"].contains(where:host.hasSuffix)
        else {return nil}
        return url
    }
    static func validName(_ name:String)->Bool {
        !name.isEmpty && name.utf8.count <= 255 && name == name.trimmingCharacters(in:.whitespacesAndNewlines) &&
            !name.hasPrefix(".") && !name.hasSuffix(".") && !name.contains("/") && !name.contains("\\") &&
            !name.contains(":") && name.rangeOfCharacter(from:.controlCharacters) == nil
    }
    static func suggestedName(_ text:String)->String {
        guard let url = source(text),!url.hasDirectoryPath,
              let leaf = url.path(percentEncoded:true).split(separator:"/").last?.removingPercentEncoding,
              validName(leaf) else {return ""}
        return leaf
    }
    static func validHash(_ text:String)->Bool {
        text.isEmpty || text.count == 64 && text.allSatisfy{$0.isASCII && $0.isHexDigit}
    }
    init(url:URL,folder:URL,name:String,digest:String) throws {
        guard Self.source(url.absoluteString) != nil,Self.validName(name),Self.validHash(digest),folder.isFileURL else {
            throw WorkbenchError("请检查下载地址、文件名和 SHA-256 校验值。")
        }
        source = url
        destination = folder.appendingPathComponent(name)
        _ = try ExclusiveFile(destination)
        var input = try ResourceExport.destination(folder)
        input["url"] = url.absoluteString
        input["name"] = name
        input["sha256"] = digest
        input["approved"] = true
        fields = input
    }
}

struct ToolboxFileReceipt:Decodable {
    let id,sha256:String
    let size:Int64
    let connections:Int
}

struct ToolboxDownload:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var address = ""
    @State private var folder = FileManager.default.urls(for:.downloadsDirectory,in:.userDomainMask).first?.path ?? ""
    @State private var filename = ""
    @State private var lastSuggestion = ""
    @State private var digest = ""
    @State private var showHash = false
    @State private var confirmation:ToolboxFileRequest?
    @State private var task:UUID?
    @State private var receipt:ToolboxFileReceipt?
    @State private var saved:URL?
    private var url:URL? {ToolboxFileRequest.source(address)}
    private var hash:String {digest.trimmingCharacters(in:.whitespacesAndNewlines)}
    private var location:URL? {
        guard folder.hasPrefix("/"),folder != "/",!folder.split(separator:"/").contains(".."),
              folder.rangeOfCharacter(from:.controlCharacters) == nil else {return nil}
        return URL(fileURLWithPath:folder,isDirectory:true)
    }
    private var issue:String? {
        if !address.isEmpty,url == nil {return "请输入使用公开域名的 HTTPS 文件直链，不能含有账号或本机地址。"}
        if !filename.isEmpty,!ToolboxFileRequest.validName(filename) {return "文件名不能包含路径、控制字符或隐藏前缀。"}
        if !ToolboxFileRequest.validHash(hash) {return "SHA-256 需要 64 位十六进制字符。"}
        return nil
    }
    private func choose() {
        let picker = NSOpenPanel()
        picker.title = NativeText.localized("选择保存位置")
        picker.canChooseDirectories = true
        picker.canChooseFiles = false
        picker.canCreateDirectories = true
        picker.directoryURL = location
        if picker.runModal() == .OK,let directory = picker.url {folder = directory.path}
    }
    private func saveAs() {
        let panel = NSSavePanel()
        panel.title = NativeText.localized("另存下载文件")
        panel.directoryURL = location
        panel.nameFieldStringValue = filename
        panel.message = NativeText.localized("如已有同名文件，请使用新的文件名。")
        guard panel.runModal() == .OK,let path = panel.url else {return}
        folder = path.deletingLastPathComponent().path
        filename = path.lastPathComponent
        confirm()
    }
    private func confirm() {
        guard !store.preview,!store.exclusiveBusy,let url,let location else {return}
        do {confirmation = try ToolboxFileRequest(url:url,folder:location,name:filename,digest:hash)}
        catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func download(_ request:ToolboxFileRequest) {
        receipt = nil
        saved = nil
        task = store.perform("下载自定义文件",kind:.transfer,key:request.taskKey) {update in
            let reply:ToolboxFileReceipt = try await Core.call(.fileDownload,request.fields,report:update)
            receipt = reply
            saved = request.destination
            return NativeText.localized("下载完成 · ")+reply.id
        }
    }
    private func row<Content:View>(_ label:String,field:Binding<String>,prompt:String,
                                    @ViewBuilder accessory:()->Content)->some View {
        HStack(spacing:10) {
            Text(NativeText.localized(label)).font(.system(size:13)).frame(width:NativeText.active == "en" ? 90:68,alignment:.leading)
            TextField(NativeText.localized(prompt),text:field).glassInput().accessibilityLabel(NativeText.localized(label))
                .onSubmit {if issue == nil && !filename.isEmpty {confirm()}}
            accessory()
        }.frame(minHeight:38)
    }
    @ViewBuilder private var status:some View {
        if let task,let entry = store.job(task) {
            HStack(spacing:12) {
                ProgressView(value:entry.fraction).controlSize(.small)
                Text(NativeText.message(entry.queued ? "等待中":entry.currentStage)).font(.caption).lineLimit(1)
                Action(title:"查看任务"){store.openTaskManager()}
                Action(title:entry.stopping ? "正在取消":"取消"){store.cancel(task)}
                    .disabled(!entry.canCancel || entry.stopping)
            }
        } else if let receipt,let saved {
            HStack {
                VStack(alignment:.leading,spacing:5) {
                    Text(verbatim:receipt.id+" · "+ByteCountFormatter.string(fromByteCount:receipt.size,countStyle:.file)+NativeText.format(" · {0} 路",receipt.connections))
                        .lineLimit(1).truncationMode(.middle)
                    Text("SHA-256  "+receipt.sha256).font(.system(size:11,design:.monospaced)).textSelection(.enabled).lineLimit(2)
                }.frame(maxWidth:.infinity,alignment:.leading)
                IconAction(symbol:"doc.on.doc",help:"复制 SHA-256"){copyText(receipt.sha256)}
                Action(title:"定位文件"){NSWorkspace.shared.activateFileViewerSelecting([saved])}
            }
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            Text("下载自定义文件").font(.system(size:15,weight:.semibold))
            Text("使用工作台下载 HTTPS 文件直链，支持多线程和限速。单个文件最多 16 GiB，下载后不会自动打开。")
                .font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
            row("下载地址",field:$address,prompt:"https://"){EmptyView()}
            row("保存到",field:store.preview ? .constant("~/Downloads"):$folder,prompt:"选择本机文件夹"){Action(title:"选择",run:choose)}
            row("文件名",field:$filename,prompt:"文件名与扩展名") {
                IconAction(symbol:"checkmark.shield",help:"设置 SHA-256 校验值",active:showHash) {
                    withAnimation(style.spring){showHash.toggle()}
                }
            }
            if showHash || !digest.isEmpty {
                row("SHA-256",field:$digest,prompt:"可选 · 由下载来源提供的 64 位校验值"){EmptyView()}
            }
            if let issue {Text(NativeText.localized(issue)).font(.callout).foregroundStyle(.orange).fixedSize(horizontal:false,vertical:true)}
            HStack(spacing:12) {
                Action(title:"开始下载",symbol:"arrow.down.to.line",prominent:true,run:confirm)
                    .disabled(url == nil || location == nil || issue != nil || filename.isEmpty || store.exclusiveBusy)
                Action(title:"另存为…",run:saveAs).disabled(url == nil || !ToolboxFileRequest.validHash(hash) || store.exclusiveBusy)
                Action(title:"打开文件夹") {
                    guard let location,let info = try? location.resourceValues(forKeys:[.isDirectoryKey,.isPackageKey,.isSymbolicLinkKey]),
                          info.isDirectory == true,info.isPackage != true,info.isSymbolicLink != true,
                          NSWorkspace.shared.open(location) else {store.failure = Message(text:"无法打开所选文件夹。");return}
                }.disabled(location == nil)
            }.frame(maxWidth:.infinity).padding(.vertical,4)
            status
        }.padding(20).frosted(radius:14).disabled(store.preview)
            .onChange(of:address){text in
                let suggestion = ToolboxFileRequest.suggestedName(text)
                if filename.isEmpty || filename == lastSuggestion {filename = suggestion}
                lastSuggestion = suggestion
            }
            .alert("确认下载文件？",isPresented:Binding(get:{confirmation != nil},set:{if !$0 {confirmation = nil}}),
                   presenting:confirmation) {request in
                Button("取消",role:.cancel){}
                Button("下载"){download(request)}
            } message:{request in
                Text("来源  \(request.source.host ?? "")\n保存到  \(request.destination.path)\n仅下载可信内容，不会覆盖已有文件。")
            }
    }
}
