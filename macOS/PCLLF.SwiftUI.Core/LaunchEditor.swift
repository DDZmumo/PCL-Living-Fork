// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct LaunchEditor:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    var item:Instance?
    @State private var draft = LaunchFields()
    @State private var saved = LaunchFields()
    @State private var review:LaunchFields?
    @State private var address:LaunchApprovalStore?
    @State private var expanded = false
    @State private var hints = false
    @State private var checking = false
    @State private var problem:String?
    @State private var loadFailed = false
    private var key:String {item.map{store.key($0.id)} ?? "global"}
    private var local:Bool {item != nil}
    private var empty:String {local ? "跟随全局设置":"默认"}
    private var changed:Bool {draft != saved || loadFailed}
    private var busy:Bool {checking || store.locked || store.scanning}
    private var collector:Binding<String> {
        Binding(get:{draft.collector?.rawValue ?? (local ? "inherit":"system")},
                set:{draft.collector = GameCollector(rawValue:$0)})
    }

    private func location() throws -> LaunchApprovalStore {
        try LaunchApprovalStore(storage:store.storage,root:store.root,instance:item?.id)
    }
    private func load() {
        draft = LaunchFields()
        saved = draft
        review = nil
        address = nil
        problem = nil
        loadFailed = false
        guard !store.preview else {return}
        do {
            let location = try location()
            address = location
            saved = try location.read()
            draft = saved
        } catch {problem = error.localizedDescription;loadFailed = true}
    }
    private func chooseCommand() {
        guard !busy,!store.preview else {return}
        let panel = NSOpenPanel()
        panel.title = NativeText.localized("选择启动前执行的程序")
        panel.message = NativeText.localized("请直接选择你信任的可执行文件。文件内容改变后，启动器会要求重新确认。")
        panel.treatsFilePackagesAsDirectories = true
        panel.showsHiddenFiles = true
        guard panel.runModal() == .OK,let file = panel.url,!busy else {return}
        checking = true
        let root = store.root
        Task {
            defer {checking = false}
            do {
                let approved = try await Task.detached(priority:.userInitiated){
                    try LaunchCommand(selecting:file,root:root)
                }.value
                guard try location() == address,root == store.root else {return}
                draft.command = approved
                problem = nil
            } catch {problem = error.localizedDescription}
        }
    }
    private func validate() {
        guard !busy,!store.preview,changed else {return}
        checking = true
        problem = nil
        let original = draft
        let root = store.root
        Task {
            defer {checking = false}
            do {
                let fields = try original.validated()
                if fields != LaunchFields() {
                    let target = item ?? store.current ?? Instance(id:"Minecraft",version:"1.21",loader:"原版",
                        java:21,ready:false,needsJava:false,reason:"")
                    let global = local ? try LaunchApprovalStore(storage:store.storage,root:root,instance:nil).read():fields
                    let launch = try AdvancedLaunch(item:target,selection:store.settings,root:root,global:global,
                                                    local:local ? fields:LaunchFields())
                    try await launch.validateEditor()
                }
                guard try location() == address,root == store.root,draft == original else {
                    throw WorkbenchError("当前目录或内容已变更，请重新确认。")
                }
                review = fields
            } catch {problem = error.localizedDescription}
        }
    }
    private func save(_ fields:LaunchFields) {
        guard !busy,!store.preview,let address else {return}
        do {
            guard try location() == address else {throw WorkbenchError("版本目录已变更，请重新打开启动设置。")}
            if !loadFailed {
                guard try address.read() == saved else {throw WorkbenchError("设置已在其他窗口修改，请重新打开后再试。")}
            }
            try address.saveConfirmed(fields)
            draft = fields
            saved = fields
            loadFailed = false
            problem = nil
            store.show(fields == LaunchFields() ? "已清除自定义启动设置":"已保存启动设置，下次启动时生效")
        } catch {problem = error.localizedDescription}
    }
    private func field(_ prompt:String,_ value:Binding<String>)->some View {
        TextField(NativeText.localized(prompt),text:value).glassInput().frame(width:220)
    }
    private var details:some View {
        SettingsGroup(title:"游戏窗口与信息") {
            SettingsRow(title:"游戏窗口标题",note:"留空使用默认标题，可输入 {name} 或 {version}。") {
                field(empty,$draft.title)
            }
            Divider()
            SettingsRow(title:"自定义信息",note:"显示在主菜单和 F3 界面。Minecraft 26.1 起不再支持。") {
                field(empty,$draft.information)
            }
            if local {
                Divider()
                SettingsRow(title:"自动进入服务器",note:"正常启动时直接加入。手动直连或继续单人世界时优先使用所选目标。") {
                    field("服务器地址，可附加端口",$draft.server)
                }
            }
        }
    }
    @ViewBuilder private var command:some View {
        SettingsRow(title:"启动前执行命令",note:local ? "全局命令执行后再运行这个程序。":"在 Minecraft 文件夹中直接运行已确认的程序。") {
            if draft.command != nil {
                IconAction(symbol:"xmark.circle",help:"移除命令"){draft.command = nil}
            }
            Action(title:draft.command == nil ? "选择程序…":"更换程序…",run:chooseCommand)
        }
        if let selected = draft.command {
            VStack(alignment:.leading,spacing:10) {
                Text(selected.path).font(.callout).textSelection(.enabled).lineLimit(2).truncationMode(.middle)
                TextField("程序参数，可使用独立的目录标记",text:Binding(
                    get:{draft.command?.arguments ?? ""},set:{draft.command?.arguments = $0})).glassInput()
                Toggle("等待命令执行完成后再继续启动",isOn:Binding(
                    get:{draft.command?.wait ?? true},set:{draft.command?.wait = $0})).toggleStyle(WorkbenchCheckBox())
                Text("支持 {minecraft}、{version_path}、{version_indie} 和 {java}。不运行 shell 表达式，不传递账号信息。")
                    .font(.caption).opacity(0.82).fixedSize(horizontal:false,vertical:true)
            }.padding(.bottom,14)
        }
    }
    private var advanced:some View {
        VStack(alignment:.leading,spacing:0) {
            HStack {
                Button {withAnimation(style.spring){expanded.toggle()}} label:{
                    HStack(spacing:10) {
                        Image(systemName:"chevron.right").rotationEffect(.degrees(expanded ? 90:0))
                        Text("高级选项").font(.system(size:15,weight:.semibold))
                        Spacer()
                    }.contentShape(Rectangle())
                }.buttonStyle(Feedback()).accessibilityValue(expanded ? "已展开":"已折叠")
                IconAction(symbol:"questionmark.circle",help:"参数说明"){hints = true}
                    .popover(isPresented:$hints) {helpText}
            }.frame(minHeight:54)
            if expanded {
                Divider()
                VStack(alignment:.leading,spacing:0) {
                    SettingsRow(title:"Java 虚拟机参数",note:"支持常用性能选项和普通 -D 属性，空格可用引号包裹。") {
                        Action(title:"恢复默认",tone:.caution){draft.jvm = ""}.disabled(draft.jvm.isEmpty)
                    }
                    ZStack(alignment:.topLeading) {
                        TextEditor(text:$draft.jvm).scrollContentBackground(.hidden).font(.system(size:13,design:.monospaced))
                            .padding(7).accessibilityLabel("Java 虚拟机参数")
                        if draft.jvm.isEmpty {
                            Text(NativeText.localized(local ? empty:"例如 -Xms512m -Duser.language=zh"))
                                .font(.system(size:13)).opacity(0.55).padding(12).allowsHitTesting(false)
                        }
                    }.frame(height:96).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                        .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border)).padding(.bottom,12)
                    Divider()
                    SettingsRow(title:"游戏参数",note:"附加到 Minecraft 参数末尾。") {
                        field(local ? empty:"例如 --checkGlErrors",$draft.game)
                    }
                    Divider()
                    command
                    Divider()
                    SettingsRow(title:"内存管理",note:"按实际 Java 版本选择兼容的垃圾回收器。") {
                        GlassChoice(title:"内存管理",selection:collector,
                                    values:(local ? ["inherit"]:[]) + GameCollector.allCases.map(\.rawValue)) {
                            GameCollector(rawValue:$0)?.title ?? "跟随全局设置"
                        }
                    }
                }.transition(style.motion ? .opacity.combined(with:.offset(y:-7)):.identity)
            }
            Divider()
            if let problem {
                Text(NativeText.message(problem)).foregroundStyle(.orange).font(.callout).fixedSize(horizontal:false,vertical:true).padding(.top,10)
            }
            HStack(spacing:8) {
                if checking {ProgressView().controlSize(.small)}
                Text(changed ? "更改尚未确认":"仅在本机保存，随下次启动生效。")
                    .font(.system(size:12)).opacity(0.85).fixedSize(horizontal:false,vertical:true)
                Spacer(minLength:5)
                if changed {Action(title:"取消修改",run:load)}
                Action(title:local ? "恢复全局":"重置",tone:.caution){draft = LaunchFields()}
                    .disabled(draft == LaunchFields() && !loadFailed)
                Action(title:"检查并保存",prominent:true,run:validate).disabled(!changed)
            }.padding(.vertical,12)
        }.padding(.horizontal,16).frosted(radius:12)
            .animation(style.spring,value:draft.command != nil)
    }
    private var helpText:some View {
        VStack(alignment:.leading,spacing:10) {
            Text("参数与替换标记").font(.headline)
            Text("可用 {name}、{version}、{minecraft}、{version_path}、{version_indie}、{pcl_version}、{date}、{time} 和加载器名。")
            Text("路径会作为单个参数处理，可使用 ${game_directory}、${assets_root} 等版本清单标记。")
            Text("不支持账号标记、额外代理、类路径、参数文件或覆盖登录权限。最大内存请使用分配滑块。")
            Text("高级设置只保存在本机钥匙串。切换页面前请检查并确认。")
        }.textSelection(.enabled).font(.callout).frame(width:325,alignment:.leading).padding(18)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:22) {
            details
            advanced
        }.disabled(busy)
            .task(id:key){load()}
            .alert(review == LaunchFields() ? "清除这些启动设置？":"确认启动设置？",
                   isPresented:Binding(get:{review != nil},set:{if !$0 {review = nil}}),presenting:review) {value in
                Button("取消",role:.cancel){}
                Button("确认保存"){save(value)}
            } message:{value in
                Text(NativeText.localized(local ? "仅对当前版本生效。":"对所有未单独设置的版本生效。") +
                     (value.command.map{NativeText.localized("\n启动前会运行你选择的程序\n")+$0.path+NativeText.localized("\n请只确认自己信任的程序和参数。")} ??
                      NativeText.localized("请确认参数由你本人设置，不含密码或令牌。")))
            }
    }
}
