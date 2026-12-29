// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

// This NSView receives keyDown only as the first responder of the visible binding dialog.
private struct BindingRecorder:NSViewRepresentable {
    var record:(String)->Void
    final class Receiver:NSView {
        var record:(String)->Void = {_ in}
        override var acceptsFirstResponder:Bool {true}
        override func viewDidMoveToWindow(){super.viewDidMoveToWindow();window?.makeFirstResponder(self)}
        override func keyDown(with event:NSEvent) {
            guard !event.isARepeat else {return}
            let known:[UInt16:String] = [36:"enter",48:"tab",49:"space",51:"backspace",53:"escape",114:"insert",115:"home",
                116:"page.up",117:"delete",119:"end",121:"page.down",123:"left",124:"right",125:"down",126:"up",
                122:"f1",120:"f2",99:"f3",118:"f4",96:"f5",97:"f6",98:"f7",100:"f8",101:"f9",109:"f10",103:"f11",111:"f12",
                24:"equal",27:"minus",30:"right.bracket",33:"left.bracket",39:"apostrophe",41:"semicolon",42:"backslash",
                43:"comma",44:"slash",47:"period",50:"grave.accent",76:"keypad.enter"]
            if let mapped = known[event.keyCode] {record("key.keyboard."+mapped);return}
            if let text = event.charactersIgnoringModifiers?.lowercased(),
               text.range(of:"^[a-z0-9]$",options:.regularExpression) != nil {record("key.keyboard."+text)}
            else {NSSound.beep()}
        }
        override func flagsChanged(with event:NSEvent) {
            let names:[UInt16:String] = [56:"left.shift",60:"right.shift",59:"left.control",62:"right.control",58:"left.alt",61:"right.alt"]
            if let value = names[event.keyCode] {record("key.keyboard."+value)}
        }
        override func mouseDown(with event:NSEvent){record("key.mouse.left")}
        override func rightMouseDown(with event:NSEvent){record("key.mouse.right")}
        override func otherMouseDown(with event:NSEvent){record(event.buttonNumber == 2 ? "key.mouse.middle":"key.mouse.\(event.buttonNumber+1)")}
    }
    func makeNSView(context:Context)->Receiver {let v = Receiver();v.record = record;return v}
    func updateNSView(_ nsView:Receiver,context:Context){nsView.record = record}
}
private struct BindingDialog:View {
    let name:String
    let set:(String)->Void
    @Environment(\.dismiss) private var close
    @State private var finished = false
    var body:some View {
        VStack(alignment:.leading,spacing:16){
            Text(name).font(.system(size:16,weight:.semibold))
            Text("请按下要绑定的按键，或在此处点击鼠标。").frame(maxWidth:.infinity,minHeight:75)
                .background(.secondary.opacity(0.08),in:RoundedRectangle(cornerRadius:6))
                .overlay(BindingRecorder(record:accept))
            HStack {
                ActionButton("取消绑定"){accept("key.keyboard.unknown")}
                Spacer()
                ActionButton("取消修改"){finished = true;close()}
            }
        }.frame(width:360).padding(24)
    }
    func accept(_ text:String) {
        guard !finished else {return}
        finished = true;close()
        if text != "key.keyboard.escape" {set(text)}
    }
}
private func keyText(_ key:String?)->String {
    guard let key else {return "未绑定"}
    switch key {
    case "key.keyboard.unknown":return "未绑定"
    case "key.mouse.left":return "鼠标左键"
    case "key.mouse.right":return "鼠标右键"
    case "key.mouse.middle":return "鼠标中键"
    default:return key.replacingOccurrences(of:"key.keyboard.",with:"").replacingOccurrences(of:"key.mouse.",with:"鼠标 ").uppercased()
    }
}

struct KeybindingsPage:View {
    @EnvironmentObject private var desk:Desk
    let item:Instance
    @State private var data:GameOptions?
    @State private var chosen:GameOptions.Bound?
    @State private var search = ""
    @State private var failure = ""
    @State private var conflicts = false
    @State private var stamp = UUID()
    var records:[GameOptions.Bound] {
        (data?.bindings ?? []).filter { b in
            (!conflicts || b.sharedCount > 1) && (search.isEmpty ||
              [b.key,b.name,b.owners,b.value ?? ""].joined(separator:" ").localizedCaseInsensitiveContains(search))
        }
    }
    var body:some View {
        LFScroll {
            LFCard(padding:12){
                HStack(spacing:9){
                    SearchBox(prompt:classic.title("PageInstanceKeybindings","SearchBox","搜索按键 / 模组名 / 文件名"),text:$search)
                    ActionButton("全部",primary:!conflicts){conflicts = false}
                    ActionButton("同键占用",primary:conflicts){conflicts = true}
                    GlyphButton("arrow.clockwise","刷新"){stamp = UUID()}
                }
            }
            LFCard("按键管理 (\(records.count))",padding:10){
                if !failure.isEmpty {Text(failure).padding(8)}
                else if data == nil {Text("正在读取按键和本地 Mod 信息").padding(8)}
                else {
                    if data?.exists == false {Text("请先运行一次游戏，生成按键配置。").foregroundStyle(.secondary).padding(8)}
                    LazyVStack(spacing:0) {
                        ForEach(records) {b in
                            HStack {
                                VStack(alignment:.leading,spacing:4){
                                    Text(b.name).lineLimit(1)
                                    Text(b.owners).font(.system(size:11)).foregroundStyle(.secondary).lineLimit(1)
                                }
                                Spacer()
                                if b.sharedCount>1 {Text("\(b.sharedCount) 项占用").font(.system(size:12)).foregroundStyle(Palette(light:desk.isLight).warning)}
                                LFButton(height:30,action:{chosen = b}) {
                                    Text(keyText(b.normalized ?? b.value)).lineLimit(1).frame(width:138)
                                }.frame(width:150)
                            }.frame(height:46).padding(.horizontal,7)
                                .disabled(!desk.canChange || data?.exists != true)
                        }
                    }
                }
            }
        }.task(id:stamp) {
            failure = "";data = nil
            do {data = try await GameOptions.read(item)}
            catch {if !Task.isCancelled {failure = localError(error)}}
        }.sheet(item:$chosen){bound in
            BindingDialog(name:bound.name){key in
                guard let data,desk.canChange else {return}
                desk.perform("保存按键配置"){_ in
                    defer {stamp = UUID()}
                    try await data.assign(item,item:bound,key:key)
                    return "已保存按键配置"
                }
            }
        }
    }
}

struct PersonalOptionsPage:View {
    @EnvironmentObject private var desk:Desk
    var instance:Instance? = nil
    @State private var data:GameOptions?
    @State private var values:[String:String] = [:]
    @State private var draft:[String:String] = [:]
    @State private var chosen:GameOptions.Definition?
    @State private var search = ""
    @State private var failure = ""
    @State private var stamp = UUID()
    let page = "PageSetupPersonal"
    var item:Instance? {instance ?? desk.current}
    var list:[GameOptions.Definition] {
        (data?.definitions ?? []).filter{search.isEmpty || ($0.key+" "+$0.title+" "+$0.category).localizedCaseInsensitiveContains(search)}
    }
    var categories:[String] {
        var result = [String]()
        for d in list where !result.contains(d.category){result.append(d.category)}
        return result
    }
    var body:some View {
        LFScroll {
            LFCard("个人游戏设置同步"){
                VStack(alignment:.leading,spacing:9){
                    if instance == nil {
                        LFCheck(title:classic.title(page,"CheckEnabled","同步个人游戏设置"),on:$desk.prefs.syncPersonal)
                    }
                    FieldLine(name:"当前游戏版本"){Text(item?.name ?? "尚未选择游戏版本").lineLimit(1)}
                    FieldLine(name:"目前导入来源版本"){Text(desk.prefs.globalSource.word ?? "尚未导入").lineLimit(1)}
                    if let item {
                        FieldLine(name:"此版本策略"){
                            Picker("此版本策略",selection:Binding(get:{desk.prefs.dontSync.contains(item.id)},set:{value in
                                if value {desk.prefs.dontSync.insert(item.id)} else {desk.prefs.dontSync.remove(item.id)}
                            })){
                                Text("跟随全局设置").tag(false)
                                Text("不同步，保留此版本的个人设置").tag(true)
                            }.labelsHidden()
                        }
                        buttons(item)
                    }
                    if !failure.isEmpty {Text(failure).foregroundStyle(Palette(light:desk.isLight).warning)}
                }.disabled(!desk.canChange)
            }
            if let item,data != nil {
                LFCard(classic.title(page,"CardSearch","选择同步项目")){
                    SearchBox(prompt:classic.title(page,"TextSearch","搜索基础按键、鼠标、视场角或音量设置"),text:$search)
                }
                ForEach(categories,id:\.self){cat in
                    ClassicGroup(cat,expanded:!search.isEmpty || cat == categories.first){
                        VStack(alignment:.leading,spacing:5){
                            ForEach(list.filter{$0.category == cat}) { opt in
                                editor(opt)
                            }
                        }.padding(.horizontal,15)
                    }
                }
                buttons(item).disabled(!desk.canChange)
            }
        }.task(id:(item?.id ?? "")+stamp.uuidString) {
            guard let item else {return}
            data = nil;failure = ""
            do {
                let current = try await GameOptions.read(item)
                data = current
                var loaded = current.entries
                for b in current.bindings where !b.saved && loaded[b.key] == nil {
                    loaded[b.key] = b.normalized
                }
                values = loaded;draft = loaded
            } catch {if !Task.isCancelled {failure = localError(error)}}
        }.sheet(item:$chosen){option in BindingDialog(name:option.title){draft[option.key] = $0}}
    }
    func buttons(_ item:Instance)->some View {
        LazyVGrid(columns:[.init(.adaptive(minimum:178),spacing:7)],alignment:.leading,spacing:8){
            ActionButton("从当前版本导入全局设置"){
                guard let data,!data.entries.isEmpty else {desk.notify("请先运行一次游戏，生成个人设置。",error:true);return}
                desk.prefs.globalOptions = data.entries;desk.prefs.globalSource = item.name
                desk.notify("已从 \(item.name) 导入全局设置。")
            }
            ActionButton("保存全局设置"){
                let keys = Set((data?.definitions ?? []).map(\.key))
                desk.prefs.globalOptions = draft.filter{keys.contains($0.key)}
                desk.prefs.globalSource = item.name;desk.notify("已保存全局设置。")
            }.disabled(draft.isEmpty || data == nil)
            ActionButton("保存此版本个人设置"){write(item,draft.filter{values[$0.key] != $0.value})}.disabled(draft == values)
            ActionButton("从全局同步"){write(item,desk.prefs.globalOptions)}.disabled(desk.prefs.globalOptions.isEmpty || data == nil)
            ActionButton("放弃修改"){stamp = UUID()}
        }
    }
    func write(_ item:Instance,_ changes:[String:String]){
        guard let data,!changes.isEmpty,desk.canChange else {return}
        let edited = changes
        desk.perform("保存此版本个人设置"){_ in
            try await GameOptions.write(item,values:edited,expected:data.hash)
            stamp = UUID();return "已保存个人设置。"
        }
    }
    @ViewBuilder func editor(_ opt:GameOptions.Definition)->some View {
        let key = opt.key
        FieldLine(name:opt.title,width:150){
            if key.hasPrefix("key_"){
                ActionButton(keyText(draft[key])){chosen = opt}
            } else if ["invertYMouse","bobView"].contains(key) {
                LFCheck(title:"启用",on:Binding(get:{draft[key] == "true"},set:{draft[key] = $0 ? "true":"false"}))
            } else {
                let fov = key == "fov",ratio = key == "mouseSensitivity" ? 200.0:100.0
                let selected = Double(draft[key] ?? "") ?? (fov ? 70:0.5)
                Slider(value:Binding(get:{selected},set:{value in draft[key] = String(value)}),
                       in:fov ? 30...110:0...1,step:fov ? 1:1/ratio)
                Text(fov ? "\(Int(selected.rounded()))°":"\(Int((selected*ratio).rounded()))%").frame(width:56)
            }
        }
    }
}
