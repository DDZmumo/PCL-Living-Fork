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
    @EnvironmentObject private var store: WorkbenchStore
    @State private var source = ""
    @State private var target = ""
    @State private var plan: LocalSyncPlan?
    @State private var selected = Set<String>()
    @State private var confirming = false
    @State private var loading = false
    @State private var failure: String?

    private var input: Parameters {
        ["root": store.root.path, "gameVolume": store.settings.gameVolume ?? "", "source": source, "target": target]
    }
    private var disabled: Bool {
        store.locked || store.preview || store.scanning || loading || source.isEmpty || target.isEmpty || source == target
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
                    Button(selected.count == plan.rows.count ? "取消全选" : "全选") {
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
                    Toggle(isOn: Binding(get: { selected.contains(change.id) }, set: {
                        if $0 { selected.insert(change.id) } else { selected.remove(change.id) }
                    })) {
                        HStack {
                            Text(change.title)
                            Spacer()
                            Text(change.before + "  →  " + change.after)
                                .font(.callout).lineLimit(2).truncationMode(.middle)
                                .help(change.id + "\n" + change.before + " → " + change.after)
                        }
                    }.toggleStyle(.checkbox)
                }
            }
        }
    }

    var body: some View {
        Surface(title: "游戏设置同步") {
            Text("从一个实例复制设置到另一个实例。仅列出双方已有的按键、鼠标、视野、音量等设置差异。")
                .font(.callout).opacity(0.8).fixedSize(horizontal: false, vertical: true)
            if store.scan.instances.count < 2 {
                Label("当前游戏目录需要至少两个实例。", systemImage: "info.circle")
            } else {
                Picker("来源实例", selection: $source) {
                    Text("选择来源").tag("")
                    ForEach(store.scan.instances) { Text($0.title).tag($0.id) }
                }.disabled(loading)
                Picker("目标实例", selection: $target) {
                    Text("选择目标").tag("")
                    ForEach(store.scan.instances.filter { $0.id != source }) { Text($0.title).tag($0.id) }
                }.disabled(loading)
                HStack {
                    if loading { ProgressView().controlSize(.small) }
                    Spacer()
                    Action(title: "预览差异", symbol: "list.bullet.rectangle") { preview() }.disabled(disabled)
                }
                if let failure { Text(failure).foregroundStyle(.orange) }
            }
        }
        .onAppear { if source.isEmpty { source = store.current?.id ?? "" } }
        .onChange(of: source) { _ in reset(); if target == source { target = "" } }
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
