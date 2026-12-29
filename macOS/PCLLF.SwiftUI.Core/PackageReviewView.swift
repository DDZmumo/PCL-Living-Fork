// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct PackageReviewView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let scope:InstanceRevision
    let status:PackageStatus
    let session:PackageSession
    let preview:PackageReview
    let dismiss:()->Void
    @State private var edits:[Int:PackageFileChoice] = [:]
    @State private var checked:[Int:PackageFileChoice] = [:]
    @State private var result:PackageReview?
    @State private var filter = 0
    @State private var query = ""
    @State private var trust = false
    @State private var unknown = false
    @State private var installer = false
    @State private var confirming = false
    @State private var checking:UUID?
    @State private var showNotices = false

    private var report:PackageReview {result ?? preview}
    private var valid:Bool {checked == edits}
    private var ready:Bool {
        scope.canWrite(store) && valid && report.errors.isEmpty && trust &&
            (!(report.requiresInstaller || report.requiresLegacy) || installer) && (!report.unknown || unknown)
    }
    private var visible:[PackageReview.File] {
        preview.changes.filter{file in
            if filter == 0 && file.previewOnly {return false}
            if filter == 1 && !file.needsChoice {return false}
            if filter == 2 && !file.canSwitch {return false}
            return query.isEmpty || file.path.localizedCaseInsensitiveContains(query) ||
                file.reason.localizedCaseInsensitiveContains(query)
        }
    }
    private func edit(_ file:PackageReview.File)->Binding<PackageFileChoice> {
        Binding(get:{edits[file.id] ?? PackageFileChoice()},set:{value in
            var normalized = value
            if normalized.chosen == file.chosen {normalized.chosen = nil}
            if normalized.disabled == file.disabled {normalized.disabled = nil}
            if normalized.chosen == false {normalized.disabled = nil}
            edits[file.id] = normalized == PackageFileChoice() ? nil:normalized
            unknown = false
            trust = false
        })
    }

    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            summary
            fileList
            if !report.warnings.isEmpty || !report.errors.isEmpty || report.skippedCount > 0 || !report.suggestions.isEmpty {
                notices
            }
            if let checking,let job = store.job(checking) {ArchiveProgress(job:job)}
            else {confirmations}
        }.alert(NativeText.format("更新「{0}」到 {1}？",scope.id,preview.version),isPresented:$confirming) {
            Button("取消",role:.cancel){}
            Button("创建还原点并更新",action:apply)
        } message:{
            Text("将应用已核对的文件和组件变更。存档与截图会保留。需要回退时，可在「更新备份」中选择本次更新前的还原点。")
        }
    }

    private var summary:some View {
        Surface(title:"更新预览") {
            HStack {
                DownloadCaption(title:preview.title + " · " + preview.version,info:session.source.title)
                Action(title:"返回",symbol:"chevron.left",run:dismiss).disabled(store.locked)
            }
            if preview.runtime {
                HStack {
                    Text(status.minecraft+" · "+status.loader).opacity(0.75)
                    Image(systemName:"arrow.right")
                    Text(preview.minecraft+" · "+preview.loader).fontWeight(.semibold)
                }.lineLimit(2)
                if let opti = preview.optiFine {Text(opti).font(.callout)}
            }
            Text("\(report.changes.filter(\.chosen).count) 项将应用，\(report.changes.filter{$0.needsChoice}.count) 项可调整，\(report.skippedCount) 项超出更新范围。")
                .font(.callout).opacity(0.84)
        }
    }
    private var fileList:some View {
        let rows = visible
        return Surface(title:"文件差异") {
            DownloadSearch(text:$query,placeholder:"搜索文件路径或原因",live:true,search:{})
            HStack {
                WorkbenchSegments(title:"差异类别",selection:$filter,entries:[
                    (0,"变更"),(1,"待核对"),(2,"模组启停"),(3,"全部")]).frame(maxWidth:380)
                Spacer(minLength:0)
                IconAction(symbol:"arrow.uturn.backward",help:"恢复默认选择") {
                    withAnimation(style.spring){edits = [:];checked = [:];result = nil;trust = false;unknown = false}
                }.disabled(edits.isEmpty)
            }
            if rows.isEmpty {Text("此分类没有匹配的文件。").opacity(0.75)}
            else {
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:4) {
                        ForEach(rows) {file in
                            PackageChangeRow(file:file,edit:edit(file))
                        }
                    }
                }.frame(height:min(390,CGFloat(rows.count)*104+CGFloat(rows.filter{$0.keys != nil}.count)*90))
            }
        }.disabled(!scope.canWrite(store))
    }
    private var notices:some View {
        DownloadGroup(title:report.errors.isEmpty ? "更新说明":"需要解决的冲突",
                      expanded:$showNotices,badge:report.errors.isEmpty ? "查看详情":"\(report.errors.count) 项冲突") {
            ScrollView {
                LazyVStack(alignment:.leading,spacing:10) {
                    ForEach(Array(report.errors.enumerated()),id:\.offset) {_,error in
                        Label(error,systemImage:"exclamationmark.triangle").foregroundStyle(.orange)
                    }
                    ForEach(Array(report.suggestions.enumerated()),id:\.offset) {_,suggestion in
                        Label(suggestion.path+" · "+suggestion.details,systemImage:"lightbulb")
                    }
                    ForEach(Array(report.warnings.enumerated()),id:\.offset) {_,note in
                        Label(note,systemImage:"info.circle")
                    }
                    if report.skippedCount > 0 {
                        Text("保留原状的文件（\(report.skippedCount)）").fontWeight(.medium)
                        ForEach(report.skipped,id:\.self) {path in Text(path).lineLimit(2)}
                        if report.skippedCount > report.skipped.count {Text("仅显示前 \(report.skipped.count) 项。")}
                    }
                }.frame(maxWidth:.infinity,alignment:.leading).textSelection(.enabled)
                    .font(.callout).fixedSize(horizontal:false,vertical:true)
            }.frame(height:210)
        }.onAppear{showNotices = !report.errors.isEmpty}
    }

    @ViewBuilder private var confirmations:some View {
        Surface(title:"确认更新") {
            if !valid {
                Setting(title:"选择已更改",note:"应用前需重新核对最终模组组合及配置冲突。") {
                    Action(title:"复查所选组合",prominent:true,run:review)
                }
            } else if !report.errors.isEmpty {
                Label("请根据冲突提示调整对应文件，再复查所选组合。",systemImage:"exclamationmark.triangle")
            } else {
                if report.unknown {
                    Toggle("已了解部分依赖或兼容性无法确认，仍继续更新",isOn:$unknown)
                }
                if report.requiresInstaller || report.requiresLegacy {
                    Toggle(report.requiresLegacy ? LegacyVersion.consent:"允许下载、校验并运行所选组件的官方安装器",isOn:$installer)
                }
                Toggle("我信任整合包来源并已核对文件差异",isOn:$trust)
                HStack {
                    Text("更新前自动创建还原点。").font(.callout).opacity(0.8)
                    Spacer()
                    Action(title:"应用更新",symbol:"arrow.triangle.2.circlepath",prominent:true){confirming = true}
                        .disabled(!ready)
                }
            }
        }.toggleStyle(WorkbenchCheckBox()).disabled(!scope.canWrite(store))
    }

    private func review() {
        guard scope.canWrite(store) else {return}
        let snapshot = edits
        let args = session.request(scope,action:"review",proof:preview.proof,edits:snapshot)
        checking = store.perform("复查整合包更新") {report in
            defer {withExtendedLifetime(session){}}
            let next:PackageReview = try await Core.call(.packUpdate,args,report:report)
            try Task.checkCancellation()
            if scope.current(in:store) {
                result = next
                checked = snapshot
                showNotices = !next.errors.isEmpty || next.unknown
            }
            return next.errors.isEmpty ? "已复查所选文件":"仍有需要处理的依赖冲突"
        }
    }
    private func apply() {
        guard ready else {return}
        var input = store.withProtection(session.request(scope,action:"apply",proof:preview.proof,edits:edits),for:scope.id)
        input["approved"] = true
        input["allowUnknown"] = report.unknown && unknown
        input["acceptInstaller"] = report.requiresInstaller && installer
        input["acceptLegacy"] = report.requiresLegacy && installer
        input["java"] = store.settings.executable(scope.id,in:store.root)
        store.settings.attachJava(to:&input)
        checking = store.perform("更新整合包 · "+preview.title) {report in
            defer {withExtendedLifetime(session){}}
            let result:PublishedFile = try await Core.call(.packUpdate,input,report:report)
            store.refresh()
            return "已更新 "+result.id+"，可在「更新备份」中回退"
        }
    }
}

private struct PackageChangeRow:View {
    @Environment(\.workbench) private var style
    let file:PackageReview.File
    @Binding var edit:PackageFileChoice
    private var chosen:Bool {edit.chosen ?? file.chosen}
    private var disabled:Bool {edit.disabled ?? file.disabled}
    private func keyChoice(_ key:PackageReview.Conflict)->Binding<Bool> {
        Binding(get:{edit.keys.contains(key.id)},set:{useAuthor in
            if useAuthor {edit.keys.insert(key.id)} else {edit.keys.remove(key.id)}
        })
    }
    var body:some View {
        VStack(alignment:.leading,spacing:8) {
            HStack(alignment:.firstTextBaseline,spacing:10) {
                Text(file.title).fontWeight(.medium).frame(minWidth:60,alignment:.leading)
                Text(file.path).lineLimit(2).truncationMode(.middle).help(file.path).textSelection(.enabled)
                Spacer(minLength:0)
                if file.canChoose {
                    Toggle(file.title == "停用个人模组" ? "停用" : file.title == "移除" ? "移除":"采用作者版本",
                           isOn:Binding(get:{chosen},set:{edit.chosen = $0}))
                }
                if file.canSwitch {
                    Toggle("启用",isOn:Binding(get:{!disabled},set:{edit.disabled = !$0}))
                        .disabled(file.canChoose && !chosen)
                }
            }
            if let old = file.local,old != file.path {Text(NativeText.localized("原文件 · ")+old).font(.caption).opacity(0.75)}
            if !file.reason.isEmpty {Text(file.reason).font(.caption).opacity(0.8).fixedSize(horizontal:false,vertical:true)}
            if let keys = file.keys,!keys.isEmpty {
                Text("配置冲突默认保留个人值，勾选后采用作者值。").font(.callout)
                ForEach(keys) {key in
                    Toggle(isOn:keyChoice(key)) {
                        VStack(alignment:.leading,spacing:3) {
                            Text(key.key).fontWeight(.medium)
                            Text(NativeText.format("个人值  {0}    →    作者值  {1}",key.mine,key.author)).font(.caption).textSelection(.enabled)
                        }.fixedSize(horizontal:false,vertical:true)
                    }
                }
            }
        }.padding(10).font(.system(size:13)).toggleStyle(WorkbenchCheckBox())
            .background(file.needsChoice ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:9))
    }
}
