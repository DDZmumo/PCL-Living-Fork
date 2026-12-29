// SPDX-License-Identifier: MPL-2.0
import SwiftUI

private struct PersonalChange:Identifiable {
    let action:String
    let title:String
    let note:String
    let input:Parameters
    let stamp:String
    let id = UUID()
}

struct PersonalOptionsEditor:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let instance:String?
    @State private var plan:PersonalOptionsPlan?
    @State private var problem:String?
    @State private var retry = 0
    @State private var local = false
    @State private var query = ""
    @State private var opened = Set(["选项"])
    @State private var changes:[String:String] = [:]
    @State private var pending:PersonalChange?
    @State private var capture:PersonalOptionsPlan.Option?
    private var target:String? {instance ?? store.current?.id}
    private var path:String? {target.map(store.key)}
    private var options:InstanceSettings {path.flatMap{store.settings.overrides[$0]} ?? InstanceSettings()}
    private var enabled:Bool {store.settings.personalSync == true}
    private var independent:Bool {options.independentOptions == true}
    private var shared:Bool {target.map(store.isShared) == true}
    private var selected:Set<String> {store.settings.personalKeys ?? plan?.allKeys ?? []}
    private var busy:Bool {store.locked || store.scanning || store.preview || plan == nil}
    private var hasChanges:Bool {!changes.isEmpty}
    private var chosen:[PersonalOptionsPlan.Option] {plan?.rows.filter{selected.contains($0.id)} ?? []}
    private var applicable:Int {chosen.filter{$0.changed && $0.conflict == nil}.count}
    private var description:String {
        if !enabled {return "全局同步已关闭。你仍可编辑方案或手动同步。"}
        if independent {return "此版本使用独立设置，启动时不会同步。"}
        if selected.isEmpty {return "尚未选择同步项目。"}
        if chosen.allSatisfy({$0.saved == nil}) {return "请从已运行过的版本导入，或在下方编辑全局方案。"}
        return store.settings.personalWriteBack == true ? "启动前应用选中的项目，正常退出后回写游戏内的修改。":"启动前应用选中的项目，退出时保留原有全局方案。"
    }
    private var identity:String {
        [store.settings.directoryKey(store.root),target ?? "",String(shared),String(store.revision),String(retry)].joined(separator:"\n")
    }
    private var request:Parameters {store.settings.personalRequest(target,root:store.root,storage:store.storage)}
    private func exclude(_ flag:Bool) {
        guard let path else {return}
        var updated = options
        updated.independentOptions = flag ? true:nil
        store.settings.overrides[path] = updated == InstanceSettings() ? nil:updated
    }
    private func load() async {
        plan = nil
        pending = nil
        problem = nil
        changes = [:]
        capture = nil
        if store.preview {
            plan = PersonalOptionsPlan(stamp:"",message:"",source:nil,updated:nil,hasFile:false,rows:[])
            return
        }
        let revision = identity
        var input = request
        // Calculate every row for the side-by-side view. Selection is applied
        // to the checked request when the user commits, not to this snapshot.
        input["keys"] = nil
        do {
            let result:PersonalOptionsPlan = try await Core.call(.personalOptions,input)
            guard !Task.isCancelled,identity == revision else {return}
            plan = result
            if !result.hasFile {local = false}
        } catch {
            if !Task.isCancelled,identity == revision {problem = error.localizedDescription}
        }
    }
    private func preview(_ action:String,_ title:String,_ note:String,fields:Parameters = [:]) {
        guard !busy,let plan else {return}
        var input = request
        input["action"] = action
        input["stamp"] = plan.stamp
        for (name,value) in fields {input[name] = value}
        let caution = shared && ["editLocal","apply"].contains(action) ? "\n此文件由多个版本共用。":""
        pending = PersonalChange(action:action,title:title,note:NativeText.message(note)+NativeText.localized(caution),input:input,stamp:plan.stamp)
    }
    private func commit(_ change:PersonalChange) {
        guard !busy,change.stamp == plan?.stamp else {return}
        var input = change.input
        input["confirmed"] = true
        let key = path
        store.perform(change.title,cancellable:false) { _ in
            let result:PersonalOptionsPlan = try await Core.call(.personalOptions,input)
            if change.action == "editLocal",let key,store.settings.personalSync == true {
                var value = store.settings.overrides[key] ?? InstanceSettings()
                value.independentOptions = true
                store.settings.overrides[key] = value
            }
            changes = [:]
            store.resourcesChanged()
            return result.message
        }
    }
    private var header:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack(spacing:16) {
                LauncherGlyph(symbol:"slider.horizontal.3",size:25).frame(width:52,height:52)
                    .background(style.ink.opacity(0.14),in:Circle())
                VStack(alignment:.leading,spacing:6) {
                    Text("个人游戏设置同步").font(.system(size:20,weight:.semibold))
                    Text(NativeText.localized(description)).font(.system(size:13)).opacity(0.85).fixedSize(horizontal:false,vertical:true)
                }.frame(maxWidth:.infinity,alignment:.leading)
                Toggle("开启全局同步",isOn:Binding(get:{enabled},set:{store.settings.personalSync = $0}))
                    .labelsHidden().toggleStyle(GlassSwitch()).disabled(busy)
            }
            if let plan {
                let saved = chosen.filter{$0.saved != nil}.count
                Text(NativeText.format("已选 {0} 项 · 已保存 {1} 项 · {2} 项差异",chosen.count,saved,applicable) +
                     (plan.updated.map{NativeText.localized(" · 更新于 ")+$0} ?? ""))
                    .font(.system(size:12.5)).opacity(0.83)
                if !plan.hasFile,let target {
                    Text("「\(target)」尚未生成 options.txt。可以先编辑全局方案。").font(.callout)
                }
                ViewThatFits(in:.horizontal) {
                    HStack(spacing:8){importButton;transferButtons}
                    VStack(alignment:.leading,spacing:8){importButton;HStack{transferButtons}}
                }.disabled(busy || hasChanges)
            }
        }.padding(.horizontal,22).padding(.vertical,18)
            .background(LinearGradient(colors:[style.ink.opacity(0.12),.clear],startPoint:.topLeading,endPoint:.center))
            .frosted(radius:16)
    }
    private var importButton:some View {
        let count = chosen.filter{$0.local != nil}.count
        return Action(title:"从当前版本导入全局设置",prominent:true) {
            preview("import","导入全局设置","将从「\(target ?? "")」导入 \(count) 项选中的有效设置，替换全局方案中的对应项。")
        }.disabled(count == 0 || chosen.contains{$0.conflict != nil})
    }
    @ViewBuilder private var transferButtons:some View {
        Action(title:"从全局同步") {
            preview("apply","应用全局设置","将用全局方案替换「\(target ?? "")」中的 \(applicable) 项设置。原文件会备份为 options.txt.pcl-backup。")
        }.disabled(applicable == 0)
        Action(title:"回写到全局") {
            preview("writeBack","回写到全局","将「\(target ?? "")」中 \(applicable) 项不同的设置写回全局方案。")
        }.disabled(applicable == 0)
    }
    private var policy:some View {
        SettingsGroup(title:"版本") {
            SettingsRow(title:"当前游戏版本",note:instance == nil ? "跟随主界面选择的版本。":"当前正在管理的版本。") {
                Text(target ?? NativeText.localized("尚未选择游戏版本")).lineLimit(1).truncationMode(.middle)
            }
            Divider()
            SettingsRow(title:"最近导入来源") {
                Text(plan?.source ?? NativeText.localized("尚未导入")).lineLimit(1).truncationMode(.middle)
            }
            if target != nil {
                Divider()
                SettingsRow(title:"此版本策略",note:shared ? "多个版本共用 options.txt，排除本版本不会拆分已共享的文件。":"保留独立设置后，自动同步和回写将跳过本版本。") {
                    GlassChoice(title:"此版本策略",selection:Binding(get:{independent},set:exclude),values:[false,true]) {
                        $0 ? "保留此版本的个人设置":"跟随全局设置"
                    }
                }
            }
            Divider()
            SettingsRow(title:"退出时回写",note:"同步开启时，正常退出后回写游戏内的更改。冲突项留待你确认。") {
                Toggle("退出时回写",isOn:Binding(get:{store.settings.personalWriteBack == true},
                    set:{store.settings.personalWriteBack = $0})).labelsHidden().toggleStyle(GlassSwitch())
            }
        }.disabled(busy)
    }
    @ViewBuilder private func conflicts(_ items:[PersonalOptionsPlan.Option])->some View {
        if !items.isEmpty {
            SettingsGroup(title:"待处理的同步冲突") {
                ForEach(items) {entry in
                    if items.first?.id != entry.id {Divider()}
                    if let values = entry.conflict {
                        SettingsRow(title:entry.title,note:"原值 \(values.baseline ?? "—") · 全局 \(values.profile ?? "—") · 游戏 \(values.game ?? "—")") {
                            ForEach([false,true],id:\.self) {game in
                                Action(title:game ? "采用游戏修改":"保留全局") {
                                    preview("resolve","处理同步冲突",NativeText.format("「{0}」将采用{1}。",NativeText.message(entry.title),NativeText.localized(game ? "游戏中的修改":"现有全局设置")),
                                            fields:["key":entry.id,"useGame":game])
                                }
                            }
                        }
                    }
                }
            }.disabled(busy || hasChanges)
        }
    }
    private func membership(_ keys:Set<String>)->Binding<Bool> {
        Binding(get:{keys.isSubset(of:selected)},set:{enabled in
            let result = enabled ? selected.union(keys):selected.subtracting(keys)
            store.settings.personalKeys = result == plan?.allKeys ? nil:result
        })
    }
    private func set(_ value:String,for row:PersonalOptionsPlan.Option) {
        changes[row.id] = value == (local ? row.local:row.saved) ? nil:value
    }
    private func binding(_ row:PersonalOptionsPlan.Option)->Binding<String> {
        Binding(get:{changes[row.id] ?? (local ? row.local:row.saved ?? row.local) ?? row.fallback},
                set:{set($0,for:row)})
    }
    private func editing(_ row:PersonalOptionsPlan.Option)->some View {
        let title = NativeText.message(row.title)+(changes[row.id] == nil ? "":NativeText.localized(" · 已改"))
        let note = NativeText.format("全局 {0}  ·  本版 {1}",NativeText.keyBinding(row.savedLabel ?? "未保存"),NativeText.keyBinding(row.localLabel ?? "—"))
        return HStack(spacing:12) {
            Toggle(NativeText.format("同步{0}",NativeText.message(row.title)),isOn:membership([row.id])).labelsHidden().toggleStyle(WorkbenchCheckBox())
            SettingsRow(title:title,note:note) {
                PersonalValueControl(option:row,value:binding(row)){capture = row}
                    .disabled(row.conflict != nil || (local && !row.hasLocal))
            }
        }.disabled(busy)
    }
    @ViewBuilder private func category(_ name:String,rows:[PersonalOptionsPlan.Option]) -> some View {
        let filter = query.trimmingCharacters(in:.whitespacesAndNewlines)
        let visible = rows.filter {row in
            filter.isEmpty || [row.title,name,row.id,row.savedLabel ?? "",row.localLabel ?? ""].contains{$0.localizedCaseInsensitiveContains(filter)}
        }
        if !visible.isEmpty {
            let expanded = opened.contains(name) || !filter.isEmpty
            let keys = Set(rows.map(\.id))
            VStack(alignment:.leading,spacing:0) {
                HStack(spacing:12) {
                    Toggle("同步整组",isOn:membership(keys)).labelsHidden().toggleStyle(WorkbenchCheckBox()).disabled(busy)
                    Button {
                        withAnimation(style.spring){if expanded {opened.remove(name)} else {opened.insert(name)}}
                    } label:{
                        HStack {
                            Text(NativeText.localized(name)).font(.system(size:15,weight:.semibold))
                            Spacer()
                            Text("已选 \(keys.intersection(selected).count) / \(keys.count)").font(.caption).opacity(0.82)
                            Image(systemName:"chevron.right").rotationEffect(.degrees(expanded ? 90:0))
                        }.contentShape(Rectangle())
                    }.buttonStyle(Feedback()).disabled(!filter.isEmpty)
                }.frame(minHeight:54)
                if expanded {
                    ForEach(visible){row in
                        Divider()
                        editing(row)
                    }
                }
            }.padding(.horizontal,16).frosted(radius:12)
        }
    }
    private var editingTools:some View {
        VStack(alignment:.leading,spacing:10) {
            HStack(spacing:6) {
                ResourceFilter(title:"编辑全局方案",symbol:"globe",selected:!local){local = false}
                    .disabled(hasChanges)
                ResourceFilter(title:"编辑本版本",symbol:"cube",selected:local){local = true}
                    .disabled(hasChanges || plan?.hasFile != true)
                Spacer()
                if hasChanges {Action(title:"放弃修改"){changes = [:]}}
                Action(title:"保存",prominent:true) {
                    let note = local ? "将修改当前版本的 \(changes.count) 项设置，保留原文件备份。开启同步时会将此版本设为独立。" :
                        "将保存 \(changes.count) 项全局设置。启用同步后，其他版本将在启动时使用勾选的项目。"
                    preview(local ? "editLocal":"edit",local ? "保存此版本设置":"保存全局设置",note,fields:["changes":changes])
                }.disabled(!hasChanges || busy)
            }
            LocalSearch(query:$query,prompt:"搜索同步项目、全局值或此版本的按键") {retry += 1}
                .disabled(hasChanges)
        }.padding(14).frosted(radius:12)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:18) {
            header
            if let plan {
                policy
                conflicts(plan.conflicts)
                editingTools
                ForEach(plan.categories,id:\.self) {name in
                    category(name,rows:plan.rows.filter{$0.category == name})
                }
                if hasChanges {editingTools}
            } else if let problem {
                Setting(title:"读取个人设置失败",note:problem){Action(title:"重试"){retry += 1}}.padding(16).frosted()
            } else if !store.preview {ProgressView().controlSize(.small).frame(maxWidth:.infinity)}
        }
        .task(id:identity){await load()}
        .alert(NativeText.localized(pending?.title ?? "保存设置"),isPresented:Binding(get:{pending != nil},set:{if !$0 {pending = nil}}),presenting:pending) {change in
            Button("取消",role:.cancel){}
            Button("确认"){commit(change)}
        } message:{change in Text(verbatim:change.note)}
        .popover(item:$capture) {row in
            let others = (plan?.rows ?? []).filter{$0.id != row.id && $0.kind == "key"}
            PersonalKeyCapture(title:row.title,initial:binding(row).wrappedValue,others:others.map{($0.title,binding($0).wrappedValue)}) {value in
                if let value {set(value,for:row)}
                capture = nil
            }
        }
    }
}
