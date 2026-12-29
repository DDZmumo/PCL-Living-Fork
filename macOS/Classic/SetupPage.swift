// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct SetupPage:View {
    @EnvironmentObject var desk:Desk
    var body:some View {
        Group {
            switch desk.areaSettings {
            case "ItemJava":JavaManagement()
            case "ItemUI":AppearancePage()
            case "ItemLink":LinkSettings()
            case "ItemUpdate":LauncherUpdatePage()
            case "ItemSystem","ItemDownload","ItemBackup":SystemSettings()
            case "ItemPersonal":PersonalOptionsPage()
            default:LaunchSettings()
            }
        }.id(desk.areaSettings)
    }
}
struct LaunchSettings:View {
    @EnvironmentObject private var desk:Desk
    var instance:Instance? = nil
    @State private var memory:CoreMemory?
    var id:String? {instance?.id}
    var page:String {id == nil ? "PageSetupLaunch":"PageInstanceSetup"}
    var independent:Bool {id.map{desk.prefs.perInstance[$0] != nil} ?? true}
    var values:Preferences {desk.prefs.forInstance(id)}
    func setting<T>(_ key:WritableKeyPath<Preferences,T>)->Binding<T> {
        Binding(get:{values[keyPath:key]},set:{v in
            if let id {
                var pref = values;pref[keyPath:key] = v
                desk.prefs.perInstance[id] = InstanceOptions(pref)
            } else {desk.prefs[keyPath:key] = v}
        })
    }
    var isolation:Binding<Int> {
        Binding(get:{desk.prefs.isolation ? desk.prefs.isolationMode:0},set:{value in
            var pref = desk.prefs
            pref.isolation = value != 0;pref.isolationMode = value
            desk.prefs = pref;desk.rescan()
        })
    }
    var body:some View {
        LFScroll {
            if let instance {
                LFCard("个人游戏设置"){
                    FieldLine(name:"个人设置同步"){
                        Picker("个人设置同步",selection:Binding(get:{desk.prefs.dontSync.contains(instance.id)},set:{keep in
                            if keep {desk.prefs.dontSync.insert(instance.id)} else {desk.prefs.dontSync.remove(instance.id)}
                        })){
                            Text("跟随全局设置").tag(false)
                            Text("不同步，保留此版本的个人设置").tag(true)
                        }.labelsHidden().disabled(!desk.canChange)
                    }
                }
            }
            Group {
                LFCard(classic.title(page,"CardArgument","启动选项")){
                    VStack(alignment:.leading,spacing:7) {
                        if id == nil {
                            FieldLine(name:classic.title(page,"LabArgumentIndie","默认版本隔离")) {
                                Picker("版本隔离",selection:isolation){
                                    Text("不启用").tag(0)
                                    Text("隔离可安装 Mod 的版本").tag(1)
                                    Text("隔离非正式版").tag(2)
                                    Text("隔离可安装 Mod 的版本与非正式版").tag(3)
                                    Text("隔离所有版本").tag(4)
                                }.labelsHidden().disabled(!desk.canChange || desk.scanning)
                                .help(classic.node(page,"ComboArgumentIndieV2")["ToolTip"] ?? "")
                            }
                        } else if let instance,instance.origin == .owned {
                            FieldLine(name:classic.title(page,"LabArgumentIndie","版本隔离")){
                                Picker("版本隔离",selection:Binding(get:{instance.game.path == instance.versionFolder.path},set:{
                                    desk.setIsolated($0,for:instance)
                                })){
                                    Text("开启").tag(true)
                                    Text("不启用").tag(false)
                                }.labelsHidden().disabled(!desk.canChange || desk.scanning)
                            }
                        }
                        FieldLine(name:"启动器可见性"){
                            Picker("启动器可见性",selection:setting(\.closeOnLaunch)) {
                                Text("游戏启动后最小化").tag(true)
                                Text("游戏启动后仍保持不变").tag(false)
                            }.labelsHidden()
                        }
                        FieldLine(name:"窗口大小") {
                            Picker("窗口大小",selection:setting(\.fullScreen)) {
                                Text("全屏").tag(true)
                                Text("自定义尺寸").tag(false)
                            }.labelsHidden().frame(maxWidth:145)
                            if !values.fullScreen {
                                NumberField(label:"宽",value:setting(\.width),limits:640...7680)
                                Text("×")
                                NumberField(label:"高",value:setting(\.height),limits:480...4320)
                            }
                        }
                        if id == nil {
                            LFCheck(title:classic.title(page,"CheckLaunchLog","显示启动日志"),on:$desk.prefs.launchShowLog).padding(.top,5)
                        }
                    }
                }
                ram
                ClassicGroup("高级选项"){
                    VStack(alignment:.leading,spacing:10){
                        FieldLine(name:"Java 虚拟机参数"){
                            SearchBox(prompt:"默认",text:setting(\.customJVMArguments))
                        }
                        FieldLine(name:"内存管理"){
                            Picker("内存管理",selection:setting(\.garbageCollector)){
                                Text("尽量使用 ZGC").tag(0)
                                Text("尽量使用分代 ZGC").tag(1)
                                Text("标准 G1GC").tag(2)
                                Text("调优 G1GC").tag(3)
                                Text("不指定（可自定义）").tag(4)
                            }.labelsHidden()
                        }
                        LFCheck(title:"自动补全游戏文件",on:setting(\.autoRepair))
                    }.padding(.horizontal,15).padding(.bottom,6)
                }
            }
            if let id,independent {
                ActionButton("恢复全局启动设置"){desk.prefs.perInstance[id] = nil}.disabled(!desk.canChange)
            }
            if id == nil {
                ActionButton(classic.title(page,"BtnSwitch","版本独立设置")){desk.openInstance("ItemSetup")}.disabled(desk.current == nil)
            }
        }.task(id:instance?.id ?? desk.current?.id){
            do {memory = try await CoreBridge.memory(instance ?? desk.current)}
            catch {if !Task.isCancelled {desk.notify(localError(error),error:true)}}
        }
    }
    var ram:some View {
        let available = memory?.steps.map{Int(($0*1024).rounded())}.filter{$0 >= 1024 && $0 <= Preferences.maxRAM} ?? []
        let steps = available.count>1 ? available:Array(stride(from:1024,through:Preferences.maxRAM,by:256))
        let ram = values.launchAutoRam ? memory?.amount ?? values.ram:values.ram
        let total = CoreBridge.totalGiB,used = max(0,total-CoreBridge.availableGiB)
        let p = Palette(light:desk.isLight)
        return LFCard("内存分配"){
            VStack(alignment:.leading,spacing:12){
                HStack(spacing:18) {
                    Picker("内存分配",selection:setting(\.launchAutoRam)) {
                        Text(classic.title(page,"RadioRamType0","自动配置")).tag(true)
                        Text(classic.title(page,"RadioRamType1","自定义")).tag(false)
                    }.pickerStyle(.radioGroup).horizontalRadioGroupLayout().labelsHidden().fixedSize()
                    Slider(value:Binding(get:{
                        Double(steps.indices.min{abs(steps[$0]-ram)<abs(steps[$1]-ram)} ?? 0)
                    },set:{n in
                        let index = Int(n.rounded())
                        if steps.indices.contains(index) {setting(\.ram).wrappedValue = steps[index]}
                    }),in:0...Double(steps.count-1),step:1).disabled(values.launchAutoRam)
                }
                GeometryReader {g in
                    let unit = g.size.width/CGFloat(max(1,total))
                    HStack(spacing:0){
                        p.muted.frame(width:unit*CGFloat(used))
                        p.tint.frame(width:unit*CGFloat(ram)/1024)
                        p.border
                    }.frame(width:g.size.width,alignment:.leading).clipped().cornerRadius(3)
                }.frame(height:8)
                HStack {
                    Text("已使用内存  " + String(format:"%.1f GB / %.1f GB",used,total)).foregroundStyle(p.muted)
                    Spacer()
                    Text("游戏分配  " + String(format:"%.1f GB",Double(ram)/1024)).foregroundStyle(p.tint)
                }.font(.system(size:12))
            }
        }
    }
}
struct NumberField:View {
    let label:String
    @Binding var value:Int
    var limits:ClosedRange<Int>
    @FocusState private var focused:Bool
    @State private var text = ""
    var body:some View {
        TextField(label,text:$text).frame(width:64).multilineTextAlignment(.center)
            .focused($focused).onSubmit{save()}.onChange(of:focused){if !$0 {save()}}
            .onAppear{text = String(value)}.onChange(of:value){if !focused {text = String($0)}}
    }
    func save(){
        if let n = Int(text) {value = min(limits.upperBound,max(limits.lowerBound,n))}
        text = String(value)
    }
}

struct JavaManagement:View {
    @EnvironmentObject var desk:Desk
    var instance:Instance? = nil
    @State private var query = ""
    let page = "PageSetupLaunch"
    var active:String {desk.prefs.forInstance(instance?.id).customJava}
    var filtered:[JVM] {desk.jvms.filter{query.isEmpty || ($0.label+" arm64 "+$0.id).localizedCaseInsensitiveContains(query)}}
    var grouped:[Int] {Set(filtered.map(\.major)).sorted(by:>)}
    var body:some View {
        LFScroll {
            LFCard(classic.title(page,"CardJavaManagement","Java 管理")){
                VStack(alignment:.leading,spacing:10){
                    FieldLine(name:"启动优先级",width:82){
                        Picker("启动优先级",selection:Binding(get:{active},set:{select($0)})){
                            Text("自动选择").tag("")
                            ForEach(desk.jvms){Text($0.label).tag($0.id)}
                            if !active.isEmpty && !desk.jvms.contains(where:{$0.id == active}){Text(active).tag(active)}
                        }.labelsHidden()
                    }
                    HStack(spacing:9){
                        ActionButton(classic.title(page,"BtnRefreshJavaManagement","刷新")){desk.rescan()}
                        ActionButton(classic.title(page,"BtnImportJavaManagement","导入")){desk.chooseJava(for:instance?.id)}
                        ActionButton(classic.title(page,"BtnToggleJavaDownload","下载 Java"),primary:true){desk.javaPicker = true}
                        if let instance {ActionButton("跟随全局设置"){desk.prefs.instanceJava[instance.id] = nil}}
                    }
                    if instance == nil {LFCheck(title:"自动下载所需的 Java",on:$desk.prefs.autoJava)}
                    SearchBox(prompt:classic.title(page,"TextJavaFilter","筛选本机 Java 的版本、发行版、架构或路径"),text:$query)
                }
            }
            if grouped.isEmpty {
                LFCard{Text(desk.scanning ? "正在搜索 Java":"没有找到匹配的 Java").foregroundStyle(.secondary)}
            }
            ForEach(grouped,id:\.self){key in
                LFCard("Java \(key)",padding:8) {
                    ForEach(filtered.filter{$0.major == key}){j in
                        HStack {
                            LFListRow(label:j.label+" · arm64",icon:"IconButtonCheck",detail:j.bin.shortPath,selected:active == j.id,height:52){select(j.id)}
                            GlyphButton("folder","打开文件位置"){desk.reveal(j.bin)}
                        }
                    }
                }
            }
        }.disabled(!desk.canChange)
    }
    func select(_ path:String){
        if let instance {desk.prefs.instanceJava[instance.id] = path}
        else {desk.prefs.customJava = path}
    }
}
struct JavaInstallerPage:View {
    @EnvironmentObject var desk:Desk
    @Environment(\.dismiss) private var dismiss
    @State private var major = 21
    @State private var version = ""
    @State private var waiting = false
    @State private var errorMessage = ""
    let available = [17:"java-runtime-gamma",21:"java-runtime-delta",25:"java-runtime-epsilon"]
    var body:some View {
        VStack(alignment:.leading,spacing:12){
            Text("下载 Java").font(.system(size:17,weight:.semibold))
            FieldLine(name:"Java 主版本"){
                Picker("Java 主版本",selection:$major) {
                    ForEach(available.keys.sorted(),id:\.self){i in Text("\(i)").tag(i)}
                }.labelsHidden().onChange(of:major){_ in version = "";errorMessage = ""}
            }
            FieldLine(name:"发行版"){Text("Mojang")}
            FieldLine(name:"架构"){Text("macOS · arm64")}
            FieldLine(name:"包类型"){Text("JRE")}
            if waiting {ProgressView().controlSize(.small)}
            if !errorMessage.isEmpty {Text(errorMessage).foregroundStyle(.secondary)}
            if !version.isEmpty {Text(version)}
            Divider()
            HStack {
                Spacer()
                ActionButton("取消"){dismiss()}.keyboardShortcut(.cancelAction)
                ActionButton("搜索"){lookup()}.disabled(waiting)
                ActionButton("下载 Java",primary:true){download()}.disabled(waiting || desk.busy)
            }
        }.padding(24).frame(width:420).onAppear{
            if let n = desk.current?.java,available[n] != nil {major = n}
        }
    }
    func lookup(){
        guard let key = available[major] else {return}
        waiting = true;errorMessage = "";version = ""
        Task {
            defer{waiting = false}
            do {
                let result = try await HTTP.json(JVM.runtimeIndex)
                guard available[major] == key else {return}
                version = result.obj("mac-os-arm64").list(key).first?.obj("version").str("name") ?? "没有找到匹配的版本"
            } catch {errorMessage = localError(error)}
        }
    }
    func download(){
        guard let key = available[major] else {return}
        dismiss()
        desk.perform("下载 Java \(major)"){report in
            let installed = try await JVM.install(key,version:major,layout:desk.layout,report:report)
            desk.rescan()
            return "已安装 " + installed.label
        }
    }
}
