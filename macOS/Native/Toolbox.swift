// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct ToolboxPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var address = ""
    @State private var request:URL?
    @State private var result:Message?
    @State private var logs:[URL]?
    private struct Luck:Decodable {let score:Int;let description:String}

    private var url:URL? {
        guard let value = URL(string:address.trimmingCharacters(in:.whitespacesAndNewlines)),
              value.scheme?.lowercased() == "https",value.host?.isEmpty == false,
              value.user == nil,value.password == nil else {return nil}
        return value
    }
    private func luck() {
        guard !store.preview else {return}
        let key = "PCLLF.Toolbox.Installation"
        let id = UserDefaults.standard.string(forKey:key) ?? UUID().uuidString
        UserDefaults.standard.set(id,forKey:key)
        Task {
            do {
                let value:Luck = try await Core.call(.luck,["id":id])
                result = Message(text:"你今天的人品值是 \(value.score)"+value.description)
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
    // Reveal only the selected instance's archived logs. The user chooses which
    // files, if any, to move to Trash in Finder. Never remove a running log.
    private func inspectLogs() {
        guard let item = store.current else {store.nav.push(.library);return}
        do {
            let directory = try InstanceLocation(item,store:store).directory.appendingPathComponent("logs",isDirectory:true)
            let keys:Set<URLResourceKey> = [.isSymbolicLinkKey,.isRegularFileKey]
            guard FileManager.default.fileExists(atPath:directory.path) else {logs = [];return}
            guard try directory.resourceValues(forKeys:keys).isSymbolicLink == false else {throw WorkbenchError("日志目录是链接，已停止检查。")}
            logs = try FileManager.default.contentsOfDirectory(at:directory,includingPropertiesForKeys:Array(keys),options:.skipsHiddenFiles)
                .filter {file in
                    guard file.lastPathComponent.hasSuffix(".log.gz"),let values = try? file.resourceValues(forKeys:keys)
                    else {return false}
                    return values.isRegularFile == true && values.isSymbolicLink == false
                }
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func tool(_ name:String,caution:Bool = false,_ action:@escaping ()->Void) -> some View {
        Button(action:action) {
            Text(name).font(.system(size:14)).lineLimit(1).minimumScaleFactor(0.85)
                .foregroundStyle(caution ? Color.orange:style.ink)
                .frame(maxWidth:.infinity,minHeight:36)
                .background(style.ink.opacity(0.08),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
        }.buttonStyle(Feedback())
    }
    var body:some View {
        StackPage {
            VStack(alignment:.leading,spacing:16) {
                VStack(alignment:.leading,spacing:12) {
                    Text("工具百宝箱").font(.system(size:15,weight:.semibold))
                    HStack(spacing:15) {
                        tool("今日人品"){luck()}.help("同一天、同一台设备的结果保持一致。")
                        tool("内存使用"){
                            let total = Double(ProcessInfo.processInfo.physicalMemory)/1073741824
                            result = Message(text:String(format:"物理内存 %.1f GiB，当前可用约 %.1f GiB。",total,Preferences.availableGiB))
                        }
                        tool("清理游戏垃圾",caution:true){inspectLogs()}.disabled(store.locked || store.scanning)
                            .help("查找当前实例的历史日志，在访达中手动清理。")
                    }
                    if let result {Text(result.text).font(.system(size:13)).textSelection(.enabled)}
                    if let logs {
                        HStack {
                            Text(logs.isEmpty ? "当前实例没有已归档的日志。":"找到 \(logs.count) 个历史日志，请在访达中选择需要移到废纸篓的文件。")
                                .font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
                            if !logs.isEmpty {
                                Spacer()
                                Action(title:"在访达显示"){NSWorkspace.shared.activateFileViewerSelecting(logs)}
                            }
                        }
                    }
                }.padding(20).frosted(radius:14)
                VStack(alignment:.leading,spacing:12) {
                    Text("下载自定义文件").font(.system(size:15,weight:.semibold))
                    Text("使用默认浏览器打开 HTTPS 下载地址。文件名和保存位置由浏览器决定。")
                        .font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
                    HStack(spacing:0) {
                        Text("下载地址").font(.system(size:13)).frame(width:75,alignment:.leading)
                        TextField("https://",text:$address).textFieldStyle(.plain).font(.system(size:14))
                            .padding(.horizontal,12).frame(height:34)
                            .background(style.paper.opacity(0.5),in:RoundedRectangle(cornerRadius:8))
                            .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
                            .onSubmit {request = url}
                    }.frame(minHeight:38)
                    HStack(spacing:12) {
                        tool("开始下载"){request = url}.frame(width:140).disabled(url == nil || store.preview)
                        tool("打开下载文件夹") {
                            if let folder = FileManager.default.urls(for:.downloadsDirectory,in:.userDomainMask).first {
                                NSWorkspace.shared.open(folder)
                            }
                        }.frame(width:140).disabled(store.preview)
                    }.frame(maxWidth:.infinity).padding(.top,4)
                }.padding(20).frosted(radius:14)
            }
        }
        .onChange(of:store.settings.directoryKey(store.root)){_ in logs = nil}
        .onChange(of:store.current?.id){_ in logs = nil}
        .alert("在浏览器中打开下载地址？",isPresented:Binding(get:{request != nil},set:{if !$0 {request = nil}}),presenting:request) {target in
            Button("取消",role:.cancel) {}
            Button("打开浏览器") {
                if !store.preview && !NSWorkspace.shared.open(target) {store.failure = Message(text:"无法打开浏览器。")}
            }
        } message:{target in Text(target.absoluteString)}
    }
}
