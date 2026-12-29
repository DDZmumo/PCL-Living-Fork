// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct LocalSyncPlan: Decodable {
    struct Change: Decodable, Identifiable {
        let id, title, category, before, after: String
    }
    let stamp: String
    let rows: [Change]
    let applied: Bool
}

struct LocalSyncContent: View {
    var initialSource:String? = nil
    @EnvironmentObject private var store: WorkbenchStore
    @State private var source = ""
    @State private var target = ""
    @State private var plan: LocalSyncPlan?
    @State private var selected = Set<String>()
    @State private var confirming = false
    @State private var loading = false
    @State private var failure: String?
    @State private var transfer = false

    private var input: Parameters {
        ["root": store.root.path, "gameVolume": store.settings.gameVolume ?? "", "source": source, "target": target,
         "sourceShared": store.isShared(source), "targetShared": store.isShared(target)]
    }
    private var disabled: Bool {
        store.locked || store.preview || store.scanning || loading || source.isEmpty || target.isEmpty ||
        store.resourceScope(source) == store.resourceScope(target)
    }

    private func reset() {
        plan = nil
        failure = nil
        confirming = false
        selected.removeAll()
    }

    private func preview() {
        guard !disabled else { return }
        reset()
        let request = input
        let revision = store.revision
        loading = true
        Task {
            defer { loading = false }
            do {
                let result: LocalSyncPlan = try await Core.call(.syncOptions, request)
                guard revision == store.revision, request["root"] as? String == store.root.path else { return }
                plan = result
            } catch { failure = error.localizedDescription }
        }
    }

    private func apply() {
        guard let plan, !disabled, !selected.isEmpty else { return }
        var request = input
        request["keys"] = Array(selected)
        request["stamp"] = plan.stamp
        request["commit"] = true
        let name = target
        reset()
        store.perform("同步游戏设置", cancellable: false) { _ in
            let result: LocalSyncPlan = try await Core.call(.syncOptions, request)
            guard result.applied else { throw WorkbenchError("未写入设置，请重新预览。") }
            store.resourcesChanged()
            return "已向「\(name)」同步 \(result.rows.count) 项游戏设置"
        }
    }

    @ViewBuilder private func changes(_ plan: LocalSyncPlan) -> some View {
        if plan.rows.isEmpty {
            EmptyViewHint(symbol: "checkmark.circle", title: "没有需要同步的设置", note: "两个实例中可同步的现有设置没有差异。")
        } else {
            Surface(title: "选择要同步的项目") {
                HStack {
                    Action(title:selected.count == plan.rows.count ? "取消全选" : "全选") {
                        selected = selected.count == plan.rows.count ? [] : Set(plan.rows.map(\.id))
                    }
                    Text("已选 \(selected.count) / \(plan.rows.count)").font(.callout)
                    Spacer()
                    Action(title: "同步到目标实例", symbol: "arrow.right", prominent: true) {
                        confirming = true
                    }.disabled(selected.isEmpty || disabled)
                }
                ForEach(plan.rows, id: \.id) { change in
                    if plan.rows.first(where: { $0.category == change.category })?.id == change.id {
                        Divider()
                        Text(change.category).font(.headline)
                    }
                    HStack(spacing:14) {
                        Text(change.title)
                        Spacer()
                        Text(change.before + "  →  " + change.after)
                            .font(.callout).lineLimit(2).truncationMode(.middle)
                            .help(change.id + "\n" + change.before + " → " + change.after)
                        Toggle(change.title,isOn: Binding(get: { selected.contains(change.id) }, set: {
                            if $0 { selected.insert(change.id) } else { selected.remove(change.id) }
                        })).labelsHidden().toggleStyle(GlassSwitch())
                    }
                }
            }
        }
    }

    var body:some View {
        HStack(spacing:5) {
            ResourceFilter(title:"个人游戏设置",symbol:"slider.horizontal.3",selected:!transfer){transfer = false}
            ResourceFilter(title:"实例间复制",symbol:"arrow.left.arrow.right",selected:transfer){transfer = true}
            Spacer()
        }.padding(8).frosted(radius:10)
        if transfer {copyEditor}
        else {PersonalOptionsEditor(instance:initialSource)}
    }
    @ViewBuilder private var copyEditor: some View {
        SettingsGroup(title: "游戏设置同步") {
            SettingsRow(title:"同步范围",note:"从一个实例复制设置到另一个实例。仅列出双方已有的按键、鼠标、视野、音量等设置差异。") {EmptyView()}
            if store.scan.instances.count < 2 {
                Label("当前游戏目录需要至少两个实例。", systemImage: "info.circle").padding(.vertical,14)
            } else {
                Divider()
                SettingsRow(title:"来源实例") {
                    SettingsInstancePicker(title:"选择来源",selection:$source,instances:store.scan.instances)
                }.disabled(loading)
                Divider()
                SettingsRow(title:"目标实例") {
                    SettingsInstancePicker(title:"选择目标",selection:$target,instances:store.scan.instances.filter{
                        store.resourceScope($0.id) != store.resourceScope(source)
                    })
                }.disabled(loading)
                HStack {
                    if loading { ProgressView().controlSize(.small) }
                    Spacer()
                    Action(title: "预览差异", symbol: "list.bullet.rectangle") { preview() }.disabled(disabled)
                }.padding(.bottom,12)
                if let failure { Text(failure).foregroundStyle(.orange).padding(.bottom,12) }
            }
        }
        .onAppear { if source.isEmpty { source = initialSource ?? store.current?.id ?? "" } }
        .onChange(of: source) { _ in reset(); if store.resourceScope(target) == store.resourceScope(source) { target = "" } }
        .onChange(of: target) { _ in reset() }
        .onChange(of: store.revision) { _ in reset() }
        .onChange(of: store.settings.directoryKey(store.root)) { _ in reset(); source = ""; target = "" }
        .alert("同步到「\(target)」？", isPresented: $confirming) {
            Button("取消", role: .cancel) {}
            Button("确认同步") { apply() }
        } message: {
            Text("将从「\(source)」复制已选的 \(selected.count) 项设置。目标实例的原配置会备份为 options.txt.pcl-backup，并替换上次备份。")
        }
        if let plan { changes(plan) }
    }
}
