// SPDX-License-Identifier: MPL-2.0
import SwiftUI

extension FavoriteShareCode {
    static func decode(_ code:String) throws -> [String] {
        let bad = WorkbenchError("请输入有效的收藏分享码。支持包含 1 至 2000 个项目编号的 JSON 数组。")
        guard code.utf8.count<=256*1024,let raw = try? JSONDecoder().decode([String].self,from:Data(code.utf8)),
              (1...2000).contains(raw.count) else {throw bad}
        var seen = Set<String>(),ordered = [String]()
        for value in raw {
            guard !value.isEmpty,value.utf8.count<=64,value.allSatisfy({$0.isASCII && ($0.isLetter || $0.isNumber)}) else {throw bad}
            let key:String
            if let number = Int32(value) {
                guard number>0 else {throw bad}
                key = "cf:"+String(number)
            } else {key = value}
            if seen.insert(key).inserted {ordered.append(key)}
        }
        return ordered
    }

    static func keys(in folder:String,settings:Preferences)->Set<String> {
        let all = Set(settings.projects.map(\.id))
        guard !folder.isEmpty else {return all}
        return all.intersection(settings.resourceFolders?[folder] ?? [])
    }
}

struct FavoriteImport {
    let found:[Project]
    let missing:[String]
    let warning:String?

    static func resolve(_ keys:[String],known:[Project],progress:@MainActor (Int,Int)->Void) async throws -> Self {
        var resolved = Dictionary(known.map{($0.id,$0)},uniquingKeysWith:{first,_ in first})
        var failures = [String]()
        let unknown = keys.filter{resolved[$0] == nil}
        var completed = keys.count-unknown.count
        await progress(completed,keys.count)
        for cf in [false,true] {
            let values = unknown.filter{$0.hasPrefix("cf:") == cf && (cf || $0.count<=32)}
            for start in stride(from:0,to:values.count,by:50) {
                try Task.checkCancellation()
                let batch = Array(values[start..<min(values.count,start+50)])
                do {
                    struct Result:Decodable {let projects:[Project]}
                    let response:Result = try await Core.call(.resourceIndex,[
                        "action":"sharedProjects","source":cf ? "curseforge":"modrinth","ids":batch])
                    for item in response.projects where batch.contains(item.id) && item.category != nil {resolved[item.id] = item}
                } catch is CancellationError {throw CancellationError()}
                catch {
                    if !failures.contains(error.localizedDescription) {failures.append(error.localizedDescription)}
                }
                completed += batch.count
                await progress(completed,keys.count)
            }
        }
        try Task.checkCancellation()
        return .init(found:keys.compactMap{resolved[$0]},missing:keys.filter{resolved[$0]==nil},
                     warning:failures.isEmpty ? nil:failures.prefix(2).joined(separator:"\n"))
    }

    func applying(to settings:Preferences,folder:String) throws -> Preferences {
        guard !found.isEmpty else {throw WorkbenchError("没有可导入的收藏。")}
        var result = settings
        var existing = Set(settings.projects.map(\.id))
        for project in found where existing.insert(project.id).inserted {result.projects.append(project)}
        guard result.projects.count<=2000 else {throw WorkbenchError("导入后将超过 2000 项收藏，请先整理收藏夹。")}
        if !folder.isEmpty {
            let name = folder.trimmingCharacters(in:.whitespacesAndNewlines)
            var groups = settings.resourceFolders ?? [:]
            guard !name.isEmpty,name.count<=40,name==folder,name.rangeOfCharacter(from:.controlCharacters)==nil,
                  !["全部收藏","默认收藏夹","All favorites","Default folder"].contains(where:{$0.caseInsensitiveCompare(name) == .orderedSame}),
                  groups[name] != nil || (groups.count<200 && !groups.keys.contains(where:{$0.caseInsensitiveCompare(name) == .orderedSame}))
            else {throw WorkbenchError("请更换收藏夹名称，或选择已有收藏夹。")}
            groups[name,default:[]].formUnion(found.map(\.id))
            result.resourceFolders = groups
        }
        return result
    }
}

struct FavoriteImportSheet:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.dismiss) private var dismiss
    @State private var code = ""
    @State private var folder = ""
    @State private var creating = false
    @State private var newName = ""
    @State private var task:Task<Void,Never>?
    @State private var progress = 0
    @State private var total = 0
    @State private var preview:FavoriteImport?
    @State private var error:String?
    private var names:[String] {[""]+Array((store.settings.resourceFolders ?? [:]).keys).sorted()}
    private var target:String {creating ? newName.trimmingCharacters(in:.whitespacesAndNewlines):folder}

    var body:some View {
        VStack(alignment:.leading,spacing:14) {
            Text("导入收藏分享码").font(.system(size:19,weight:.semibold))
            HStack(spacing:12) {
                if creating {TextField("新收藏夹名称",text:$newName).glassInput()}
                else {
                    DownloadChoice(label:"收藏夹",value:$folder,options:names,title:{$0.isEmpty ? "全部收藏":$0})
                }
                Action(title:creating ? "选择已有收藏夹":"新建收藏夹"){creating.toggle()}
            }
            if let error {Text(error).font(.callout).foregroundStyle(.orange).fixedSize(horizontal:false,vertical:true)}
            if let preview {
                Text("已核对 \(preview.found.count) 项 · 跳过 \(preview.missing.count) 项").fontWeight(.medium)
                if let warning = preview.warning {Text(warning).foregroundStyle(.orange).font(.callout)}
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:5) {
                        ForEach(preview.found) {item in
                            HStack {
                                Text(item.title).lineLimit(1)
                                Spacer()
                                Text(item.platformTitle+" · "+NativeText.localized(item.category?.rawValue ?? "资源")).font(.caption)
                            }.padding(8).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                        }
                        if !preview.missing.isEmpty {
                            Text(NativeText.localized("无法核实 · ")+preview.missing.joined(separator:NativeText.active == "en" ? ", ":"、"))
                                .font(.caption).foregroundStyle(.orange).textSelection(.enabled)
                                .fixedSize(horizontal:false,vertical:true)
                        }
                    }
                }
            } else if task != nil {
                Spacer()
                ProgressView("正在向平台核对收藏项目 · \(progress)/\(total)",value:Double(progress),total:Double(max(1,total)))
                Spacer()
            } else {
                Text("粘贴 PCL 收藏分享码。仅向项目所属的资源平台查询未收藏的编号，不会自动下载或运行文件。")
                    .font(.callout).fixedSize(horizontal:false,vertical:true)
                TextEditor(text:$code).font(.system(size:12,design:.monospaced)).scrollContentBackground(.hidden)
                    .padding(8).background(style.selection,in:RoundedRectangle(cornerRadius:10))
            }
            HStack(spacing:10) {
                Action(title:"取消"){task?.cancel();dismiss()}.keyboardShortcut(.cancelAction)
                Spacer()
                if let preview {
                    Action(title:"返回"){self.preview = nil;error = nil}
                    if !preview.missing.isEmpty {Action(title:"重试"){resolve()}}
                    Action(title:preview.missing.isEmpty ? "确认导入":"只导入可用的项目",prominent:true){apply(preview)}
                        .disabled(preview.found.isEmpty || (creating && target.isEmpty))
                } else if task == nil {
                    Action(title:"读取项目",prominent:true){resolve()}.disabled(code.isEmpty || store.preview)
                }
            }
        }.padding(20).frame(width:590,height:448).background(style.paper).foregroundStyle(style.ink)
            .environment(\.colorScheme,style.dark ? .dark:.light)
            .onAppear {folder = store.favoriteFolder}
            .onDisappear {task?.cancel()}
    }
    private func resolve() {
        guard task==nil,!store.preview else {return}
        error = nil
        do {
            let keys = try FavoriteShareCode.decode(code)
            preview = nil
            total = keys.count
            task = Task {
                defer {task = nil}
                do {
                    let result = try await FavoriteImport.resolve(keys,known:store.settings.projects) {count,_ in progress = count}
                    guard !Task.isCancelled else {return}
                    withAnimation(style.spring) {preview = result}
                } catch is CancellationError {}
                catch {self.error = error.localizedDescription}
            }
        } catch {self.error = error.localizedDescription}
    }
    private func apply(_ preview:FavoriteImport) {
        guard !store.preview else {return}
        do {
            if creating && names.contains(where:{$0.caseInsensitiveCompare(target) == .orderedSame}) {
                throw WorkbenchError("同名收藏夹已存在，请选择已有收藏夹。")
            }
            store.settings = try preview.applying(to:store.settings,folder:target)
            store.favoriteFolder = target
            if let kind = preview.found.first?.category {store.favoriteCategory = kind}
            store.show("已导入 \(preview.found.count) 个项目"+(preview.missing.isEmpty ? "":"，跳过 \(preview.missing.count) 个"))
            dismiss()
        } catch {self.error = error.localizedDescription}
    }
}
