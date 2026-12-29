// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct LocalBindings: Decodable {
    struct Row: Decodable, Identifiable {
        let id, name, owner, display: String
        let reset: String?
        let shared: Int
        var label:String {owner == "Minecraft" ? NativeText.message(name):name}
        var sourceLabel:String {owner == "未知归属" ? NativeText.localized(owner):owner}
        var keyLabel:String {NativeText.keyBinding(display)}
    }
    let stamp: String?
    let rows: [Row]
    let note: String
}

struct LocalKeyResult: Decodable {
    let display: String
    let conflicts: [String]
    let applied: Bool
}

struct LocalKeys: View {
    @EnvironmentObject private var store: WorkbenchStore
    let scope: LocalScope
    @State private var data: LocalBindings?
    @State private var query = ""
    @State private var conflicts = false
    @State private var selected: LocalBindings.Row?
    @State private var errorText: String?
    @State private var reload = 0
    @State private var comparing = false
    @State private var template:[String:PersonalOptionsPlan.Option] = [:]
    @State private var templateError:String?
    private struct Load:Hashable {let scope:LocalScope;let reload:Int}

    @ViewBuilder private func list(_ data: LocalBindings) -> some View {
        let text = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let matching = data.rows.filter { row in
            text.isEmpty || [row.name,row.label,row.id,row.owner,row.sourceLabel,row.display,row.keyLabel].contains { $0.localizedCaseInsensitiveContains(text) }
        }
        let collisions = matching.filter { $0.shared > 1 }.sorted { $0.display < $1.display }
        let visible = conflicts ? collisions : matching
        HStack(spacing:4) {
            ResourceFilter(title:"全部 (\(matching.count))",symbol:"list.bullet",selected:!conflicts){conflicts = false}
            ResourceFilter(title:"同键占用 (\(collisions.count))",symbol:"exclamationmark.triangle",selected:conflicts){conflicts = true}
            Spacer()
            ResourceFilter(title:"对照全局",symbol:"rectangle.split.2x1",selected:comparing){comparing.toggle()}
        }
        if comparing {
            HStack {
                Text(NativeText.message(templateError ?? (template.isEmpty ? "尚无已保存的全局按键。":"左侧为全局按键，右侧为此版本的当前绑定。")))
                    .font(.caption).opacity(0.82)
                Spacer()
                Action(title:"管理全局方案"){store.nav.push(.instance(scope.id,.sync))}
            }
        }
        if !data.note.isEmpty { Text(NativeText.message(data.note)).font(.callout).opacity(0.85) }
        if visible.isEmpty {
            Text(conflicts ? "未发现同键占用" : "没有匹配的按键").font(.system(size:14)).opacity(0.8).padding(5)
        } else {
            LazyVStack(spacing: 2) {
                ForEach(visible) { row in
                    InstanceFileRow {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(row.label).fontWeight(.medium).lineLimit(1).help(row.id)
                            Text(row.sourceLabel).font(.caption).opacity(0.72).lineLimit(1).help(row.owner)
                        }.frame(maxWidth: .infinity, alignment: .leading)
                        if row.shared > 1 {
                            Label("\(row.shared) 项共用", systemImage: "exclamationmark.triangle")
                                .font(.caption).foregroundStyle(.orange)
                        }
                        if comparing {
                            let global = template[row.id]?.savedLabel
                            Text(global.map(NativeText.keyBinding) ?? "—").font(.callout).frame(minWidth:60,alignment:.trailing)
                                .opacity(global == nil ? 0.55:1)
                            Image(systemName:global == row.display ? "equal":"arrow.right").font(.caption).opacity(0.7)
                        }
                        Action(title: row.keyLabel) { selected = row }
                            .disabled(!data.note.isEmpty || !scope.writable(store))
                            .accessibilityHint(NativeText.format("修改{0}",row.label))
                    }
                }
            }
        }
    }

    var body: some View {
        VStack(spacing:0) {
            StackPage {
                LocalSearch(query:$query,prompt:"搜索按键、功能或所属模组") {reload += 1}.frosted(radius:8)
                if let data {
                    VStack(alignment:.leading,spacing:10) {list(data)}
                        .padding(.horizontal,16).padding(.vertical,14).frosted(radius:10)
                } else if let errorText {
                    EmptyViewHint(symbol:"exclamationmark.triangle",title:"按键读取失败",note:errorText)
                } else {ProgressView().controlSize(.small).frame(maxWidth:.infinity)}
            }.disabled(selected != nil)
            if let row = selected,let stamp = data?.stamp {
                LocalCapture(scope:scope,row:row,stamp:stamp,global:template[row.id]?.saved) {selected = nil}
                    .id(row.id).padding(.leading,24).padding(.trailing,32).padding(.bottom,24)
            }
        }
        .task(id:Load(scope:scope,reload:reload)) {
            data = nil
            errorText = nil
            template = [:]
            templateError = nil
            selected = nil
            if store.preview { data = LocalBindings(stamp: nil, rows: [], note: ""); return }
            do {
                let result: LocalBindings = try await Core.call(.bindings, scope.input)
                if !Task.isCancelled && scope.current(store) { data = result }
            } catch {
                if !Task.isCancelled && scope.current(store) { errorText = error.localizedDescription }
            }
            guard !Task.isCancelled,scope.current(store) else {return}
            do {
                let input = store.settings.personalRequest(scope.id,root:store.root,storage:store.storage)
                let plan:PersonalOptionsPlan = try await Core.call(.personalOptions,input)
                if !Task.isCancelled,scope.current(store) {
                    template = Dictionary(uniqueKeysWithValues:plan.rows.filter{$0.kind == "key" && $0.saved != nil}.map{($0.id,$0)})
                }
            } catch {
                if !Task.isCancelled,scope.current(store) {templateError = error.localizedDescription}
            }
        }
    }
}

private struct LocalCapture: View {
    @EnvironmentObject private var store: WorkbenchStore
    @Environment(\.workbench) private var style
    let scope: LocalScope
    let row: LocalBindings.Row
    let stamp: String
    let global:String?
    let dismiss:()->Void
    @State private var independent = false
    private var follows:Bool {
        global != nil && store.settings.followsPersonal(scope.id,in:store.root) &&
        store.settings.personalKeys?.contains(row.id) != false
    }
    @State private var choice: String?
    @State private var proposal: LocalKeyResult?
    @State private var errorText: String?

    private func request(_ key: String) -> Parameters {
        var input = scope.input
        input["key"] = row.id
        input["stamp"] = stamp
        input["value"] = key
        return input
    }

    private func set(_ value: String?) {
        errorText = nil
        if choice != value { proposal = nil }
        choice = value
    }

    private func save() {
        guard let choice, let proposal, scope.writable(store) else { return }
        var input = request(choice)
        input["commit"] = true
        input["allowConflict"] = !proposal.conflicts.isEmpty
        let retain = independent && follows && global != choice
        dismiss()
        store.perform("修改按键", cancellable: false) { _ in
            let result: LocalKeyResult = try await Core.call(.bindKey, input)
            guard result.applied else { throw WorkbenchError("按键未应用，请刷新后再试。") }
            if retain {
                let path = store.key(scope.id)
                var options = store.settings.overrides[path] ?? InstanceSettings()
                options.independentOptions = true
                store.settings.overrides[path] = options
            }
            store.resourcesChanged()
            return NativeText.format("已将「{0}」设为 {1}",row.label,NativeText.keyBinding(result.display))
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("修改按键").font(.title2.bold())
            Text(row.label + NativeText.localized(" · 当前为 ") + row.keyLabel).lineLimit(2)
            ZStack {
                RoundedRectangle(cornerRadius:12).fill(style.selection)
                VStack(spacing: 6) {
                    Text(proposal.map{NativeText.keyBinding($0.display)} ?? NativeText.localized("请按下一个键")).font(.title3.bold())
                    Text("也可在这里按鼠标键，按 Esc 取消").font(.callout)
                }
                LocalKeyReceiver { value in
                    if let value { set(value) } else { dismiss() }
                }
            }.frame(height: 94)
            if let errorText { Text(errorText).foregroundStyle(.orange) }
            if let proposal, !proposal.conflicts.isEmpty {
                Label("这个键还用于以下操作", systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
                Text(proposal.conflicts.joined(separator: "\n")).lineLimit(6).font(.callout)
            }
            if let choice,follows,choice != global {
                Toggle("此版本保留独立设置，避免下次启动时全局方案覆盖此按键",isOn:$independent)
                    .toggleStyle(WorkbenchCheckBox())
            }
            HStack {
                if let reset = row.reset { Action(title:"恢复默认") { set(reset) } }
                if let global {Action(title:"采用全局"){set(global.components(separatedBy:":").first)}}
                Action(title:"清除绑定",tone:.caution) { set("key.keyboard.unknown") }
                Spacer()
                Action(title:"取消") {dismiss()}
                Action(title:proposal?.conflicts.isEmpty == false ? "仍然绑定":"保存",prominent:true) {save()}
                    .disabled(proposal == nil || !scope.writable(store))
            }
        }.padding(16).frosted(radius:14)
        .task(id: choice) {
            guard let choice else { return }
            do {
                let result: LocalKeyResult = try await Core.call(.bindKey, request(choice))
                if !Task.isCancelled && scope.writable(store) { proposal = result }
            } catch { if !Task.isCancelled { errorText = error.localizedDescription } }
        }
    }
}

// A first responder in the capture dock captures only its own window's input.
struct LocalKeyReceiver: NSViewRepresentable {
    let receive: (String?) -> Void
    func makeNSView(context: Context) -> Receiver { Receiver() }
    func updateNSView(_ view: Receiver, context: Context) { view.receive = receive }

    final class Receiver: NSView {
        var receive: ((String?) -> Void)?
        override var acceptsFirstResponder: Bool { true }
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                window?.makeFirstResponder(self)
            }
        }

        // macOS virtual key codes, independent of the active input source.
        static let names: [UInt16: String] = [
            0:"a",1:"s",2:"d",3:"f",4:"h",5:"g",6:"z",7:"x",8:"c",9:"v",11:"b",12:"q",13:"w",14:"e",15:"r",16:"y",17:"t",
            18:"1",19:"2",20:"3",21:"4",22:"6",23:"5",24:"equal",25:"9",26:"7",27:"minus",28:"8",29:"0",
            30:"right.bracket",31:"o",32:"u",33:"left.bracket",34:"i",35:"p",36:"enter",37:"l",38:"j",39:"apostrophe",
            40:"k",41:"semicolon",42:"backslash",43:"comma",44:"slash",45:"n",46:"m",47:"period",48:"tab",
            49:"space",50:"grave.accent",51:"backspace",56:"left.shift",57:"caps.lock",58:"left.alt",59:"left.control",
            60:"right.shift",61:"right.alt",62:"right.control",64:"f17",65:"keypad.decimal",67:"keypad.multiply",69:"keypad.add",
            71:"num.lock",75:"keypad.divide",76:"keypad.enter",78:"keypad.subtract",79:"f18",80:"f19",81:"keypad.equal",
            82:"keypad.0",83:"keypad.1",84:"keypad.2",85:"keypad.3",86:"keypad.4",87:"keypad.5",88:"keypad.6",
            89:"keypad.7",90:"f20",91:"keypad.8",92:"keypad.9",96:"f5",97:"f6",98:"f7",99:"f3",100:"f8",101:"f9",
            103:"f11",105:"f13",106:"f16",107:"f14",109:"f10",111:"f12",113:"f15",114:"insert",115:"home",
            116:"page.up",117:"delete",118:"f4",119:"end",120:"f2",121:"page.down",122:"f1",
            123:"left",124:"right",125:"down",126:"up"
        ]
        override func keyDown(with event: NSEvent) {
            if event.keyCode == 53 { receive?(nil) }
            else if let name = Self.names[event.keyCode] { receive?("key.keyboard." + name) }
            else { NSSound.beep() }
        }
        override func flagsChanged(with event: NSEvent) {
            if !event.modifierFlags.intersection([.shift, .option, .control, .capsLock]).isEmpty,
               Self.names[event.keyCode] != nil { keyDown(with: event) }
        }
        override func mouseDown(with event: NSEvent) { receive?("key.mouse.left") }
        override func rightMouseDown(with event: NSEvent) { receive?("key.mouse.right") }
        override func otherMouseDown(with event: NSEvent) {
            if (2...4).contains(event.buttonNumber) { receive?("key.mouse." + (event.buttonNumber == 2 ? "middle" : String(event.buttonNumber+1))) }
        }
    }
}
